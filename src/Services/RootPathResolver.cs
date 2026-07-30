using System.IO;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Community.VisualStudio.Toolkit;
using DTE = EnvDTE.DTE;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace FileView.Services
{
    internal static class RootPathResolver
    {
        private static readonly string[] SolutionExtensions = { ".sln", ".slnx", ".slnf" };

        public static async Task<string?> ResolveAsync(Community.VisualStudio.Toolkit.Solution? toolkitSolution = null)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            string? solutionDirectory = await GetSolutionDirectoryAsync(toolkitSolution);
            if (string.IsNullOrEmpty(solutionDirectory) || !Directory.Exists(solutionDirectory))
            {
                return null;
            }

            // Nearest git root wins when present; otherwise the solution folder.
            return FindGitRoot(solutionDirectory!) ?? solutionDirectory;
        }

        private static async Task<string?> GetSolutionDirectoryAsync(Community.VisualStudio.Toolkit.Solution? toolkitSolution)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            // 1) DTE solution path (.sln / .slnx / .slnf)
            try
            {
                var dte = ServiceProvider.GlobalProvider.GetService(typeof(DTE)) as DTE;
                string? dtePath = dte?.Solution?.FullName;
                string? fromDte = DirectoryFromSolutionPath(dtePath);
                if (!string.IsNullOrEmpty(fromDte))
                {
                    return fromDte;
                }
            }
            catch (Exception ex)
            {
                ex.LogError();
            }

            // 2) IVsSolution.GetSolutionInfo
            try
            {
                if (ServiceProvider.GlobalProvider.GetService(typeof(SVsSolution)) is IVsSolution vsSolution)
                {
                    int hr = vsSolution.GetSolutionInfo(out string directory, out string file, out string _);
                    if (hr >= 0)
                    {
                        string? fromFile = DirectoryFromSolutionPath(file);
                        if (!string.IsNullOrEmpty(fromFile))
                        {
                            return fromFile;
                        }

                        if (!string.IsNullOrWhiteSpace(directory))
                        {
                            string dir = Path.GetFullPath(directory.TrimEnd(
                                Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                            if (Directory.Exists(dir))
                            {
                                return dir;
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                ex.LogError();
            }

            // 3) Toolkit solution (event arg or current)
            try
            {
                Community.VisualStudio.Toolkit.Solution? solution = toolkitSolution ?? await VS.Solutions.GetCurrentSolutionAsync();
                string? fromToolkit = DirectoryFromSolutionPath(solution?.FullPath);
                if (!string.IsNullOrEmpty(fromToolkit))
                {
                    return fromToolkit;
                }
            }
            catch (Exception ex)
            {
                ex.LogError();
            }

            return null;
        }

        /// <summary>
        /// Resolves the directory that owns the open solution (.sln / .slnx / .slnf).
        /// Does not call GetDirectoryName on paths that are already directories.
        /// </summary>
        internal static string? DirectoryFromSolutionPath(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return null;
            }

            try
            {
                path = path!.Trim().Trim('"');
                if (string.IsNullOrEmpty(path))
                {
                    return null;
                }

                string full = Path.GetFullPath(path);

                if (File.Exists(full))
                {
                    string ext = Path.GetExtension(full);
                    if (IsSolutionExtension(ext))
                    {
                        if (ext.Equals(".slnf", StringComparison.OrdinalIgnoreCase))
                        {
                            string? targetDir = TryGetSlnfSolutionDirectory(full);
                            if (!string.IsNullOrEmpty(targetDir))
                            {
                                return targetDir;
                            }
                        }

                        return Path.GetDirectoryName(full);
                    }

                    return Path.GetDirectoryName(full);
                }

                if (Directory.Exists(full))
                {
                    return full;
                }

                // Path may point at a solution file that GetFullPath normalized.
                if (IsSolutionExtension(Path.GetExtension(full)))
                {
                    string? dir = Path.GetDirectoryName(full);
                    if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                    {
                        return dir;
                    }
                }

                return null;
            }
            catch (Exception ex)
            {
                ex.LogError();
                return null;
            }
        }

        public static string? FindGitRoot(string startDirectory)
        {
            if (string.IsNullOrWhiteSpace(startDirectory))
            {
                return null;
            }

            DirectoryInfo? current;
            try
            {
                current = new DirectoryInfo(Path.GetFullPath(startDirectory));
            }
            catch (Exception ex)
            {
                ex.LogError();
                return null;
            }

            while (current != null)
            {
                string gitPath = Path.Combine(current.FullName, ".git");
                if (Directory.Exists(gitPath) || File.Exists(gitPath))
                {
                    return current.FullName;
                }

                current = current.Parent;
            }

            return null;
        }

        private static bool IsSolutionExtension(string? extension)
        {
            if (string.IsNullOrEmpty(extension))
            {
                return false;
            }

            foreach (string candidate in SolutionExtensions)
            {
                if (extension!.Equals(candidate, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static string? TryGetSlnfSolutionDirectory(string slnfPath)
        {
            try
            {
                string text = File.ReadAllText(slnfPath);
                Match match = Regex.Match(
                    text,
                    "\"path\"\\s*:\\s*\"([^\"]+)\"",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

                if (!match.Success)
                {
                    return null;
                }

                string raw = match.Groups[1].Value.Replace("\\\\", "\\");
                string slnfDir = Path.GetDirectoryName(slnfPath) ?? string.Empty;
                string solutionPath = Path.IsPathRooted(raw)
                    ? Path.GetFullPath(raw)
                    : Path.GetFullPath(Path.Combine(slnfDir, raw));

                if (File.Exists(solutionPath))
                {
                    return Path.GetDirectoryName(solutionPath);
                }

                if (Directory.Exists(solutionPath))
                {
                    return solutionPath;
                }
            }
            catch (Exception ex)
            {
                ex.LogError();
            }

            return null;
        }
    }
}
