using System.IO;
using Microsoft.VisualStudio.Imaging;
using Microsoft.VisualStudio.Imaging.Interop;
using Microsoft.VisualStudio.Shell.Interop;

namespace FileView.Services
{
    internal sealed class IconProvider : IIconResolver
    {
        private static readonly Dictionary<string, ImageMoniker> SpecialFolders =
            new Dictionary<string, ImageMoniker>(StringComparer.OrdinalIgnoreCase)
            {
                [".git"] = KnownMonikers.Git,
                [".vs"] = KnownMonikers.VisualStudio,
                [".github"] = KnownMonikers.GitHub,
                [".vscode"] = KnownMonikers.JSScript,
                ["node_modules"] = KnownMonikers.NodejsProject,
                ["bin"] = KnownMonikers.BinaryFile,
                ["obj"] = KnownMonikers.BinaryFile,
                ["packages"] = KnownMonikers.Package,
                [".nuget"] = KnownMonikers.NuGet,
                ["src"] = KnownMonikers.FolderOpened,
                ["test"] = KnownMonikers.FolderOpened,
                ["tests"] = KnownMonikers.FolderOpened,
                ["docs"] = KnownMonikers.DocumentCollection,
                [".idea"] = KnownMonikers.FolderClosed,
            };

        // Plain dictionaries: every member asserts the UI thread, so there is nothing to
        // synchronize against.
        private readonly Dictionary<string, ImageMoniker> _folderCache =
            new Dictionary<string, ImageMoniker>(StringComparer.OrdinalIgnoreCase);

        private readonly Dictionary<string, ImageMoniker> _fileCache =
            new Dictionary<string, ImageMoniker>(StringComparer.OrdinalIgnoreCase);

        public static IconProvider Instance { get; } = new IconProvider();

        public ImageMoniker GetIcon(string fullPath, string name, bool isDirectory)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            return isDirectory ? GetFolderMoniker(name) : GetFileMoniker(fullPath);
        }

        public ImageMoniker GetFolderMoniker(string folderName)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (_folderCache.TryGetValue(folderName, out ImageMoniker cached))
            {
                return cached;
            }

            ImageMoniker moniker = SpecialFolders.TryGetValue(folderName, out ImageMoniker special)
                ? special
                : KnownMonikers.FolderClosed;

            _folderCache[folderName] = moniker;
            return moniker;
        }

        public ImageMoniker GetFileMoniker(string filePath)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            // Extensionless files (LICENSE, Dockerfile, Makefile) each get their own icon, so
            // they are cached by name instead of sharing a single "no extension" slot.
            string extension = Path.GetExtension(filePath);
            string cacheKey = string.IsNullOrEmpty(extension)
                ? "name:" + PathHelper.GetLeafName(filePath)
                : extension;

            if (_fileCache.TryGetValue(cacheKey, out ImageMoniker cached))
            {
                return cached;
            }

            ImageMoniker moniker = KnownMonikers.Document;
            try
            {
                if (Package.GetGlobalService(typeof(SVsImageService)) is IVsImageService2 imageService)
                {
                    moniker = imageService.GetImageMonikerForFile(filePath);
                    if (moniker.Id == 0 && moniker.Guid == Guid.Empty)
                    {
                        moniker = KnownMonikers.Document;
                    }
                }
            }
            catch (Exception ex)
            {
                ex.LogError();
                moniker = KnownMonikers.Document;
            }

            _fileCache[cacheKey] = moniker;
            return moniker;
        }
    }
}
