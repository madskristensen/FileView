using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Text;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Forms;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FileView.Models;
using FileView.Services;
using Microsoft.VisualStudio.Imaging;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using TextBox = System.Windows.Controls.TextBox;
using UserControl = System.Windows.Controls.UserControl;

namespace FileView.ToolWindows
{
    public partial class FileViewControl : UserControl
    {
        private readonly ObservableCollection<FileSystemItem> _roots = new ObservableCollection<FileSystemItem>();
        private readonly List<string> _additionalAbsoluteRoots = new List<string>();
        private FileSystemItem? _rightClickedNode;
        private FileSystemItem? _editingItem;
        private bool _isCommittingEdit;
        private Point _dragStartPoint;
        private bool _isDragging;
        private MultiDirectoryWatcher? _watcher;
        private string? _baseRootPath;
        private HashSet<string>? _preSearchExpanded;

        public FileViewControl()
        {
            InitializeComponent();

            FileTree.ItemsSource = _roots;
            FileTree.PreviewMouseLeftButtonDown += OnPreviewMouseLeftButtonDown;
            FileTree.PreviewMouseMove += OnPreviewMouseMove;
            FileTree.PreviewMouseRightButtonDown += OnPreviewMouseRightButtonDown;
            FileTree.PreviewMouseRightButtonUp += OnPreviewMouseRightButtonUp;
            FileTree.MouseDoubleClick += OnMouseDoubleClick;
            FileTree.DragOver += OnDragOver;
            FileTree.Drop += OnDrop;
            FileTree.KeyDown += OnKeyDown;

            UpdateEmptyState();
        }

        internal static FileViewControl? Instance { get; private set; }

        internal FileSystemItem? RightClickedNode => _rightClickedNode;

        internal FileSystemItem? SelectedNode => FileTree.SelectedItem as FileSystemItem;

        internal string? RootPath => _baseRootPath;

        public void Attach()
        {
            Instance = this;
        }

        public void Detach()
        {
            if (ReferenceEquals(Instance, this))
            {
                Instance = null;
            }

            DisposeWatcher();
        }

        internal void LoadRoot(string? rootPath)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            try
            {
                DisposeWatcher();
                _baseRootPath = rootPath;
                _preSearchExpanded = null;
                _roots.Clear();
                _additionalAbsoluteRoots.Clear();

                if (string.IsNullOrEmpty(rootPath) || !Directory.Exists(rootPath))
                {
                    UpdateEmptyState();
                    return;
                }

                // Primary root is always the solution/git folder.
                // .folders.json is optional and only adds extra roots when present.
                var primary = CreateRootItem(rootPath!, isAdditionalRoot: false);
                primary.EnsureChildrenLoaded();
                primary.IsExpanded = true;
                _roots.Add(primary);

                LoadAdditionalRoots(rootPath!);

                _watcher = new MultiDirectoryWatcher(Dispatcher);
                _watcher.Reset(_roots);
            }
            catch (Exception ex)
            {
                ex.LogError();
                _roots.Clear();
            }

            UpdateEmptyState();
        }

