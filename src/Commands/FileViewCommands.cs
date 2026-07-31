using System.Threading.Tasks;
using FileView.Models;
using FileView.Services;
using FileView.ToolWindows;

namespace FileView
{
    internal static class FileViewCommandHelpers
    {
        public static FileSystemItem? GetTarget()
        {
            FileViewControl? control = FileViewControl.Instance;
            return control?.RightClickedNode ?? control?.SelectedNode;
        }

        public static IReadOnlyList<FileSystemItem> GetTargets()
        {
            return FileViewControl.Instance?.SelectedNodes ?? (IReadOnlyList<FileSystemItem>)Array.Empty<FileSystemItem>();
        }

        public static FileViewControl? Control => FileViewControl.Instance;
    }

    [Command(PackageIds.OpenItemCommand)]
    internal sealed class OpenItemCommand : BaseCommand<OpenItemCommand>
    {
        protected override void BeforeQueryStatus(EventArgs e)
        {
            FileSystemItem? item = FileViewCommandHelpers.GetTarget();
            Command.Visible = item is not null && !item.IsAdditionalRoot;
            Command.Enabled = Command.Visible;
            if (item is not null)
            {
                Command.Text = item.IsDirectory ? "Toggle Expand" : "Open";
            }
        }

        protected override async Task ExecuteAsync(OleMenuCmdEventArgs e)
        {
            IReadOnlyList<FileSystemItem> targets = FileViewCommandHelpers.GetTargets();
            if (targets.Count > 0)
            {
                await FileOperations.OpenAsync(targets);
            }
        }
    }

    [Command(PackageIds.OpenInExplorerCommand)]
    internal sealed class OpenInExplorerCommand : BaseCommand<OpenInExplorerCommand>
    {
        protected override void BeforeQueryStatus(EventArgs e)
        {
            Command.Enabled = FileViewCommandHelpers.GetTarget() is not null;
        }

        protected override Task ExecuteAsync(OleMenuCmdEventArgs e)
        {
            if (FileViewCommandHelpers.GetTarget() is FileSystemItem item)
            {
                FileOperations.OpenInExplorer(item);
            }

            return Task.CompletedTask;
        }
    }

    [Command(PackageIds.OpenInVSCodeCommand)]
    internal sealed class OpenInVSCodeCommand : BaseCommand<OpenInVSCodeCommand>
    {
        protected override void BeforeQueryStatus(EventArgs e)
        {
            Command.Enabled = FileViewCommandHelpers.GetTarget() is not null;
        }

        protected override Task ExecuteAsync(OleMenuCmdEventArgs e)
        {
            if (FileViewCommandHelpers.GetTarget() is FileSystemItem item)
            {
                FileOperations.OpenInVSCode(item);
            }

            return Task.CompletedTask;
        }
    }

    [Command(PackageIds.CopyPathCommand)]
    internal sealed class CopyPathCommand : BaseCommand<CopyPathCommand>
    {
        protected override void BeforeQueryStatus(EventArgs e)
        {
            Command.Enabled = FileViewCommandHelpers.GetTarget() is not null;
        }

        protected override Task ExecuteAsync(OleMenuCmdEventArgs e)
        {
            FileOperations.CopyPath(FileViewCommandHelpers.GetTargets());

            return Task.CompletedTask;
        }
    }

    [Command(PackageIds.CopyRelativePathCommand)]
    internal sealed class CopyRelativePathCommand : BaseCommand<CopyRelativePathCommand>
    {
        protected override void BeforeQueryStatus(EventArgs e)
        {
            Command.Enabled = FileViewCommandHelpers.GetTarget() is not null;
        }

        protected override Task ExecuteAsync(OleMenuCmdEventArgs e)
        {
            FileOperations.CopyRelativePath(
                FileViewCommandHelpers.GetTargets(),
                FileViewCommandHelpers.Control?.RootPath);

            return Task.CompletedTask;
        }
    }

    [Command(PackageIds.DeleteItemCommand)]
    internal sealed class DeleteItemCommand : BaseCommand<DeleteItemCommand>
    {
        protected override void BeforeQueryStatus(EventArgs e)
        {
            Command.Enabled = FileViewCommandHelpers.GetTargets().Any(i => i.Parent is not null && !i.IsRoot);
        }

