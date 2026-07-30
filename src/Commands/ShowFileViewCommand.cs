using System.Threading.Tasks;
using FileView.ToolWindows;

namespace FileView
{
    [Command(PackageIds.ShowFileViewCommand)]
    internal sealed class ShowFileViewCommand : BaseCommand<ShowFileViewCommand>
    {
        protected override async Task ExecuteAsync(OleMenuCmdEventArgs e)
        {
            await FileViewToolWindow.ShowAsync();
            // Window may already exist from a previous show — re-resolve open solution root.
            await FileViewPackage.ReloadFileViewAsync();
        }
    }
}
