using FileView.Models;

namespace FileView.Services
{
    /// <summary>
    /// The parsed result of a <c>git status --porcelain</c> run for one repository. Paths are
    /// stored relative to the repository root with forward slashes, which is the form git emits.
    /// </summary>
    internal sealed class GitStatusMap
    {
        public static readonly GitStatusMap Empty = new GitStatusMap(
            new Dictionary<string, GitStatus>(StringComparer.OrdinalIgnoreCase),
            new List<DirectoryPrefix>());

        private readonly Dictionary<string, GitStatus> _statuses;
        private readonly IReadOnlyList<DirectoryPrefix> _directoryPrefixes;

        internal GitStatusMap(Dictionary<string, GitStatus> statuses, IReadOnlyList<DirectoryPrefix> directoryPrefixes)
        {
            _statuses = statuses;
            _directoryPrefixes = directoryPrefixes;
        }

        public bool IsEmpty => _statuses.Count == 0 && _directoryPrefixes.Count == 0;

        /// <summary>
        /// Returns the state of a path relative to the repository root. Git collapses a wholly
        /// untracked or ignored folder into a single entry, so anything below one is resolved by
        /// prefix instead of by an entry of its own. A map only exists for a real repository, so
        /// anything git did not report is tracked and unchanged.
        /// </summary>
        public GitStatus GetStatus(string relativePath)
        {
            string normalized = GitStatusParser.Normalize(relativePath);

            if (normalized.Length == 0)
            {
                return GitStatus.Unmodified;
            }

            if (_statuses.TryGetValue(normalized, out GitStatus status))
            {
                return status;
            }

            // Collapsed folders can nest, so the deepest one describes the path best.
            GitStatus inherited = GitStatus.Unmodified;
            int bestLength = 0;

            foreach (DirectoryPrefix prefix in _directoryPrefixes)
            {
                if (prefix.Path.Length > bestLength
                    && normalized.StartsWith(prefix.Path, StringComparison.OrdinalIgnoreCase))
                {
                    inherited = prefix.Status;
                    bestLength = prefix.Path.Length;
                }
            }

            return inherited;
        }

        /// <summary>
        /// A folder that git reported as a single entry, standing in for everything inside it.
        /// </summary>
        internal readonly struct DirectoryPrefix
        {
            public DirectoryPrefix(string path, GitStatus status)
            {
                Path = path;
                Status = status;
            }

            /// <summary>The relative folder path, always with a trailing slash.</summary>
            public string Path { get; }

            public GitStatus Status { get; }
        }
    }

    /// <summary>
    /// Parses the NUL-separated output of <c>git status --porcelain -z</c>. Kept free of process
    /// and Visual Studio dependencies so the format handling can be unit tested.
    /// </summary>
    internal static class GitStatusParser
    {
        public static GitStatusMap Parse(string? output)
        {
            if (string.IsNullOrEmpty(output))
            {
                return GitStatusMap.Empty;
            }

            var statuses = new Dictionary<string, GitStatus>(StringComparer.OrdinalIgnoreCase);
            var directoryPrefixes = new List<GitStatusMap.DirectoryPrefix>();

            int recordStart = 0;
            while (recordStart < output!.Length)
            {
                int recordEnd = output.IndexOf('\0', recordStart);
                if (recordEnd < 0)
                {
                    recordEnd = output.Length;
                }

                int recordLength = recordEnd - recordStart;
                recordStart = recordEnd + 1;

                // An entry is "XY <path>"; the shortest valid one is two codes, a space, and a
                // single character of path.
                if (recordLength < 4)
                {
                    continue;
                }

                char x = output[recordEnd - recordLength];
                char y = output[recordEnd - recordLength + 1];
                string path = output.Substring(recordEnd - recordLength + 3, recordLength - 3);

                // Renames and copies are followed by the original path in its own record, which
                // must not be parsed as a status entry of its own.
                if (x == 'R' || x == 'C')
                {
                    int originalEnd = output.IndexOf('\0', recordStart);
                    recordStart = originalEnd < 0 ? output.Length : originalEnd + 1;
                }

                GitStatus status = MapStatus(x, y);
                if (status == GitStatus.None)
                {
                    continue;
                }

                string normalized = Normalize(path);
                if (normalized.Length == 0)
                {
                    continue;
                }

                bool isDirectory = path.EndsWith("/", StringComparison.Ordinal)
                                   || path.EndsWith("\\", StringComparison.Ordinal);

                // A wholly untracked or ignored folder arrives as one entry that stands in for
                // every file beneath it.
                if (isDirectory && (status == GitStatus.Untracked || status == GitStatus.Ignored))
                {
                    directoryPrefixes.Add(new GitStatusMap.DirectoryPrefix(normalized + "/", status));
                }

                // Ignored content is noise, so it never promotes an ancestor.
                if (status == GitStatus.Ignored)
                {
                    Promote(statuses, normalized, GitStatus.Ignored);
                    continue;
                }

                Promote(statuses, normalized, status);

                // A folder shows the strongest state of anything inside it, so the change is
                // rolled up through every ancestor.
                foreach (string ancestor in EnumerateAncestors(normalized))
                {
                    Promote(statuses, ancestor, status);
                }
            }

            return new GitStatusMap(statuses, directoryPrefixes);
        }

        /// <summary>
        /// Converts a path to the form git uses: forward slashes and no trailing separator.
        /// </summary>
        public static string Normalize(string? path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return string.Empty;
            }

            return path!.Replace('\\', '/').Trim('/');
        }

        private static void Promote(Dictionary<string, GitStatus> statuses, string path, GitStatus status)
        {
            if (!statuses.TryGetValue(path, out GitStatus existing) || status > existing)
            {
                statuses[path] = status;
            }
        }

        private static IEnumerable<string> EnumerateAncestors(string path)
        {
            int index = path.LastIndexOf('/');

            while (index > 0)
            {
                path = path.Substring(0, index);
                yield return path;
                index = path.LastIndexOf('/');
            }
        }

        private static GitStatus MapStatus(char x, char y)
        {
            if (x == '?' && y == '?')
            {
                return GitStatus.Untracked;
            }

            if (x == '!' && y == '!')
            {
                return GitStatus.Ignored;
            }

            // Both sides carrying a change, or either side unmerged, means a conflict.
            if (x == 'U' || y == 'U' || (x == 'A' && y == 'A') || (x == 'D' && y == 'D'))
            {
                return GitStatus.Conflicted;
            }

            if (x == 'A' || y == 'A')
            {
                return GitStatus.Added;
            }

            if (x is 'M' or 'R' or 'C' or 'D' or 'T' || y is 'M' or 'R' or 'C' or 'D' or 'T')
            {
                return GitStatus.Modified;
            }

            return GitStatus.None;
        }
    }
}
