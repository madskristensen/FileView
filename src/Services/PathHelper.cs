using System.IO;

namespace FileView.Services
{
    /// <summary>
    /// Pure path helpers with no Visual Studio dependencies so they can be unit tested.
    /// </summary>
    internal static class PathHelper
    {
        public static string EnsureTrailingSeparator(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return path;
            }

            if (path.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal) ||
                path.EndsWith(Path.AltDirectorySeparatorChar.ToString(), StringComparison.Ordinal))
            {
                return path;
            }

            return path + Path.DirectorySeparatorChar;
        }

        public static string TrimTrailingSeparator(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return path;
            }

            return path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        /// <summary>
        /// Returns the file or directory name of a path, tolerating trailing separators.
        /// </summary>
        public static string GetLeafName(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return string.Empty;
            }

            string trimmed = TrimTrailingSeparator(path);
            string name = Path.GetFileName(trimmed);
            return string.IsNullOrEmpty(name) ? trimmed : name;
        }

        /// <summary>
        /// Returns true when <paramref name="targetPath"/> is <paramref name="sourcePath"/>
        /// itself or lives underneath it. Used to block dropping a folder into its own subtree.
        /// </summary>
        public static bool IsDescendantOrSelf(string sourcePath, string targetPath)
        {
            if (string.IsNullOrEmpty(sourcePath) || string.IsNullOrEmpty(targetPath))
            {
                return false;
            }

            string source = EnsureTrailingSeparator(TrimTrailingSeparator(sourcePath));
            string target = EnsureTrailingSeparator(TrimTrailingSeparator(targetPath));

            return target.StartsWith(source, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Returns <paramref name="path"/> relative to <paramref name="relativeTo"/>, or the
        /// full path when the two live on different roots.
        /// </summary>
        public static string GetRelativePath(string relativeTo, string path)
        {
            string fromFull = Path.GetFullPath(relativeTo);
            string toFull = Path.GetFullPath(path);

            if (string.Equals(
                    TrimTrailingSeparator(fromFull),
                    TrimTrailingSeparator(toFull),
                    StringComparison.OrdinalIgnoreCase))
            {
                return ".";
            }

            string from = EnsureTrailingSeparator(fromFull);

            if (toFull.StartsWith(from, StringComparison.OrdinalIgnoreCase))
            {
                return toFull.Substring(from.Length);
            }

            var fromUri = new Uri(from);
            var toUri = new Uri(toFull);

            if (!string.Equals(fromUri.Scheme, toUri.Scheme, StringComparison.OrdinalIgnoreCase))
            {
                return toFull;
            }

            return Uri.UnescapeDataString(fromUri.MakeRelativeUri(toUri).ToString())
                .Replace('/', Path.DirectorySeparatorChar);
        }

        /// <summary>
        /// Returns <paramref name="path"/> when it is free, otherwise appends a " - Copy" suffix
        /// until an unused name is found.
        /// </summary>
        public static string GetUniquePath(string path)
        {
            if (!File.Exists(path) && !Directory.Exists(path))
            {
                return path;
            }

            string dir = Path.GetDirectoryName(path) ?? string.Empty;
            string name = Path.GetFileNameWithoutExtension(path);
            string ext = Path.GetExtension(path);

            int i = 1;
            string candidate;
            do
            {
                string suffix = i == 1 ? " - Copy" : " - Copy (" + i + ")";
                candidate = Path.Combine(dir, name + suffix + ext);
                i++;
            }
            while (File.Exists(candidate) || Directory.Exists(candidate));

            return candidate;
        }
    }
}
