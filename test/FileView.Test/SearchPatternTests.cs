using FileView.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FileView.Test
{
    [TestClass]
    public class SearchPatternTests
    {
        [TestMethod]
        public void PlainText_IsSubstringMatchOnName()
        {
            SearchPattern pattern = SearchPattern.Create("widget", matchCase: false);

            Assert.IsFalse(pattern.MatchesPath);
            Assert.IsTrue(pattern.IsMatch("MyWidget.cs", "src/MyWidget.cs"));
            Assert.IsFalse(pattern.IsMatch("Other.cs", "src/Other.cs"));
        }

        [TestMethod]
        public void PlainText_MatchCase_IsHonored()
        {
            SearchPattern pattern = SearchPattern.Create("Widget", matchCase: true);

            Assert.IsTrue(pattern.IsMatch("Widget.cs", "Widget.cs"));
            Assert.IsFalse(pattern.IsMatch("widget.cs", "widget.cs"));
        }

        [TestMethod]
        public void Wildcard_IsAnchoredToTheWholeName()
        {
            SearchPattern pattern = SearchPattern.Create("*.cs", matchCase: false);

            Assert.IsTrue(pattern.IsMatch("Widget.cs", "src/Widget.cs"));
            Assert.IsFalse(pattern.IsMatch("Widget.cshtml", "src/Widget.cshtml"));
        }

        [TestMethod]
        public void QuestionMark_MatchesExactlyOneCharacter()
        {
            SearchPattern pattern = SearchPattern.Create("a?.cs", matchCase: false);

            Assert.IsTrue(pattern.IsMatch("a1.cs", "a1.cs"));
            Assert.IsFalse(pattern.IsMatch("a12.cs", "a12.cs"));
        }

        [TestMethod]
        public void PathGlob_SingleStarDoesNotCrossFolders()
        {
            SearchPattern pattern = SearchPattern.Create("src/*.cs", matchCase: false);

            Assert.IsTrue(pattern.MatchesPath);
            Assert.IsTrue(pattern.IsMatch("Widget.cs", "src/Widget.cs"));
            Assert.IsFalse(pattern.IsMatch("Widget.cs", "src/deep/Widget.cs"));
        }

        [TestMethod]
        public void PathGlob_DoubleStarCrossesFoldersAndMatchesNone()
        {
            SearchPattern pattern = SearchPattern.Create("src/**/*.cs", matchCase: false);

            Assert.IsTrue(pattern.IsMatch("Widget.cs", "src/Widget.cs"));
            Assert.IsTrue(pattern.IsMatch("Widget.cs", "src/a/b/Widget.cs"));
            Assert.IsFalse(pattern.IsMatch("Widget.cs", "test/Widget.cs"));
        }

        [TestMethod]
        public void PathGlob_BackslashesAreEquivalentToForwardSlashes()
        {
            SearchPattern pattern = SearchPattern.Create(@"src\*.cs", matchCase: false);

            Assert.IsTrue(pattern.IsMatch("Widget.cs", "src/Widget.cs"));
        }

        [TestMethod]
        public void PathFragmentWithoutWildcards_IsSubstringMatchOnPath()
        {
            SearchPattern pattern = SearchPattern.Create("deep/widget", matchCase: false);

            Assert.IsTrue(pattern.MatchesPath);
            Assert.IsTrue(pattern.IsMatch("Widget.cs", "src/deep/Widget.cs"));
            Assert.IsFalse(pattern.IsMatch("Widget.cs", "src/Widget.cs"));
        }

        [TestMethod]
        public void RegexMetaCharactersAreTreatedLiterally()
        {
            SearchPattern pattern = SearchPattern.Create("a+b*", matchCase: false);

            Assert.IsTrue(pattern.IsMatch("a+bc", "a+bc"));
            Assert.IsFalse(pattern.IsMatch("aab", "aab"));
        }

        [TestMethod]
        public void SurroundingWhitespaceIsIgnored()
        {
            SearchPattern pattern = SearchPattern.Create("  widget  ", matchCase: false);

            Assert.IsTrue(pattern.IsMatch("MyWidget.cs", "src/MyWidget.cs"));
        }

        [TestMethod]
        public void PathGlob_TrailingDoubleStar_MatchesTheWholeSubtree()
        {
            SearchPattern pattern = SearchPattern.Create("src/**", matchCase: false);

            Assert.IsTrue(pattern.IsMatch("Widget.cs", "src/Widget.cs"));
            Assert.IsTrue(pattern.IsMatch("Widget.cs", "src/a/b/Widget.cs"));
            Assert.IsFalse(pattern.IsMatch("Widget.cs", "test/Widget.cs"));
        }

        [TestMethod]
        public void PathGlob_QuestionMarkDoesNotCrossFolders()
        {
            SearchPattern pattern = SearchPattern.Create("s?c/*.cs", matchCase: false);

            Assert.IsTrue(pattern.IsMatch("Widget.cs", "src/Widget.cs"));
            Assert.IsFalse(pattern.IsMatch("Widget.cs", "s/c/Widget.cs"));
        }

        [TestMethod]
        public void PathGlob_MatchCase_IsHonored()
        {
            SearchPattern pattern = SearchPattern.Create("Src/*.cs", matchCase: true);

            Assert.IsTrue(pattern.IsMatch("Widget.cs", "Src/Widget.cs"));
            Assert.IsFalse(pattern.IsMatch("Widget.cs", "src/Widget.cs"));
        }

        [TestMethod]
        public void PathQuery_IsMatchedAgainstThePathEvenWhenTheNameWouldMatch()
        {
            SearchPattern pattern = SearchPattern.Create("src/Widget.cs", matchCase: false);

            Assert.IsTrue(pattern.MatchesPath);
            Assert.IsFalse(pattern.IsMatch("src/Widget.cs", string.Empty), "An empty candidate never matches.");
        }
    }
}