        /// <summary>
        /// Adds the extra roots from .folders.json. Each entry is isolated so a single malformed
        /// path cannot prevent the primary root from loading.
        /// </summary>
        private void LoadAdditionalRoots(string rootPath)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            foreach (string stored in FoldersConfig.LoadRelativePaths(rootPath))
            {
                try
                {
                    string? absolute = FoldersConfig.ToAbsolutePath(rootPath, stored);
                    if (absolute is null || !Directory.Exists(absolute))
                    {
                        continue;
                    }

                    if (string.Equals(absolute, rootPath, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (_additionalAbsoluteRoots.Any(p => string.Equals(p, absolute, StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }

                    _additionalAbsoluteRoots.Add(absolute);
                    var extra = CreateRootItem(absolute, isAdditionalRoot: true);
                    extra.EnsureChildrenLoaded();
                    extra.IsExpanded = true;
                    _roots.Add(extra);
                }
                catch (Exception ex)
                {
                    ex.LogError();
                }
            }
        }

        internal void Clear()
        {
            DisposeWatcher();
            _roots.Clear();
            _additionalAbsoluteRoots.Clear();
            _baseRootPath = null;
            _rightClickedNode = null;
            _preSearchExpanded = null;
            UpdateEmptyState();
        }

        internal void Refresh()
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (!string.IsNullOrEmpty(_baseRootPath))
            {
                LoadRoot(_baseRootPath);
            }
        }

        internal bool HasItems => _roots.Count > 0;

        /// <summary>
        /// Collapses every loaded folder while keeping the root nodes expanded.
        /// </summary>
        internal void CollapseAll()
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            foreach (FileSystemItem root in _roots)
            {
                foreach (FileSystemItem item in root.EnumerateLoadedDescendants())
                {
                    if (item.IsDirectory)
                    {
                        item.IsExpanded = false;
                    }
                }
            }
        }

        internal void AddFolder()
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (string.IsNullOrEmpty(_baseRootPath))
            {
                VS.MessageBox.ShowError("File View", "Open a solution before adding folders.");
                return;
            }

            using (var dialog = new FolderBrowserDialog())
            {
                dialog.Description = "Select a folder to add to File View";
                dialog.ShowNewFolderButton = true;
                if (!string.IsNullOrEmpty(_baseRootPath))
                {
                    dialog.SelectedPath = _baseRootPath;
                }

                if (dialog.ShowDialog() != DialogResult.OK || string.IsNullOrWhiteSpace(dialog.SelectedPath))
                {
                    return;
                }

                AddAdditionalRoot(dialog.SelectedPath!);
            }
        }

        internal void RemoveAdditionalRoot(FileSystemItem item)
        {
            if (!item.IsAdditionalRoot)
            {
                return;
            }

            _additionalAbsoluteRoots.RemoveAll(p => string.Equals(p, item.FullPath, StringComparison.OrdinalIgnoreCase));
            _roots.Remove(item);
            PersistAdditionalRoots();
            _watcher?.Reset(_roots);
            UpdateEmptyState();
        }

        /// <summary>
        /// The item a command should act on: the node that was right-clicked when a context menu
        /// is open, otherwise the selected node.
        /// </summary>
        internal FileSystemItem? TargetItem => _rightClickedNode ?? SelectedNode;

        /// <summary>
        /// The folder a create or paste operation should write into. Files resolve to their
        /// parent folder, matching the behaviour of Solution Explorer and File Explorer.
        /// </summary>
        internal FileSystemItem? TargetFolder
        {
            get
            {
                FileSystemItem? item = TargetItem;
                if (item is null)
                {
                    return _roots.FirstOrDefault();
                }

                return item.IsDirectory ? item : item.Parent;
            }
        }

        internal bool CanRename => TargetItem is { IsRoot: false };

        internal bool CanPaste => TargetFolder is not null && ClipboardOperations.HasPaths();

        /// <summary>
        /// Creates an empty file or folder with a free default name and immediately puts the new
        /// node into edit mode, so the user types the real name in the tree.
        /// </summary>
        internal void CreateNewItem(bool isDirectory)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            FileSystemItem? folder = TargetFolder;
            if (folder is null)
            {
                return;
            }

