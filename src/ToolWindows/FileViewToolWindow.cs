using System.ComponentModel.Design;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Community.VisualStudio.Toolkit;
using FileView.Services;
using Microsoft.Internal.VisualStudio.PlatformUI;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Imaging;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace FileView.ToolWindows
{
    public class FileViewToolWindow : BaseToolWindow<FileViewToolWindow>
    {
        public override string GetTitle(int toolWindowId) => "File View";

        public override Type PaneType => typeof(Pane);

                public override async Task<FrameworkElement> CreateAsync(int toolWindowId, CancellationToken cancellationToken)
        {
            // Detect currently open solution here — no autoload / solution-open event required.
            string? root = await RootPathResolver.ResolveAsync();

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);

            var control = new FileViewControl();
            control.Attach();
            control.LoadRoot(root);
            return control;
        }

        [Guid("b7e2c4a1-8f3d-4e6a-9c1b-2d5f7a8e9b0c")]
        internal class Pane : ToolWindowPane
        {
            private WindowSearchBooleanOption? _matchCaseOption;
            private IVsEnumWindowSearchOptions? _optionsEnum;

            public Pane()
            {
                BitmapImageMoniker = KnownMonikers.FolderOpened;
                ToolBar = new CommandID(PackageGuids.FileView, PackageIds.FileViewToolbar);
                ToolBarLocation = (int)VSTWT_LOCATION.VSTWT_TOP;
            }

            public override bool SearchEnabled => true;

            public WindowSearchBooleanOption MatchCaseOption =>
                _matchCaseOption ??= new WindowSearchBooleanOption("Match case", "Match case", false);

            public override IVsEnumWindowSearchOptions SearchOptionsEnum
            {
                get
                {
                    if (_optionsEnum is null)
                    {
                        var list = new List<IVsWindowSearchOption> { MatchCaseOption };
                        _optionsEnum = new WindowSearchOptionEnumerator(list);
                    }

                    return _optionsEnum;
                }
            }

            public override IVsSearchTask CreateSearch(
                uint dwCookie,
                IVsSearchQuery pSearchQuery,
                IVsSearchCallback pSearchCallback)
            {
                if (pSearchQuery is null || pSearchCallback is null)
                {
                    return null!;
                }

                return new FileViewSearchTask(dwCookie, pSearchQuery, pSearchCallback, this);
            }

            public override void ClearSearch()
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                if (Content is FileViewControl control)
                {
                    control.ClearSearch();
                }
            }

            public override void ProvideSearchSettings(IVsUIDataSource pSearchSettings)
            {
                Utilities.SetValue(
                    pSearchSettings,
                    SearchSettingsDataSource.SearchStartTypeProperty.Name,
                    (uint)VSSEARCHSTARTTYPE.SST_INSTANT);

                Utilities.SetValue(
                    pSearchSettings,
                    SearchSettingsDataSource.SearchProgressTypeProperty.Name,
                    (uint)VSSEARCHPROGRESSTYPE.SPT_INDETERMINATE);

                Utilities.SetValue(
                    pSearchSettings,
                    SearchSettingsDataSource.SearchWatermarkProperty.Name,
                    "Search File View");
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing && Content is FileViewControl control)
                {
                    control.Detach();
                }

                base.Dispose(disposing);
            }

            private sealed class FileViewSearchTask : VsSearchTask
            {
                private readonly Pane _pane;

                public FileViewSearchTask(
                    uint dwCookie,
                    IVsSearchQuery pSearchQuery,
                    IVsSearchCallback pSearchCallback,
                    Pane pane)
                    : base(dwCookie, pSearchQuery, pSearchCallback)
                {
                    _pane = pane;
                }

                protected override void OnStartSearch()
                {
                    ErrorCode = VSConstants.S_OK;
                    string query = SearchQuery.SearchString ?? string.Empty;

                    try
                    {
                        bool matchCase = _pane.MatchCaseOption.Value;

                        ThreadHelper.JoinableTaskFactory.Run(async () =>
                        {
                            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                            if (_pane.Content is FileViewControl control)
                            {
                                control.ApplySearchFilter(query, matchCase);
                            }
                        });

                        SearchResults = string.IsNullOrWhiteSpace(query) ? 0u : 1u;
                    }
                    catch
                    {
                        ErrorCode = VSConstants.E_FAIL;
                        SearchResults = 0;
                    }

                    base.OnStartSearch();
                }

                protected override void OnStopSearch()
                {
                    SearchResults = 0;
                }
            }
        }
    }
}
