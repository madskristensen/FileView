using FileView.Models;
using FileView.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FileView.Test
{
    [TestClass]
    public class GitStatusParserTests
    {
        [TestMethod]
        [DataRow("")]
        [DataRow(null)]
        public void Parse_WithoutOutput_ReturnsEmptyMap(string? output)
        {
            GitStatusMap map = GitStatusParser.Parse(output);

            Assert.IsTrue(map.IsEmpty);
            Assert.AreEqual(GitStatus.Unmodified, map.GetStatus("src/file.cs"));
        }

        [TestMethod]
        [DataRow("?? a.txt", nameof(GitStatus.Untracked))]
        [DataRow("!! a.txt", nameof(GitStatus.Ignored))]
        [DataRow("UU a.txt", nameof(GitStatus.Conflicted))]
        [DataRow("AA a.txt", nameof(GitStatus.Conflicted))]
        [DataRow("DD a.txt", nameof(GitStatus.Conflicted))]
        [DataRow("A  a.txt", nameof(GitStatus.Added))]
        [DataRow("M  a.txt", nameof(GitStatus.Modified))]
        [DataRow(" M a.txt", nameof(GitStatus.Modified))]
        [DataRow(" D a.txt", nameof(GitStatus.Modified))]
        [DataRow("MM a.txt", nameof(GitStatus.Modified))]
        public void Parse_MapsPorcelainCodes(string record, string expected)
        {
            GitStatusMap map = GitStatusParser.Parse(record + "\0");

            Assert.AreEqual(expected, map.GetStatus("a.txt").ToString());
        }

        [TestMethod]
        public void Parse_RenameEntry_SkipsOriginalPathRecord()
        {
            GitStatusMap map = GitStatusParser.Parse("R  new.txt\0old.txt\0?? other.txt\0");

            Assert.AreEqual(GitStatus.Modified, map.GetStatus("new.txt"));
            Assert.AreEqual(GitStatus.Unmodified, map.GetStatus("old.txt"));
            Assert.AreEqual(GitStatus.Untracked, map.GetStatus("other.txt"));
        }

        [TestMethod]
        public void Parse_RollsStatusUpThroughAncestors()
        {
            GitStatusMap map = GitStatusParser.Parse(" M src/deep/nested/file.cs\0");

            Assert.AreEqual(GitStatus.Modified, map.GetStatus("src"));
            Assert.AreEqual(GitStatus.Modified, map.GetStatus("src/deep"));
            Assert.AreEqual(GitStatus.Modified, map.GetStatus("src/deep/nested"));
        }

        [TestMethod]
        public void Parse_AncestorTakesMostSevereChildStatus()
        {
            GitStatusMap map = GitStatusParser.Parse(" M src/a.cs\0UU src/b.cs\0");

            Assert.AreEqual(GitStatus.Conflicted, map.GetStatus("src"));
        }

        [TestMethod]
        public void Parse_IgnoredDoesNotRollUpToAncestors()
        {
            GitStatusMap map = GitStatusParser.Parse("!! src/bin/\0");

            Assert.AreEqual(GitStatus.Unmodified, map.GetStatus("src"));
            Assert.AreEqual(GitStatus.Ignored, map.GetStatus("src/bin"));
        }

        [TestMethod]
        public void GetStatus_ResolvesFilesUnderAnIgnoredDirectory()
        {
            GitStatusMap map = GitStatusParser.Parse("!! bin/\0");

            Assert.AreEqual(GitStatus.Ignored, map.GetStatus("bin/Debug/app.dll"));
        }

        [TestMethod]
        public void GetStatus_ResolvesFilesUnderACollapsedUntrackedDirectory()
        {
            GitStatusMap map = GitStatusParser.Parse("?? src/newfolder/\0");

            Assert.AreEqual(GitStatus.Untracked, map.GetStatus("src/newfolder"));
            Assert.AreEqual(GitStatus.Untracked, map.GetStatus("src/newfolder/deep/file.cs"));
        }

        [TestMethod]
        public void Parse_CollapsedUntrackedDirectory_StillRollsUpToAncestors()
        {
            GitStatusMap map = GitStatusParser.Parse("?? src/newfolder/\0");

            Assert.AreEqual(GitStatus.Untracked, map.GetStatus("src"));
        }

        [TestMethod]
        public void GetStatus_NestedCollapsedDirectories_DeepestOneWins()
        {
            GitStatusMap map = GitStatusParser.Parse("?? src/newfolder/\0!! src/newfolder/obj/\0");

            Assert.AreEqual(GitStatus.Untracked, map.GetStatus("src/newfolder/a.cs"));
            Assert.AreEqual(GitStatus.Ignored, map.GetStatus("src/newfolder/obj/a.dll"));
        }

        [TestMethod]
        public void GetStatus_SiblingSharingAPrefix_IsNotTreatedAsChild()
        {
            GitStatusMap map = GitStatusParser.Parse("!! bin/\0");

            Assert.AreEqual(GitStatus.Unmodified, map.GetStatus("binaries/a.txt"));
        }

        [TestMethod]
        public void GetStatus_AcceptsBackslashesAndTrailingSeparators()
        {
            GitStatusMap map = GitStatusParser.Parse(" M src/a.cs\0");

            Assert.AreEqual(GitStatus.Modified, map.GetStatus(@"src\a.cs"));
            Assert.AreEqual(GitStatus.Modified, map.GetStatus("/src/"));
        }

        [TestMethod]
        public void GetStatus_ForRepositoryRoot_ReturnsUnmodified()
        {
            GitStatusMap map = GitStatusParser.Parse(" M src/a.cs\0");

            Assert.AreEqual(GitStatus.Unmodified, map.GetStatus(string.Empty));
        }

        [TestMethod]
        public void Parse_IgnoresMalformedRecords()
        {
            GitStatusMap map = GitStatusParser.Parse("\0 M\0 M src/a.cs\0");

            Assert.AreEqual(GitStatus.Modified, map.GetStatus("src/a.cs"));
        }

        [TestMethod]
        [DataRow(null, "")]
        [DataRow("", "")]
        [DataRow("/src/a.cs/", "src/a.cs")]
        [DataRow(@"src\a.cs", "src/a.cs")]
        public void Normalize_ProducesGitStylePaths(string? input, string expected)
        {
            Assert.AreEqual(expected, GitStatusParser.Normalize(input));
        }
    }
}
