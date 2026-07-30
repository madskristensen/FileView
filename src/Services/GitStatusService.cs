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

        public bool HasData => _repositories.Count > 0;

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
        public async Task<bool> RefreshAsync(IReadOnlyList<string> rootPaths, CancellationToken cancellationToken)
        {
            if (rootPaths.Count == 0)
            {
                bool had = _repositories.Count > 0;
                _repositories = Array.Empty<Repository>();
                return had;
            }

            IReadOnlyList<Repository> repositories = await Task.Run(
                () => Load(rootPaths, cancellationToken),
                cancellationToken);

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
                    || !string.Equals(current[i].Signature, candidate[i].Signature, StringComparison.Ordinal))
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

        private static IReadOnlyList<Repository> Load(IReadOnlyList<string> rootPaths, CancellationToken cancellationToken)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var repositories = new List<Repository>();

            foreach (string rootPath in rootPaths)
            {
                cancellationToken.ThrowIfCancellationRequested();

                string? gitRoot = RootPathResolver.FindGitRoot(rootPath);
                if (gitRoot is null || !seen.Add(gitRoot))
                {
                    continue;
                }

                string? output = RunGitStatus(gitRoot);
                if (output is null)
                {
                    continue;
                }

                GitStatusMap map = GitStatusParser.Parse(output);
                if (!map.IsEmpty)
                {
                    repositories.Add(new Repository(gitRoot, map, output));
                }
            }

            return repositories;
        }

        private static string? RunGitStatus(string workingDirectory)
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

                    // Stderr has to be drained on its own. Reading only stdout lets a chatty git
                    // fill the error pipe buffer and block, while we block waiting for output
                    // that will never come.
                    var error = new StringBuilder();
                    process.ErrorDataReceived += (sender, e) =>
                    {
                        if (e.Data != null)
                        {
                            lock (error)
                            {
                                error.AppendLine(e.Data);
                            }
                        }
                    };

                    process.BeginErrorReadLine();

                    string output = process.StandardOutput.ReadToEnd();

                    if (!process.WaitForExit((int)ProcessTimeout.TotalMilliseconds))
                    {
                        try
                        {
                            process.Kill();
                        }
                        catch (Exception ex)
                        {
                            ex.LogError();
                        }

                        return null;
                    }

                    // The parameterless overload flushes the pending stderr callbacks.
                    process.WaitForExit();

                    if (process.ExitCode == 0)
                    {
                        return output;
                    }

                    string message;
                    lock (error)
                    {
                        message = error.ToString().Trim();
                    }

                    new InvalidOperationException(
                        $"git status exited with {process.ExitCode} in '{workingDirectory}'. {message}").LogError();

                    return null;
                }
            }
            catch (Exception ex)
            {
                // Git may not be installed or on PATH; colouring is simply unavailable then.
                ex.LogError();
                return null;
            }
        }

        private sealed class Repository
        {
            public Repository(string root, GitStatusMap map, string signature)
            {
                Root = PathHelper.TrimTrailingSeparator(root);
                Map = map;
                Signature = signature;
            }

            public string Root { get; }

            public GitStatusMap Map { get; }

            /// <summary>The raw git output, used to detect that nothing actually changed.</summary>
            public string Signature { get; }
        }
    }
}
