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

        [TestMethod]
        public void SaveAndLoad_FolderNameContainingBracket_RoundTrips()
        {
            // A hand-rolled parser that scans for the first ']' truncates the array here.
            FoldersConfig.SaveRelativePaths(_tempRoot, new[] { "weird]name", "plain" });

            IReadOnlyList<string> paths = FoldersConfig.LoadRelativePaths(_tempRoot);

            CollectionAssert.AreEquivalent(new[] { "weird]name", "plain" }, paths.ToList());
        }

        [TestMethod]
        public void SaveAndLoad_FolderNameContainingEscapes_RoundTrips()
        {
            FoldersConfig.SaveRelativePaths(_tempRoot, new[] { "quote\"name", "tab\tname" });

            IReadOnlyList<string> paths = FoldersConfig.LoadRelativePaths(_tempRoot);

            CollectionAssert.AreEquivalent(new[] { "quote\"name", "tab\tname" }, paths.ToList());
        }

        [TestMethod]
        public void LoadRelativePaths_EmptyFile_ReturnsEmpty()
        {
            File.WriteAllText(FoldersConfig.GetConfigPath(_tempRoot), string.Empty);

            Assert.AreEqual(0, FoldersConfig.LoadRelativePaths(_tempRoot).Count);
        }

        [TestMethod]
        public void LoadRelativePaths_MissingFoldersProperty_ReturnsEmpty()
        {
            File.WriteAllText(FoldersConfig.GetConfigPath(_tempRoot), "{ \"other\": [ \"a\" ] }");

            Assert.AreEqual(0, FoldersConfig.LoadRelativePaths(_tempRoot).Count);
        }

        [TestMethod]
        public void LoadRelativePaths_SkipsBlankEntries()
        {
            File.WriteAllText(
                FoldersConfig.GetConfigPath(_tempRoot),
                "{ \"folders\": [ \"a\", \"\", \"  \", \"b\" ] }");

            CollectionAssert.AreEqual(new[] { "a", "b" }, FoldersConfig.LoadRelativePaths(_tempRoot).ToList());
        }

        [TestMethod]
        public void SaveRelativePaths_WritesParsableJson()
        {
            FoldersConfig.SaveRelativePaths(_tempRoot, new[] { "tools" });

            string json = File.ReadAllText(FoldersConfig.GetConfigPath(_tempRoot));

            using (System.Text.Json.JsonDocument document = System.Text.Json.JsonDocument.Parse(json))
            {
                System.Text.Json.JsonElement folders = document.RootElement.GetProperty("folders");
                Assert.AreEqual(1, folders.GetArrayLength());
                Assert.AreEqual("tools", folders[0].GetString());
            }
        }

        [TestMethod]
        public void ToAbsolutePath_InvalidPath_ReturnsNullInsteadOfThrowing()
        {
            // A malformed entry must never abort loading the rest of the tree.
            Assert.IsNull(FoldersConfig.ToAbsolutePath(_tempRoot, "bad|name<>?"));
        }

        [TestMethod]
        public void ToStoragePath_ParentSibling_ReturnsRelative()
        {
            string baseRoot = Path.Combine(_tempRoot, "repo");
            string sibling = Path.Combine(_tempRoot, "shared");
            Directory.CreateDirectory(baseRoot);
            Directory.CreateDirectory(sibling);

            string stored = FoldersConfig.ToStoragePath(baseRoot, sibling);

            Assert.AreEqual(Path.Combine("..", "shared"), stored);
        }

        [TestMethod]
        public void ToStoragePath_RoundTripsBackToTheSameFolder()
        {
            string baseRoot = Path.Combine(_tempRoot, "repo");
            string sibling = Path.Combine(_tempRoot, "shared");
            Directory.CreateDirectory(baseRoot);
            Directory.CreateDirectory(sibling);

            string stored = FoldersConfig.ToStoragePath(baseRoot, sibling);
            string? roundTripped = FoldersConfig.ToAbsolutePath(baseRoot, stored);

            Assert.AreEqual(Path.GetFullPath(sibling), roundTripped);
        }
    }
}