using System.IO;
using Microsoft.VisualStudio.Imaging;
using Microsoft.VisualStudio.Imaging.Interop;
using Microsoft.VisualStudio.Shell.Interop;

namespace FileView.Services
{
    internal sealed class IconProvider : IIconResolver
    {
        private static readonly (ImageMoniker Closed, ImageMoniker Expanded) DefaultFolderIcons =
            (KnownMonikers.FolderClosed, KnownMonikers.FolderOpened);

        private static readonly Dictionary<string, (ImageMoniker Closed, ImageMoniker Expanded)> SpecialFolders =
            new Dictionary<string, (ImageMoniker Closed, ImageMoniker Expanded)>(StringComparer.OrdinalIgnoreCase)
            {
                [".docker"] = (KnownMonikers.Docker, KnownMonikers.Docker),
                ["docker"] = (KnownMonikers.Docker, KnownMonikers.Docker),
                ["dockerfiles"] = (KnownMonikers.Docker, KnownMonikers.Docker),
                [".git"] = (KnownMonikers.Git, KnownMonikers.Git),
                ["patches"] = (KnownMonikers.Git, KnownMonikers.Git),
                ["githooks"] = (KnownMonikers.Git, KnownMonikers.Git),
                [".githooks"] = (KnownMonikers.Git, KnownMonikers.Git),
                ["submodules"] = (KnownMonikers.Git, KnownMonikers.Git),
                [".submodules"] = (KnownMonikers.Git, KnownMonikers.Git),
                [".github"] = (KnownMonikers.GitHub, KnownMonikers.GitHub),
                [".vs"] = (KnownMonikers.VisualStudio, KnownMonikers.VisualStudio),
                [".vscode"] = (KnownMonikers.VisualStudioOnline, KnownMonikers.VisualStudioOnline),
                ["node_modules"] = (KnownMonikers.NodejsProject, KnownMonikers.NodejsProject),
                ["properties"] = (KnownMonikers.PropertiesFolderClosed, KnownMonikers.PropertiesFolderOpen),
                ["bin"] = (KnownMonikers.ReferenceFolderClosed, KnownMonikers.ReferenceFolderOpened),
                ["obj"] = (KnownMonikers.ReferenceFolderClosed, KnownMonikers.ReferenceFolderOpened),
                ["wwwroot"] = (KnownMonikers.WebFolderClosed, KnownMonikers.WebFolderOpened),
                ["packages"] = (KnownMonikers.Package, KnownMonikers.Package),
                [".nuget"] = (KnownMonikers.NuGet, KnownMonikers.NuGet),
                ["docs"] = (KnownMonikers.DocumentCollection, KnownMonikers.DocumentCollection),
            };

        // Plain dictionaries: every member asserts the UI thread, so there is nothing to
        // synchronize against.
        private readonly Dictionary<string, (ImageMoniker Closed, ImageMoniker Expanded)> _folderCache =
            new Dictionary<string, (ImageMoniker Closed, ImageMoniker Expanded)>(StringComparer.OrdinalIgnoreCase);

        private readonly Dictionary<string, ImageMoniker> _fileCache =
            new Dictionary<string, ImageMoniker>(StringComparer.OrdinalIgnoreCase);

        private readonly Lazy<IVsImageService2?> _imageService =
            new Lazy<IVsImageService2?>(() => Package.GetGlobalService(typeof(SVsImageService)) as IVsImageService2);

        public static IconProvider Instance { get; } = new IconProvider();

        public ImageMoniker GetIcon(string fullPath, string name, bool isDirectory)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            return isDirectory ? GetFolderIcons(name).Closed : GetFileMoniker(fullPath);
        }

        public ImageMoniker GetExpandedIcon(string fullPath, string name, bool isDirectory)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            return isDirectory ? GetFolderIcons(name).Expanded : GetFileMoniker(fullPath);
        }

        private (ImageMoniker Closed, ImageMoniker Expanded) GetFolderIcons(string folderName)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (_folderCache.TryGetValue(folderName, out (ImageMoniker Closed, ImageMoniker Expanded) cached))
            {
                return cached;
            }

            (ImageMoniker Closed, ImageMoniker Expanded) icons =
                SpecialFolders.TryGetValue(folderName, out (ImageMoniker Closed, ImageMoniker Expanded) special)
                    ? special
                    : DefaultFolderIcons;

            _folderCache[folderName] = icons;
            return icons;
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
                if (_imageService.Value is IVsImageService2 imageService)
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
