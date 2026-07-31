using Microsoft.VisualStudio.Imaging.Interop;

namespace FileView.Services
{
    /// <summary>
    /// Supplies collapsed and expanded icons for tree nodes. The tree model depends on this
    /// abstraction rather than on <see cref="IconProvider"/> directly so it stays free of
    /// Visual Studio services.
    /// </summary>
    internal interface IIconResolver
    {
        ImageMoniker GetIcon(string fullPath, string name, bool isDirectory);

        ImageMoniker GetExpandedIcon(string fullPath, string name, bool isDirectory);
    }
}
