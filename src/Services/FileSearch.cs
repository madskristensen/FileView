using System.IO;
using System.Threading;

namespace FileView.Services
{
    /// <summary>
    /// Walks the file system looking for name matches. Runs off the UI thread: it touches only
    /// paths, never the tree model, so it can be cancelled and unit tested in isolation.
    /// </summary>
    internal static class FileSearch
    {
        public const int DefaultMaxResults = 1000;

        /// <summary>
        /// Directories that are expensive to walk and almost never interesting in a file tree
        /// search. Skipping them is what keeps instant search responsive on large repositories.
        /// </summary>
        public static readonly IReadOnlyCollection<string> ExcludedDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".git",
            ".vs",
            ".svn",
            ".hg",
            "node_modules",
            "bin",
            "obj",
            "packages",
        };

        public static IReadOnlyList<string> Find(
            IEnumerable<string> roots,
            string query,
            bool matchCase,
            int maxResults = DefaultMaxResults,
            CancellationToken cancellationToken = default)
        {
            var results = new List<string>();

            if (roots is null || string.IsNullOrWhiteSpace(query) || maxResults <= 0)
            {
                return results;
            }

            StringComparison comparison = matchCase
                ? StringComparison.Ordinal
                : StringComparison.OrdinalIgnoreCase;

            string trimmed = query.Trim();
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var queue = new Queue<string>();

            foreach (string root in roots)
            {
                if (!string.IsNullOrEmpty(root) && visited.Add(root))
                {
                    queue.Enqueue(root);
                }
            }

            while (queue.Count > 0 && results.Count < maxResults)
            {
                cancellationToken.ThrowIfCancellationRequested();

                string current = queue.Dequeue();

                foreach (DirectoryEntry entry in Scan(current))
                {
                    if (results.Count >= maxResults)
                    {
                        break;
                    }

                    if (entry.Name.IndexOf(trimmed, comparison) >= 0)
                    {
                        results.Add(entry.FullPath);
                    }

                    if (entry.IsDirectory
                        && !ExcludedDirectories.Contains(entry.Name)
                        && visited.Add(entry.FullPath))
                    {
                        queue.Enqueue(entry.FullPath);
                    }
                }
            }

            return results;
        }

        private static IReadOnlyList<DirectoryEntry> Scan(string directory)
        {
            try
            {
                return DirectoryScanner.Scan(directory);
            }
            catch (Exception ex)
            {
                // A single unreadable directory must not abort the whole search.
                ex.LogError();
                return Array.Empty<DirectoryEntry>();
            }
        }

        /// <summary>
        /// Expands every match into the set of paths that must stay visible, and separately the
        /// set of directories that must be expanded to reveal them.
        /// </summary>
        public static void BuildVisibility(
            IEnumerable<string> matches,
            IEnumerable<string> roots,
            out HashSet<string> visiblePaths,
            out HashSet<string> expandPaths)
        {
            visiblePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            expandPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var rootSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string root in roots)
            {
                if (!string.IsNullOrEmpty(root))
                {
                    rootSet.Add(PathHelper.TrimTrailingSeparator(root));
                }
            }

            foreach (string match in matches)
            {
                if (string.IsNullOrEmpty(match))
                {
                    continue;
                }

                visiblePaths.Add(match);

                string? parent = GetParent(match);
                while (!string.IsNullOrEmpty(parent))
                {
                    string trimmedParent = PathHelper.TrimTrailingSeparator(parent!);

                    visiblePaths.Add(trimmedParent);

                    if (!expandPaths.Add(trimmedParent))
                    {
                        // Ancestors of this directory were already recorded.
                        break;
                    }

                    if (rootSet.Contains(trimmedParent))
                    {
                        break;
                    }

                    parent = GetParent(trimmedParent);
                }
            }
        }

        private static string? GetParent(string path)
        {
            try
            {
                return Path.GetDirectoryName(PathHelper.TrimTrailingSeparator(path));
            }
            catch (Exception ex)
            {
                ex.LogError();
                return null;
            }
        }
    }
}
