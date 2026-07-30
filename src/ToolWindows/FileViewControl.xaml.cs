using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Text;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Forms;
using System.Windows.Input;
using System.Windows.Media;
using FileView.Models;
using FileView.Services;
using Microsoft.VisualStudio.Imaging;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using UserControl = System.Windows.Controls.UserControl;

namespace FileView.ToolWindows
{
    public partial class FileViewControl : UserControl
    {
        private readonly ObservableCollection<FileSystemItem> _roots = new ObservableCollection<FileSystemItem>();
        private readonly List<string> _additionalAbsoluteRoots = new List<string>();
        private FileSystemItem? _rightClickedNode;
        private Point _dragStartPoint;
        private bool _isDragging;
        private MultiDirectoryWatcher? _watcher;
        private string? _baseRootPath;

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

        /// <summary>
        /// Last resolved solution/git root. Applied when the tool window attaches,
        /// so solution-open reload works even if the window was not open yet.
        /// </summary>
        internal static string? PendingRootPath { get; set; }

        internal FileSystemItem? RightClickedNode => _rightClickedNode;

        internal FileSystemItem? SelectedNode =>
            FileTree.SelectedItem as FileSystemItem ?? _rightClickedNode;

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
                PendingRootPath = rootPath;
                _baseRootPath = rootPath;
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

                foreach (string stored in FoldersConfig.LoadRelativePaths(rootPath!))
                {
                    string? absolute = FoldersConfig.ToAbsolutePath(rootPath!, stored);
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

                _watcher = new MultiDirectoryWatcher(Dispatcher);
                _watcher.Reset(_roots);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[FileView] LoadRoot failed: " + ex);
                _roots.Clear();
            }

            UpdateEmptyState();
        }

        internal void Clear()
        {
            DisposeWatcher();
            _roots.Clear();
            _additionalAbsoluteRoots.Clear();
            _baseRootPath = null;
            UpdateEmptyState();
        }

        internal void Refresh()
        {
            if (!string.IsNullOrEmpty(_baseRootPath))
            {
                LoadRoot(_baseRootPath);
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

                AddAdditionalRoot(dialog.SelectedPath);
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

        internal void ApplySearchFilter(string? query, bool matchCase)
        {
            if (_roots.Count == 0)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(query))
            {
                foreach (FileSystemItem root in _roots)
                {
                    ClearSearchFilter(root);
                }

                return;
            }

            StringComparison comparison = matchCase
                ? StringComparison.Ordinal
                : StringComparison.OrdinalIgnoreCase;

            string trimmed = query!.Trim();
            foreach (FileSystemItem root in _roots)
            {
                FilterNode(root, trimmed, comparison, isRoot: true);
            }
        }

        internal void ClearSearch()
        {
            foreach (FileSystemItem root in _roots)
            {
                ClearSearchFilter(root);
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
            var item = new FileSystemItem(path, isDirectory: true, parent: null, isAdditionalRoot: isAdditionalRoot);
            item.Icon = isAdditionalRoot
                ? KnownMonikers.FolderOpened
                : IconProvider.GetMoniker(item);
            return item;
        }

        private static bool FilterNode(FileSystemItem node, string query, StringComparison comparison, bool isRoot)
        {
            bool selfMatch = node.Name.IndexOf(query, comparison) >= 0
                || (!isRoot && node.FullPath.IndexOf(query, comparison) >= 0);

            bool childMatch = false;
            if (node.IsDirectory)
            {
                node.EnsureChildrenLoaded();

                foreach (FileSystemItem child in new List<FileSystemItem>(node.Children))
                {
                    if (FilterNode(child, query, comparison, isRoot: false))
                    {
                        childMatch = true;
                    }
                }
            }

            bool visible = selfMatch || childMatch || isRoot;
            node.IsVisible = visible;

            if (childMatch)
            {
                node.IsExpanded = true;
            }

            return selfMatch || childMatch;
        }

        private static void ClearSearchFilter(FileSystemItem node)
        {
            node.IsVisible = true;
            if (!node.ChildrenLoaded)
            {
                return;
            }

            foreach (FileSystemItem child in node.Children)
            {
                ClearSearchFilter(child);
            }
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

        private void OnMouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (GetItemAt(e.OriginalSource as DependencyObject) is not FileSystemItem item)
            {
                return;
            }

            ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
            {
                await FileOperations.OpenAsync(item);
            });
        }

        private void OnKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == Key.Delete && SelectedNode is FileSystemItem item)
            {
                if (item.IsAdditionalRoot)
                {
                    RemoveAdditionalRoot(item);
                }
                else if (item.Parent is not null)
                {
                    ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
                    {
                        await FileOperations.DeleteAsync(item);
                    });
                }

                e.Handled = true;
            }
            else if (e.Key == Key.F5)
            {
                Refresh();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && SelectedNode is FileSystemItem selected)
            {
                ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
                {
                    await FileOperations.OpenAsync(selected);
                });
                e.Handled = true;
            }
        }

        private void OnPreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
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

            var points = new POINTS[]
            {
                new POINTS
                {
                    x = (short)screenPoint.X,
                    y = (short)screenPoint.Y
                }
            };

            shell.ShowContextMenu(0, ref cmdSetGuid, menuId, points, pCmdTrgtActive: null);
        }

        private void OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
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

            if (item.IsRoot)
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

            target.EnsureChildrenLoaded();

            foreach (string path in paths)
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(path) || (!File.Exists(path) && !Directory.Exists(path)))
                    {
                        continue;
                    }

                    if (IsDescendantOrSelf(path, target.FullPath))
                    {
                        continue;
                    }

                    if (!copy && string.Equals(
                            Path.GetDirectoryName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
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
                    VS.MessageBox.ShowError("File View", ex.Message);
                }
            }

            target.RefreshChildren();

            if (!copy && e.Data.GetDataPresent("FileViewItem") && e.Data.GetData("FileViewItem") is FileSystemItem sourceItem)
            {
                sourceItem.Parent?.RefreshChildren();
            }

            e.Handled = true;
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
            catch
            {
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
            catch
            {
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
                    catch
                    {
                    }

                    if (File.Exists(path) || Directory.Exists(path))
                    {
                        results.Add(path);
                    }
                }
            }
            catch
            {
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
            catch
            {
            }
        }

        private static bool IsDescendantOrSelf(string sourcePath, string targetDir)
        {
            string normalizedSource = sourcePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            string normalizedTarget = targetDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;

            return normalizedTarget.StartsWith(normalizedSource, StringComparison.OrdinalIgnoreCase);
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
