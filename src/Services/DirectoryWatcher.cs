using System.Collections.Generic;
using System.IO;
using System.Windows.Threading;
using FileView.Models;

namespace FileView.Services
{
    internal sealed class DirectoryWatcher : IDisposable
    {
        private readonly FileSystemItem _root;
        private readonly Dispatcher _dispatcher;
        private FileSystemWatcher? _watcher;
        private DispatcherTimer? _debounceTimer;
        private readonly HashSet<string> _pendingDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private bool _disposed;

        public DirectoryWatcher(FileSystemItem root, Dispatcher dispatcher)
        {
            _root = root;
            _dispatcher = dispatcher;
        }

        public void Start()
        {
            if (!Directory.Exists(_root.FullPath))
            {
                return;
            }

            _watcher = new FileSystemWatcher(_root.FullPath)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite
            };

            _watcher.Created += OnChanged;
            _watcher.Deleted += OnChanged;
            _watcher.Renamed += OnRenamed;
            _watcher.Changed += OnChanged;
            _watcher.EnableRaisingEvents = true;

            _debounceTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(400)
            };
            _debounceTimer.Tick += OnDebounceTick;
        }

        private void OnChanged(object sender, FileSystemEventArgs e)
        {
            QueueRefresh(Path.GetDirectoryName(e.FullPath));
        }

        private void OnRenamed(object sender, RenamedEventArgs e)
        {
            QueueRefresh(Path.GetDirectoryName(e.FullPath));
            QueueRefresh(Path.GetDirectoryName(e.OldFullPath));
        }

        private void QueueRefresh(string? directory)
        {
            if (string.IsNullOrEmpty(directory) || _disposed)
            {
                return;
            }

            lock (_pendingDirs)
            {
                _pendingDirs.Add(directory!);
            }

            _dispatcher.BeginInvoke(new Action(() =>
            {
                if (_debounceTimer is null || _disposed)
                {
                    return;
                }

                _debounceTimer.Stop();
                _debounceTimer.Start();
            }));
        }

        private void OnDebounceTick(object? sender, EventArgs e)
        {
            _debounceTimer?.Stop();

            List<string> dirs;
            lock (_pendingDirs)
            {
                dirs = new List<string>(_pendingDirs);
                _pendingDirs.Clear();
            }

            foreach (string dir in dirs)
            {
                RefreshDirectory(dir);
            }
        }

        private void RefreshDirectory(string directory)
        {
            if (string.Equals(directory, _root.FullPath, StringComparison.OrdinalIgnoreCase))
            {
                if (_root.ChildrenLoaded)
                {
                    _root.RefreshChildren();
                }

                return;
            }

            FileSystemItem? node = FindLoadedDirectory(_root, directory);
            if (node != null && node.ChildrenLoaded)
            {
                node.RefreshChildren();
            }
        }

        private static FileSystemItem? FindLoadedDirectory(FileSystemItem current, string path)
        {
            if (string.Equals(current.FullPath, path, StringComparison.OrdinalIgnoreCase))
            {
                return current;
            }

            if (!current.ChildrenLoaded)
            {
                return null;
            }

            foreach (FileSystemItem child in current.Children)
            {
                if (!child.IsDirectory)
                {
                    continue;
                }

                string childPath = child.FullPath.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                if (path.StartsWith(childPath, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(child.FullPath, path, StringComparison.OrdinalIgnoreCase))
                {
                    FileSystemItem? found = FindLoadedDirectory(child, path);
                    if (found != null)
                    {
                        return found;
                    }
                }
            }

            return null;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;

            if (_debounceTimer != null)
            {
                _debounceTimer.Stop();
                _debounceTimer.Tick -= OnDebounceTick;
                _debounceTimer = null;
            }

            if (_watcher != null)
            {
                _watcher.EnableRaisingEvents = false;
                _watcher.Created -= OnChanged;
                _watcher.Deleted -= OnChanged;
                _watcher.Renamed -= OnRenamed;
                _watcher.Changed -= OnChanged;
                _watcher.Dispose();
                _watcher = null;
            }
        }
    }
}

