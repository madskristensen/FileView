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
            new List<string>());

        private readonly Dictionary<string, GitStatus> _statuses;
        private readonly IReadOnlyList<string> _ignoredDirectories;

        internal GitStatusMap(Dictionary<string, GitStatus> statuses, IReadOnlyList<string> ignoredDirectories)
        {
            _statuses = statuses;
            _ignoredDirectories = ignoredDirectories;
        }

        public bool IsEmpty => _statuses.Count == 0 && _ignoredDirectories.Count == 0;

        /// <summary>
        /// Returns the state of a path relative to the repository root. Git collapses an ignored
        /// folder into a single entry, so anything below one is resolved by prefix.
        /// </summary>
        public GitStatus GetStatus(string relativePath)
        {
            string normalized = GitStatusParser.Normalize(relativePath);

            if (normalized.Length == 0)
            {
                return GitStatus.None;
            }

            if (_statuses.TryGetValue(normalized, out GitStatus status))
            {
                return status;
            }

            foreach (string ignored in _ignoredDirectories)
            {
                if (normalized.StartsWith(ignored, StringComparison.OrdinalIgnoreCase))
                {
                    return GitStatus.Ignored;
                }
            }

            return GitStatus.None;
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
            var ignoredDirectories = new List<string>();

            string[] records = output!.Split('\0');

            for (int i = 0; i < records.Length; i++)
            {
                string record = records[i];

                // An entry is "XY <path>"; the shortest valid one is two codes, a space, and a
                // single character of path.
                if (record.Length < 4)
                {
                    continue;
                }

                char x = record[0];
                char y = record[1];
                string path = record.Substring(3);

                // Renames and copies are followed by the original path in its own record, which
                // must not be parsed as a status entry of its own.
                if (x == 'R' || x == 'C')
                {
                    i++;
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

                if (status == GitStatus.Ignored)
                {
                    if (isDirectory)
                    {
                        ignoredDirectories.Add(normalized + "/");
                    }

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

            return new GitStatusMap(statuses, ignoredDirectories);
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
