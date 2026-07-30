using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using Microsoft.VisualStudio.Imaging.Interop;

namespace FileView.Models
{
    internal sealed class FileSystemItem : INotifyPropertyChanged
    {
        private static readonly FileSystemItem DummyChild = new FileSystemItem();

        private readonly ObservableCollection<FileSystemItem> _children = new ObservableCollection<FileSystemItem>();
        private bool _isExpanded;
        private bool _isSelected;
        private bool _isVisible = true;
        private bool _childrenLoaded;
        private ImageMoniker _icon;
        private string _name = string.Empty;

        private FileSystemItem()
        {
            _childrenLoaded = true;
        }

        public FileSystemItem(string fullPath, bool isDirectory, FileSystemItem? parent = null, bool isAdditionalRoot = false)
        {
            FullPath = fullPath;
            IsDirectory = isDirectory;
            Parent = parent;
            IsAdditionalRoot = isAdditionalRoot;
            _name = isDirectory
                ? new DirectoryInfo(fullPath).Name
                : Path.GetFileName(fullPath);

            if (string.IsNullOrEmpty(_name))
            {
                _name = fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }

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

        public bool IsExpanded
        {
            get => _isExpanded;
            set
            {
                if (!SetProperty(ref _isExpanded, value))
                {
                    return;
                }

                if (value)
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

        public bool IsVisible
        {
            get => _isVisible;
            set => SetProperty(ref _isVisible, value);
        }

        public bool ChildrenLoaded => _childrenLoaded;
        public ObservableCollection<FileSystemItem> Children => _children;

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
            if (_childrenLoaded || !IsDirectory)
            {
                return;
            }

            _childrenLoaded = true;
            _children.Clear();

            try
            {
                var directory = new DirectoryInfo(FullPath);
                if (!directory.Exists)
                {
                    return;
                }

                var dirs = new List<DirectoryInfo>();
                foreach (DirectoryInfo d in directory.EnumerateDirectories())
                {
                    if ((d.Attributes & FileAttributes.ReparsePoint) == 0)
                    {
                        dirs.Add(d);
                    }
                }

                dirs.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));

                foreach (DirectoryInfo childDir in dirs)
                {
                    var item = new FileSystemItem(childDir.FullName, isDirectory: true, parent: this);
                    item.Icon = Services.IconProvider.GetMoniker(item);
                    _children.Add(item);
                }

                var files = new List<FileInfo>(directory.EnumerateFiles());
                files.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));

                foreach (FileInfo childFile in files)
                {
                    var item = new FileSystemItem(childFile.FullName, isDirectory: false, parent: this);
                    item.Icon = Services.IconProvider.GetMoniker(item);
                    _children.Add(item);
                }
            }
            catch (Exception)
            {
            }
        }

        public void RefreshChildren()
        {
            if (!IsDirectory)
            {
                return;
            }

            bool wasExpanded = _isExpanded;
            _childrenLoaded = false;
            _children.Clear();
            _children.Add(DummyChild);

            if (wasExpanded)
            {
                EnsureChildrenLoaded();
                _isExpanded = true;
                OnPropertyChanged(nameof(IsExpanded));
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

        public void ExpandAncestors()
        {
            FileSystemItem? current = Parent;
            while (current != null)
            {
                current.IsExpanded = true;
                current = current.Parent;
            }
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
