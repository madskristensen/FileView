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
        private readonly List<FileSystemItem> _selection = new List<FileSystemItem>();
        private readonly SemaphoreSlim _configWriteGate = new SemaphoreSlim(1, 1);
        private FileSystemItem? _rightClickedNode;
        private FileSystemItem? _editingItem;
        private FileSystemItem? _selectionAnchor;
        private FileSystemItem? _pendingSingleSelect;
        private bool _suppressSelectionSync;
        private bool _isCommittingEdit;
        private CancellationTokenSource? _gitStatusCts;
        private CancellationTokenSource? _rootLoadCts;
        private readonly Dictionary<FileSystemItem, Task<IReadOnlyList<DirectoryEntry>>> _loadingChildren =
            new Dictionary<FileSystemItem, Task<IReadOnlyList<DirectoryEntry>>>();
        private Point _dragStartPoint;
        private bool _isDragging;
        private MultiDirectoryWatcher? _watcher;
        private string? _baseRootPath;
        private HashSet<string>? _preSearchExpanded;
        private bool _showAllFiles;
        private int _configVersion;

        public FileViewControl()
        {
            InitializeComponent();

            FileTree.ItemsSource = _roots;
            FileTree.PreviewMouseLeftButtonDown += OnPreviewMouseLeftButtonDown;
            FileTree.PreviewMouseLeftButtonUp += OnPreviewMouseLeftButtonUp;
            FileTree.PreviewMouseMove += OnPreviewMouseMove;
            FileTree.PreviewMouseRightButtonDown += OnPreviewMouseRightButtonDown;
            FileTree.PreviewMouseRightButtonUp += OnPreviewMouseRightButtonUp;
            FileTree.MouseDoubleClick += OnMouseDoubleClick;
            FileTree.SelectedItemChanged += OnSelectedItemChanged;
            FileTree.DragOver += OnDragOver;
            FileTree.Drop += OnDrop;
            FileTree.KeyDown += OnKeyDown;
            FileTree.AddHandler(TreeViewItem.ExpandedEvent, new RoutedEventHandler(OnItemExpanded));

            UpdateEmptyState();
        }

        internal static FileViewControl? Instance { get; private set; }

        internal FileSystemItem? RightClickedNode => _rightClickedNode;

        internal FileSystemItem? SelectedNode => FileTree.SelectedItem as FileSystemItem;

        internal string? RootPath => _baseRootPath;

        public void Attach()
        {
            Instance = this;
            VS.Events.DocumentEvents.Saved += OnDocumentSaved;
        }

        public void Detach()
        {
            VS.Events.DocumentEvents.Saved -= OnDocumentSaved;

            if (ReferenceEquals(Instance, this))
            {
                Instance = null;
            }

            CancelGitStatusRefresh();
            CancelRootLoad();
            DisposeWatcher();
        }

        /// <summary>
        /// Editing a file does not change any file name, so the file system watcher never fires
        /// for it. A save is the moment its Git status can change.
        /// </summary>
        private void OnDocumentSaved(string file)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            QueueGitStatusRefresh();
        }

        private void OnWatchedFilesChanged(object sender, EventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            QueueGitStatusRefresh();
        }

        /// <summary>
        /// Starts a status run, abandoning any run still in flight. Git is only consulted when a
        /// repository is actually involved, so a plain folder costs nothing.
        /// </summary>
        private void QueueGitStatusRefresh()
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            CancelGitStatusRefresh();

            if (_roots.Count == 0)
            {
                GitStatusService.Instance.Clear();
                return;
            }

            string[] rootPaths = _roots.Select(r => r.FullPath).ToArray();
            var cts = new CancellationTokenSource();
            _gitStatusCts = cts;

            RunFireAndForget(async () =>
            {
                try
                {
                    if (!await GitStatusService.Instance.RefreshAsync(rootPaths, cts.Token))
                    {
                        return;
                    }

                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cts.Token);

                    FileSystemItem[] items = _roots
                        .SelectMany(root => new[] { root }.Concat(root.EnumerateLoadedDescendants()))
                        .ToArray();

                    GitStatus[] statuses = await Task.Run(() => items
                        .Select(item => GitStatusService.Instance.GetStatus(item.FullPath, item.IsDirectory))
                        .ToArray(), cts.Token);

                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cts.Token);
                    if (!ReferenceEquals(_gitStatusCts, cts))
                    {
                        return;
                    }

                    for (int i = 0; i < items.Length; i++)
                    {
                        if (items[i].GitStatus != statuses[i])
                        {
                            items[i].GitStatus = statuses[i];
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    // Superseded by a newer run.
                }
                finally
                {
                    if (ReferenceEquals(_gitStatusCts, cts))
                    {
                        _gitStatusCts = null;
                    }

                    cts.Dispose();
                }
            });
        }

        private void CancelGitStatusRefresh()
        {
            CancellationTokenSource? previous = _gitStatusCts;
            _gitStatusCts = null;

            if (previous is null)
            {
                return;
            }

            try
            {
                previous.Cancel();
            }
            catch (Exception ex)
            {
                ex.LogError();
            }
        }

        internal void LoadRoot(string? rootPath)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            CancelRootLoad();
            CancelGitStatusRefresh();
            DisposeWatcher();
            _baseRootPath = rootPath;
            _preSearchExpanded = null;
            ResetSelection();
            _roots.Clear();
            _additionalAbsoluteRoots.Clear();
            UpdateEmptyState();

            if (string.IsNullOrEmpty(rootPath))
            {
                GitStatusService.Instance.Clear();
                return;
            }

            var cts = new CancellationTokenSource();
            _rootLoadCts = cts;
            RunFireAndForget(() => LoadRootAsync(rootPath!, cts));
        }

        private async Task LoadRootAsync(string rootPath, CancellationTokenSource cts)
        {
            try
            {
                string[] paths = await Task.Run(() => ResolveRootPaths(rootPath, cts.Token), cts.Token);

                // Directory scans and Git discovery/status run together so time-to-first-paint is
                // max(scan, git) rather than scan + git. Status is ready before any row is shown
                // so ignored items never appear and then vanish.
                Task<GitDiscovery> discoveryTask = Task.Run(
                    () => DiscoverGit(paths, cts.Token),
                    cts.Token);

                RootLoadData[] scanned;
                using (var gate = new SemaphoreSlim(4))
                {
                    Task<RootLoadData>[] scanTasks = paths.Select(
                        (path, index) => ScanRootAsync(path, index != 0, gate, cts.Token)).ToArray();

                    Task gitTask = ApplyGitDiscoveryAsync(discoveryTask, cts.Token);
                    scanned = await Task.WhenAll(scanTasks);
                    await gitTask;
                }

                GitDiscovery discovery = await discoveryTask;
                for (int i = 0; i < scanned.Length; i++)
                {
                    scanned[i].ShowsGitStatusGutter = discovery.UnderGit[i];
                }

                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cts.Token);
                if (!ReferenceEquals(_rootLoadCts, cts))
                {
                    return;
                }

                foreach (RootLoadData root in scanned)
                {
                    var item = CreateRootItem(root.Path, root.IsAdditionalRoot, root.ShowsGitStatusGutter);
                    item.EnsureChildrenLoaded(root.Entries);
                    item.IsExpanded = true;
                    _roots.Add(item);

                    if (root.IsAdditionalRoot)
                    {
                        _additionalAbsoluteRoots.Add(root.Path);
                    }
                }

                _watcher = new MultiDirectoryWatcher(Dispatcher);
                _watcher.Changed += OnWatchedFilesChanged;
                _watcher.Reset(_roots);
                UpdateEmptyState();
            }
            catch (OperationCanceledException)
            {
                // Superseded by a newer root load.
            }
            catch (Exception ex)
            {
                await ex.LogAsync();
            }
            finally
            {
                if (ReferenceEquals(_rootLoadCts, cts))
                {
                    _rootLoadCts = null;
                }

                cts.Dispose();
            }
        }

        private static GitDiscovery DiscoverGit(IReadOnlyList<string> paths, CancellationToken cancellationToken)
        {
            var underGit = new bool[paths.Count];
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var gitRoots = new List<string>();

            for (int i = 0; i < paths.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                string? gitRoot = RootPathResolver.FindGitRoot(paths[i]);
                underGit[i] = gitRoot != null;
                if (gitRoot != null && seen.Add(gitRoot))
                {
                    gitRoots.Add(gitRoot);
                }
            }

            return new GitDiscovery(underGit, gitRoots);
        }

        private static async Task ApplyGitDiscoveryAsync(
            Task<GitDiscovery> discoveryTask,
            CancellationToken cancellationToken)
        {
            GitDiscovery discovery = await discoveryTask;
            // Empty gitRoots clears the previous solution's cache.
            await GitStatusService.Instance.RefreshGitRootsAsync(discovery.GitRoots, cancellationToken);
        }

        private static async Task<RootLoadData> ScanRootAsync(
            string path,
            bool isAdditionalRoot,
            SemaphoreSlim gate,
            CancellationToken cancellationToken)
        {
            await gate.WaitAsync(cancellationToken);
            try
            {
                return await Task.Run(
                    () => new RootLoadData(path, isAdditionalRoot, DirectoryScanner.Scan(path)),
                    cancellationToken);
            }
            finally
            {
                gate.Release();
            }
        }

        private static string[] ResolveRootPaths(string rootPath, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Directory.Exists(rootPath))
            {
                return Array.Empty<string>();
            }

            var paths = new List<string> { rootPath };
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { rootPath };

            foreach (string stored in FoldersConfig.LoadRelativePaths(rootPath))
            {
                cancellationToken.ThrowIfCancellationRequested();
                string? absolute = FoldersConfig.ToAbsolutePath(rootPath, stored);
                if (absolute != null && Directory.Exists(absolute) && seen.Add(absolute))
                {
                    paths.Add(absolute);
                }
            }

            return paths.ToArray();
        }

        private void CancelRootLoad()
        {
            CancellationTokenSource? previous = _rootLoadCts;
            _rootLoadCts = null;
            previous?.Cancel();
        }

        internal void Clear()
        {
            CancelRootLoad();
            CancelGitStatusRefresh();
            DisposeWatcher();
            ResetSelection();
            _roots.Clear();
            _additionalAbsoluteRoots.Clear();
            _baseRootPath = null;
            _rightClickedNode = null;
            _preSearchExpanded = null;
            GitStatusService.Instance.Clear();
            UpdateEmptyState();
        }

        private void ResetSelection()
        {
            SetSelection(Array.Empty<FileSystemItem>());
            _selectionAnchor = null;
            _pendingSingleSelect = null;
            _editingItem = null;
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

        internal bool ShowAllFiles => _showAllFiles;

        internal void ToggleShowAllFiles()
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            _showAllFiles = !_showAllFiles;

            foreach (FileSystemItem root in _roots)
            {
                root.SetShowIgnoredFiles(_showAllFiles);
            }

            if (!_showAllFiles && _selection.Any(item => !item.IsVisible))
            {
                ResetSelection();
            }
        }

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
            ResetSelection();
            _rightClickedNode = null;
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
        /// Every item a command should act on. When the target is part of the multi-selection the
        /// whole selection is returned, so one right-click can delete or copy all of it.
        /// </summary>
        internal IReadOnlyList<FileSystemItem> SelectedNodes
        {
            get
            {
                FileSystemItem? target = TargetItem;
                if (target is null)
                {
                    return Array.Empty<FileSystemItem>();
                }

                return _selection.Contains(target)
                    ? _selection.ToList()
                    : new[] { target };
            }
        }

        private void SetSelection(IEnumerable<FileSystemItem> items)
        {
            foreach (FileSystemItem previous in _selection)
            {
                previous.IsMultiSelected = false;
            }

            _selection.Clear();

            foreach (FileSystemItem item in items)
            {
                if (_selection.Contains(item))
                {
                    continue;
                }

                item.IsMultiSelected = true;
                _selection.Add(item);
            }
        }

        private void SelectSingle(FileSystemItem item)
        {
            SetSelection(new[] { item });
            _selectionAnchor = item;
        }

        private void ToggleSelection(FileSystemItem item)
        {
            if (_selection.Remove(item))
            {
                item.IsMultiSelected = false;
                return;
            }

            item.IsMultiSelected = true;
            _selection.Add(item);
        }

        /// <summary>
        /// Selects everything between two rows in the order the rows appear on screen, which is
        /// what Shift+click and Shift+arrow have to agree on.
        /// </summary>
        private void SelectRange(FileSystemItem from, FileSystemItem to)
        {
            List<FileSystemItem> visible = GetVisibleItems();
            int start = visible.IndexOf(from);
            int end = visible.IndexOf(to);

            if (start < 0 || end < 0)
            {
                SelectSingle(to);
                return;
            }

            if (start > end)
            {
                (start, end) = (end, start);
            }

            SetSelection(visible.GetRange(start, end - start + 1));
        }

        private List<FileSystemItem> GetVisibleItems()
        {
            return _roots.SelectMany(r => r.EnumerateVisibleSubtree()).ToList();
        }

        private void OnSelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
        {
            if (_suppressSelectionSync)
            {
                return;
            }

            // Any selection change we did not make ourselves - arrow keys, a plain click, or a
            // programmatic reveal - collapses the multi-selection back to a single item.
            if (e.NewValue is FileSystemItem item)
            {
                SelectSingle(item);
            }
            else
            {
                SetSelection(Array.Empty<FileSystemItem>());
                _selectionAnchor = null;
            }
        }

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
            if (folder is not null)
            {
                RunFireAndForget(() => CreateNewItemAsync(folder, isDirectory));
            }
        }

        private async Task CreateNewItemAsync(FileSystemItem folder, bool isDirectory)
        {
            try
            {
                await EnsureChildrenLoadedAsync(folder, CancellationToken.None);
                folder.IsExpanded = true;

                string path = await Task.Run(() =>
                {
                    string candidate = PathHelper.GetUniqueNewPath(
                        folder.FullPath,
                        isDirectory ? "NewFolder" : "NewFile.txt");
                    string name = PathHelper.GetLeafName(candidate);

                    return isDirectory
                        ? FileOperations.CreateFolder(folder.FullPath, name)
                        : FileOperations.CreateFile(folder.FullPath, name);
                });

                await RefreshChildrenAsync(folder, CancellationToken.None);
                BeginEdit(FindChild(folder, path));
            }
            catch (Exception ex)
            {
                await ex.LogAsync();
                await VS.MessageBox.ShowErrorAsync("File View", ex.Message);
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

            folder.IsExpanded = true;

            var sourceDirectories = paths
                .Select(p => Path.GetDirectoryName(PathHelper.TrimTrailingSeparator(p)))
                .Where(d => !string.IsNullOrEmpty(d))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            RunFireAndForget(async () =>
            {
                await TransferItemsAsync(paths, folder, copy: !isMove);

                if (isMove)
                {
                    foreach (string? directory in sourceDirectories)
                    {
                        await RefreshDirectoryAsync(directory);
                    }
                }
            });
        }

        /// <summary>
        /// The paths a clipboard operation should act on. Root nodes are excluded because moving
        /// or copying them would take the tree apart.
        /// </summary>
        private IReadOnlyList<string> GetTransferablePaths()
        {
            return SelectedNodes
                .Where(i => !i.IsRoot)
                .Select(i => i.FullPath)
                .ToList();
        }

        private async Task RefreshDirectoryAsync(string? directory)
        {
            if (string.IsNullOrEmpty(directory))
            {
                return;
            }

            foreach (FileSystemItem root in _roots)
            {
                if (root.FindLoadedDirectory(directory!) is FileSystemItem item)
                {
                    await RefreshChildrenAsync(item, CancellationToken.None);
                }
            }
        }

        private async Task RefreshChildrenAsync(FileSystemItem item, CancellationToken cancellationToken)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            if (!item.ChildrenLoaded)
            {
                return;
            }

            IReadOnlyList<DirectoryEntry> entries = await Task.Run(
                () => DirectoryScanner.Scan(item.FullPath),
                cancellationToken);

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            item.RefreshChildren(entries);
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

                if (parent is not null)
                {
                    await RefreshChildrenAsync(parent, CancellationToken.None);
                }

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
                await ApplyFilterAsync(root, visiblePaths, expandPaths, isRoot: true, cancellationToken);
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

            foreach (FileSystemItem child in node.Children)
            {
                RestoreNode(child, expandedBeforeSearch);
            }
        }

        private async Task ApplyFilterAsync(
            FileSystemItem node,
            HashSet<string> visiblePaths,
            HashSet<string> expandPaths,
            bool isRoot,
            CancellationToken cancellationToken)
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

            await EnsureChildrenLoadedAsync(node, cancellationToken);

            foreach (FileSystemItem child in node.Children.ToList())
            {
                await ApplyFilterAsync(child, visiblePaths, expandPaths, isRoot: false, cancellationToken);
            }

            if (!isRoot)
            {
                node.IsExpanded = true;
            }
        }

        private void AddAdditionalRoot(string folderPath)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            RunFireAndForget(() => AddAdditionalRootAsync(folderPath));
        }

        private async Task AddAdditionalRootAsync(string folderPath)
        {
            string? absolute = await Task.Run(() =>
            {
                string fullPath = Path.GetFullPath(folderPath);
                return Directory.Exists(fullPath) ? fullPath : null;
            });

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            if (absolute is null)
            {
                await VS.MessageBox.ShowErrorAsync("File View", "Folder does not exist.");
                return;
            }

            if (string.Equals(absolute, _baseRootPath, StringComparison.OrdinalIgnoreCase))
            {
                await VS.MessageBox.ShowAsync("File View", "That folder is already the primary root.");
                return;
            }

            if (_additionalAbsoluteRoots.Any(p => string.Equals(p, absolute, StringComparison.OrdinalIgnoreCase)))
            {
                await VS.MessageBox.ShowAsync("File View", "That folder is already in File View.");
                return;
            }

            string[] statusRoots = _roots.Select(r => r.FullPath).Append(absolute).ToArray();

            Task<(IReadOnlyList<DirectoryEntry> Entries, bool ShowsGitStatusGutter)> prepareTask = Task.Run(() =>
            {
                IReadOnlyList<DirectoryEntry> scanned = DirectoryScanner.Scan(absolute);
                bool underGit = RootPathResolver.FindGitRoot(absolute) != null;
                return (scanned, underGit);
            });

            // Full tree-root refresh keeps nested repos consistent; runs beside the directory scan.
            Task gitTask = GitStatusService.Instance.RefreshAsync(statusRoots, CancellationToken.None);

            (IReadOnlyList<DirectoryEntry> entries, bool showsGitStatusGutter) = await prepareTask;
            await gitTask;

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            _additionalAbsoluteRoots.Add(absolute);
            var item = CreateRootItem(absolute, isAdditionalRoot: true, showsGitStatusGutter);
            item.EnsureChildrenLoaded(entries);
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

            string baseRootPath = _baseRootPath!;
            string[] roots = _additionalAbsoluteRoots.ToArray();
            int version = ++_configVersion;

            RunFireAndForget(async () =>
            {
                await _configWriteGate.WaitAsync();
                try
                {
                    if (version != _configVersion)
                    {
                        return;
                    }

                    await Task.Run(() =>
                    {
                        var stored = roots.Select(abs => FoldersConfig.ToStoragePath(baseRootPath, abs)).ToList();
                        FoldersConfig.SaveRelativePaths(baseRootPath, stored);
                    });
                }
                finally
                {
                    _configWriteGate.Release();
                }
            });
        }

        private FileSystemItem CreateRootItem(string path, bool isAdditionalRoot, bool showsGitStatusGutter)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            var item = new FileSystemItem(
                path,
                isDirectory: true,
                parent: null,
                isAdditionalRoot: isAdditionalRoot,
                iconResolver: IconProvider.Instance,
                gitStatusResolver: GitStatusService.Instance,
                loadChildrenSynchronouslyOnExpand: false,
                showsGitStatusGutter: showsGitStatusGutter);

            item.SetShowIgnoredFiles(_showAllFiles);
            item.Icon = isAdditionalRoot
                ? KnownMonikers.LinkedFolderClosed
                : IconProvider.Instance.GetIcon(path, item.Name, isDirectory: true);
            item.ExpandedIcon = isAdditionalRoot
                ? KnownMonikers.LinkedFolderOpened
                : IconProvider.Instance.GetExpandedIcon(path, item.Name, isDirectory: true);
            item.RefreshGitStatus();

            return item;
        }

        private void OnItemExpanded(object sender, RoutedEventArgs e)
        {
            if (e.OriginalSource is TreeViewItem { DataContext: FileSystemItem item })
            {
                RunFireAndForget(() => EnsureChildrenLoadedAsync(item, CancellationToken.None));
            }
        }

        private async Task EnsureChildrenLoadedAsync(FileSystemItem item, CancellationToken cancellationToken)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            if (item.ChildrenLoaded)
            {
                return;
            }

            if (!_loadingChildren.TryGetValue(item, out Task<IReadOnlyList<DirectoryEntry>>? scanTask))
            {
                scanTask = Task.Run(() => DirectoryScanner.Scan(item.FullPath));
                _loadingChildren.Add(item, scanTask);
            }

            try
            {
                IReadOnlyList<DirectoryEntry> entries = await scanTask;
                cancellationToken.ThrowIfCancellationRequested();

                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
                item.EnsureChildrenLoaded(entries);
            }
            finally
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                if (_loadingChildren.TryGetValue(item, out Task<IReadOnlyList<DirectoryEntry>>? current)
                    && ReferenceEquals(current, scanTask))
                {
                    _loadingChildren.Remove(item);
                }
            }
        }

        private void UpdateEmptyState()
        {
            bool empty = _roots.Count == 0;
            EmptyMessage.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            FileTree.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        }

        private sealed class RootLoadData
        {
            public RootLoadData(string path, bool isAdditionalRoot, IReadOnlyList<DirectoryEntry> entries)
            {
                Path = path;
                IsAdditionalRoot = isAdditionalRoot;
                Entries = entries;
            }

            public string Path { get; }

            public bool IsAdditionalRoot { get; }

            public IReadOnlyList<DirectoryEntry> Entries { get; }

            public bool ShowsGitStatusGutter { get; set; }
        }

        private readonly struct GitDiscovery
        {
            public GitDiscovery(bool[] underGit, IReadOnlyList<string> gitRoots)
            {
                UnderGit = underGit;
                GitRoots = gitRoots;
            }

            public bool[] UnderGit { get; }

            public IReadOnlyList<string> GitRoots { get; }
        }

        private void DisposeWatcher()
        {
            if (_watcher is not null)
            {
                _watcher.Changed -= OnWatchedFilesChanged;
                _watcher.Dispose();
                _watcher = null;
            }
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
            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;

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
                    case Key.A:
                        SetSelection(GetVisibleItems());
                        e.Handled = true;
                        return;
                }
            }

            if (shift && (e.Key == Key.Up || e.Key == Key.Down))
            {
                ExtendSelection(e.Key == Key.Down ? 1 : -1);
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Delete)
            {
                DeleteSelection();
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
            else if (e.Key == Key.Enter && SelectedNodes.Count > 0)
            {
                IReadOnlyList<FileSystemItem> selected = SelectedNodes;
                RunFireAndForget(() => FileOperations.OpenAsync(selected));
                e.Handled = true;
            }
        }

        /// <summary>
        /// Deletes the selection. Additional roots are only removed from the tree, never from
        /// disk, so pressing Delete on one cannot destroy an unrelated folder.
        /// </summary>
        internal void DeleteSelection()
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            IReadOnlyList<FileSystemItem> selected = SelectedNodes;

            foreach (FileSystemItem root in selected.Where(i => i.IsAdditionalRoot).ToList())
            {
                RemoveAdditionalRoot(root);
            }

            List<FileSystemItem> deletable = selected
                .Where(i => !i.IsAdditionalRoot && i.Parent is not null)
                .ToList();

            if (deletable.Count > 0)
            {
                List<FileSystemItem> parents = deletable.Select(item => item.Parent!).Distinct().ToList();
                RunFireAndForget(async () =>
                {
                    if (await FileOperations.DeleteAsync(deletable))
                    {
                        foreach (FileSystemItem parent in parents)
                        {
                            await RefreshChildrenAsync(parent, CancellationToken.None);
                        }
                    }
                });
            }
        }

        /// <summary>
        /// Moves the current row one step and extends the selection from the anchor, which is how
        /// Shift+Up and Shift+Down behave everywhere else in Windows.
        /// </summary>
        private void ExtendSelection(int direction)
        {
            if (SelectedNode is not FileSystemItem current)
            {
                return;
            }

            List<FileSystemItem> visible = GetVisibleItems();
            int index = visible.IndexOf(current) + direction;

            if (index < 0 || index >= visible.Count)
            {
                return;
            }

            _selectionAnchor ??= current;
            FileSystemItem next = visible[index];

            _suppressSelectionSync = true;
            try
            {
                SelectRange(_selectionAnchor, next);
                next.IsSelected = true;
            }
            finally
            {
                _suppressSelectionSync = false;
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
                _rightClickedNode = tvi.DataContext as FileSystemItem;

                bool insideSelection = _rightClickedNode is not null
                                       && _selection.Count > 1
                                       && _selection.Contains(_rightClickedNode);

                _suppressSelectionSync = insideSelection;
                try
                {
                    tvi.IsSelected = true;
                }
                finally
                {
                    _suppressSelectionSync = false;
                }

                tvi.Focus();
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
            _pendingSingleSelect = null;

            if (IsWithinNameEditor(e.OriginalSource as DependencyObject))
            {
                return;
            }

            if (GetItemAt(e.OriginalSource as DependencyObject) is not FileSystemItem item)
            {
                return;
            }

            bool control = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;

            if (!control && !shift)
            {
                // Clicking inside an existing multi-selection must keep it until the button is
                // released, otherwise dragging several items at once would be impossible.
                if (_selection.Count > 1 && _selection.Contains(item))
                {
                    _pendingSingleSelect = item;
                    FindAncestor<TreeViewItem>(e.OriginalSource as DependencyObject)?.Focus();
                    e.Handled = true;
                }

                return;
            }

            FindAncestor<TreeViewItem>(e.OriginalSource as DependencyObject)?.Focus();

            _suppressSelectionSync = true;
            try
            {
                if (shift && _selectionAnchor is not null)
                {
                    SelectRange(_selectionAnchor, item);
                    item.IsSelected = true;
                }
                else
                {
                    ToggleSelection(item);
                    _selectionAnchor = item;

                    if (item.IsMultiSelected)
                    {
                        item.IsSelected = true;
                    }
                }
            }
            finally
            {
                _suppressSelectionSync = false;
            }

            e.Handled = true;
        }

        private void OnPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            FileSystemItem? pending = _pendingSingleSelect;
            _pendingSingleSelect = null;

            if (pending is null || _isDragging)
            {
                return;
            }

            SelectSingle(pending);
            pending.IsSelected = true;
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
            _pendingSingleSelect = null;

            try
            {
                List<FileSystemItem> dragged = _selection.Contains(item)
                    ? _selection.Where(i => !i.IsRoot).ToList()
                    : new List<FileSystemItem> { item };

                string[] fullPaths = dragged.Select(i => i.FullPath).ToArray();

                // Standard FileDrop so Explorer, VS, and other apps accept the drag.
                var paths = new StringCollection();
                foreach (string path in fullPaths)
                {
                    paths.Add(path);
                }

                var data = new System.Windows.DataObject();
                data.SetFileDropList(paths);
                data.SetData(System.Windows.DataFormats.FileDrop, fullPaths);
                data.SetData("FileNameW", item.FullPath);
                data.SetData("FileName", item.FullPath);
                data.SetData("FileViewItems", dragged);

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

            List<FileSystemItem> sourceParents = !copy
                && e.Data.GetDataPresent("FileViewItems")
                && e.Data.GetData("FileViewItems") is List<FileSystemItem> sourceItems
                    ? sourceItems.Where(i => i.Parent is not null).Select(i => i.Parent!).Distinct().ToList()
                    : new List<FileSystemItem>();

            RunFireAndForget(async () =>
            {
                await TransferItemsAsync(paths, target, copy);

                foreach (FileSystemItem parent in sourceParents)
                {
                    await RefreshChildrenAsync(parent, CancellationToken.None);
                }
            });

            e.Handled = true;
        }

        /// <summary>
        /// Moves or copies <paramref name="paths"/> into <paramref name="target"/>. Shared by
        /// drag and drop and by paste so both honour the same guards.
        /// </summary>
        private async Task TransferItemsAsync(IEnumerable<string> paths, FileSystemItem target, bool copy)
        {
            string[] sourcePaths = paths.ToArray();
            await EnsureChildrenLoadedAsync(target, CancellationToken.None);

            List<Exception> errors = await Task.Run(() =>
            {
                var failures = new List<Exception>();

                foreach (string path in sourcePaths)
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
                        failures.Add(ex);
                    }
                }

                return failures;
            });

            await RefreshChildrenAsync(target, CancellationToken.None);

            foreach (Exception ex in errors)
            {
                await ex.LogAsync();
                await VS.MessageBox.ShowErrorAsync("File View", ex.Message);
            }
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

                    results.Add(path);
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