        protected override async Task ExecuteAsync(OleMenuCmdEventArgs e)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            FileViewCommandHelpers.Control?.DeleteSelection();
        }
    }

    [Command(PackageIds.RefreshCommand)]
    internal sealed class RefreshCommand : BaseCommand<RefreshCommand>
    {
        protected override async Task ExecuteAsync(OleMenuCmdEventArgs e)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            FileViewCommandHelpers.Control?.Refresh();
        }
    }

    [Command(PackageIds.AddFolderCommand)]
    internal sealed class AddFolderCommand : BaseCommand<AddFolderCommand>
    {
        protected override void BeforeQueryStatus(EventArgs e)
        {
            Command.Enabled = !string.IsNullOrEmpty(FileViewCommandHelpers.Control?.RootPath);
        }

        protected override async Task ExecuteAsync(OleMenuCmdEventArgs e)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            FileViewCommandHelpers.Control?.AddFolder();
        }
    }

    [Command(PackageIds.CollapseAllCommand)]
    internal sealed class CollapseAllCommand : BaseCommand<CollapseAllCommand>
    {
        protected override void BeforeQueryStatus(EventArgs e)
        {
            Command.Enabled = FileViewCommandHelpers.Control is { HasItems: true };
        }

        protected override async Task ExecuteAsync(OleMenuCmdEventArgs e)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            FileViewCommandHelpers.Control?.CollapseAll();
        }
    }

    [Command(PackageIds.ShowAllFilesCommand)]
    internal sealed class ShowAllFilesCommand : BaseCommand<ShowAllFilesCommand>
    {
        protected override void BeforeQueryStatus(EventArgs e)
        {
            FileViewControl? control = FileViewCommandHelpers.Control;
            Command.Enabled = control is { HasItems: true };
            Command.Checked = control?.ShowAllFiles == true;
        }

        protected override async Task ExecuteAsync(OleMenuCmdEventArgs e)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            FileViewCommandHelpers.Control?.ToggleShowAllFiles();
        }
    }

    [Command(PackageIds.RemoveFolderCommand)]
    internal sealed class RemoveFolderCommand : BaseCommand<RemoveFolderCommand>
    {
        protected override void BeforeQueryStatus(EventArgs e)
        {
            FileSystemItem? item = FileViewCommandHelpers.GetTarget();
            Command.Enabled = item is { IsAdditionalRoot: true };
        }

        protected override Task ExecuteAsync(OleMenuCmdEventArgs e)
        {
            if (FileViewCommandHelpers.GetTarget() is FileSystemItem item)
            {
                FileViewCommandHelpers.Control?.RemoveAdditionalRoot(item);
            }

            return Task.CompletedTask;
        }
    }

    [Command(PackageIds.NewFileCommand)]
    internal sealed class NewFileCommand : BaseCommand<NewFileCommand>
    {
        protected override void BeforeQueryStatus(EventArgs e)
        {
            Command.Enabled = FileViewCommandHelpers.Control?.TargetFolder is not null;
        }

        protected override async Task ExecuteAsync(OleMenuCmdEventArgs e)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            FileViewCommandHelpers.Control?.CreateNewItem(isDirectory: false);
        }
    }

    [Command(PackageIds.NewFolderCommand)]
    internal sealed class NewFolderCommand : BaseCommand<NewFolderCommand>
    {
        protected override void BeforeQueryStatus(EventArgs e)
        {
            Command.Enabled = FileViewCommandHelpers.Control?.TargetFolder is not null;
        }

        protected override async Task ExecuteAsync(OleMenuCmdEventArgs e)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            FileViewCommandHelpers.Control?.CreateNewItem(isDirectory: true);
        }
    }

    [Command(PackageIds.RenameCommand)]
    internal sealed class RenameCommand : BaseCommand<RenameCommand>
    {
        protected override void BeforeQueryStatus(EventArgs e)
        {
            Command.Enabled = FileViewCommandHelpers.Control is { CanRename: true };
        }

        protected override async Task ExecuteAsync(OleMenuCmdEventArgs e)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            FileViewCommandHelpers.Control?.BeginRename();
        }
    }

    [Command(PackageIds.CutCommand)]
    internal sealed class CutCommand : BaseCommand<CutCommand>
    {
        protected override void BeforeQueryStatus(EventArgs e)
        {
            Command.Enabled = FileViewCommandHelpers.GetTargets().Any(i => !i.IsRoot);
        }

        protected override async Task ExecuteAsync(OleMenuCmdEventArgs e)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            FileViewCommandHelpers.Control?.CutToClipboard();
        }
    }

    [Command(PackageIds.CopyCommand)]
    internal sealed class CopyCommand : BaseCommand<CopyCommand>
    {
        protected override void BeforeQueryStatus(EventArgs e)
        {
            Command.Enabled = FileViewCommandHelpers.GetTargets().Any(i => !i.IsRoot);
        }

        protected override async Task ExecuteAsync(OleMenuCmdEventArgs e)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            FileViewCommandHelpers.Control?.CopyToClipboard();
        }
    }

    [Command(PackageIds.PasteCommand)]
    internal sealed class PasteCommand : BaseCommand<PasteCommand>
    {
        protected override void BeforeQueryStatus(EventArgs e)
        {
            Command.Enabled = FileViewCommandHelpers.Control is { CanPaste: true };
        }

        protected override async Task ExecuteAsync(OleMenuCmdEventArgs e)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            FileViewCommandHelpers.Control?.PasteFromClipboard();
        }
    }
}
