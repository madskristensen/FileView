using System.Collections.Concurrent;
using System.Collections.Generic;
using FileView.Models;
using Microsoft.VisualStudio.Imaging;
using Microsoft.VisualStudio.Imaging.Interop;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace FileView.Services
{
    internal static class IconProvider
    {
        private static readonly ConcurrentDictionary<string, ImageMoniker> FolderMonikerCache =
            new ConcurrentDictionary<string, ImageMoniker>(StringComparer.OrdinalIgnoreCase);

        private static readonly ConcurrentDictionary<string, ImageMoniker> FileMonikerCache =
            new ConcurrentDictionary<string, ImageMoniker>(StringComparer.OrdinalIgnoreCase);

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

        public static ImageMoniker GetMoniker(FileSystemItem item)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            return item.IsDirectory ? GetFolderMoniker(item.Name) : GetFileMoniker(item.FullPath);
        }

        public static ImageMoniker GetFolderMoniker(string folderName)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (FolderMonikerCache.TryGetValue(folderName, out ImageMoniker cached))
            {
                return cached;
            }

            ImageMoniker moniker = SpecialFolders.TryGetValue(folderName, out ImageMoniker special)
                ? special
                : KnownMonikers.FolderClosed;

            FolderMonikerCache[folderName] = moniker;
            return moniker;
        }

        public static ImageMoniker GetFileMoniker(string filePath)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            string extension = System.IO.Path.GetExtension(filePath);
            string cacheKey = string.IsNullOrEmpty(extension) ? ".__noext" : extension;

            if (FileMonikerCache.TryGetValue(cacheKey, out ImageMoniker cached))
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
            catch
            {
                moniker = KnownMonikers.Document;
            }

            FileMonikerCache[cacheKey] = moniker;
            return moniker;
        }
    }
}

