using System.IO;
using System.Windows.Threading;
using FileView.Models;

namespace FileView.Services
{
    internal sealed class MultiDirectoryWatcher : IDisposable
    {
        private readonly List<DirectoryWatcher> _watchers = new List<DirectoryWatcher>();
        private readonly Dispatcher _dispatcher;
        private bool _disposed;

        public MultiDirectoryWatcher(Dispatcher dispatcher)
        {
            _dispatcher = dispatcher;
        }

        public void Reset(IEnumerable<FileSystemItem> roots)
        {
            DisposeWatchers();

            if (_disposed)
            {
                return;
            }

            foreach (FileSystemItem root in roots)
            {
                if (!root.IsDirectory || !Directory.Exists(root.FullPath))
                {
                    continue;
                }

                var watcher = new DirectoryWatcher(root, _dispatcher);
                watcher.Start();
                _watchers.Add(watcher);
            }
        }

        private void DisposeWatchers()
        {
            foreach (DirectoryWatcher watcher in _watchers)
            {
                watcher.Dispose();
            }

            _watchers.Clear();
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            DisposeWatchers();
        }
    }
}
