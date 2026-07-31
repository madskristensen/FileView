using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileView;
using FileView.Models;
using FileView.Services;
using Microsoft.VisualStudio.Imaging.Interop;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FileView.Test
{
    [TestClass]
    public class FileSystemItemTests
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

        private FileSystemItem CreateRoot()
        {
            return new FileSystemItem(_tempRoot, isDirectory: true);
        }

        private string RootName => Path.GetFileName(_tempRoot);

        private static List<string> NamesOf(FileSystemItem item)
        {
            return item.Children.Select(c => c.Name).ToList();
        }

        [TestMethod]
        public void NewDirectory_HasPlaceholderAndIsNotLoaded()
        {
            FileSystemItem root = CreateRoot();

            Assert.IsFalse(root.ChildrenLoaded);
            Assert.AreEqual(1, root.Children.Count, "A directory needs a placeholder child to show an expander.");
        }

        [TestMethod]
        public void NewFile_IsAlreadyLoadedAndHasNoChildren()
        {
            string file = Path.Combine(_tempRoot, "a.txt");
            File.WriteAllText(file, "x");

            var item = new FileSystemItem(file, isDirectory: false);

            Assert.IsTrue(item.ChildrenLoaded);
            Assert.AreEqual(0, item.Children.Count);
        }

        [TestMethod]
        public void EnsureChildrenLoaded_ListsDirectoriesThenFiles()
        {
            File.WriteAllText(Path.Combine(_tempRoot, "b.txt"), "x");
            Directory.CreateDirectory(Path.Combine(_tempRoot, "a"));

            FileSystemItem root = CreateRoot();
            root.EnsureChildrenLoaded();

            Assert.IsTrue(root.ChildrenLoaded);
            CollectionAssert.AreEqual(new[] { "a", "b.txt" }, NamesOf(root));
        }

        [TestMethod]
        public void EnsureChildrenLoaded_SetsParentAndKind()
        {
            Directory.CreateDirectory(Path.Combine(_tempRoot, "sub"));

            FileSystemItem root = CreateRoot();
            root.EnsureChildrenLoaded();

            FileSystemItem child = root.Children.Single();
            Assert.AreSame(root, child.Parent);
            Assert.IsTrue(child.IsDirectory);
            Assert.IsFalse(child.IsRoot);
            Assert.IsTrue(root.IsRoot);
        }

        [TestMethod]
        public void RefreshChildren_KeepsIdentityOfSurvivingChildren()
        {
            Directory.CreateDirectory(Path.Combine(_tempRoot, "keep"));

            FileSystemItem root = CreateRoot();
            root.EnsureChildrenLoaded();
            FileSystemItem before = root.Children.Single();

            root.RefreshChildren();

            Assert.AreSame(before, root.Children.Single(), "Unchanged children must not be recreated.");
        }

        [TestMethod]
        public void RefreshChildren_PreservesExpansionOfUnrelatedSubtree()
        {
            // This is the regression that made saving a file collapse the whole tree.
            string nested = Path.Combine(_tempRoot, "keep", "inner");
            Directory.CreateDirectory(nested);

            FileSystemItem root = CreateRoot();
            root.EnsureChildrenLoaded();

            FileSystemItem keep = root.Children.Single(c => c.Name == "keep");
            keep.IsExpanded = true;
            FileSystemItem inner = keep.Children.Single(c => c.Name == "inner");
            inner.IsExpanded = true;

            // An unrelated file appears in the root.
            File.WriteAllText(Path.Combine(_tempRoot, "new.txt"), "x");
            root.RefreshChildren();

            FileSystemItem keepAfter = root.Children.Single(c => c.Name == "keep");
            Assert.AreSame(keep, keepAfter);
            Assert.IsTrue(keepAfter.IsExpanded, "An unrelated change must not collapse an expanded folder.");
            Assert.IsTrue(keepAfter.ChildrenLoaded);
            Assert.AreSame(inner, keepAfter.Children.Single(c => c.Name == "inner"));
            Assert.IsTrue(inner.IsExpanded);
        }

        [TestMethod]
        public void RefreshChildren_PreservesSelection()
        {
            File.WriteAllText(Path.Combine(_tempRoot, "a.txt"), "x");

            FileSystemItem root = CreateRoot();
            root.EnsureChildrenLoaded();
            FileSystemItem selected = root.Children.Single();
            selected.IsSelected = true;

            File.WriteAllText(Path.Combine(_tempRoot, "b.txt"), "x");
            root.RefreshChildren();

            Assert.IsTrue(root.Children.Single(c => c.Name == "a.txt").IsSelected);
        }

        [TestMethod]
        public void RefreshChildren_AddsNewEntriesInSortOrder()
        {
            File.WriteAllText(Path.Combine(_tempRoot, "c.txt"), "x");

            FileSystemItem root = CreateRoot();
            root.EnsureChildrenLoaded();

            File.WriteAllText(Path.Combine(_tempRoot, "a.txt"), "x");
            Directory.CreateDirectory(Path.Combine(_tempRoot, "zdir"));
            root.RefreshChildren();

            CollectionAssert.AreEqual(new[] { "zdir", "a.txt", "c.txt" }, NamesOf(root));
        }

        [TestMethod]
        public void RefreshChildren_RemovesDeletedEntries()
        {
            File.WriteAllText(Path.Combine(_tempRoot, "a.txt"), "x");
            File.WriteAllText(Path.Combine(_tempRoot, "b.txt"), "x");

            FileSystemItem root = CreateRoot();
            root.EnsureChildrenLoaded();

            File.Delete(Path.Combine(_tempRoot, "a.txt"));
            root.RefreshChildren();

            CollectionAssert.AreEqual(new[] { "b.txt" }, NamesOf(root));
        }

        [TestMethod]
        public void RefreshChildren_ReplacesEntryWhenFileBecomesDirectory()
        {
            string path = Path.Combine(_tempRoot, "thing");
            File.WriteAllText(path, "x");

            FileSystemItem root = CreateRoot();
            root.EnsureChildrenLoaded();
            Assert.IsFalse(root.Children.Single().IsDirectory);

            File.Delete(path);
            Directory.CreateDirectory(path);
            root.RefreshChildren();

            Assert.AreEqual(1, root.Children.Count, "The stale entry of the other kind must be dropped.");
            Assert.IsTrue(root.Children.Single().IsDirectory);
        }

        [TestMethod]
        public void RefreshChildren_OnUnloadedDirectory_KeepsPlaceholder()
        {
            Directory.CreateDirectory(Path.Combine(_tempRoot, "sub"));

            FileSystemItem root = CreateRoot();
            root.RefreshChildren();

            Assert.IsFalse(root.ChildrenLoaded);
            Assert.AreEqual(1, root.Children.Count);
        }

        [TestMethod]
        public void RefreshChildren_EmptiedDirectory_RemovesEverything()
        {
            File.WriteAllText(Path.Combine(_tempRoot, "a.txt"), "x");

            FileSystemItem root = CreateRoot();
            root.EnsureChildrenLoaded();

            File.Delete(Path.Combine(_tempRoot, "a.txt"));
            root.RefreshChildren();

            Assert.AreEqual(0, root.Children.Count);
        }

        [TestMethod]
        public void IsExpanded_LoadsChildrenOnDemand()
        {
            Directory.CreateDirectory(Path.Combine(_tempRoot, "sub"));

            FileSystemItem root = CreateRoot();
            Assert.IsFalse(root.ChildrenLoaded);

            root.IsExpanded = true;

            Assert.IsTrue(root.ChildrenLoaded);
            CollectionAssert.AreEqual(new[] { "sub" }, NamesOf(root));
        }

        [TestMethod]
        public void IsExpanded_WhenSynchronousLoadingIsDisabled_KeepsPlaceholder()
        {
            Directory.CreateDirectory(Path.Combine(_tempRoot, "sub"));

            var root = new FileSystemItem(
                _tempRoot,
                isDirectory: true,
                loadChildrenSynchronouslyOnExpand: false);

            root.IsExpanded = true;

            Assert.IsFalse(root.ChildrenLoaded);
            Assert.AreEqual(1, root.Children.Count);
        }

        [TestMethod]
        public void EnumerateLoadedDescendants_SkipsPlaceholdersAndUnloadedBranches()
        {
            Directory.CreateDirectory(Path.Combine(_tempRoot, "a", "b"));
            File.WriteAllText(Path.Combine(_tempRoot, "root.txt"), "x");

            FileSystemItem root = CreateRoot();
            root.EnsureChildrenLoaded();

            // "a" is not expanded, so its children must not be reported.
            CollectionAssert.AreEquivalent(
                new[] { "a", "root.txt" },
                root.EnumerateLoadedDescendants().Select(i => i.Name).ToList());

            root.Children.Single(c => c.Name == "a").EnsureChildrenLoaded();

            CollectionAssert.AreEquivalent(
                new[] { "a", "b", "root.txt" },
                root.EnumerateLoadedDescendants().Select(i => i.Name).ToList());
        }

        [TestMethod]
        public void EnumerateVisibleSubtree_CollapsedFolder_ReportsOnlyTheFolder()
        {
            Directory.CreateDirectory(Path.Combine(_tempRoot, "a"));
            File.WriteAllText(Path.Combine(_tempRoot, "a", "inner.txt"), "x");
            File.WriteAllText(Path.Combine(_tempRoot, "root.txt"), "x");

            FileSystemItem root = CreateRoot();
            root.IsExpanded = true;

            CollectionAssert.AreEqual(
                new[] { RootName, "a", "root.txt" },
                root.EnumerateVisibleSubtree().Select(i => i.Name).ToList());
        }

        [TestMethod]
        public void EnumerateVisibleSubtree_ExpandedFolder_ReturnsRowsInDisplayOrder()
        {
            Directory.CreateDirectory(Path.Combine(_tempRoot, "a"));
            File.WriteAllText(Path.Combine(_tempRoot, "a", "inner.txt"), "x");
            File.WriteAllText(Path.Combine(_tempRoot, "root.txt"), "x");

            FileSystemItem root = CreateRoot();
            root.IsExpanded = true;
            root.Children.Single(c => c.Name == "a").IsExpanded = true;

            CollectionAssert.AreEqual(
                new[] { RootName, "a", "inner.txt", "root.txt" },
                root.EnumerateVisibleSubtree().Select(i => i.Name).ToList());
        }

        [TestMethod]
        public void EnumerateVisibleSubtree_FilteredOutNode_IsSkippedWithItsSubtree()
        {
            Directory.CreateDirectory(Path.Combine(_tempRoot, "a"));
            File.WriteAllText(Path.Combine(_tempRoot, "a", "inner.txt"), "x");
            File.WriteAllText(Path.Combine(_tempRoot, "root.txt"), "x");

            FileSystemItem root = CreateRoot();
            root.IsExpanded = true;

            FileSystemItem a = root.Children.Single(c => c.Name == "a");
            a.IsExpanded = true;
            a.IsVisible = false;

            CollectionAssert.AreEqual(
                new[] { RootName, "root.txt" },
                root.EnumerateVisibleSubtree().Select(i => i.Name).ToList());
        }

        [TestMethod]
        public void EnumerateVisibleSubtree_HiddenRoot_ReturnsNothing()
        {
            FileSystemItem root = CreateRoot();
            root.IsVisible = false;

            Assert.AreEqual(0, root.EnumerateVisibleSubtree().Count());
        }

        [TestMethod]
        public void FindLoadedDirectory_FindsSelfAndLoadedDescendants()
        {
            Directory.CreateDirectory(Path.Combine(_tempRoot, "a", "b"));

            FileSystemItem root = CreateRoot();
            root.EnsureChildrenLoaded();

            Assert.AreSame(root, root.FindLoadedDirectory(_tempRoot));

            FileSystemItem a = root.Children.Single();
            Assert.AreSame(a, root.FindLoadedDirectory(Path.Combine(_tempRoot, "a")));

            // "b" has not been materialized yet.
            Assert.IsNull(root.FindLoadedDirectory(Path.Combine(_tempRoot, "a", "b")));

            a.EnsureChildrenLoaded();
            Assert.IsNotNull(root.FindLoadedDirectory(Path.Combine(_tempRoot, "a", "b")));
        }

        [TestMethod]
        public void FindLoadedDirectory_UnrelatedPath_ReturnsNull()
        {
            FileSystemItem root = CreateRoot();
            root.EnsureChildrenLoaded();

            Assert.IsNull(root.FindLoadedDirectory(@"C:\somewhere\else"));
            Assert.IsNull(root.FindLoadedDirectory(string.Empty));
        }

        [TestMethod]
        public void ExpandAncestors_ExpandsParentChainOnly()
        {
            Directory.CreateDirectory(Path.Combine(_tempRoot, "a", "b"));

            FileSystemItem root = CreateRoot();
            root.EnsureChildrenLoaded();
            FileSystemItem a = root.Children.Single();
            a.EnsureChildrenLoaded();
            FileSystemItem b = a.Children.Single();

            b.ExpandAncestors();

            Assert.IsTrue(a.IsExpanded);
            Assert.IsTrue(root.IsExpanded);
            Assert.IsFalse(b.IsExpanded, "The node itself is not expanded, only its ancestors.");
        }

        [TestMethod]
        public void Name_UsesLeafOfPath()
        {
            var item = new FileSystemItem(Path.Combine(_tempRoot, "sub") + Path.DirectorySeparatorChar, isDirectory: true);

            Assert.AreEqual("sub", item.Name);
        }

        [TestMethod]
        public void PropertyChanged_RaisedForIsVisible()
        {
            FileSystemItem root = CreateRoot();
            var changed = new List<string?>();
            root.PropertyChanged += (s, e) => changed.Add(e.PropertyName);

            root.IsVisible = false;
            root.IsVisible = false;

            CollectionAssert.AreEqual(new[] { nameof(FileSystemItem.IsVisible) }, changed);
        }

        [TestMethod]
        public void IgnoredItem_IsHiddenUntilShowIgnoredFilesIsEnabled()
        {
            FileSystemItem parent = CreateRoot();
            var item = new FileSystemItem(Path.Combine(_tempRoot, "ignored.txt"), isDirectory: false, parent)
            {
                GitStatus = GitStatus.Ignored
            };

            Assert.IsFalse(item.IsVisible);

            item.SetShowIgnoredFiles(true);

            Assert.IsTrue(item.IsVisible);
        }

        [TestMethod]
        public void ShowIgnoredFiles_DoesNotOverrideSearchVisibility()
        {
            FileSystemItem parent = CreateRoot();
            var item = new FileSystemItem(Path.Combine(_tempRoot, "ignored.txt"), isDirectory: false, parent)
            {
                GitStatus = GitStatus.Ignored,
                IsVisible = false
            };

            item.SetShowIgnoredFiles(true);

            Assert.IsFalse(item.IsVisible);
        }

        [TestMethod]
        public void IgnoredRoot_RemainsVisible()
        {
            FileSystemItem root = CreateRoot();

            root.GitStatus = GitStatus.Ignored;

            Assert.IsTrue(root.IsVisible);
        }

        [TestMethod]
        public void ShowIgnoredFiles_IsInheritedByChildrenLoadedLater()
        {
            File.WriteAllText(Path.Combine(_tempRoot, "ignored.txt"), "x");

            var status = new FakeGitStatusResolver { Status = GitStatus.Ignored };
            var root = new FileSystemItem(_tempRoot, isDirectory: true, gitStatusResolver: status);
            root.SetShowIgnoredFiles(true);
            root.EnsureChildrenLoaded();

            Assert.IsTrue(root.Children.Single().IsVisible);
        }

        [TestMethod]
        public void ContextMenuId_DependsOnTheKindOfNode()
        {
            Directory.CreateDirectory(Path.Combine(_tempRoot, "sub"));
            File.WriteAllText(Path.Combine(_tempRoot, "a.txt"), "x");

            FileSystemItem root = CreateRoot();
            root.EnsureChildrenLoaded();

            var additionalRoot = new FileSystemItem(_tempRoot, isDirectory: true, isAdditionalRoot: true);

            Assert.AreEqual(PackageIds.FolderContextMenu, root.Children.Single(c => c.IsDirectory).ContextMenuId);
            Assert.AreEqual(PackageIds.FileContextMenu, root.Children.Single(c => !c.IsDirectory).ContextMenuId);
            Assert.AreEqual(PackageIds.AdditionalRootContextMenu, additionalRoot.ContextMenuId);
        }

        [TestMethod]
        public void RefreshLoadedTree_RefreshesEveryMaterializedDirectory()
        {
            Directory.CreateDirectory(Path.Combine(_tempRoot, "a", "b"));

            FileSystemItem root = CreateRoot();
            root.EnsureChildrenLoaded();
            FileSystemItem a = root.Children.Single();
            a.EnsureChildrenLoaded();

            File.WriteAllText(Path.Combine(_tempRoot, "a", "b", "deep.txt"), "x");
            File.WriteAllText(Path.Combine(_tempRoot, "a", "added.txt"), "x");

            root.RefreshLoadedTree();

            CollectionAssert.AreEqual(new[] { "b", "added.txt" }, NamesOf(a));

            FileSystemItem b = a.Children.Single(c => c.Name == "b");
            Assert.IsFalse(b.ChildrenLoaded, "An unexpanded folder must stay unmaterialized.");
            Assert.AreEqual(1, b.Children.Count, "Its placeholder must survive the refresh.");
        }

        [TestMethod]
        public void RefreshLoadedTree_UnloadedDirectory_IsLeftAlone()
        {
            Directory.CreateDirectory(Path.Combine(_tempRoot, "sub"));

            FileSystemItem root = CreateRoot();
            root.RefreshLoadedTree();

            Assert.IsFalse(root.ChildrenLoaded);
            Assert.AreEqual(1, root.Children.Count);
        }

        [TestMethod]
        public void Children_AreCreatedWithTheIconFromTheResolver()
        {
            Directory.CreateDirectory(Path.Combine(_tempRoot, "sub"));
            File.WriteAllText(Path.Combine(_tempRoot, "a.txt"), "x");

            var icons = new FakeIconResolver();
            var root = new FileSystemItem(_tempRoot, isDirectory: true, iconResolver: icons);
            root.EnsureChildrenLoaded();

            FileSystemItem folder = root.Children.Single(c => c.IsDirectory);
            FileSystemItem file = root.Children.Single(c => !c.IsDirectory);

            Assert.AreEqual(FakeIconResolver.FolderIcon, folder.Icon.Id);
            Assert.AreEqual(FakeIconResolver.ExpandedFolderIcon, folder.ExpandedIcon.Id);
            Assert.AreEqual(FakeIconResolver.FileIcon, file.Icon.Id);
            Assert.AreEqual(FakeIconResolver.FileIcon, file.ExpandedIcon.Id);
            CollectionAssert.AreEquivalent(new[] { "sub", "a.txt" }, icons.RequestedNames);
        }

        [TestMethod]
        public void GitStatusToolTip_DescribesTheCurrentStatus()
        {
            FileSystemItem item = CreateRoot();

            item.GitStatus = GitStatus.Conflicted;

            Assert.AreEqual("Merge conflict", item.GitStatusToolTip);
        }

        [TestMethod]
        public void GitStatusToolTip_OutsideARepository_IsNull()
        {
            FileSystemItem item = CreateRoot();

            Assert.IsNull(item.GitStatusToolTip);
        }

        [TestMethod]
        public void ShowsGitStatusGutter_DefaultsToFalseOutsideARepository()
        {
            FileSystemItem root = CreateRoot();

            Assert.IsFalse(root.ShowsGitStatusGutter);
        }

        [TestMethod]
        public void ShowsGitStatusGutter_IsInheritedByChildren()
        {
            File.WriteAllText(Path.Combine(_tempRoot, "a.txt"), "x");
            Directory.CreateDirectory(Path.Combine(_tempRoot, "sub"));

            var root = new FileSystemItem(_tempRoot, isDirectory: true, showsGitStatusGutter: true);
            root.EnsureChildrenLoaded();

            Assert.IsTrue(root.ShowsGitStatusGutter);
            Assert.IsTrue(root.Children.All(child => child.ShowsGitStatusGutter));

            FileSystemItem sub = root.Children.Single(c => c.IsDirectory);
            sub.EnsureChildrenLoaded();
            File.WriteAllText(Path.Combine(_tempRoot, "sub", "nested.txt"), "x");
            sub.RefreshChildren();

            Assert.IsTrue(sub.Children.Single().ShowsGitStatusGutter);
        }

        [TestMethod]
        public void Children_AreCreatedWithTheStatusFromTheResolver()
        {
            File.WriteAllText(Path.Combine(_tempRoot, "a.txt"), "x");

            var status = new FakeGitStatusResolver { Status = GitStatus.Modified };
            var root = new FileSystemItem(_tempRoot, isDirectory: true, gitStatusResolver: status);
            root.EnsureChildrenLoaded();

            Assert.AreEqual(GitStatus.Modified, root.Children.Single().GitStatus);
        }

        [TestMethod]
        public void Resolvers_ArePassedDownToGrandchildren()
        {
            Directory.CreateDirectory(Path.Combine(_tempRoot, "a", "b"));

            var icons = new FakeIconResolver();
            var status = new FakeGitStatusResolver { Status = GitStatus.Untracked };
            var root = new FileSystemItem(_tempRoot, isDirectory: true, iconResolver: icons, gitStatusResolver: status);
            root.EnsureChildrenLoaded();

            FileSystemItem a = root.Children.Single();
            a.EnsureChildrenLoaded();
            FileSystemItem b = a.Children.Single();

            Assert.AreEqual(FakeIconResolver.FolderIcon, b.Icon.Id);
            Assert.AreEqual(GitStatus.Untracked, b.GitStatus);
        }

        [TestMethod]
        public void RefreshChildren_NewEntry_GetsAnIconAndAStatus()
        {
            var icons = new FakeIconResolver();
            var status = new FakeGitStatusResolver { Status = GitStatus.Added };
            var root = new FileSystemItem(_tempRoot, isDirectory: true, iconResolver: icons, gitStatusResolver: status);
            root.EnsureChildrenLoaded();

            File.WriteAllText(Path.Combine(_tempRoot, "new.txt"), "x");
            root.RefreshChildren();

            FileSystemItem added = root.Children.Single();
            Assert.AreEqual(FakeIconResolver.FileIcon, added.Icon.Id);
            Assert.AreEqual(GitStatus.Added, added.GitStatus);
        }

        [TestMethod]
        public void RefreshGitStatusTree_UpdatesSelfAndEveryLoadedDescendant()
        {
            Directory.CreateDirectory(Path.Combine(_tempRoot, "a"));
            File.WriteAllText(Path.Combine(_tempRoot, "a", "inner.txt"), "x");
            Directory.CreateDirectory(Path.Combine(_tempRoot, "unloaded"));
            File.WriteAllText(Path.Combine(_tempRoot, "unloaded", "hidden.txt"), "x");

            var status = new FakeGitStatusResolver { Status = GitStatus.Unmodified };
            var root = new FileSystemItem(_tempRoot, isDirectory: true, gitStatusResolver: status);
            root.EnsureChildrenLoaded();
            root.Children.Single(c => c.Name == "a").EnsureChildrenLoaded();

            status.Status = GitStatus.Conflicted;
            root.RefreshGitStatusTree();

            Assert.AreEqual(GitStatus.Conflicted, root.GitStatus);

            foreach (FileSystemItem descendant in root.EnumerateLoadedDescendants())
            {
                Assert.AreEqual(GitStatus.Conflicted, descendant.GitStatus, descendant.Name);
            }
        }

        [TestMethod]
        public void RefreshGitStatus_WithoutAResolver_LeavesTheStatusAlone()
        {
            FileSystemItem root = CreateRoot();

            root.RefreshGitStatusTree();

            Assert.AreEqual(GitStatus.None, root.GitStatus);
        }

        private sealed class FakeIconResolver : IIconResolver
        {
            public const int FolderIcon = 1;
            public const int FileIcon = 2;
            public const int ExpandedFolderIcon = 3;

            private static readonly Guid Catalog = new Guid("2d3b1f0c-6c1e-4a0e-9f4a-1a1a1a1a1a1a");

            public List<string> RequestedNames { get; } = new List<string>();

            public ImageMoniker GetIcon(string fullPath, string name, bool isDirectory)
            {
                RequestedNames.Add(name);
                return CreateMoniker(isDirectory ? FolderIcon : FileIcon);
            }

            public ImageMoniker GetExpandedIcon(string fullPath, string name, bool isDirectory)
            {
                return CreateMoniker(isDirectory ? ExpandedFolderIcon : FileIcon);
            }

            private static ImageMoniker CreateMoniker(int id)
            {
                return new ImageMoniker
                {
                    Guid = Catalog,
                    Id = id,
                };
            }
        }

        private sealed class FakeGitStatusResolver : IGitStatusResolver
        {
            public GitStatus Status { get; set; }

            public GitStatus GetStatus(string fullPath, bool isDirectory) => Status;
        }
    }
}