            try
            {
                folder.EnsureChildrenLoaded();
                folder.IsExpanded = true;

                string path = PathHelper.GetUniqueNewPath(folder.FullPath, isDirectory ? "NewFolder" : "NewFile.txt");
                string name = PathHelper.GetLeafName(path);

                if (isDirectory)
                {
                    FileOperations.CreateFolder(folder.FullPath, name);
                }
                else
                {
                    FileOperations.CreateFile(folder.FullPath, name);
                }

                folder.RefreshChildren();
                BeginEdit(FindChild(folder, path));
            }
            catch (Exception ex)
            {
                ex.LogError();
                VS.MessageBox.ShowError("File View", ex.Message);
            }
        }

        internal void BeginRename()
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (TargetItem is FileSystemItem item && !item.IsRoot)
            {
                BeginEdit(item);
            }
        }

        internal void CutToClipboard()
        {
            ClipboardOperations.Cut(GetTransferablePaths());
        }

        internal void CopyToClipboard()
        {
            ClipboardOperations.Copy(GetTransferablePaths());
        }

        internal void PasteFromClipboard()
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            FileSystemItem? folder = TargetFolder;
            if (folder is null)
            {
                return;
            }

            IReadOnlyList<string> paths = ClipboardOperations.GetPaths(out bool isMove);
            if (paths.Count == 0)
            {
                return;
            }

            folder.EnsureChildrenLoaded();
            folder.IsExpanded = true;

            var sourceDirectories = paths
                .Select(p => Path.GetDirectoryName(PathHelper.TrimTrailingSeparator(p)))
                .Where(d => !string.IsNullOrEmpty(d))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            TransferItems(paths, folder, copy: !isMove);

            if (isMove)
            {
                foreach (string? directory in sourceDirectories)
                {
                    RefreshDirectory(directory);
                }
            }
        }

        /// <summary>
        /// The paths a clipboard operation should act on. Root nodes are excluded because moving
        /// or copying them would take the tree apart.
        /// </summary>
        private IReadOnlyList<string> GetTransferablePaths()
        {
            if (TargetItem is FileSystemItem item && !item.IsRoot)
            {
                return new[] { item.FullPath };
            }

            return Array.Empty<string>();
        }

        private void RefreshDirectory(string? directory)
        {
            if (string.IsNullOrEmpty(directory))
            {
                return;
            }

            foreach (FileSystemItem root in _roots)
            {
                root.FindLoadedDirectory(directory!)?.RefreshChildren();
            }
        }

        private static FileSystemItem? FindChild(FileSystemItem parent, string fullPath)
        {
            return parent.Children.FirstOrDefault(
                c => string.Equals(c.FullPath, fullPath, StringComparison.OrdinalIgnoreCase));
        }

        private void BeginEdit(FileSystemItem? item)
        {
            if (item is null || item.IsRoot)
            {
                return;
            }

            CancelEdit();

            item.ExpandAncestors();
            item.IsSelected = true;
            _editingItem = item;
            item.IsEditing = true;
        }

        private void CancelEdit()
        {
            FileSystemItem? editing = _editingItem;
            _editingItem = null;

            if (editing is not null)
            {
                editing.IsEditing = false;
            }
        }

        private void CommitEdit(FileSystemItem item, string? newName)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (!item.IsEditing || _isCommittingEdit)
            {
                return;
            }

            _isCommittingEdit = true;
            try
            {
                item.IsEditing = false;
                _editingItem = null;
            }
            finally
            {
                _isCommittingEdit = false;
            }

            string trimmed = (newName ?? string.Empty).Trim();

            if (trimmed.Length == 0 || string.Equals(trimmed, item.Name, StringComparison.Ordinal))
            {
                return;
            }

            if (!PathHelper.IsValidName(trimmed, out string? error))
            {
                VS.MessageBox.ShowError("File View", error ?? "The name is not valid.");
                return;
            }

            FileSystemItem? parent = item.Parent;

            RunFireAndForget(async () =>
            {
                string? renamed = await FileOperations.RenameAsync(item.FullPath, trimmed);

                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

                parent?.RefreshChildren();

                if (renamed is not null && parent is not null && FindChild(parent, renamed) is FileSystemItem moved)
                {
                    moved.IsSelected = true;
                }
            });
        }

        private void OnNameEditorVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (sender is not TextBox box || !box.IsVisible)
            {
                return;
            }

            // The text box is revealed by a trigger, so focus has to wait until WPF has finished
            // laying the new element out.
#pragma warning disable VSTHRD001
            _ = Dispatcher.BeginInvoke(
                DispatcherPriority.Input,
                new Action(() =>
                {
                    box.Focus();
                    SelectEditableNamePart(box);
                }));
