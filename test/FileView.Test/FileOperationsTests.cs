using System;
using System.IO;
using System.Linq;
using FileView.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FileView.Test
{
    /// <summary>
    /// Covers the file system side of <see cref="FileOperations"/>. The members that talk to the
    /// shell, the clipboard, or the running document table are deliberately left out because they
    /// cannot run outside Visual Studio.
    /// </summary>
    [TestClass]
    public class FileOperationsTests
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

        private string CreateFile(string relativePath, string content = "x")
        {
            string path = Path.Combine(_tempRoot, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
            return path;
        }

        private string CreateDirectory(string relativePath)
        {
            string path = Path.Combine(_tempRoot, relativePath);
            Directory.CreateDirectory(path);
            return path;
        }

        [TestMethod]
        public void CreateFile_CreatesAnEmptyFileAndReleasesTheHandle()
        {
            string path = FileOperations.CreateFile(_tempRoot, "notes.txt");

            Assert.AreEqual(Path.Combine(_tempRoot, "notes.txt"), path);
            Assert.IsTrue(File.Exists(path));
            Assert.AreEqual(0, new FileInfo(path).Length);

            // The create stream must be closed, otherwise the caller cannot open the new file.
            File.WriteAllText(path, "written");
            Assert.AreEqual("written", File.ReadAllText(path));
        }

        [TestMethod]
        public void CreateFile_ExistingFile_LeavesItUntouched()
        {
            CreateFile("notes.txt", "original");

            Assert.ThrowsException<IOException>(() => FileOperations.CreateFile(_tempRoot, "notes.txt"));
            Assert.AreEqual("original", File.ReadAllText(Path.Combine(_tempRoot, "notes.txt")));
        }

        [TestMethod]
        public void CreateFile_NameTakenByADirectory_Throws()
        {
            CreateDirectory("notes.txt");

            Assert.ThrowsException<IOException>(() => FileOperations.CreateFile(_tempRoot, "notes.txt"));
        }

        [TestMethod]
        public void CreateFolder_CreatesTheDirectory()
        {
            string path = FileOperations.CreateFolder(_tempRoot, "assets");

            Assert.AreEqual(Path.Combine(_tempRoot, "assets"), path);
            Assert.IsTrue(Directory.Exists(path));
        }

        [TestMethod]
        public void CreateFolder_ExistingDirectory_Throws()
        {
            CreateDirectory("assets");

            Assert.ThrowsException<IOException>(() => FileOperations.CreateFolder(_tempRoot, "assets"));
        }

        [TestMethod]
        public void CreateFolder_NameTakenByAFile_Throws()
        {
            CreateFile("assets");

            Assert.ThrowsException<IOException>(() => FileOperations.CreateFolder(_tempRoot, "assets"));
        }

        [TestMethod]
        public void Move_File_MovesItIntoTheDestination()
        {
            string source = CreateFile("a.txt", "content");
            string destination = CreateDirectory("target");

            FileOperations.Move(source, destination);

            Assert.IsFalse(File.Exists(source));
            Assert.AreEqual("content", File.ReadAllText(Path.Combine(destination, "a.txt")));
        }

        [TestMethod]
        public void Move_Directory_MovesTheWholeSubtree()
        {
            CreateFile(Path.Combine("source", "deep", "a.txt"), "content");
            string source = Path.Combine(_tempRoot, "source");
            string destination = CreateDirectory("target");

            FileOperations.Move(source, destination);

            Assert.IsFalse(Directory.Exists(source));
            Assert.AreEqual(
                "content",
                File.ReadAllText(Path.Combine(destination, "source", "deep", "a.txt")));
        }

        [TestMethod]
        public void Move_IntoItsOwnDirectory_IsANoOp()
        {
            string source = CreateFile("a.txt", "content");

            FileOperations.Move(source, _tempRoot);

            Assert.AreEqual("content", File.ReadAllText(source));
        }

        [TestMethod]
        public void Move_ExistingDestinationName_ThrowsAndKeepsBothFiles()
        {
            string source = CreateFile("a.txt", "source");
            string destination = CreateDirectory("target");
            File.WriteAllText(Path.Combine(destination, "a.txt"), "existing");

            Assert.ThrowsException<IOException>(() => FileOperations.Move(source, destination));

            Assert.AreEqual("source", File.ReadAllText(source));
            Assert.AreEqual("existing", File.ReadAllText(Path.Combine(destination, "a.txt")));
        }

        [TestMethod]
        public void Move_MissingSource_DoesNothing()
        {
            string destination = CreateDirectory("target");

            FileOperations.Move(Path.Combine(_tempRoot, "gone.txt"), destination);

            Assert.AreEqual(0, Directory.GetFileSystemEntries(destination).Length);
        }

        [TestMethod]
        public void Move_TrailingSeparatorOnSource_UsesTheFolderName()
        {
            CreateDirectory("source");
            string destination = CreateDirectory("target");

            FileOperations.Move(Path.Combine(_tempRoot, "source") + Path.DirectorySeparatorChar, destination);

            Assert.IsTrue(Directory.Exists(Path.Combine(destination, "source")));
        }

        [TestMethod]
        public void Copy_File_LeavesTheSourceInPlace()
        {
            string source = CreateFile("a.txt", "content");
            string destination = CreateDirectory("target");

            FileOperations.Copy(source, destination);

            Assert.AreEqual("content", File.ReadAllText(source));
            Assert.AreEqual("content", File.ReadAllText(Path.Combine(destination, "a.txt")));
        }

        [TestMethod]
        public void Copy_IntoItsOwnDirectory_AppendsCopySuffix()
        {
            string source = CreateFile("a.txt", "content");

            FileOperations.Copy(source, _tempRoot);

            Assert.AreEqual("content", File.ReadAllText(source));
            Assert.AreEqual("content", File.ReadAllText(Path.Combine(_tempRoot, "a - Copy.txt")));
        }

        [TestMethod]
        public void Copy_RepeatedIntoItsOwnDirectory_KeepsFindingAFreeName()
        {
            string source = CreateFile("a.txt", "content");

            FileOperations.Copy(source, _tempRoot);
            FileOperations.Copy(source, _tempRoot);

            Assert.IsTrue(File.Exists(Path.Combine(_tempRoot, "a - Copy.txt")));
            Assert.IsTrue(File.Exists(Path.Combine(_tempRoot, "a - Copy (2).txt")));
        }

        [TestMethod]
        public void Copy_Directory_CopiesNestedContent()
        {
            CreateFile(Path.Combine("source", "deep", "a.txt"), "content");
            CreateFile(Path.Combine("source", "b.txt"), "other");
            string source = Path.Combine(_tempRoot, "source");
            string destination = CreateDirectory("target");

            FileOperations.Copy(source, destination);

            Assert.AreEqual("content", File.ReadAllText(Path.Combine(destination, "source", "deep", "a.txt")));
            Assert.AreEqual("other", File.ReadAllText(Path.Combine(destination, "source", "b.txt")));
            Assert.IsTrue(Directory.Exists(source), "The source must survive a copy.");
        }

        [TestMethod]
        public void Copy_DirectoryOntoAnExistingName_UsesACopySuffix()
        {
            CreateFile(Path.Combine("source", "a.txt"), "content");
            string source = Path.Combine(_tempRoot, "source");
            string destination = CreateDirectory("target");
            Directory.CreateDirectory(Path.Combine(destination, "source"));

            FileOperations.Copy(source, destination);

            Assert.AreEqual(
                "content",
                File.ReadAllText(Path.Combine(destination, "source - Copy", "a.txt")));
            Assert.AreEqual(
                0,
                Directory.GetFileSystemEntries(Path.Combine(destination, "source")).Length,
                "The pre-existing folder must not be merged into.");
        }

        [TestMethod]
        public void Copy_MissingSource_DoesNothing()
        {
            string destination = CreateDirectory("target");

            FileOperations.Copy(Path.Combine(_tempRoot, "gone.txt"), destination);

            Assert.AreEqual(0, Directory.GetFileSystemEntries(destination).Length);
        }

        [TestMethod]
        public void Copy_EmptyDirectory_IsRecreated()
        {
            string source = CreateDirectory("source");
            string destination = CreateDirectory("target");

            FileOperations.Copy(source, destination);

            Assert.IsTrue(Directory.Exists(Path.Combine(destination, "source")));
            Assert.AreEqual(0, Directory.GetFileSystemEntries(Path.Combine(destination, "source")).Length);
        }
    }
}
