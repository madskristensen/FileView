using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FileView.Services
{
    internal static class FoldersConfig
    {
        public const string FileName = ".folders.json";

        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        private static readonly JsonSerializerOptions ReadOptions = new JsonSerializerOptions
        {
            AllowTrailingCommas = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            PropertyNameCaseInsensitive = true,
        };

        private static readonly JsonSerializerOptions WriteOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
        };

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
                if (string.IsNullOrWhiteSpace(text))
                {
                    return Array.Empty<string>();
                }

                FoldersDocument? document = JsonSerializer.Deserialize<FoldersDocument>(text, ReadOptions);
                if (document?.Folders is null)
                {
                    return Array.Empty<string>();
                }

                return document.Folders
                    .Where(p => !string.IsNullOrWhiteSpace(p))
                    .Select(p => p!.Trim())
                    .ToList();
            }
            catch (Exception ex)
            {
                ex.LogError();
                return Array.Empty<string>();
            }
        }

        public static void SaveRelativePaths(string baseRoot, IEnumerable<string> relativePaths)
        {
            Directory.CreateDirectory(baseRoot);

            var folders = relativePaths
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p => p.Replace('\\', '/'))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToList();

            string json = JsonSerializer.Serialize(new FoldersDocument { Folders = folders }, WriteOptions);
            File.WriteAllText(GetConfigPath(baseRoot), json, Utf8NoBom);
        }

        /// <summary>
        /// Converts an absolute folder into the form stored in the config file: relative to the
        /// primary root when possible, otherwise the absolute path.
        /// </summary>
        public static string ToStoragePath(string baseRoot, string absoluteFolder)
        {
            try
            {
                string relative = PathHelper.TrimTrailingSeparator(
                    PathHelper.GetRelativePath(baseRoot, absoluteFolder));

                if (string.IsNullOrEmpty(relative) || relative == ".")
                {
                    return absoluteFolder;
                }

                return relative;
            }
            catch (Exception ex)
            {
                ex.LogError();
                return absoluteFolder;
            }
        }

        public static string? ToAbsolutePath(string baseRoot, string storedPath)
        {
            if (string.IsNullOrWhiteSpace(storedPath))
            {
                return null;
            }

            try
            {
                string normalized = storedPath.Replace('/', Path.DirectorySeparatorChar);

                return Path.IsPathRooted(normalized)
                    ? Path.GetFullPath(normalized)
                    : Path.GetFullPath(Path.Combine(baseRoot, normalized));
            }
            catch (Exception ex)
            {
                // A malformed entry must never prevent the rest of the tree from loading.
                ex.LogError();
                return null;
            }
        }

        private sealed class FoldersDocument
        {
            [JsonPropertyName("folders")]
            public List<string>? Folders { get; set; }
        }
    }
}
