using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FileView.Models;

namespace FileView.Services
{
    /// <summary>
    /// Runs <c>git status</c> for the repositories behind the tree roots and answers status
    /// lookups from the cached result. All process work happens off the UI thread.
    /// </summary>
    internal sealed class GitStatusService : IGitStatusResolver
    {
        /// <summary>
        /// A status run on a very large repository should never hold the tree hostage, so it is
        /// abandoned rather than waited on indefinitely.
        /// </summary>
        private static readonly TimeSpan ProcessTimeout = TimeSpan.FromSeconds(20);

        private static readonly char[] Separators = { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar };

        private volatile IReadOnlyList<Repository> _repositories = Array.Empty<Repository>();

        public static GitStatusService Instance { get; } = new GitStatusService();

        public GitStatus GetStatus(string fullPath, bool isDirectory)
        {
            IReadOnlyList<Repository> repositories = _repositories;

            if (repositories.Count == 0 || string.IsNullOrEmpty(fullPath))
            {
                return GitStatus.None;
            }

            // Nested repositories are possible, so the deepest matching root wins.
            Repository? best = null;

            foreach (Repository repository in repositories)
            {
                if (!PathHelper.IsDescendantOrSelf(repository.Root, fullPath))
                {
                    continue;
                }

                if (best is null || repository.Root.Length > best.Root.Length)
                {
                    best = repository;
                }
            }

            if (best is null)
            {
                return GitStatus.None;
            }

            string relative = fullPath.Substring(best.Root.Length).TrimStart(Separators);
            return best.Map.GetStatus(relative);
        }

        /// <summary>
        /// Rebuilds the cache for every repository that owns one of <paramref name="rootPaths"/>.
        /// Returns true when the cache changed and the tree should be recoloured.
        /// </summary>
        public Task<bool> RefreshAsync(IReadOnlyList<string> rootPaths, CancellationToken cancellationToken)
        {
            if (rootPaths.Count == 0)
            {
                return ClearAndReportAsync();
            }

            return ReplaceCacheAsync(LoadFromTreeRootsAsync(rootPaths, cancellationToken), cancellationToken);
        }

        /// <summary>
        /// Rebuilds the cache from known Git repository roots, skipping parent-directory discovery.
        /// Callers that already ran <see cref="RootPathResolver.FindGitRoot"/> should use this.
        /// </summary>
        public Task<bool> RefreshGitRootsAsync(IReadOnlyList<string> gitRoots, CancellationToken cancellationToken)
        {
            if (gitRoots.Count == 0)
            {
                return ClearAndReportAsync();
            }

            return ReplaceCacheAsync(LoadFromGitRootsAsync(gitRoots, cancellationToken), cancellationToken);
        }

        private Task<bool> ClearAndReportAsync()
        {
            bool had = _repositories.Count > 0;
            _repositories = Array.Empty<Repository>();
            return Task.FromResult(had);
        }

        private async Task<bool> ReplaceCacheAsync(
            Task<IReadOnlyList<Repository>> load,
            CancellationToken cancellationToken)
        {
            IReadOnlyList<Repository> repositories = await load;

            cancellationToken.ThrowIfCancellationRequested();

            // Watcher ticks are frequent and most of them leave the status untouched, so the
            // tree is only repainted when the output really moved.
            if (IsSameAs(_repositories, repositories))
            {
                return false;
            }

            _repositories = repositories;
            return true;
        }

        private static bool IsSameAs(IReadOnlyList<Repository> current, IReadOnlyList<Repository> candidate)
        {
            if (current.Count != candidate.Count)
            {
                return false;
            }

            for (int i = 0; i < current.Count; i++)
            {
                if (!string.Equals(current[i].Root, candidate[i].Root, StringComparison.OrdinalIgnoreCase)
                    || !current[i].Signature.Equals(candidate[i].Signature))
                {
                    return false;
                }
            }

            return true;
        }

        public void Clear()
        {
            _repositories = Array.Empty<Repository>();
        }

        private static Task<IReadOnlyList<Repository>> LoadFromTreeRootsAsync(
            IReadOnlyList<string> rootPaths,
            CancellationToken cancellationToken)
        {
            // JoinableTaskFactory resumes after await on the UI thread. Git process IO and
            // porcelain parsing must stay off that thread or solution load freezes on large repos.
            return Task.Run(
                () => LoadOffUIAsync(DiscoverGitRoots(rootPaths, cancellationToken), cancellationToken),
                cancellationToken);
        }

        private static Task<IReadOnlyList<Repository>> LoadFromGitRootsAsync(
            IReadOnlyList<string> gitRoots,
            CancellationToken cancellationToken)
        {
            return Task.Run(
                () => LoadOffUIAsync(DedupeGitRoots(gitRoots, cancellationToken), cancellationToken),
                cancellationToken);
        }

        private static List<string> DiscoverGitRoots(
            IReadOnlyList<string> rootPaths,
            CancellationToken cancellationToken)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var gitRoots = new List<string>();

            foreach (string rootPath in rootPaths)
            {
                cancellationToken.ThrowIfCancellationRequested();

                string? gitRoot = RootPathResolver.FindGitRoot(rootPath);
                if (gitRoot != null && seen.Add(gitRoot))
                {
                    gitRoots.Add(gitRoot);
                }
            }

            return gitRoots;
        }

        private static List<string> DedupeGitRoots(
            IReadOnlyList<string> gitRoots,
            CancellationToken cancellationToken)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var unique = new List<string>(gitRoots.Count);

