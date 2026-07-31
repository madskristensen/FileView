using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FileView.Models;
using FileView.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FileView.Test
{
    /// <summary>
    /// Exercises <see cref="GitStatusService"/> against real repositories created in a temp
    /// folder. This is what covers the repository discovery, the deepest-root-wins rule, and the
    /// relative path arithmetic that the parser tests cannot reach on their own.
    /// </summary>
    [TestClass]
    public class GitStatusServiceTests
    {
        private string _tempRoot = null!;

        [TestInitialize]
        public void Initialize()
        {
            _tempRoot = Path.Combine(Path.GetTempPath(), "FileView.Test." + Path.GetRandomFileName());
            Directory.CreateDirectory(_tempRoot);
        }

        [TestCleanup]
        public void Cleanup()
        {
            if (!Directory.Exists(_tempRoot))
            {
                return;
            }

            // Git marks objects read-only, which blocks a plain recursive delete.
            foreach (string file in Directory.GetFiles(_tempRoot, "*", SearchOption.AllDirectories))
            {
                try
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                }
                catch (Exception)
                {
                    // A file we cannot reset is also one we cannot delete; the temp folder is
                    // disposable either way.
                }
            }

            try
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        /// <summary>
        /// Creates a repository with one committed file, one modified file, and one untracked
        /// file, or reports the test as inconclusive when git is unavailable.
        /// </summary>
        private string CreateRepository(string relativePath)
        {
            string root = Path.Combine(_tempRoot, relativePath);
            Directory.CreateDirectory(Path.Combine(root, "src"));

            File.WriteAllText(Path.Combine(root, "src", "tracked.cs"), "original");
            File.WriteAllText(Path.Combine(root, "src", "changed.cs"), "original");

            Run(root, "init -q");
            Run(root, "add -A");
            Run(root, "-c user.email=test@example.com -c user.name=Test commit -q -m init --no-gpg-sign");

            File.WriteAllText(Path.Combine(root, "src", "changed.cs"), "modified");
            File.WriteAllText(Path.Combine(root, "src", "new.cs"), "new");

            return root;
        }

        private static void Run(string workingDirectory, string arguments)
        {
            var startInfo = new ProcessStartInfo("git", arguments)
            {
                WorkingDirectory = workingDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };

            try
            {
                using (Process? process = Process.Start(startInfo))
                {
                    if (process is null)
                    {
                        Assert.Inconclusive("Git is not available on this machine.");
                        return;
                    }

                    process.StandardOutput.ReadToEnd();
                    string error = process.StandardError.ReadToEnd();
                    process.WaitForExit(30000);

                    if (process.ExitCode != 0)
                    {
                        Assert.Inconclusive("git " + arguments + " failed: " + error);
                    }
                }
            }
            catch (System.ComponentModel.Win32Exception)
            {
                Assert.Inconclusive("Git is not installed or not on PATH.");
            }
        }

        private static async Task<GitStatusService> RefreshAsync(params string[] roots)
        {
            var service = new GitStatusService();
            await service.RefreshAsync(roots, CancellationToken.None);
            return service;
        }

        [TestMethod]
        public async Task GetStatus_ReportsTrackedModifiedAndUntrackedFiles()
        {
            string root = CreateRepository("repo");
            GitStatusService service = await RefreshAsync(root);

            Assert.AreEqual(GitStatus.Unmodified, service.GetStatus(Path.Combine(root, "src", "tracked.cs"), false));
            Assert.AreEqual(GitStatus.Modified, service.GetStatus(Path.Combine(root, "src", "changed.cs"), false));
            Assert.AreEqual(GitStatus.Untracked, service.GetStatus(Path.Combine(root, "src", "new.cs"), false));
        }

        [TestMethod]
        public async Task GetStatus_FolderTakesTheStrongestStateBelowIt()
        {
            string root = CreateRepository("repo");
            GitStatusService service = await RefreshAsync(root);

            Assert.AreEqual(GitStatus.Modified, service.GetStatus(Path.Combine(root, "src"), true));
        }

        [TestMethod]
        public async Task GetStatus_RepositoryRoot_IsUnmodified()
        {
            string root = CreateRepository("repo");
            GitStatusService service = await RefreshAsync(root);

            Assert.AreEqual(GitStatus.Unmodified, service.GetStatus(root, true));
        }

        [TestMethod]
        public async Task GetStatus_PathOutsideEveryRepository_ReturnsNone()
        {
            string root = CreateRepository("repo");
            GitStatusService service = await RefreshAsync(root);

            string outside = Path.Combine(_tempRoot, "loose", "a.txt");

            Assert.AreEqual(GitStatus.None, service.GetStatus(outside, false));
        }

        [TestMethod]
        public async Task GetStatus_SiblingSharingAPrefix_IsNotTreatedAsPartOfTheRepository()
        {
            string root = CreateRepository("repo");
            GitStatusService service = await RefreshAsync(root);

            Assert.AreEqual(GitStatus.None, service.GetStatus(root + "-other" + Path.DirectorySeparatorChar + "a.txt", false));
        }

        [TestMethod]
        public void GetStatus_WithoutARefresh_ReturnsNone()
        {
            var service = new GitStatusService();

            Assert.AreEqual(GitStatus.None, service.GetStatus(Path.Combine(_tempRoot, "a.txt"), false));
        }

        [TestMethod]
        public async Task GetStatus_NestedRepositories_DeepestRootWins()
        {
            string outer = CreateRepository("outer");
            string inner = CreateRepository(Path.Combine("outer", "vendor", "inner"));

            GitStatusService service = await RefreshAsync(outer, inner);

            // "changed.cs" is modified in both repositories, but only the inner repository can
            // resolve it relative to its own root.
            Assert.AreEqual(GitStatus.Modified, service.GetStatus(Path.Combine(inner, "src", "changed.cs"), false));
            Assert.AreEqual(GitStatus.Unmodified, service.GetStatus(Path.Combine(inner, "src", "tracked.cs"), false));
        }

        [TestMethod]
        public async Task RefreshAsync_UnchangedRepository_ReportsNoChange()
        {
            string root = CreateRepository("repo");
            var service = new GitStatusService();

            Assert.IsTrue(await service.RefreshAsync(new[] { root }, CancellationToken.None));
            Assert.IsFalse(
                await service.RefreshAsync(new[] { root }, CancellationToken.None),
                "An unchanged repository must not force the tree to repaint.");
        }

        [TestMethod]
        public async Task RefreshAsync_ChangedRepository_ReportsChange()
        {
            string root = CreateRepository("repo");
            var service = new GitStatusService();
            await service.RefreshAsync(new[] { root }, CancellationToken.None);

            File.WriteAllText(Path.Combine(root, "src", "another.cs"), "new");

            Assert.IsTrue(await service.RefreshAsync(new[] { root }, CancellationToken.None));
            Assert.AreEqual(GitStatus.Untracked, service.GetStatus(Path.Combine(root, "src", "another.cs"), false));
        }

        [TestMethod]
        public async Task RefreshAsync_NoRoots_ClearsTheCache()
        {
            string root = CreateRepository("repo");
            var service = new GitStatusService();
            await service.RefreshAsync(new[] { root }, CancellationToken.None);

            Assert.IsTrue(await service.RefreshAsync(Array.Empty<string>(), CancellationToken.None));
            Assert.AreEqual(GitStatus.None, service.GetStatus(Path.Combine(root, "src", "changed.cs"), false));
            Assert.IsFalse(
                await service.RefreshAsync(Array.Empty<string>(), CancellationToken.None),
                "Clearing an already empty cache is not a change.");
        }

        [TestMethod]
        public async Task RefreshAsync_RootBelowTheRepositoryRoot_StillResolvesStatus()
        {
            string root = CreateRepository("repo");

            // The tree root is a subfolder, but git status has to run from the repository root
            // for the relative paths to line up.
            GitStatusService service = await RefreshAsync(Path.Combine(root, "src"), root);

            Assert.AreEqual(GitStatus.Modified, service.GetStatus(Path.Combine(root, "src", "changed.cs"), false));
        }

        [TestMethod]
        public async Task RefreshAsync_RootOutsideAnyRepository_LeavesTheCacheEmpty()
        {
            string loose = Path.Combine(_tempRoot, "loose");
            Directory.CreateDirectory(loose);

            if (RootPathResolver.FindGitRoot(loose) != null)
            {
                Assert.Inconclusive("The temp folder lives inside a repository on this machine.");
                return;
            }

            GitStatusService service = await RefreshAsync(loose);

            Assert.AreEqual(GitStatus.None, service.GetStatus(Path.Combine(loose, "a.txt"), false));
        }

        [TestMethod]
        public async Task Clear_DropsEveryCachedRepository()
        {
            string root = CreateRepository("repo");
            GitStatusService service = await RefreshAsync(root);

            service.Clear();

            Assert.AreEqual(GitStatus.None, service.GetStatus(Path.Combine(root, "src", "changed.cs"), false));
        }

        [TestMethod]
        public async Task RefreshAsync_CancelledToken_Throws()
        {
            string root = CreateRepository("repo");
            var service = new GitStatusService();

            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();

                await Assert.ThrowsExceptionAsync<TaskCanceledException>(
                    () => service.RefreshAsync(new[] { root }, cts.Token));
            }
        }
    }
}
