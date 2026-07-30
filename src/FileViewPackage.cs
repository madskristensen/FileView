global using Community.VisualStudio.Toolkit;
global using Microsoft.VisualStudio.Shell;
global using System;
global using System.Collections.Generic;
global using System.Linq;
global using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Threading;
using FileView.Services;
using FileView.ToolWindows;

namespace FileView
{
    [PackageRegistration(UseManagedResourcesOnly = true, AllowsBackgroundLoading = true)]
    [InstalledProductRegistration(Vsix.Name, Vsix.Description, Vsix.Version)]
    [ProvideMenuResource("Menus.ctmenu", 1)]
    [ProvideToolWindow(typeof(FileViewToolWindow.Pane), Style = VsDockStyle.Tabbed, Window = WindowGuids.SolutionExplorer)]
    [Guid(PackageGuids.FileViewString)]
    public sealed class FileViewPackage : ToolkitPackage
    {
        protected override async Task InitializeAsync(CancellationToken cancellationToken, IProgress<ServiceProgressData> progress)
        {
            await this.RegisterCommandsAsync();
            this.RegisterToolWindows();

            await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);

            // Only active after the package loads (e.g. user opened File View). No ProvideAutoLoad.
            VS.Events.SolutionEvents.OnAfterOpenSolution += OnAfterOpenSolution;
            VS.Events.SolutionEvents.OnAfterCloseSolution += OnAfterCloseSolution;
        }

        private void OnAfterOpenSolution(Solution? solution)
        {
            // Refresh if the tool window is already open.
            _ = JoinableTaskFactory.RunAsync(() => ReloadFileViewAsync(solution));
        }

        private void OnAfterCloseSolution()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            FileViewControl.PendingRootPath = null;
            FileViewControl.Instance?.Clear();
        }

        internal static async Task ReloadFileViewAsync(Solution? solution = null)
        {
            try
            {
                string? root = await RootPathResolver.ResolveAsync(solution);
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

                // Primary root always loads; .folders.json only adds extras when present.
                FileViewControl.PendingRootPath = root;
                FileViewControl.Instance?.LoadRoot(root);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[FileView] Reload failed: " + ex);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                VS.Events.SolutionEvents.OnAfterOpenSolution -= OnAfterOpenSolution;
                VS.Events.SolutionEvents.OnAfterCloseSolution -= OnAfterCloseSolution;
            }

            base.Dispose(disposing);
        }
    }
}