#pragma warning restore VSTHRD001
        }

        /// <summary>
        /// Selects the file name without its extension, so typing replaces the name but keeps
        /// the extension the user already chose.
        /// </summary>
        private static void SelectEditableNamePart(TextBox box)
        {
            string text = box.Text ?? string.Empty;
            int dot = text.LastIndexOf('.');

            if (box.Tag is FileSystemItem { IsDirectory: false } && dot > 0)
            {
                box.Select(0, dot);
            }
            else
            {
                box.SelectAll();
            }
        }

        private void OnNameEditorPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (sender is not TextBox box || box.Tag is not FileSystemItem item)
            {
                return;
            }

            if (e.Key == Key.Enter)
            {
                CommitEdit(item, box.Text);
                FileTree.Focus();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                CancelEdit();
                FileTree.Focus();
                e.Handled = true;
            }
        }

        private void OnNameEditorLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (sender is TextBox { Tag: FileSystemItem item } box)
            {
                CommitEdit(item, box.Text);
            }
        }

        /// <summary>
        /// Runs the search off the UI thread and then reveals only the branches that contain a
        /// match. The tree is never walked from the UI thread, so instant search stays responsive
        /// on large repositories.
        /// </summary>
        internal async Task ApplySearchFilterAsync(string? query, bool matchCase, CancellationToken cancellationToken)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);

            if (_roots.Count == 0)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(query))
            {
                ClearSearch();
                return;
            }

            string trimmed = query!.Trim();
            string[] rootPaths = _roots.Select(r => r.FullPath).ToArray();

            _preSearchExpanded ??= CaptureExpandedPaths();

            IReadOnlyList<string> matches = await Task.Run(
                () => FileSearch.Find(rootPaths, trimmed, matchCase, FileSearch.DefaultMaxResults, cancellationToken),
                cancellationToken);

            FileSearch.BuildVisibility(matches, rootPaths, out HashSet<string> visiblePaths, out HashSet<string> expandPaths);

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            foreach (FileSystemItem root in _roots)
            {
                ApplyFilter(root, visiblePaths, expandPaths, isRoot: true);
            }
        }

        internal void ClearSearch()
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            HashSet<string>? expanded = _preSearchExpanded;
            _preSearchExpanded = null;

            foreach (FileSystemItem root in _roots)
            {
                RestoreNode(root, expanded);
            }
        }

        private HashSet<string> CaptureExpandedPaths()
        {
            var expanded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (FileSystemItem root in _roots)
            {
                if (root.IsExpanded)
                {
                    expanded.Add(root.FullPath);
                }

                foreach (FileSystemItem item in root.EnumerateLoadedDescendants())
                {
                    if (item.IsExpanded)
                    {
                        expanded.Add(item.FullPath);
                    }
                }
            }

            return expanded;
        }

        /// <summary>
        /// Makes everything visible again and restores the expansion state captured before the
        /// first search, so clearing a search does not leave the tree fully expanded.
        /// </summary>
        private static void RestoreNode(FileSystemItem node, HashSet<string>? expandedBeforeSearch)
        {
            node.IsVisible = true;

            if (!node.ChildrenLoaded)
            {
                return;
            }

            if (expandedBeforeSearch != null && !node.IsRoot && node.IsDirectory)
            {
                node.IsExpanded = expandedBeforeSearch.Contains(node.FullPath);
            }

            foreach (FileSystemItem child in new List<FileSystemItem>(node.Children))
            {
                RestoreNode(child, expandedBeforeSearch);
            }
        }

        private static void ApplyFilter(
            FileSystemItem node,
            HashSet<string> visiblePaths,
            HashSet<string> expandPaths,
            bool isRoot)
        {
            bool onMatchPath = isRoot || visiblePaths.Contains(node.FullPath);
            node.IsVisible = onMatchPath;

            if (!node.IsDirectory)
            {
                return;
            }

            // Only directories that lead to a match are materialized. A directory that merely
            // matches by name keeps its children collapsed and unloaded.
            bool leadsToMatch = isRoot || expandPaths.Contains(node.FullPath);
            if (!leadsToMatch)
            {
                if (node.ChildrenLoaded)
                {
                    node.IsExpanded = false;
                }

                return;
            }

            node.EnsureChildrenLoaded();

            foreach (FileSystemItem child in new List<FileSystemItem>(node.Children))
            {
                ApplyFilter(child, visiblePaths, expandPaths, isRoot: false);
            }

            if (!isRoot)
            {
                node.IsExpanded = true;
            }
        }

        private void AddAdditionalRoot(string folderPath)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            string absolute = Path.GetFullPath(folderPath);
            if (!Directory.Exists(absolute))
            {
                VS.MessageBox.ShowError("File View", "Folder does not exist.");
                return;
            }

            if (string.Equals(absolute, _baseRootPath, StringComparison.OrdinalIgnoreCase))
            {
                VS.MessageBox.Show("File View", "That folder is already the primary root.");
                return;
            }

            if (_additionalAbsoluteRoots.Any(p => string.Equals(p, absolute, StringComparison.OrdinalIgnoreCase)))
            {
                VS.MessageBox.Show("File View", "That folder is already in File View.");
                return;
            }

            _additionalAbsoluteRoots.Add(absolute);
            var item = CreateRootItem(absolute, isAdditionalRoot: true);
            item.EnsureChildrenLoaded();
            item.IsExpanded = true;
            _roots.Add(item);
            PersistAdditionalRoots();
            _watcher?.Reset(_roots);
            UpdateEmptyState();
        }

        private void PersistAdditionalRoots()
        {
            if (string.IsNullOrEmpty(_baseRootPath))
            {
                return;
            }

            var stored = _additionalAbsoluteRoots
                .Select(abs => FoldersConfig.ToStoragePath(_baseRootPath!, abs))
                .ToList();

            FoldersConfig.SaveRelativePaths(_baseRootPath!, stored);
        }

        private static FileSystemItem CreateRootItem(string path, bool isAdditionalRoot)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            var item = new FileSystemItem(
                path,
                isDirectory: true,
                parent: null,
                isAdditionalRoot: isAdditionalRoot,
                iconResolver: IconProvider.Instance);

            item.Icon = isAdditionalRoot
                ? KnownMonikers.FolderOpened
                : IconProvider.Instance.GetIcon(path, item.Name, isDirectory: true);

            return item;
        }

        private void UpdateEmptyState()
        {
            bool empty = _roots.Count == 0;
            EmptyMessage.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            FileTree.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        }

        private void DisposeWatcher()
        {
            _watcher?.Dispose();
            _watcher = null;
        }

        /// <summary>
        /// Runs an async operation started from a UI event handler. Exceptions are reported by
        /// <c>FireAndForget</c>, so the returned task is intentionally not awaited.
        /// </summary>
