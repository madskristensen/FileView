using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using FileView.Services;
using Microsoft.VisualStudio.Imaging.Interop;
namespace FileView.Models
{
    internal sealed class FileSystemItem : INotifyPropertyChanged
    {
        private static readonly FileSystemItem DummyChild = new FileSystemItem();

        private readonly ObservableCollection<FileSystemItem> _children = new ObservableCollection<FileSystemItem>();
        private readonly IIconResolver? _iconResolver;
        private readonly IGitStatusResolver? _gitStatusResolver;
        private readonly bool _loadChildrenSynchronouslyOnExpand;
        private readonly bool _showsGitStatusGutter;
        private bool _isExpanded;
        private bool _isSelected;
        private bool _isMultiSelected;
        private bool _isEditing;
        private bool _isSearchVisible = true;
        private bool _showIgnoredFiles;
        private bool _childrenLoaded;
        private ImageMoniker _icon;
        private ImageMoniker _expandedIcon;
        private GitStatus _gitStatus;
        private string _name = string.Empty;

        private FileSystemItem()
        {
            FullPath = string.Empty;
            _childrenLoaded = true;
        }

        public FileSystemItem(
            string fullPath,
            bool isDirectory,
            FileSystemItem? parent = null,
            bool isAdditionalRoot = false,
            IIconResolver? iconResolver = null,
            IGitStatusResolver? gitStatusResolver = null,
            bool loadChildrenSynchronouslyOnExpand = true,
            bool showsGitStatusGutter = false)
        {
            FullPath = fullPath;
            IsDirectory = isDirectory;
            Parent = parent;
            IsAdditionalRoot = isAdditionalRoot;
            _iconResolver = iconResolver;
            _gitStatusResolver = gitStatusResolver;
            _loadChildrenSynchronouslyOnExpand = loadChildrenSynchronouslyOnExpand;
            _showsGitStatusGutter = showsGitStatusGutter;
            _name = PathHelper.GetLeafName(fullPath);

            if (isDirectory)
            {
                _children.Add(DummyChild);
            }
            else
            {
                _childrenLoaded = true;
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public string FullPath { get; }
        public bool IsDirectory { get; }
        public FileSystemItem? Parent { get; }
        public bool IsAdditionalRoot { get; }
        public bool IsRoot => Parent is null;

        /// <summary>
        /// True when this node lives under a Git repository. The tree reserves glyph space up
        /// front so applying status later does not shift row content sideways.
        /// </summary>
        public bool ShowsGitStatusGutter => _showsGitStatusGutter;

        public string Name
        {
            get => _name;
            private set => SetProperty(ref _name, value);
        }

        public ImageMoniker Icon
        {
            get => _icon;
            set => SetProperty(ref _icon, value);
        }

        public ImageMoniker ExpandedIcon
        {
            get => _expandedIcon;
            set => SetProperty(ref _expandedIcon, value);
        }

        public string? GitStatusToolTip
        {
            get
            {
                return GitStatus switch
                {
                    GitStatus.Unmodified => "Unchanged",
                    GitStatus.Ignored => "Ignored by Git",
                    GitStatus.Untracked => "Untracked",
                    GitStatus.Added => "Pending - Add",
                    GitStatus.Modified => "Pending - Edit",
                    GitStatus.Conflicted => "Merge conflict",
                    _ => null,
                };
            }
        }

        /// <summary>
        /// The source control state used to colour this row.
        /// </summary>
        public GitStatus GitStatus
        {
            get => _gitStatus;
            set
            {
                bool wasVisible = IsVisible;
                if (!SetProperty(ref _gitStatus, value))
                {
                    return;
                }

                OnPropertyChanged(nameof(GitStatusToolTip));

                if (wasVisible != IsVisible)
                {
                    OnPropertyChanged(nameof(IsVisible));
                }
            }
        }

        public bool IsExpanded
        {
            get => _isExpanded;
            set
            {
                if (!SetProperty(ref _isExpanded, value))
                {
                    return;
                }

                if (value && _loadChildrenSynchronouslyOnExpand)
                {
                    EnsureChildrenLoaded();
                }
            }
        }

        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }

        /// <summary>
        /// True when this item is part of the current multi-selection. The tree view can only
        /// track one selected item itself, so the extra rows are highlighted from this flag.
        /// </summary>
        public bool IsMultiSelected
        {
            get => _isMultiSelected;
            set => SetProperty(ref _isMultiSelected, value);
        }

        /// <summary>
        /// True while the user is typing a new name for this item. The tree template swaps the
        /// label for an editable text box, which is how new files and renames are named.
        /// </summary>
        public bool IsEditing
        {
            get => _isEditing;
            set => SetProperty(ref _isEditing, value);
        }

        public bool IsVisible
        {
            get => _isSearchVisible && (IsRoot || _showIgnoredFiles || _gitStatus != GitStatus.Ignored);
            set
            {
                if (_isSearchVisible == value)
                {
                    return;
                }

                bool wasVisible = IsVisible;
                _isSearchVisible = value;

                if (wasVisible != IsVisible)
                {
                    OnPropertyChanged(nameof(IsVisible));
                }
            }
        }

        public bool ChildrenLoaded => _childrenLoaded;
        public ObservableCollection<FileSystemItem> Children => _children;

        public void SetShowIgnoredFiles(bool showIgnoredFiles)
        {
            bool wasVisible = IsVisible;
            _showIgnoredFiles = showIgnoredFiles;

            if (wasVisible != IsVisible)
            {
                OnPropertyChanged(nameof(IsVisible));
            }

            foreach (FileSystemItem child in _children)
            {
                if (!ReferenceEquals(child, DummyChild))
                {
                    child.SetShowIgnoredFiles(showIgnoredFiles);
                }
            }
        }

        public int ContextMenuId
        {
            get
            {
                if (IsAdditionalRoot)
                {
                    return PackageIds.AdditionalRootContextMenu;
                }

                return IsDirectory ? PackageIds.FolderContextMenu : PackageIds.FileContextMenu;
            }
        }

        public void EnsureChildrenLoaded()
        {
            EnsureChildrenLoaded(DirectoryScanner.Scan(FullPath));
        }

        internal void EnsureChildrenLoaded(IReadOnlyList<DirectoryEntry> entries)
        {
            if (_childrenLoaded || !IsDirectory)
            {
                return;
            }

            _childrenLoaded = true;
            _children.Clear();

            foreach (DirectoryEntry entry in entries)
            {
                _children.Add(CreateChild(entry));
            }
        }

        /// <summary>
        /// Re-reads this directory and reconciles the existing child items in place. Items that
        /// still exist keep their identity, so expansion state and selection survive a refresh
        /// triggered by an unrelated file change.
        /// </summary>
        public void RefreshChildren()
        {
            RefreshChildren(DirectoryScanner.Scan(FullPath));
        }

        internal void RefreshChildren(IReadOnlyList<DirectoryEntry> entries)
        {
            if (!IsDirectory || !_childrenLoaded)
            {
                // Nothing has been materialized yet; the placeholder already forces a fresh
                // read the next time this node is expanded.
                return;
            }

            var desired = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (DirectoryEntry entry in entries)
            {
                desired[entry.FullPath] = entry.IsDirectory;
            }

            var existing = new Dictionary<string, FileSystemItem>(StringComparer.OrdinalIgnoreCase);

            for (int i = _children.Count - 1; i >= 0; i--)
            {
                FileSystemItem child = _children[i];

                if (ReferenceEquals(child, DummyChild)
                    || !desired.TryGetValue(child.FullPath, out bool isDirectory)
                    || isDirectory != child.IsDirectory)
                {
                    _children.RemoveAt(i);
                    continue;
                }

                existing[child.FullPath] = child;
            }

            for (int i = 0; i < entries.Count; i++)
            {
                DirectoryEntry entry = entries[i];

                if (existing.TryGetValue(entry.FullPath, out FileSystemItem? kept))
                {
                    if (!ReferenceEquals(_children[i], kept))
                    {
                        _children.Remove(kept);
                        _children.Insert(i, kept);
                    }

                    continue;
                }

                _children.Insert(i, CreateChild(entry));
            }
        }

        /// <summary>
        /// Refreshes this directory and every directory below it that has already been loaded.
        /// Used when file system notifications are lost and the tree may be stale.
        /// </summary>
        public void RefreshLoadedTree()
        {
            if (!IsDirectory || !_childrenLoaded)
            {
                return;
            }

            RefreshChildren();

            foreach (FileSystemItem child in new List<FileSystemItem>(_children))
            {
                if (child.IsDirectory)
                {
                    child.RefreshLoadedTree();
                }
            }
        }

        /// <summary>
        /// Yields this item and every descendant the user can currently see, in the order the
        /// rows appear in the tree. Range selection with Shift walks this sequence.
        /// </summary>
        public IEnumerable<FileSystemItem> EnumerateVisibleSubtree()
        {
            if (!IsVisible)
            {
                yield break;
            }

            yield return this;

            if (!IsDirectory || !IsExpanded || !_childrenLoaded)
            {
                yield break;
            }

            foreach (FileSystemItem child in _children)
            {
                if (ReferenceEquals(child, DummyChild))
                {
                    continue;
                }

                foreach (FileSystemItem descendant in child.EnumerateVisibleSubtree())
                {
                    yield return descendant;
                }
            }
        }

        public IEnumerable<FileSystemItem> EnumerateLoadedDescendants()
        {
            if (!_childrenLoaded)
            {
                yield break;
            }

            foreach (FileSystemItem child in _children)
            {
                if (ReferenceEquals(child, DummyChild))
                {
                    continue;
                }

                yield return child;

                foreach (FileSystemItem descendant in child.EnumerateLoadedDescendants())
                {
                    yield return descendant;
                }
            }
        }

        /// <summary>
        /// Finds an already-loaded descendant directory by path, without materializing
        /// anything the user has not expanded.
        /// </summary>
        public FileSystemItem? FindLoadedDirectory(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return null;
            }

            if (string.Equals(FullPath, path, StringComparison.OrdinalIgnoreCase))
            {
                return this;
            }

            if (!_childrenLoaded || !PathHelper.IsDescendantOrSelf(FullPath, path))
            {
                return null;
            }

            foreach (FileSystemItem child in _children)
            {
                if (!child.IsDirectory)
                {
                    continue;
                }

                FileSystemItem? found = child.FindLoadedDirectory(path);
                if (found != null)
                {
                    return found;
                }
            }

            return null;
        }

