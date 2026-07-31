using System;
using System.IO;
using FileView.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FileView.Test
{
    [TestClass]
    public class PathHelperTests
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
        public void IsDescendantOrSelf_SamePath_ReturnsTrue()
        {
            Assert.IsTrue(PathHelper.IsDescendantOrSelf(@"C:\repo\src", @"C:\repo\src"));
        }

        [TestMethod]
        public void IsDescendantOrSelf_IgnoresTrailingSeparators()
        {
            Assert.IsTrue(PathHelper.IsDescendantOrSelf(@"C:\repo\src\", @"C:\repo\src"));
            Assert.IsTrue(PathHelper.IsDescendantOrSelf(@"C:\repo\src", @"C:\repo\src\"));
        }

        [TestMethod]
        public void IsDescendantOrSelf_NestedTarget_ReturnsTrue()
        {
            Assert.IsTrue(PathHelper.IsDescendantOrSelf(@"C:\repo", @"C:\repo\src\deep"));
        }

        [TestMethod]
        public void IsDescendantOrSelf_SiblingWithSharedPrefix_ReturnsFalse()
        {
            // Guards the classic prefix bug: "C:\ab" is not inside "C:\a".
            Assert.IsFalse(PathHelper.IsDescendantOrSelf(@"C:\repo\a", @"C:\repo\ab"));
            Assert.IsFalse(PathHelper.IsDescendantOrSelf(@"C:\repo\src", @"C:\repo\src2\deep"));
        }

        [TestMethod]
        public void IsDescendantOrSelf_ParentTarget_ReturnsFalse()
        {
            Assert.IsFalse(PathHelper.IsDescendantOrSelf(@"C:\repo\src", @"C:\repo"));
        }

        [TestMethod]
        public void IsDescendantOrSelf_IsCaseInsensitive()
        {
            Assert.IsTrue(PathHelper.IsDescendantOrSelf(@"C:\Repo", @"c:\repo\src"));
        }

        [TestMethod]
        public void IsDescendantOrSelf_EmptyInput_ReturnsFalse()
        {
            Assert.IsFalse(PathHelper.IsDescendantOrSelf(string.Empty, @"C:\repo"));
            Assert.IsFalse(PathHelper.IsDescendantOrSelf(@"C:\repo", string.Empty));
        }

        [TestMethod]
        public void GetLeafName_HandlesTrailingSeparator()
        {
            Assert.AreEqual("src", PathHelper.GetLeafName(@"C:\repo\src\"));
            Assert.AreEqual("src", PathHelper.GetLeafName(@"C:\repo\src"));
            Assert.AreEqual("file.txt", PathHelper.GetLeafName(@"C:\repo\file.txt"));
        }

        [TestMethod]
        public void GetLeafName_EmptyInput_ReturnsEmpty()
        {
            Assert.AreEqual(string.Empty, PathHelper.GetLeafName(string.Empty));
        }

        [TestMethod]
        public void GetRelativePath_ChildPath_ReturnsRelative()
        {
            Assert.AreEqual(
                Path.Combine("src", "app.cs"),
                PathHelper.GetRelativePath(@"C:\repo", @"C:\repo\src\app.cs"));
        }

        [TestMethod]
        public void GetRelativePath_SamePath_ReturnsDot()
        {
            Assert.AreEqual(".", PathHelper.GetRelativePath(@"C:\repo", @"C:\repo"));
        }

        [TestMethod]
        public void GetRelativePath_SiblingPath_ReturnsParentTraversal()
        {
            string relative = PathHelper.GetRelativePath(@"C:\repo\src", @"C:\repo\shared");

            Assert.AreEqual(Path.Combine("..", "shared"), relative);
        }

        [TestMethod]
        public void GetRelativePath_DifferentDrive_ReturnsRootedPath()
        {
            string relative = PathHelper.GetRelativePath(@"C:\repo", @"D:\shared\tools");

            Assert.IsTrue(
                Path.IsPathRooted(relative),
                "A path on another drive must stay usable as an absolute path, but was: " + relative);
        }

        [TestMethod]
        public void GetUniquePath_FreeName_ReturnsInput()
        {
            string path = Path.Combine(_tempRoot, "notes.txt");

            Assert.AreEqual(path, PathHelper.GetUniquePath(path));
        }

        [TestMethod]
        public void GetUniquePath_ExistingFile_AppendsCopySuffix()
        {
            string path = Path.Combine(_tempRoot, "notes.txt");
            File.WriteAllText(path, "x");

            Assert.AreEqual(Path.Combine(_tempRoot, "notes - Copy.txt"), PathHelper.GetUniquePath(path));
        }

        [TestMethod]
        public void GetUniquePath_MultipleCollisions_IncrementsCounter()
        {
            string path = Path.Combine(_tempRoot, "notes.txt");
            File.WriteAllText(path, "x");
            File.WriteAllText(Path.Combine(_tempRoot, "notes - Copy.txt"), "x");

            Assert.AreEqual(Path.Combine(_tempRoot, "notes - Copy (2).txt"), PathHelper.GetUniquePath(path));
        }

        [TestMethod]
        public void GetUniquePath_ExistingDirectory_AppendsCopySuffix()
        {
            string path = Path.Combine(_tempRoot, "assets");
            Directory.CreateDirectory(path);

            Assert.AreEqual(Path.Combine(_tempRoot, "assets - Copy"), PathHelper.GetUniquePath(path));
        }

        [TestMethod]
        public void EnsureTrailingSeparator_IsIdempotent()
        {
            string once = PathHelper.EnsureTrailingSeparator(@"C:\repo");
            string twice = PathHelper.EnsureTrailingSeparator(once);

            Assert.AreEqual(once, twice);
            Assert.AreEqual(@"C:\repo" + Path.DirectorySeparatorChar, once);
        }

        [TestMethod]
        public void EnsureTrailingSeparator_ForwardSlash_IsAccepted()
        {
            Assert.AreEqual("C:/repo/", PathHelper.EnsureTrailingSeparator("C:/repo/"));
        }

        [TestMethod]
        public void TrimTrailingSeparator_RemovesRepeatedAndMixedSeparators()
        {
            Assert.AreEqual(@"C:\repo", PathHelper.TrimTrailingSeparator(@"C:\repo\\"));
            Assert.AreEqual(@"C:\repo", PathHelper.TrimTrailingSeparator(@"C:\repo/"));
            Assert.AreEqual(@"C:\repo", PathHelper.TrimTrailingSeparator(@"C:\repo"));
            Assert.AreEqual(string.Empty, PathHelper.TrimTrailingSeparator(string.Empty));
        }

        [TestMethod]
        public void GetLeafName_DriveRoot_ReturnsTheDrive()
        {
            // Path.GetFileName of a drive is empty, so the trimmed path stands in for the name.
            Assert.AreEqual("C:", PathHelper.GetLeafName(@"C:\"));
        }

        [TestMethod]
        public void GetLeafName_BareName_IsReturnedAsIs()
        {
            Assert.AreEqual("file.txt", PathHelper.GetLeafName("file.txt"));
        }

        [TestMethod]
        public void GetRelativePath_TrailingSeparatorOnEither_IsIgnored()
        {
            Assert.AreEqual(".", PathHelper.GetRelativePath(@"C:\repo\", @"C:\repo"));
            Assert.AreEqual(".", PathHelper.GetRelativePath(@"C:\repo", @"C:\repo\"));
        }

        [TestMethod]
        public void GetRelativePath_IsCaseInsensitive()
        {
            Assert.AreEqual("src", PathHelper.GetRelativePath(@"C:\Repo", @"c:\repo\src"));
        }

        [TestMethod]
        public void GetUniqueNewPath_ExtensionlessCandidate_AppendsNumber()
        {
            File.WriteAllText(Path.Combine(_tempRoot, "LICENSE"), string.Empty);

            Assert.AreEqual(
                Path.Combine(_tempRoot, "LICENSE2"),
                PathHelper.GetUniqueNewPath(_tempRoot, "LICENSE"));
        }

        [TestMethod]
        public void GetUniqueNewPath_DottedName_KeepsOnlyTheLastSegmentAsExtension()
        {
            File.WriteAllText(Path.Combine(_tempRoot, "a.b.txt"), string.Empty);

            Assert.AreEqual(
                Path.Combine(_tempRoot, "a.b2.txt"),
                PathHelper.GetUniqueNewPath(_tempRoot, "a.b.txt"));
        }

        [TestMethod]
        public void IsValidName_TrimsBeforeValidating()
        {
            Assert.IsTrue(PathHelper.IsValidName("  readme.md  ", out string? error), error);
        }

        [TestMethod]
        public void IsValidName_ReservedNameWithExtension_IsRejected()
        {
            Assert.IsFalse(PathHelper.IsValidName("COM1.txt", out _));
            Assert.IsTrue(PathHelper.IsValidName("COM10.txt", out _), "Only COM1 to COM9 are reserved.");
        }

        [DataTestMethod]
        [DataRow("readme.md")]
        [DataRow("My File.txt")]
        [DataRow(".gitignore")]
        [DataRow("folder")]
        public void IsValidName_AcceptsOrdinaryNames(string name)
        {
            Assert.IsTrue(PathHelper.IsValidName(name, out string? error), error);
            Assert.IsNull(error);
        }

        [DataTestMethod]
        [DataRow("")]
        [DataRow("   ")]
        [DataRow(".")]
        [DataRow("..")]
        [DataRow(@"sub\file.txt")]
        [DataRow("sub/file.txt")]
        [DataRow("bad:name.txt")]
        [DataRow("bad|name.txt")]
        [DataRow("trailing.")]
        [DataRow("CON")]
        [DataRow("nul.txt")]
        public void IsValidName_RejectsInvalidNames(string name)
        {
            Assert.IsFalse(PathHelper.IsValidName(name, out string? error));
            Assert.IsFalse(string.IsNullOrEmpty(error));
        }

        [TestMethod]
        public void IsValidName_Null_ReturnsFalse()
        {
            Assert.IsFalse(PathHelper.IsValidName(null, out string? error));
            Assert.IsFalse(string.IsNullOrEmpty(error));
        }

        [TestMethod]
        public void GetUniqueNewPath_FreeName_ReturnsCandidate()
        {
            string path = PathHelper.GetUniqueNewPath(_tempRoot, "NewFile.txt");

            Assert.AreEqual(Path.Combine(_tempRoot, "NewFile.txt"), path);
        }

        [TestMethod]
        public void GetUniqueNewPath_TakenNames_AppendsNumberBeforeExtension()
        {
            File.WriteAllText(Path.Combine(_tempRoot, "NewFile.txt"), string.Empty);
            File.WriteAllText(Path.Combine(_tempRoot, "NewFile2.txt"), string.Empty);

            string path = PathHelper.GetUniqueNewPath(_tempRoot, "NewFile.txt");

            Assert.AreEqual(Path.Combine(_tempRoot, "NewFile3.txt"), path);
        }

        [TestMethod]
        public void GetUniqueNewPath_TakenFolder_AppendsNumber()
        {
            Directory.CreateDirectory(Path.Combine(_tempRoot, "NewFolder"));

            string path = PathHelper.GetUniqueNewPath(_tempRoot, "NewFolder");

            Assert.AreEqual(Path.Combine(_tempRoot, "NewFolder2"), path);
        }
    }
}
