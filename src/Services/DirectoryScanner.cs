using System.IO;

namespace FileView.Services
{
    internal readonly struct DirectoryEntry
    {
        public DirectoryEntry(string fullPath, string name, bool isDirectory)
        {
            FullPath = fullPath;
            Name = name;
            IsDirectory = isDirectory;
        }

        public string FullPath { get; }
        public string Name { get; }
        public bool IsDirectory { get; }
    }

    /// <summary>
    /// Enumerates a single directory level. Kept free of Visual Studio dependencies so the
    /// ordering and filtering rules can be unit tested.
    /// </summary>
    internal static class DirectoryScanner
    {
        /// <summary>
        /// Returns the immediate children of <paramref name="directory"/>: directories first,
        /// then files, each sorted case-insensitively. Reparse points (junctions, symlinks) are
        /// skipped so the tree cannot recurse infinitely.
        /// </summary>
        public static IReadOnlyList<DirectoryEntry> Scan(string directory)
        {
            var results = new List<DirectoryEntry>();

            if (string.IsNullOrEmpty(directory))
            {
                return results;
            }

            try
            {
                var info = new DirectoryInfo(directory);
                if (!info.Exists)
                {
                    return results;
                }

                var dirs = new List<DirectoryEntry>();
                foreach (DirectoryInfo child in info.EnumerateDirectories())
                {
                    if ((child.Attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        continue;
                    }

                    dirs.Add(new DirectoryEntry(child.FullName, child.Name, isDirectory: true));
                }

                var files = new List<DirectoryEntry>();
                foreach (FileInfo child in info.EnumerateFiles())
                {
                    files.Add(new DirectoryEntry(child.FullName, child.Name, isDirectory: false));
                }

                dirs.Sort(CompareByName);
                files.Sort(CompareByName);

                results.Capacity = dirs.Count + files.Count;
                results.AddRange(dirs);
                results.AddRange(files);
            }
            catch (Exception ex)
            {
                ex.LogError();
            }

            return results;
        }

        private static int CompareByName(DirectoryEntry a, DirectoryEntry b)
        {
            return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        }
    }
}