            foreach (string gitRoot in gitRoots)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (string.IsNullOrWhiteSpace(gitRoot))
                {
                    continue;
                }

                string trimmed = PathHelper.TrimTrailingSeparator(gitRoot);
                if (seen.Add(trimmed))
                {
                    unique.Add(trimmed);
                }
            }

            return unique;
        }

        private static async Task<IReadOnlyList<Repository>> LoadOffUIAsync(
            IReadOnlyList<string> gitRoots,
            CancellationToken cancellationToken)
        {
            using (var gate = new SemaphoreSlim(4))
            {
                Task<Repository?>[] tasks = gitRoots.Select(async gitRoot =>
                {
                    await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                    try
                    {
                        string? output = await RunGitStatusAsync(gitRoot, cancellationToken)
                            .ConfigureAwait(false);
                        if (output is null)
                        {
                            return null;
                        }

                        // A clean repository reports nothing, but its files are still tracked, so
                        // the repository is recorded either way.
                        return new Repository(
                            gitRoot,
                            GitStatusParser.Parse(output),
                            StatusSignature.Create(output));
                    }
                    finally
                    {
                        gate.Release();
                    }
                }).ToArray();

                Repository?[] repositories = await Task.WhenAll(tasks).ConfigureAwait(false);
                return repositories.Where(repository => repository != null).Cast<Repository>().ToList();
            }
        }

        private static async Task<string?> RunGitStatusAsync(
            string workingDirectory,
            CancellationToken cancellationToken)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = "git",

                // --ignored=traditional only collapses a whole folder into a single entry while
                // --untracked-files stays below "all". Asking for "all" as well makes git list
                // every ignored and untracked file individually, which on a repository with a
                // large node_modules or obj tree is orders of magnitude more output for exactly
                // the same colouring. GitStatusMap resolves the collapsed folders by prefix.
                Arguments = "status --porcelain -z --untracked-files=normal --ignored=traditional",
                WorkingDirectory = workingDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            };

            try
            {
                using (Process? process = Process.Start(startInfo))
                {
                    if (process is null)
                    {
                        return null;
                    }

                    Task<string> outputTask = process.StandardOutput.ReadToEndAsync();
                    Task<string> errorTask = process.StandardError.ReadToEndAsync();
                    var exited = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
                    EventHandler onExited = (sender, e) => exited.TrySetResult(null);

                    process.EnableRaisingEvents = true;
                    process.Exited += onExited;
                    if (process.HasExited)
                    {
                        exited.TrySetResult(null);
                    }

                    try
                    {
                        using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                        {
                            Task timeoutTask = Task.Delay(ProcessTimeout, timeoutCts.Token);
                            Task completed = await Task.WhenAny(exited.Task, timeoutTask)
                                .ConfigureAwait(false);

                            if (!ReferenceEquals(completed, exited.Task))
                            {
                                bool killed = false;
                                try
                                {
                                    process.Kill();
                                    killed = true;
                                }
                                catch (Exception ex)
                                {
                                    await ex.LogAsync().ConfigureAwait(false);
                                }

                                if (killed)
                                {
                                    await exited.Task.ConfigureAwait(false);

                                    try
                                    {
                                        await Task.WhenAll(outputTask, errorTask).ConfigureAwait(false);
                                    }
                                    catch (Exception ex)
                                    {
                                        await ex.LogAsync().ConfigureAwait(false);
                                    }
                                }

                                cancellationToken.ThrowIfCancellationRequested();
                                return null;
                            }

                            timeoutCts.Cancel();
                        }

                        string output = await outputTask.ConfigureAwait(false);
                        string error = await errorTask.ConfigureAwait(false);
                        if (process.ExitCode == 0)
                        {
                            return output;
                        }

                        await new InvalidOperationException(
                            $"git status exited with {process.ExitCode} in '{workingDirectory}'. {error.Trim()}")
                            .LogAsync()
                            .ConfigureAwait(false);

                        return null;
                    }
                    finally
                    {
                        process.Exited -= onExited;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                // Git may not be installed or on PATH; colouring is simply unavailable then.
                await ex.LogAsync().ConfigureAwait(false);
                return null;
            }
        }

        private sealed class Repository
        {
            public Repository(string root, GitStatusMap map, StatusSignature signature)
            {
                Root = PathHelper.TrimTrailingSeparator(root);
                Map = map;
                Signature = signature;
            }

            public string Root { get; }

            public GitStatusMap Map { get; }

            public StatusSignature Signature { get; }
        }

        private readonly struct StatusSignature : IEquatable<StatusSignature>
        {
            private StatusSignature(int length, int hash1, int hash2)
            {
                Length = length;
                Hash1 = hash1;
                Hash2 = hash2;
            }

            private int Length { get; }

            private int Hash1 { get; }

            private int Hash2 { get; }

            public static StatusSignature Create(string value)
            {
                unchecked
                {
                    int hash1 = 5381;
                    int hash2 = 52711;

                    foreach (char c in value)
                    {
                        hash1 = (hash1 * 33) ^ c;
                        hash2 = (hash2 * 31) + c;
                    }

                    return new StatusSignature(value.Length, hash1, hash2);
                }
            }

            public bool Equals(StatusSignature other)
            {
                return Length == other.Length && Hash1 == other.Hash1 && Hash2 == other.Hash2;
            }
        }
    }
}
