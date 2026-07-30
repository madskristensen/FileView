using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using FileView.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FileView.Test
{
    [TestClass]
    public class RootPathResolverTests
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
        public void DirectoryFromSolutionPath_NullOrWhitespace_ReturnsNull()
        {
            Assert.IsNull(RootPathResolver.DirectoryFromSolutionPath(null));
            Assert.IsNull(RootPathResolver.DirectoryFromSolutionPath("   "));
        }

        [TestMethod]
        public void DirectoryFromSolutionPath_SlnFile_ReturnsContainingDirectory()
        {
            string sln = Path.Combine(_tempRoot, "App.sln");
            File.WriteAllText(sln, string.Empty);

            string? dir = RootPathResolver.DirectoryFromSolutionPath(sln);

            Assert.AreEqual(Path.GetFullPath(_tempRoot), dir);
        }

        [TestMethod]
        public void DirectoryFromSolutionPath_SlnxFile_ReturnsContainingDirectory()
        {
            string slnx = Path.Combine(_tempRoot, "App.slnx");
            File.WriteAllText(slnx, "<Solution />");

            string? dir = RootPathResolver.DirectoryFromSolutionPath(slnx);

            Assert.AreEqual(Path.GetFullPath(_tempRoot), dir);
        }

        [TestMethod]
        public void DirectoryFromSolutionPath_Directory_DoesNotWalkUp()
        {
            string? dir = RootPathResolver.DirectoryFromSolutionPath(_tempRoot);

            Assert.AreEqual(Path.GetFullPath(_tempRoot), dir);
        }

        [TestMethod]
        public void DirectoryFromSolutionPath_Slnf_ResolvesReferencedSolutionDirectory()
        {
            string solutionDir = Path.Combine(_tempRoot, "src");
            Directory.CreateDirectory(solutionDir);
            string sln = Path.Combine(solutionDir, "App.sln");
            File.WriteAllText(sln, string.Empty);

            string filterDir = Path.Combine(_tempRoot, "filters");
            Directory.CreateDirectory(filterDir);
            string slnf = Path.Combine(filterDir, "App.slnf");
            File.WriteAllText(slnf, @"{
  ""solution"": {
    ""path"": ""..\\src\\App.sln"",
    ""projects"": []
  }
}");

            string? dir = RootPathResolver.DirectoryFromSolutionPath(slnf);

            Assert.AreEqual(Path.GetFullPath(solutionDir), dir);
        }

        [TestMethod]
        public void FindGitRoot_FindsNearestGitDirectory()
        {
            string gitRoot = Path.Combine(_tempRoot, "repo");
            string nested = Path.Combine(gitRoot, "src", "proj");
            Directory.CreateDirectory(nested);
            Directory.CreateDirectory(Path.Combine(gitRoot, ".git"));

            string? found = RootPathResolver.FindGitRoot(nested);

            Assert.AreEqual(Path.GetFullPath(gitRoot), found);
        }

        [TestMethod]
        public void FindGitRoot_FindsGitFileWorktree()
        {
            string gitRoot = Path.Combine(_tempRoot, "repo");
            string nested = Path.Combine(gitRoot, "src");
            Directory.CreateDirectory(nested);
            File.WriteAllText(Path.Combine(gitRoot, ".git"), "gitdir: ../.git/worktrees/main");

            string? found = RootPathResolver.FindGitRoot(nested);

            Assert.AreEqual(Path.GetFullPath(gitRoot), found);
        }

        [TestMethod]
        public void FindGitRoot_NoGitInTree_DoesNotReportTempRootAsGit()
        {
            string nested = Path.Combine(_tempRoot, "a", "b");
            Directory.CreateDirectory(nested);

            string? found = RootPathResolver.FindGitRoot(nested);
            string fullTemp = Path.GetFullPath(_tempRoot);

            if (found != null)
            {
                bool insideTemp =
                    string.Equals(found, fullTemp, StringComparison.OrdinalIgnoreCase) ||
                    found.StartsWith(fullTemp + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

                Assert.IsFalse(insideTemp, "Should not find a git root inside the isolated temp tree.");
            }
        }
    }
}