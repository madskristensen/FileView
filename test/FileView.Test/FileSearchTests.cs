using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using FileView.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FileView.Test
{
    [TestClass]
    public class FileSearchTests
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

        private string CreateFile(params string[] segments)
        {
            string path = Path.Combine(new[] { _tempRoot }.Concat(segments).ToArray());
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "x");
            return path;
        }

        [TestMethod]
        public void Find_MatchesNestedFileByName()
        {
            string expected = CreateFile("src", "deep", "Widget.cs");
            CreateFile("src", "Other.cs");

            IReadOnlyList<string> matches = FileSearch.Find(new[] { _tempRoot }, "widget", matchCase: false);

            CollectionAssert.AreEqual(new[] { expected }, matches.ToList());
        }

        [TestMethod]
        public void Find_MatchesDirectoryNames()
        {
            string dir = Path.Combine(_tempRoot, "Widgets");
            Directory.CreateDirectory(dir);

            IReadOnlyList<string> matches = FileSearch.Find(new[] { _tempRoot }, "widget", matchCase: false);

            CollectionAssert.Contains(matches.ToList(), dir);
        }

        [TestMethod]
        public void Find_MatchCase_IsHonored()
        {
            CreateFile("Widget.cs");

            Assert.AreEqual(0, FileSearch.Find(new[] { _tempRoot }, "widget", matchCase: true).Count);
            Assert.AreEqual(1, FileSearch.Find(new[] { _tempRoot }, "Widget", matchCase: true).Count);
        }

        [TestMethod]
        public void Find_SkipsExcludedDirectories()
        {
            CreateFile("node_modules", "widget.js");
            CreateFile("bin", "widget.dll");
            CreateFile(".git", "widget");
            string expected = CreateFile("src", "widget.cs");

            IReadOnlyList<string> matches = FileSearch.Find(new[] { _tempRoot }, "widget", matchCase: false);

            CollectionAssert.AreEqual(new[] { expected }, matches.ToList());
        }

        [TestMethod]
        public void Find_ExcludedDirectoryItself_StillMatchesButIsNotWalked()
        {
            // The folder name matches, so it is reported, but its contents are not searched.
            Directory.CreateDirectory(Path.Combine(_tempRoot, "bin"));
            CreateFile("bin", "binary-thing.txt");

            IReadOnlyList<string> matches = FileSearch.Find(new[] { _tempRoot }, "bin", matchCase: false);

            CollectionAssert.AreEqual(new[] { Path.Combine(_tempRoot, "bin") }, matches.ToList());
        }

        [TestMethod]
        public void Find_RespectsMaxResults()
        {
            for (int i = 0; i < 10; i++)
            {
                CreateFile("widget" + i + ".cs");
            }

            IReadOnlyList<string> matches = FileSearch.Find(new[] { _tempRoot }, "widget", matchCase: false, maxResults: 3);

            Assert.AreEqual(3, matches.Count);
        }

        [TestMethod]
        public void Find_BlankQuery_ReturnsEmpty()
        {
            CreateFile("widget.cs");

            Assert.AreEqual(0, FileSearch.Find(new[] { _tempRoot }, "   ", matchCase: false).Count);
            Assert.AreEqual(0, FileSearch.Find(new[] { _tempRoot }, string.Empty, matchCase: false).Count);
        }

        [TestMethod]
        public void Find_SearchesAllRootsWithoutDuplicates()
        {
            string a = CreateFile("a", "widget.cs");
            string b = CreateFile("b", "widget.cs");
            string rootA = Path.Combine(_tempRoot, "a");
            string rootB = Path.Combine(_tempRoot, "b");

            IReadOnlyList<string> matches = FileSearch.Find(new[] { rootA, rootB, rootA }, "widget", matchCase: false);

            CollectionAssert.AreEquivalent(new[] { a, b }, matches.ToList());
        }

        [TestMethod]
        public void Find_CancelledToken_Throws()
        {
            CreateFile("widget.cs");

            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();

                Assert.ThrowsException<OperationCanceledException>(() =>
                    FileSearch.Find(new[] { _tempRoot }, "widget", matchCase: false, FileSearch.DefaultMaxResults, cts.Token));
            }
        }

        [TestMethod]
        public void Find_Wildcard_MatchesExtension()
        {
            string expected = CreateFile("src", "Widget.cs");
            CreateFile("src", "Widget.txt");

            IReadOnlyList<string> matches = FileSearch.Find(new[] { _tempRoot }, "*.cs", matchCase: false);

            CollectionAssert.AreEqual(new[] { expected }, matches.ToList());
        }

        [TestMethod]
        public void Find_Wildcard_IsAnchored()
        {
            CreateFile("Widget.cs");

            Assert.AreEqual(1, FileSearch.Find(new[] { _tempRoot }, "Widget*", matchCase: false).Count, "Widget* must match Widget.cs.");
            Assert.AreEqual(0, FileSearch.Find(new[] { _tempRoot }, "idget*", matchCase: false).Count, "A glob is anchored, so it must not match mid-name.");
        }

        [TestMethod]
        public void Find_QuestionMark_MatchesSingleCharacter()
        {
            string expected = CreateFile("a1.cs");
            CreateFile("a12.cs");

            IReadOnlyList<string> matches = FileSearch.Find(new[] { _tempRoot }, "a?.cs", matchCase: false);

            CollectionAssert.AreEqual(new[] { expected }, matches.ToList());
        }

        [TestMethod]
        public void Find_Wildcard_HonorsMatchCase()
        {
            CreateFile("Widget.cs");

            Assert.AreEqual(0, FileSearch.Find(new[] { _tempRoot }, "widget.*", matchCase: true).Count);
            Assert.AreEqual(1, FileSearch.Find(new[] { _tempRoot }, "Widget.*", matchCase: true).Count);
        }

        [TestMethod]
        public void Find_PathGlob_MatchesRelativePath()
        {
            string expected = CreateFile("src", "deep", "Widget.cs");
            CreateFile("other", "Widget.cs");

            IReadOnlyList<string> matches = FileSearch.Find(new[] { _tempRoot }, "src/**/*.cs", matchCase: false);

            CollectionAssert.AreEqual(new[] { expected }, matches.ToList());
        }

        [TestMethod]
        public void Find_PathGlob_DoubleStarMatchesZeroFolders()
        {
            string expected = CreateFile("src", "Widget.cs");

            IReadOnlyList<string> matches = FileSearch.Find(new[] { _tempRoot }, "src/**/*.cs", matchCase: false);

            CollectionAssert.AreEqual(new[] { expected }, matches.ToList());
        }

        [TestMethod]
        public void Find_PathGlob_SingleStarStaysInsideOneSegment()
        {
            CreateFile("src", "deep", "Widget.cs");

            Assert.AreEqual(0, FileSearch.Find(new[] { _tempRoot }, "src/*.cs", matchCase: false).Count);
        }

        [TestMethod]
        public void Find_PathGlob_AcceptsBackslashes()
        {
            string expected = CreateFile("src", "Widget.cs");

            IReadOnlyList<string> matches = FileSearch.Find(new[] { _tempRoot }, @"src\*.cs", matchCase: false);

            CollectionAssert.AreEqual(new[] { expected }, matches.ToList());
        }

        [TestMethod]
        public void Find_PathFragmentWithoutWildcards_MatchesRelativePath()
        {
            string expected = CreateFile("src", "deep", "Widget.cs");
            CreateFile("Widget.cs");

            IReadOnlyList<string> matches = FileSearch.Find(new[] { _tempRoot }, "deep/widget", matchCase: false);

            CollectionAssert.AreEqual(new[] { expected }, matches.ToList());
        }

        [TestMethod]
        public void BuildVisibility_IncludesMatchAndItsAncestors()
        {
            string match = Path.Combine(_tempRoot, "src", "deep", "Widget.cs");

            FileSearch.BuildVisibility(
                new[] { match },
                new[] { _tempRoot },
                out HashSet<string> visible,
                out HashSet<string> expand);

            Assert.IsTrue(visible.Contains(match), "The match itself must be visible.");
            Assert.IsTrue(visible.Contains(Path.Combine(_tempRoot, "src", "deep")));
            Assert.IsTrue(visible.Contains(Path.Combine(_tempRoot, "src")));
            Assert.IsTrue(visible.Contains(_tempRoot));

            Assert.IsFalse(expand.Contains(match), "A matching file is not something to expand.");
            Assert.IsTrue(expand.Contains(Path.Combine(_tempRoot, "src", "deep")));
            Assert.IsTrue(expand.Contains(Path.Combine(_tempRoot, "src")));
            Assert.IsTrue(expand.Contains(_tempRoot));
        }

        [TestMethod]
        public void BuildVisibility_StopsAtTheRoot()
        {
            string match = Path.Combine(_tempRoot, "src", "Widget.cs");

            FileSearch.BuildVisibility(
                new[] { match },
                new[] { _tempRoot },
                out HashSet<string> visible,
                out HashSet<string> expand);

            string? aboveRoot = Path.GetDirectoryName(_tempRoot);

            Assert.IsFalse(visible.Contains(aboveRoot!), "Walking must stop at the configured root.");
            Assert.IsFalse(expand.Contains(aboveRoot!));
        }

        [TestMethod]
        public void BuildVisibility_SharedAncestorsAreRecordedOnce()
        {
            string first = Path.Combine(_tempRoot, "src", "A.cs");
            string second = Path.Combine(_tempRoot, "src", "B.cs");

            FileSearch.BuildVisibility(
                new[] { first, second },
                new[] { _tempRoot },
                out HashSet<string> visible,
                out HashSet<string> expand);

            Assert.IsTrue(visible.Contains(first));
            Assert.IsTrue(visible.Contains(second));
            Assert.IsTrue(expand.Contains(Path.Combine(_tempRoot, "src")));
            Assert.IsTrue(expand.Contains(_tempRoot));
        }

        [TestMethod]
        public void BuildVisibility_NoMatches_ProducesEmptySets()
        {
            FileSearch.BuildVisibility(
                Array.Empty<string>(),
                new[] { _tempRoot },
                out HashSet<string> visible,
                out HashSet<string> expand);

            Assert.AreEqual(0, visible.Count);
            Assert.AreEqual(0, expand.Count);
        }

        [TestMethod]
        public void BuildVisibility_MatchIsTheRoot_IsVisibleButNotExpanded()
        {
            FileSearch.BuildVisibility(
                new[] { _tempRoot },
                new[] { _tempRoot },
                out HashSet<string> visible,
                out HashSet<string> expand);

            Assert.IsTrue(visible.Contains(_tempRoot));
            Assert.IsFalse(expand.Contains(_tempRoot), "A matching root does not have to be expanded for itself.");
        }

        [TestMethod]
        public void Find_NullRoots_ReturnsEmpty()
        {
            Assert.AreEqual(0, FileSearch.Find(null!, "widget", matchCase: false).Count);
        }

        [TestMethod]
        public void Find_NonPositiveMaxResults_ReturnsEmpty()
        {
            CreateFile("widget.cs");

            Assert.AreEqual(0, FileSearch.Find(new[] { _tempRoot }, "widget", matchCase: false, maxResults: 0).Count);
        }

        [TestMethod]
        public void Find_MissingRoot_IsSkipped()
        {
            string expected = CreateFile("widget.cs");

            IReadOnlyList<string> matches = FileSearch.Find(
                new[] { Path.Combine(_tempRoot, "gone"), _tempRoot },
                "widget",
                matchCase: false);

            CollectionAssert.AreEqual(new[] { expected }, matches.ToList());
        }

        [TestMethod]
        public void Find_BlankRootEntries_AreIgnored()
        {
            string expected = CreateFile("widget.cs");

            IReadOnlyList<string> matches = FileSearch.Find(
                new[] { string.Empty, _tempRoot },
                "widget",
                matchCase: false);

            CollectionAssert.AreEqual(new[] { expected }, matches.ToList());
        }

        [TestMethod]
        public void Find_NestedRootInsideAnotherRoot_DoesNotReportDuplicates()
        {
            string expected = CreateFile(Path.Combine("a", "widget.cs"));

            IReadOnlyList<string> matches = FileSearch.Find(
                new[] { _tempRoot, Path.Combine(_tempRoot, "a") },
                "widget",
                matchCase: false);

            CollectionAssert.AreEqual(new[] { expected }, matches.ToList());
        }
    }
}
