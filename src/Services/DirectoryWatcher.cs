using System.IO;
using System.Windows.Threading;
using FileView.Models;

namespace FileView.Services
{
    internal sealed class DirectoryWatcher : IDisposable
    {
        /// <summary>
        /// A build can touch thousands of files at once. The default 8 KB buffer overflows long
        /// before the debounce interval elapses, which silently stops notifications.
        /// </summary>
        private const int BufferSize = 64 * 1024;

        /// <summary>
        /// Past this many distinct directories it is cheaper to refresh the loaded tree once
        /// than to walk each directory individually.
        /// </summary>
        private const int MaxPendingDirectories = 256;

        private static readonly TimeSpan DebounceInterval = TimeSpan.FromMilliseconds(400);

        private readonly FileSystemItem _root;
        private readonly Dispatcher _dispatcher;
        private readonly HashSet<string> _pendingDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly object _gate = new object();

        private FileSystemWatcher? _watcher;
        private DispatcherTimer? _debounceTimer;
        private bool _refreshScheduled;
        private bool _refreshAll;
        private bool _disposed;

        public DirectoryWatcher(FileSystemItem root, Dispatcher dispatcher)
        {
            _root = root;
            _dispatcher = dispatcher;
        }

        /// <summary>
        /// Raised on the UI thread after a debounced batch of file system changes has been
        /// applied to the tree.
        /// </summary>
        public event EventHandler? Changed;

        public void Start()
        {
            if (_disposed || !Directory.Exists(_root.FullPath))
            {
                return;
            }

            _debounceTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
            {
                Interval = DebounceInterval
            };
            _debounceTimer.Tick += OnDebounceTick;

            CreateWatcher();
        }

        private void CreateWatcher()
        {
            try
            {
                var watcher = new FileSystemWatcher(_root.FullPath)
                {
                    IncludeSubdirectories = true,
                    InternalBufferSize = BufferSize,

                    // Names normally drive the tree. LastWrite is included only so the Changed
                    // handler can refresh Git status when a .gitignore file changes externally.
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite
                };

                watcher.Created += OnChanged;
                watcher.Deleted += OnChanged;
                watcher.Changed += OnFileChanged;
                watcher.Renamed += OnRenamed;
                watcher.Error += OnError;
                watcher.EnableRaisingEvents = true;

                _watcher = watcher;
            }
            catch (Exception ex)
            {
                ex.LogError();
            }
        }

        private void DisposeWatcher()
        {
            FileSystemWatcher? watcher = _watcher;
            _watcher = null;

            if (watcher is null)
            {
                return;
            }

            try
            {
                watcher.EnableRaisingEvents = false;
                watcher.Created -= OnChanged;
                watcher.Deleted -= OnChanged;
                watcher.Changed -= OnFileChanged;
                watcher.Renamed -= OnRenamed;
                watcher.Error -= OnError;
                watcher.Dispose();
            }
            catch (Exception ex)
            {
                ex.LogError();
            }
        }

        private void OnChanged(object sender, FileSystemEventArgs e)
        {
            QueueRefresh(Path.GetDirectoryName(e.FullPath));
        }

        private void OnFileChanged(object sender, FileSystemEventArgs e)
        {
            if (string.Equals(Path.GetFileName(e.FullPath), ".gitignore", StringComparison.OrdinalIgnoreCase))
            {
                QueueRefresh(Path.GetDirectoryName(e.FullPath));
            }
        }

        private void OnRenamed(object sender, RenamedEventArgs e)
        {
            QueueRefresh(Path.GetDirectoryName(e.FullPath));
            QueueRefresh(Path.GetDirectoryName(e.OldFullPath));
        }

        /// <summary>
        /// Raised when the notification buffer overflows. Events have been lost, so the whole
        /// loaded tree is rebuilt and the watcher is recreated.
        /// </summary>
        private void OnError(object sender, ErrorEventArgs e)
        {
            e.GetException().LogError();

            if (_disposed)
            {
                return;
            }

            lock (_gate)
            {
                _refreshAll = true;
                _pendingDirs.Clear();
            }

            ScheduleTick(restartWatcher: true);
        }

        private void QueueRefresh(string? directory)
        {
            if (string.IsNullOrEmpty(directory) || _disposed)
            {
                return;
            }

            lock (_gate)
            {
                if (_pendingDirs.Count >= MaxPendingDirectories)
                {
                    _refreshAll = true;
                    _pendingDirs.Clear();
                }
                else if (!_refreshAll)
                {
                    _pendingDirs.Add(directory!);
                }
            }

            ScheduleTick(restartWatcher: false);
        }

        /// <summary>
        /// Posts at most one dispatcher callback per debounce window. Without this gate a build
        /// queues one UI operation per file system event.
        /// </summary>
        private void ScheduleTick(bool restartWatcher)
        {
            lock (_gate)
            {
                if (_refreshScheduled)
                {
                    return;
                }

                _refreshScheduled = true;
            }

            // VSTHRD001/VSTHRD110: the WPF DispatcherTimer below can only be touched from the
            // thread that owns it, so the dispatcher must be used here rather than the
            // JoinableTaskFactory. The callback is intentionally not awaited.
#pragma warning disable VSTHRD001, VSTHRD110
            _dispatcher.BeginInvoke(new Action(() =>
            {
                lock (_gate)
                {
                    _refreshScheduled = false;
                }

                if (_disposed)
                {
                    return;
                }

                if (restartWatcher)
                {
                    DisposeWatcher();
                    CreateWatcher();
                }

                _debounceTimer?.Stop();
                _debounceTimer?.Start();
            }));
#pragma warning restore VSTHRD001, VSTHRD110
        }

        private void OnDebounceTick(object? sender, EventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            _debounceTimer?.Stop();

            if (_disposed)
            {
                return;
            }

            bool refreshAll;
            List<string> dirs;

            lock (_gate)
            {
                refreshAll = _refreshAll;
                _refreshAll = false;
                dirs = new List<string>(_pendingDirs);
                _pendingDirs.Clear();
            }

            if (refreshAll)
            {
                _root.RefreshLoadedTree();
            }
            else
            {
                foreach (string dir in dirs)
                {
                    _root.FindLoadedDirectory(dir)?.RefreshChildren();
                }
            }

            Changed?.Invoke(this, EventArgs.Empty);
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

            DisposeWatcher();
        }
    }
}