        public void ExpandAncestors()
        {
            FileSystemItem? current = Parent;
            while (current != null)
            {
                current.IsExpanded = true;
                current = current.Parent;
            }
        }

        public void RefreshGitStatus()
        {
            if (_gitStatusResolver != null)
            {
                GitStatus = _gitStatusResolver.GetStatus(FullPath, IsDirectory);
            }
        }

        /// <summary>
        /// Re-reads the source control state for this item and every materialized descendant.
        /// </summary>
        public void RefreshGitStatusTree()
        {
            RefreshGitStatus();

            foreach (FileSystemItem descendant in EnumerateLoadedDescendants())
            {
                descendant.RefreshGitStatus();
            }
        }

        private FileSystemItem CreateChild(DirectoryEntry entry)
        {
            var item = new FileSystemItem(
                entry.FullPath,
                entry.IsDirectory,
                parent: this,
                isAdditionalRoot: false,
                iconResolver: _iconResolver,
                gitStatusResolver: _gitStatusResolver,
                loadChildrenSynchronouslyOnExpand: _loadChildrenSynchronouslyOnExpand,
                showsGitStatusGutter: _showsGitStatusGutter);

            item.SetShowIgnoredFiles(_showIgnoredFiles);

            if (_iconResolver != null)
            {
                item.Icon = _iconResolver.GetIcon(entry.FullPath, entry.Name, entry.IsDirectory);
                item.ExpandedIcon = _iconResolver.GetExpandedIcon(entry.FullPath, entry.Name, entry.IsDirectory);
            }

            item.RefreshGitStatus();

            return item;
        }

        private bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value))
            {
                return false;
            }

            field = value;
            OnPropertyChanged(propertyName);
            return true;
        }

        private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
