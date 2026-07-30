using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FileView.Services
{
    internal static class FoldersConfig
    {
        public const string FileName = ".folders.json";

        public static string GetConfigPath(string baseRoot)
        {
            return Path.Combine(baseRoot, FileName);
        }

        public static IReadOnlyList<string> LoadRelativePaths(string baseRoot)
        {
            try
            {
                string path = GetConfigPath(baseRoot);
                if (!File.Exists(path))
                {
                    return Array.Empty<string>();
                }

                string text = File.ReadAllText(path);
                return ParseFoldersArray(text);
            }
            catch
            {
                return Array.Empty<string>();
            }
        }

        public static void SaveRelativePaths(string baseRoot, IEnumerable<string> relativePaths)
        {
            Directory.CreateDirectory(baseRoot);
            string path = GetConfigPath(baseRoot);

            var folders = relativePaths
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p => p.Replace('\\', '/'))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var sb = new StringBuilder();
            sb.AppendLine("{");
            sb.AppendLine("  \"folders\": [");
            for (int i = 0; i < folders.Count; i++)
            {
                string comma = i < folders.Count - 1 ? "," : string.Empty;
                sb.Append("    \"").Append(EscapeJson(folders[i])).Append('"').AppendLine(comma);
            }
            sb.AppendLine("  ]");
            sb.AppendLine("}");

            File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
        }

        public static string ToStoragePath(string baseRoot, string absoluteFolder)
        {
            try
            {
                var fromUri = new Uri(AppendSep(baseRoot));
                var toUri = new Uri(AppendSep(absoluteFolder));
                string relative = Uri.UnescapeDataString(fromUri.MakeRelativeUri(toUri).ToString())
                    .Replace('/', Path.DirectorySeparatorChar)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

                if (string.IsNullOrEmpty(relative) || relative == ".")
                {
                    return absoluteFolder;
                }

                // Prefer relative form; fall back to absolute for different roots
                return relative;
            }
            catch
            {
                return absoluteFolder;
            }
        }

        public static string? ToAbsolutePath(string baseRoot, string storedPath)
        {
            if (string.IsNullOrWhiteSpace(storedPath))
            {
                return null;
            }

            string normalized = storedPath.Replace('/', Path.DirectorySeparatorChar);
            if (Path.IsPathRooted(normalized))
            {
                return Path.GetFullPath(normalized);
            }

            return Path.GetFullPath(Path.Combine(baseRoot, normalized));
        }

        private static List<string> ParseFoldersArray(string json)
        {
            var result = new List<string>();
            int foldersIdx = json.IndexOf("\"folders\"", StringComparison.OrdinalIgnoreCase);
            if (foldersIdx < 0)
            {
                return result;
            }

            int arrayStart = json.IndexOf('[', foldersIdx);
            int arrayEnd = json.IndexOf(']', arrayStart + 1);
            if (arrayStart < 0 || arrayEnd < 0)
            {
                return result;
            }

            string body = json.Substring(arrayStart + 1, arrayEnd - arrayStart - 1);
            int i = 0;
            while (i < body.Length)
            {
                int q1 = body.IndexOf('"', i);
                if (q1 < 0)
                {
                    break;
                }

                int q2 = q1 + 1;
                var sb = new StringBuilder();
                while (q2 < body.Length)
                {
                    char c = body[q2];
                    if (c == '\\' && q2 + 1 < body.Length)
                    {
                        sb.Append(body[q2 + 1]);
                        q2 += 2;
                        continue;
                    }

                    if (c == '"')
                    {
                        break;
                    }

                    sb.Append(c);
                    q2++;
                }

                result.Add(sb.ToString());
                i = q2 + 1;
            }

            return result;
        }

        private static string EscapeJson(string value)
        {
            return value.Replace("\\", "\\\\").Replace("\"", "\\\"");
        }

        private static string AppendSep(string path)
        {
            if (!path.EndsWith(Path.DirectorySeparatorChar.ToString()) &&
                !path.EndsWith(Path.AltDirectorySeparatorChar.ToString()))
            {
                return path + Path.DirectorySeparatorChar;
            }

            return path;
        }
    }
}