#pragma warning disable VSSDK007
        private static void RunFireAndForget(Func<Task> operation)
        {
            ThreadHelper.JoinableTaskFactory.RunAsync(operation).FireAndForget();
        }
#pragma warning restore VSSDK007

        private void OnMouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (IsWithinNameEditor(e.OriginalSource as DependencyObject))
            {
                return;
            }

            if (GetItemAt(e.OriginalSource as DependencyObject) is not FileSystemItem item)
            {
                return;
            }

            RunFireAndForget(() => FileOperations.OpenAsync(item));
        }

        private void OnKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            // Keys typed into the inline name editor must never reach the tree shortcuts.
            if (e.OriginalSource is TextBox)
            {
                return;
            }

            bool control = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;

            if (control)
            {
                switch (e.Key)
                {
                    case Key.X:
                        CutToClipboard();
                        e.Handled = true;
                        return;
                    case Key.C:
                        CopyToClipboard();
                        e.Handled = true;
                        return;
                    case Key.V:
                        PasteFromClipboard();
                        e.Handled = true;
                        return;
                }
            }

            if (e.Key == Key.Delete && SelectedNode is FileSystemItem item)
            {
                if (item.IsAdditionalRoot)
                {
                    RemoveAdditionalRoot(item);
                }
                else if (item.Parent is not null)
                {
                    RunFireAndForget(() => FileOperations.DeleteAsync(item));
                }

                e.Handled = true;
            }
            else if (e.Key == Key.F2)
            {
                BeginRename();
                e.Handled = true;
            }
            else if (e.Key == Key.F5)
            {
                Refresh();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && SelectedNode is FileSystemItem selected)
            {
                RunFireAndForget(() => FileOperations.OpenAsync(selected));
                e.Handled = true;
            }
        }

        private void OnPreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (IsWithinNameEditor(e.OriginalSource as DependencyObject))
            {
                return;
            }

            TreeViewItem? tvi = FindAncestor<TreeViewItem>(e.OriginalSource as DependencyObject);
            if (tvi != null)
            {
                tvi.IsSelected = true;
                tvi.Focus();
                _rightClickedNode = tvi.DataContext as FileSystemItem;
                e.Handled = true;
            }
            else
            {
                _rightClickedNode = null;
            }
        }

        private void OnPreviewMouseRightButtonUp(object sender, MouseButtonEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (_rightClickedNode is null || _rightClickedNode.ContextMenuId == 0)
            {
                return;
            }

            ShowVsContextMenu(_rightClickedNode.ContextMenuId, e);
            e.Handled = true;
        }

        private void ShowVsContextMenu(int menuId, MouseButtonEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            var shell = Package.GetGlobalService(typeof(SVsUIShell)) as IVsUIShell;
            if (shell is null)
            {
                return;
            }

            shell.UpdateCommandUI(1);

            UIElement source = e.OriginalSource as UIElement ?? this;
            Point screenPoint = source.PointToScreen(e.GetPosition(source));
            Guid cmdSetGuid = PackageGuids.FileView;

            // POINTS is 16-bit; large or negative multi-monitor coordinates must be clamped
            // rather than silently wrapped.
            var points = new POINTS[]
            {
                new POINTS
                {
                    x = ToShort(screenPoint.X),
                    y = ToShort(screenPoint.Y)
                }
            };

            shell.ShowContextMenu(0, ref cmdSetGuid, menuId, points, pCmdTrgtActive: null);
        }

        private static short ToShort(double value)
        {
            if (double.IsNaN(value))
            {
                return 0;
            }

            return (short)Math.Max(short.MinValue, Math.Min(short.MaxValue, Math.Round(value)));
        }

        private void OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            // A left click supersedes the previous right click, otherwise commands could act on
            // a node the user is no longer pointing at.
            _rightClickedNode = null;
            _dragStartPoint = e.GetPosition(null);
            _isDragging = false;
        }

        private void OnPreviewMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed || _isDragging)
            {
                return;
            }

            Point pos = e.GetPosition(null);
            Vector diff = _dragStartPoint - pos;

            if (Math.Abs(diff.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(diff.Y) < SystemParameters.MinimumVerticalDragDistance)
            {
                return;
            }

            if (GetItemAt(e.OriginalSource as DependencyObject) is not FileSystemItem item)
            {
                return;
            }

            if (item.IsRoot || item.IsEditing || IsWithinNameEditor(e.OriginalSource as DependencyObject))
            {
                return;
            }

            _isDragging = true;
            try
            {
                // Standard FileDrop so Explorer, VS, and other apps accept the drag.
                var paths = new StringCollection { item.FullPath };
                var data = new System.Windows.DataObject();
                data.SetFileDropList(paths);
                data.SetData(System.Windows.DataFormats.FileDrop, new[] { item.FullPath });
                data.SetData("FileNameW", item.FullPath);
                data.SetData("FileName", item.FullPath);
                data.SetData("FileViewItem", item);

                DragDrop.DoDragDrop(
                    FileTree,
                    data,
                    System.Windows.DragDropEffects.Copy | System.Windows.DragDropEffects.Move | System.Windows.DragDropEffects.Link);
            }
            finally
            {
                _isDragging = false;
            }
        }

        private void OnDragOver(object sender, System.Windows.DragEventArgs e)
        {
            FileSystemItem? target = GetDropTargetFolder(e.OriginalSource as DependencyObject);
            if (target is null || !HasDroppableFiles(e.Data))
            {
                e.Effects = System.Windows.DragDropEffects.None;
                e.Handled = true;
                return;
            }

            bool copy = (e.KeyStates & DragDropKeyStates.ControlKey) == DragDropKeyStates.ControlKey
                        || (e.AllowedEffects & System.Windows.DragDropEffects.Move) == 0;
            e.Effects = copy ? System.Windows.DragDropEffects.Copy : System.Windows.DragDropEffects.Move;
            e.Handled = true;
        }

        private void OnDrop(object sender, System.Windows.DragEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            FileSystemItem? target = GetDropTargetFolder(e.OriginalSource as DependencyObject);
            if (target is null)
            {
                return;
            }

            string[] paths = GetDroppedPaths(e.Data);
            if (paths.Length == 0)
            {
                return;
            }

            bool copy = (e.KeyStates & DragDropKeyStates.ControlKey) == DragDropKeyStates.ControlKey
                        || (e.AllowedEffects & System.Windows.DragDropEffects.Move) == 0;

            TransferItems(paths, target, copy);

            if (!copy && e.Data.GetDataPresent("FileViewItem") && e.Data.GetData("FileViewItem") is FileSystemItem sourceItem)
            {
                sourceItem.Parent?.RefreshChildren();
            }

            e.Handled = true;
        }

        /// <summary>
        /// Moves or copies <paramref name="paths"/> into <paramref name="target"/>. Shared by
        /// drag and drop and by paste so both honour the same guards.
        /// </summary>
        private static void TransferItems(IEnumerable<string> paths, FileSystemItem target, bool copy)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            target.EnsureChildrenLoaded();

            foreach (string path in paths)
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(path) || (!File.Exists(path) && !Directory.Exists(path)))
                    {
                        continue;
                    }

                    if (PathHelper.IsDescendantOrSelf(path, target.FullPath))
                    {
                        continue;
                    }

                    if (!copy && string.Equals(
                            Path.GetDirectoryName(PathHelper.TrimTrailingSeparator(path)),
                            target.FullPath,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (copy)
                    {
                        FileOperations.Copy(path, target.FullPath);
                    }
                    else
                    {
                        FileOperations.Move(path, target.FullPath);
                    }
                }
                catch (Exception ex)
                {
                    ex.LogError();
                    VS.MessageBox.ShowError("File View", ex.Message);
                }
            }

            target.RefreshChildren();
        }

        private static bool HasDroppableFiles(System.Windows.IDataObject data)
        {
            try
            {
                if (data.GetDataPresent(System.Windows.DataFormats.FileDrop, autoConvert: true))
                {
                    return true;
                }

                if (data.GetDataPresent(VsStgProjectItemsFormat) ||
                    data.GetDataPresent(VsRefProjectItemsFormat))
                {
                    return true;
                }

                if (data.GetDataPresent("FileNameW") || data.GetDataPresent("FileName"))
                {
                    return true;
                }
            }
            catch (Exception ex)
            {
                ex.LogError();
            }

            return false;
        }

        private static string[] GetDroppedPaths(System.Windows.IDataObject data)
        {
            var results = new List<string>();

            TryAddFileDrop(data, results);
            TryAddVsProjectItems(data, VsStgProjectItemsFormat, results);
            TryAddVsProjectItems(data, VsRefProjectItemsFormat, results);
            TryAddFileNameFormat(data, "FileNameW", results);
            TryAddFileNameFormat(data, "FileName", results);

            return results
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p =>
                {
                    try { return Path.GetFullPath(p); }
                    catch { return p; }
                })
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        private static void TryAddFileDrop(System.Windows.IDataObject data, List<string> results)
        {
            try
            {
                if (!data.GetDataPresent(System.Windows.DataFormats.FileDrop, autoConvert: true))
                {
                    return;
                }

                object? raw = data.GetData(System.Windows.DataFormats.FileDrop, autoConvert: true);
                if (raw is string[] files)
                {
                    results.AddRange(files);
                }
                else if (raw is string single)
                {
                    results.Add(single);
                }
            }
            catch (Exception ex)
            {
                ex.LogError();
            }
        }

        private const string VsStgProjectItemsFormat = "CF_VSSTGPROJECTITEMS";
        private const string VsRefProjectItemsFormat = "CF_VSREFPROJECTITEMS";

        private static void TryAddVsProjectItems(System.Windows.IDataObject data, string format, List<string> results)
        {
            try
            {
                if (!data.GetDataPresent(format))
                {
                    return;
                }

                string? text = ReadDataObjectText(data, format);
                if (string.IsNullOrEmpty(text))
                {
                    return;
                }

                foreach (string entry in text!.Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string path = entry;
                    // VS format: {projectGuid}|project|fullPath  (or similar pipe-delimited)
                    int lastPipe = entry.LastIndexOf('|');
                    if (lastPipe >= 0 && lastPipe < entry.Length - 1)
                    {
                        path = entry.Substring(lastPipe + 1);
                    }

                    path = path.Trim().Trim('"');
                    if (string.IsNullOrWhiteSpace(path))
                    {
                        continue;
                    }

                    try
                    {
                        path = Path.GetFullPath(path);
                    }
                    catch (Exception ex)
                    {
                        ex.LogError();
                    }

                    if (File.Exists(path) || Directory.Exists(path))
                    {
                        results.Add(path);
                    }
                }
            }
            catch (Exception ex)
            {
                ex.LogError();
            }
        }

        private static string? ReadDataObjectText(System.Windows.IDataObject data, string format)
        {
            object? raw = data.GetData(format);
            if (raw is string s)
            {
                return s;
            }

            if (raw is MemoryStream stream)
            {
                byte[] bytes = stream.ToArray();
                if (bytes.Length == 0)
                {
                    return null;
                }

                // Prefer Unicode (VS clipboard formats are typically UTF-16LE).
                if (bytes.Length >= 2 && bytes.Length % 2 == 0)
                {
                    return Encoding.Unicode.GetString(bytes);
                }

                return Encoding.Default.GetString(bytes);
            }

            if (raw is byte[] buffer)
            {
                return Encoding.Unicode.GetString(buffer);
            }

            return raw?.ToString();
        }

        private static void TryAddFileNameFormat(System.Windows.IDataObject data, string format, List<string> results)
        {
            try
            {
                if (!data.GetDataPresent(format))
                {
                    return;
                }

                object? raw = data.GetData(format);
                if (raw is string path && !string.IsNullOrWhiteSpace(path))
                {
                    results.Add(path.TrimEnd('\0'));
                    return;
                }

                if (raw is MemoryStream stream)
                {
                    byte[] bytes = stream.ToArray();
                    string text = format.EndsWith("W", StringComparison.OrdinalIgnoreCase)
                        ? Encoding.Unicode.GetString(bytes)
                        : Encoding.Default.GetString(bytes);
                    text = text.TrimEnd('\0', ' ', '\r', '\n');
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        results.Add(text);
                    }
                }
            }
            catch (Exception ex)
            {
                ex.LogError();
            }
        }

        private FileSystemItem? GetDropTargetFolder(DependencyObject? source)
        {
            FileSystemItem? item = GetItemAt(source);
            if (item is null)
            {
                return _roots.FirstOrDefault();
            }

            return item.IsDirectory ? item : item.Parent;
        }

        private static FileSystemItem? GetItemAt(DependencyObject? source)
        {
            TreeViewItem? tvi = FindAncestor<TreeViewItem>(source);
            return tvi?.DataContext as FileSystemItem;
        }

        private static bool IsWithinNameEditor(DependencyObject? source)
        {
            return FindAncestor<TextBox>(source) is not null;
        }

        private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
        {
            while (current != null)
            {
                if (current is T match)
                {
                    return match;
                }

                current = VisualTreeHelper.GetParent(current);
            }

            return null;
        }
    }
}
