using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using FileView.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FileView.Test
{
    [TestClass]
    public class FoldersConfigTests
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
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }

        [TestMethod]
        public void LoadRelativePaths_MissingFile_ReturnsEmpty()
        {
            IReadOnlyList<string> paths = FoldersConfig.LoadRelativePaths(_tempRoot);

            Assert.AreEqual(0, paths.Count);
        }

        [TestMethod]
        public void SaveAndLoad_RoundTripsRelativePaths()
        {
            FoldersConfig.SaveRelativePaths(_tempRoot, new[] { "../shared", "tools\\scripts" });

            string configPath = FoldersConfig.GetConfigPath(_tempRoot);
            Assert.IsTrue(File.Exists(configPath));

            IReadOnlyList<string> paths = FoldersConfig.LoadRelativePaths(_tempRoot);

            CollectionAssert.AreEqual(new[] { "../shared", "tools/scripts" }, paths.ToList());
        }

        [TestMethod]
        public void SaveRelativePaths_DedupesAndSorts()
        {
            FoldersConfig.SaveRelativePaths(_tempRoot, new[] { "b", "a", "B", " ", "" });

            IReadOnlyList<string> paths = FoldersConfig.LoadRelativePaths(_tempRoot);

            CollectionAssert.AreEqual(new[] { "a", "b" }, paths.ToList());
        }

        [TestMethod]
        public void ToAbsolutePath_Relative_CombinesWithBase()
        {
            string? absolute = FoldersConfig.ToAbsolutePath(_tempRoot, "nested/folder");

            Assert.IsNotNull(absolute);
            Assert.AreEqual(
                Path.GetFullPath(Path.Combine(_tempRoot, "nested", "folder")),
                absolute);
        }

        [TestMethod]
        public void ToAbsolutePath_Absolute_ReturnsFullPath()
        {
            string input = Path.Combine(_tempRoot, "abs");
            string? absolute = FoldersConfig.ToAbsolutePath(_tempRoot, input);

            Assert.AreEqual(Path.GetFullPath(input), absolute);
        }

        [TestMethod]
        public void ToAbsolutePath_Blank_ReturnsNull()
        {
            Assert.IsNull(FoldersConfig.ToAbsolutePath(_tempRoot, "  "));
            Assert.IsNull(FoldersConfig.ToAbsolutePath(_tempRoot, string.Empty));
        }

        [TestMethod]
        public void ToStoragePath_SameDriveChild_ReturnsRelative()
        {
            string child = Path.Combine(_tempRoot, "extra");
            Directory.CreateDirectory(child);

            string stored = FoldersConfig.ToStoragePath(_tempRoot, child);

            Assert.AreEqual("extra", stored);
        }

        [TestMethod]
        public void LoadRelativePaths_MalformedJson_ReturnsEmpty()
        {
            File.WriteAllText(FoldersConfig.GetConfigPath(_tempRoot), "{ not valid");

            IReadOnlyList<string> paths = FoldersConfig.LoadRelativePaths(_tempRoot);

            Assert.AreEqual(0, paths.Count);
        }
    }
}