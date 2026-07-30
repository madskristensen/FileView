using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using Community.VisualStudio.Toolkit;
using FileView.Models;
using Microsoft.VisualStudio.Shell;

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

        public static void OpenInVSCode(FileSystemItem item)
        {
            string? codePath = FindVSCode();
            if (codePath is null)
            {
                VS.MessageBox.ShowError("File View", "Could not find VS Code on PATH or in common install locations.");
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

        public static void CopyPath(FileSystemItem item)
        {
            SetClipboardText(item.FullPath);
        }

        public static void CopyRelativePath(FileSystemItem item, string? rootPath)
        {
            if (string.IsNullOrEmpty(rootPath))
            {
                CopyPath(item);
                return;
            }

            string relative;
            try
            {
                relative = PathHelper.GetRelativePath(rootPath!, item.FullPath);
            }
            catch (Exception ex)
            {
                ex.LogError();
                relative = item.FullPath;
            }

            SetClipboardText(relative);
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

        public static async Task<bool> DeleteAsync(FileSystemItem item)
        {
            string kind = item.IsDirectory ? "folder" : "file";
            bool confirmed = await VS.MessageBox.ShowConfirmAsync(
                "File View",
                "Move the " + kind + " '" + item.Name + "' to the Recycle Bin?");

            if (!confirmed)
            {
                return false;
            }

            try
            {
                SendToRecycleBin(item.FullPath);
                item.Parent?.RefreshChildren();
                return true;
            }
            catch (Exception ex)
            {
                await ex.LogAsync();
                await VS.MessageBox.ShowErrorAsync("File View", "Failed to delete: " + ex.Message);
                return false;
            }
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

        private static void SendToRecycleBin(string path)
        {
            var fs = new SHFILEOPSTRUCT
            {
                wFunc = FO_DELETE,
                pFrom = path + "\0\0",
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
