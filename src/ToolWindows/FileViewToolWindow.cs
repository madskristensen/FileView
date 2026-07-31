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
            private CancellationTokenSource? _searchCts;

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

                CancelSearch();

                if (Content is FileViewControl control)
                {
                    control.ClearSearch();
                }
            }

            /// <summary>
            /// Cancels the previous search and returns the source owned by the new search. Typing
            /// quickly must abandon in-flight work rather than queue it up.
            /// </summary>
            internal CancellationTokenSource BeginSearch()
            {
                CancelSearch();

                var cts = new CancellationTokenSource();
                _searchCts = cts;
                return cts;
            }

            internal void CompleteSearch(CancellationTokenSource cts)
            {
                if (ReferenceEquals(_searchCts, cts))
                {
                    _searchCts = null;
                }

                cts.Dispose();
            }

            internal void CancelSearch()
            {
                CancellationTokenSource? previous = _searchCts;
                _searchCts = null;

                if (previous is null)
                {
                    return;
                }

                try
                {
                    previous.Cancel();
                }
                catch (Exception ex)
                {
                    ex.LogError();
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
                    "Search files");
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    CancelSearch();

                    if (Content is FileViewControl control)
                    {
                        control.Detach();
                    }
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
                    CancellationTokenSource cts = _pane.BeginSearch();

#pragma warning disable VSSDK007
                    ThreadHelper.JoinableTaskFactory.RunAsync(() => SearchAsync(cts)).FireAndForget();
#pragma warning restore VSSDK007
                }

                private async Task SearchAsync(CancellationTokenSource cts)
                {
                    CancellationToken token = cts.Token;

                    try
                    {
                        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(token);

                        bool matchCase = _pane.MatchCaseOption.Value;
                        string query = SearchQuery.SearchString ?? string.Empty;

                        if (_pane.Content is FileViewControl control)
                        {
                            await control.ApplySearchFilterAsync(query, matchCase, token);
                        }

                        SearchResults = string.IsNullOrWhiteSpace(query) ? 0u : 1u;
                    }
                    catch (OperationCanceledException)
                    {
                        SearchResults = 0;
                    }
                    catch (Exception ex)
                    {
                        await ex.LogAsync();
                        ErrorCode = VSConstants.E_FAIL;
                        SearchResults = 0;
                    }
                    finally
                    {
                        _pane.CompleteSearch(cts);
                        base.OnStartSearch();
                    }
                }

                protected override void OnStopSearch()
                {
                    _pane.CancelSearch();
                    SearchResults = 0;
                }
            }
        }
    }
}
