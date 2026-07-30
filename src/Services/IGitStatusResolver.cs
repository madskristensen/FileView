using FileView.Models;

namespace FileView.Services
{
    /// <summary>
    /// Supplies source control state for tree nodes. The tree model depends on this abstraction
    /// rather than on <see cref="GitStatusService"/> directly so the model stays testable.
    /// </summary>
    internal interface IGitStatusResolver
    {
        GitStatus GetStatus(string fullPath, bool isDirectory);
    }
}
