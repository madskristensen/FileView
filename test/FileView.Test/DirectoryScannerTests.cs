using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileView.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FileView.Test
{
    [TestClass]
    public class DirectoryScannerTests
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

            // Junctions created by the reparse point test cannot be removed by a recursive
            // managed delete, so they are unlinked first.
            foreach (string dir in Directory.GetDirectories(_tempRoot))
            {
                var info = new DirectoryInfo(dir);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    info.Delete(recursive: false);
                }
            }

            Directory.Delete(_tempRoot, recursive: true);
        }

        [TestMethod]
        public void Scan_MissingDirectory_ReturnsEmpty()
        {
            IReadOnlyList<DirectoryEntry> entries = DirectoryScanner.Scan(Path.Combine(_tempRoot, "nope"));

            Assert.AreEqual(0, entries.Count);
        }

        [TestMethod]
        public void Scan_EmptyPath_ReturnsEmpty()
        {
            Assert.AreEqual(0, DirectoryScanner.Scan(string.Empty).Count);
        }

        [TestMethod]
        public void Scan_ListsDirectoriesBeforeFiles()
        {
            File.WriteAllText(Path.Combine(_tempRoot, "aaa.txt"), "x");
            Directory.CreateDirectory(Path.Combine(_tempRoot, "zzz"));

            IReadOnlyList<DirectoryEntry> entries = DirectoryScanner.Scan(_tempRoot);

            Assert.AreEqual(2, entries.Count);
            Assert.AreEqual("zzz", entries[0].Name);
            Assert.IsTrue(entries[0].IsDirectory);
            Assert.AreEqual("aaa.txt", entries[1].Name);
            Assert.IsFalse(entries[1].IsDirectory);
        }

        [TestMethod]
        public void Scan_SortsCaseInsensitively()
        {
            foreach (string name in new[] { "Beta", "alpha", "Gamma" })
            {
                Directory.CreateDirectory(Path.Combine(_tempRoot, name));
            }

            foreach (string name in new[] { "b.txt", "A.txt", "c.txt" })
            {
                File.WriteAllText(Path.Combine(_tempRoot, name), "x");
            }

            IReadOnlyList<DirectoryEntry> entries = DirectoryScanner.Scan(_tempRoot);

            CollectionAssert.AreEqual(
                new[] { "alpha", "Beta", "Gamma", "A.txt", "b.txt", "c.txt" },
                entries.Select(e => e.Name).ToList());
        }

        [TestMethod]
        public void Scan_ReturnsFullPaths()
        {
            Directory.CreateDirectory(Path.Combine(_tempRoot, "sub"));

            DirectoryEntry entry = DirectoryScanner.Scan(_tempRoot).Single();

            Assert.AreEqual(Path.Combine(_tempRoot, "sub"), entry.FullPath);
        }

        [TestMethod]
        public void Scan_SkipsReparsePoints()
        {
            string target = Path.Combine(_tempRoot, "target");
            Directory.CreateDirectory(target);

            string link = Path.Combine(_tempRoot, "link");
            if (!TryCreateJunction(link, target))
            {
                Assert.Inconclusive("Could not create a directory junction on this machine.");
                return;
            }

            IReadOnlyList<DirectoryEntry> entries = DirectoryScanner.Scan(_tempRoot);

            CollectionAssert.AreEqual(new[] { "target" }, entries.Select(e => e.Name).ToList());
        }

        private static bool TryCreateJunction(string link, string target)
        {
            try
            {
                var startInfo = new ProcessStartInfo("cmd.exe", "/c mklink /J \"" + link + "\" \"" + target + "\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };

                using (Process? process = Process.Start(startInfo))
                {
                    if (process is null)
                    {
                        return false;
                    }

                    process.WaitForExit(10000);
                    return process.ExitCode == 0 && Directory.Exists(link);
                }
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}
