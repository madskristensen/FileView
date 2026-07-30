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

        /// <summary>
        /// Raised on the UI thread when any watched root has finished applying a batch of file
        /// system changes.
        /// </summary>
        public event EventHandler? Changed;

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
                watcher.Changed += OnWatcherChanged;
                watcher.Start();
                _watchers.Add(watcher);
            }
        }

        private void OnWatcherChanged(object sender, EventArgs e)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }

        private void DisposeWatchers()
        {
            foreach (DirectoryWatcher watcher in _watchers)
            {
                watcher.Changed -= OnWatcherChanged;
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
