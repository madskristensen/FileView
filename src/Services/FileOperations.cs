using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using Community.VisualStudio.Toolkit;
using FileView.Models;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace FileView.Services
{
    internal static class FileOperations
    {
        private const int FO_DELETE = 0x0003;
        private const int FOF_ALLOWUNDO = 0x0040;
        private const int FOF_NOCONFIRMATION = 0x0010;
        private const int FOF_SILENT = 0x0004;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd;
            public int wFunc;
            public string pFrom;
            public string pTo;
            public short fFlags;
            public bool fAnyOperationsAborted;
            public IntPtr hNameMappings;
            public string lpszProgressTitle;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHFileOperation(ref SHFILEOPSTRUCT fileOp);

        public static async Task OpenAsync(FileSystemItem item)
        {
            if (item.IsDirectory)
            {
                item.IsExpanded = !item.IsExpanded;
                return;
            }

            await VS.Documents.OpenAsync(item.FullPath);
        }

        /// <summary>
        /// Opens every selected file. Folders are only toggled when they are the sole selection,
        /// because expanding several at once is never what the user meant by pressing Enter.
        /// </summary>
        public static async Task OpenAsync(IReadOnlyList<FileSystemItem> items)
        {
            if (items.Count == 1)
            {
                await OpenAsync(items[0]);
                return;
            }

            foreach (FileSystemItem item in items.Where(i => !i.IsDirectory))
            {
                await VS.Documents.OpenAsync(item.FullPath);
            }
        }

        public static void OpenInExplorer(FileSystemItem item)
        {
            string arguments = item.IsDirectory
                ? "\"" + item.FullPath + "\""
                : "/select,\"" + item.FullPath + "\"";

            StartProcess(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = arguments,
                UseShellExecute = true
            });
        }

        public static async Task OpenInVSCodeAsync(FileSystemItem item)
        {
            string? codePath = await Task.Run(FindVSCode);
            if (codePath is null)
            {
                await VS.MessageBox.ShowErrorAsync(
                    "File View",
                    "Could not find VS Code on PATH or in common install locations.");
                return;
            }

            StartProcess(new ProcessStartInfo
            {
                FileName = codePath,
                Arguments = "\"" + item.FullPath + "\"",
                UseShellExecute = false,
                CreateNoWindow = true
            });
        }

        public static void CopyPath(IReadOnlyList<FileSystemItem> items)
        {
            if (items.Count == 0)
            {
                return;
            }

            SetClipboardText(string.Join(Environment.NewLine, items.Select(i => i.FullPath)));
        }

        public static void CopyRelativePath(IReadOnlyList<FileSystemItem> items, string? rootPath)
        {
            if (items.Count == 0)
            {
                return;
            }

            if (string.IsNullOrEmpty(rootPath))
            {
                CopyPath(items);
                return;
            }

            var relative = new List<string>(items.Count);

            foreach (FileSystemItem item in items)
            {
                try
                {
                    relative.Add(PathHelper.GetRelativePath(rootPath!, item.FullPath));
                }
                catch (Exception ex)
                {
                    ex.LogError();
                    relative.Add(item.FullPath);
                }
            }

            SetClipboardText(string.Join(Environment.NewLine, relative));
        }

        /// <summary>
        /// The clipboard is a shared OS resource and is regularly locked by other processes, so
        /// a failure here must never surface as an unhandled exception on the UI thread.
        /// </summary>
        private static void SetClipboardText(string text)
        {
            try
            {
                Clipboard.SetText(text);
            }
            catch (Exception ex)
            {
                ex.LogError();
                VS.MessageBox.ShowError("File View", "Could not copy to the clipboard. Another application may be using it.");
            }
        }

        private static void StartProcess(ProcessStartInfo startInfo)
        {
            try
            {
                Process.Start(startInfo);
            }
            catch (Exception ex)
            {
                ex.LogError();
                VS.MessageBox.ShowError("File View", "Could not start '" + startInfo.FileName + "': " + ex.Message);
            }
        }

        public static Task<bool> DeleteAsync(FileSystemItem item)
        {
            return DeleteAsync(new[] { item });
        }

        /// <summary>
        /// Moves every deletable item to the Recycle Bin behind a single confirmation. Root nodes
        /// are skipped because removing them would take the tree apart.
        /// </summary>
        public static async Task<bool> DeleteAsync(IReadOnlyList<FileSystemItem> items)
        {
            List<FileSystemItem> deletable = items
                .Where(i => i.Parent is not null && !i.IsRoot)
                .ToList();

            if (deletable.Count == 0)
            {
                return false;
            }

            string message = deletable.Count == 1
                ? "Move the " + (deletable[0].IsDirectory ? "folder" : "file") + " '" + deletable[0].Name + "' to the Recycle Bin?"
                : "Move these " + deletable.Count + " items to the Recycle Bin?";

            bool confirmed = await VS.MessageBox.ShowConfirmAsync("File View", message);

            if (!confirmed)
            {
                return false;
            }

            try
            {
                foreach (FileSystemItem item in deletable)
                {
                    await CloseOpenDocumentsAsync(item.FullPath);
                }

                string[] paths = deletable.Select(i => i.FullPath).ToArray();
                await Task.Run(() => SendToRecycleBin(paths));

                return true;
            }
            catch (Exception ex)
            {
                await ex.LogAsync();
                await VS.MessageBox.ShowErrorAsync("File View", "Failed to delete: " + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// Creates an empty file and returns its path. The caller supplies a name that is already
        /// known to be free, so an existing file is never overwritten.
        /// </summary>
        public static string CreateFile(string directory, string name)
        {
            string path = Path.Combine(directory, name);

            if (File.Exists(path) || Directory.Exists(path))
            {
                throw new IOException("'" + name + "' already exists in this folder.");
            }

            using (File.Create(path))
            {
            }

            return path;
        }

        public static string CreateFolder(string directory, string name)
        {
            string path = Path.Combine(directory, name);

            if (File.Exists(path) || Directory.Exists(path))
            {
                throw new IOException("'" + name + "' already exists in this folder.");
            }

            Directory.CreateDirectory(path);
            return path;
        }

        /// <summary>
        /// Renames a file or folder and returns the new path. Documents open in the editor are
        /// closed first, otherwise Visual Studio keeps an editor bound to a path that no longer
        /// exists; the renamed file is reopened afterwards.
        /// </summary>
        public static async Task<string?> RenameAsync(string path, string newName)
        {
            string? directory = Path.GetDirectoryName(PathHelper.TrimTrailingSeparator(path));
            if (string.IsNullOrEmpty(directory))
            {
                return null;
            }

            string destination = Path.Combine(directory!, newName);

            if (string.Equals(path, destination, StringComparison.Ordinal))
            {
                return path;
            }

            // A case-only rename resolves to the same entry, so the "already exists" guard has
            // to ignore it.
            bool caseOnlyRename = string.Equals(path, destination, StringComparison.OrdinalIgnoreCase);

            bool destinationExists = await Task.Run(
                () => File.Exists(destination) || Directory.Exists(destination));
            if (!caseOnlyRename && destinationExists)
            {
                await VS.MessageBox.ShowErrorAsync("File View", "'" + newName + "' already exists in this folder.");
                return null;
            }

            try
            {
                bool wasOpen = await CloseOpenDocumentsAsync(path);

                bool destinationIsFile = await Task.Run(() =>
                {
                    if (Directory.Exists(path))
                    {
                        Directory.Move(path, destination);
                        return false;
                    }

                    File.Move(path, destination);
                    return true;
                });

                if (wasOpen && destinationIsFile)
                {
                    await VS.Documents.OpenAsync(destination);
                }

                return destination;
            }
            catch (Exception ex)
            {
                await ex.LogAsync();
                await VS.MessageBox.ShowErrorAsync("File View", "Failed to rename: " + ex.Message);
                return null;
            }
        }

        /// <summary>
        /// Closes any open editor for <paramref name="path"/> or, when it is a directory, for
        /// anything beneath it. Returns true when at least one document was closed.
        /// </summary>
        public static async Task<bool> CloseOpenDocumentsAsync(string path)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            bool closedAny = false;

            try
            {
                foreach (string open in GetOpenDocumentPaths())
                {
                    if (!string.Equals(open, path, StringComparison.OrdinalIgnoreCase)
                        && !PathHelper.IsDescendantOrSelf(path, open))
                    {
                        continue;
                    }

                    if (VsShellUtilities.IsDocumentOpen(
                            ServiceProvider.GlobalProvider,
                            open,
                            Guid.Empty,
                            out _,
                            out _,
                            out IVsWindowFrame frame)
                        && frame != null)
                    {
                        frame.CloseFrame((uint)__FRAMECLOSE.FRAMECLOSE_PromptSave);
                        closedAny = true;
                    }
                }
            }
            catch (Exception ex)
            {
                await ex.LogAsync();
            }

            return closedAny;
        }

        private static IReadOnlyList<string> GetOpenDocumentPaths()
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            var paths = new List<string>();

            try
            {
                if (Package.GetGlobalService(typeof(SVsRunningDocumentTable)) is not IVsRunningDocumentTable rdt)
                {
                    return paths;
                }

                if (rdt.GetRunningDocumentsEnum(out IEnumRunningDocuments enumerator) != VSConstants.S_OK
                    || enumerator is null)
                {
                    return paths;
                }

                var cookies = new uint[1];
                while (enumerator.Next(1, cookies, out uint fetched) == VSConstants.S_OK && fetched == 1)
                {
                    int hr = rdt.GetDocumentInfo(
                        cookies[0],
                        out _,
                        out _,
                        out _,
                        out string moniker,
                        out _,
                        out _,
                        out IntPtr documentData);

                    if (documentData != IntPtr.Zero)
                    {
                        Marshal.Release(documentData);
                    }

                    if (hr == VSConstants.S_OK && !string.IsNullOrEmpty(moniker))
                    {
                        paths.Add(moniker);
                    }
                }
            }
            catch (Exception ex)
            {
                ex.LogError();
            }

            return paths;
        }

        public static void Move(string sourcePath, string destinationDirectory)
        {
            string name = PathHelper.GetLeafName(sourcePath);
            string dest = Path.Combine(destinationDirectory, name);

            if (string.Equals(sourcePath, dest, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (File.Exists(dest) || Directory.Exists(dest))
            {
                throw new IOException("'" + name + "' already exists in the destination folder.");
            }

            if (Directory.Exists(sourcePath))
            {
                Directory.Move(sourcePath, dest);
            }
            else if (File.Exists(sourcePath))
            {
                File.Move(sourcePath, dest);
            }
        }

        public static void Copy(string sourcePath, string destinationDirectory)
        {
            string name = PathHelper.GetLeafName(sourcePath);
            string dest = PathHelper.GetUniquePath(Path.Combine(destinationDirectory, name));

            if (Directory.Exists(sourcePath))
            {
                CopyDirectory(sourcePath, dest);
            }
            else if (File.Exists(sourcePath))
            {
                File.Copy(sourcePath, dest);
            }
        }

        /// <summary>
        /// Deletes through the shell so the items land in the Recycle Bin. SHFileOperation takes
        /// a double-null-terminated list, which is what makes a single undo entry possible.
        /// </summary>
        private static void SendToRecycleBin(IReadOnlyList<string> paths)
        {
            var fs = new SHFILEOPSTRUCT
            {
                wFunc = FO_DELETE,
                pFrom = string.Join("\0", paths) + "\0\0",
                fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT,
                pTo = null!,
                lpszProgressTitle = null!
            };

            int result = SHFileOperation(ref fs);
            if (result != 0 || fs.fAnyOperationsAborted)
            {
                throw new IOException("Delete operation failed or was aborted (code " + result + ").");
            }
        }

        private static void CopyDirectory(string sourceDir, string destDir)
        {
            Directory.CreateDirectory(destDir);

            foreach (string file in Directory.GetFiles(sourceDir))
            {
                File.Copy(file, Path.Combine(destDir, Path.GetFileName(file)));
            }

            foreach (string dir in Directory.GetDirectories(sourceDir))
            {
                CopyDirectory(dir, Path.Combine(destDir, Path.GetFileName(dir)));
            }
        }

        private static string? FindVSCode()
        {
            string? fromPath = FindOnPath("code.cmd") ?? FindOnPath("code.exe") ?? FindOnPath("code");
            if (fromPath != null)
            {
                return fromPath;
            }

            string[] candidates =
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\Microsoft VS Code\Code.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Microsoft VS Code\Code.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Microsoft VS Code\Code.exe"),
            };

            foreach (string candidate in candidates)
            {
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }

            return null;
        }

        private static string? FindOnPath(string fileName)
        {
            string? pathEnv = Environment.GetEnvironmentVariable("PATH");
            if (string.IsNullOrEmpty(pathEnv))
            {
                return null;
            }

            foreach (string dir in pathEnv.Split(Path.PathSeparator))
            {
                try
                {
                    string candidate = Path.Combine(dir.Trim('"'), fileName);
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
                catch (Exception ex)
                {
                    ex.LogError();
                }
            }

            return null;
        }
    }
}
