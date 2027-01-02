using FluentBrowser.Pages;

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Windows.Storage;
using WinUI3Localizer;

namespace FluentBrowser;

public sealed partial class MainWindow
{
    private sealed class BrowserTab
    {
        public TabViewItem TabItem { get; }
        private FrameworkElement _content = null!;
        public FrameworkElement Content
        {
            get => _content;
            set
            {
                if (ReferenceEquals(_content, value))
                    return;

                var previous = _content;
                _content = value;
                if (previous is PdfViewer viewer)
                    viewer.Dispose();
            }
        }
        public WebView2? WebView { get; set; }
        public Page? ErrorPage { get; set; }

        public TextBlock Title { get; }
        public ProgressRing ProgressRing { get; }
        public Button AudioButton { get; }
        public Image Favicon { get; }
        public bool IsClosed { get; set; }
        public bool IsClosePending { get; set; }
        public CoreWebView2DevToolsProtocolEventReceiver? FrameNavigatedReceiver { get; set; }
        public bool IsPdfDocument { get; set; }
        public int PdfFrameVersion { get; set; }
        public int PdfNavigationVersion { get; set; }
        public bool PdfLoadStarted { get; set; }
        public bool PdfNavigationPending { get; set; }
        public bool PdfResponseIsPdf { get; set; }
        public CoreWebView2WebResourceResponseView? PdfResponse { get; set; }
#if DEBUG
        public string DebugContentType { get; set; } = "...";
#endif
        public TaskCompletionSource<bool>? PendingCloseNavigationCanceled { get; set; }
        public bool IsInitializing { get; set; } = true;
        public bool WasDiscarded { get; set; }
        public DateTime LastDeactivatedUtc { get; set; } = DateTime.UtcNow;
        public string LastKnownUrl { get; set; } = string.Empty;
        public string? AddressBarDraft { get; set; }
        public bool AddressBarFocused { get; set; }
        public int AddressBarSelectionStart { get; set; }
        public int AddressBarSelectionLength { get; set; }
        public bool AddressBarSelectionSaved { get; set; }
        public FrameworkElement? HistoryPage { get; set; }
        public string? HistoryPageUri { get; set; }
        public TabFindState Find { get; } = new();

        public Dictionary<string, FrameworkElement> InternalPages { get; } =
            new(StringComparer.OrdinalIgnoreCase);

        public List<NavigationHistoryEntry> NavigationHistory { get; } = [];
        public int NavigationHistoryIndex { get; set; } = -1;
        public int? WebViewNavigationHistoryStartIndex { get; set; }
        public int NavigationHistorySyncVersion { get; set; }
        public int? PendingHistoryNavigationIndex { get; set; }
        public int? PendingHistoryNavigationPreviousIndex { get; set; }
        public ulong? PendingNavigationId { get; set; }
        public byte? PendingNavigationEntryId { get; set; }
        public int PendingNavigationPreviousIndex { get; set; } = -1;
        public bool PendingNavigationCreatedEntry { get; set; }
        public NavigationHistoryEntry[]? PendingDiscardedForwardEntries { get; set; }
        public int ExtensionTabId { get; }

        public BrowserTab(
            int extensionTabId,
            TabViewItem tabItem,
            FrameworkElement content,
            TextBlock title,
            ProgressRing progressRing,
            Button audioButton,
            Image favicon,
            WebView2? webView = null)
        {
            ExtensionTabId = extensionTabId;
            TabItem = tabItem;
            Content = content;
            AddressBarFocused = content is StartPage;
            Title = title;
            ProgressRing = progressRing;
            AudioButton = audioButton;
            Favicon = favicon;
            WebView = webView;
        }
    }

    private abstract record TabNavigationSnapshot;

    private const int MaxNavigationHistoryEntries = 256;

    private sealed record NavigationHistoryEntry(
        byte Id,
        string Uri,
        string Title)
    {
        public long? WebViewHistoryEntryId { get; init; }
    }

    private sealed record WebTabSnapshot(string Url) : TabNavigationSnapshot;

    private sealed record InternalPageTabSnapshot(string Url) : TabNavigationSnapshot;

    private sealed record ClosedTab(
        TabNavigationSnapshot Navigation,
        NavigationHistoryEntry[] NavigationHistory,
        int NavigationHistoryIndex,
        int Index);

    private bool IsDisplayedWebView(WebView2 webView) =>
        SelectedTab is BrowserTab tab &&
        ReferenceEquals(tab.WebView, webView) &&
        ReferenceEquals(tab.Content, webView);

    private static bool IsInternalPageDisplayed(BrowserTab tab) =>
        tab.HistoryPage is not null &&
        ReferenceEquals(tab.Content, tab.HistoryPage);

    private const int MaxClosedTabs = 25;

    private readonly Stack<ClosedTab> _closedTabs = [];
    private readonly Queue<TabViewItem> _pendingTabCloses = [];
    private bool _processingTabCloses;

    private bool _compactTabWidth;

    private void PushClosedTab(ClosedTab closedTab)
    {
        _closedTabs.Push(closedTab);

        if (_closedTabs.Count <= MaxClosedTabs)
            return;

        ClosedTab[] keep = [.. _closedTabs.Take(MaxClosedTabs).Reverse()];

        _closedTabs.Clear();

        foreach (ClosedTab entry in keep)
            _closedTabs.Push(entry);
    }

    private void TabView_AddButtonClick(TabView sender, object args)
    {
        var tab = CreatePageTab(typeof(StartPage));

        AddNewTab(tab, true);
    }

    private void TabView_TabCloseRequested(
        TabView sender,
        TabViewTabCloseRequestedEventArgs args) =>
        CloseTab(args.Tab);

    private void CloseTab(TabViewItem tab)
    {
        if (tab.Tag is not BrowserTab browserTab)
        {
            Debug.WriteLine("closing untracked tab");
            MainTabView.TabItems.Remove(tab);
            return;
        }

        if (browserTab.IsClosed || browserTab.IsClosePending)
            return;

        browserTab.IsClosePending = true;
        _pendingTabCloses.Enqueue(tab);

        if (!_processingTabCloses)
            _ = ProcessPendingTabClosesAsync();
    }

    private async Task ProcessPendingTabClosesAsync()
    {
        if (_processingTabCloses)
            return;

        _processingTabCloses = true;

        try
        {
            while (_pendingTabCloses.Count > 0)
            {
                TabViewItem tab = _pendingTabCloses.Dequeue();
                await CloseTabAsync(tab);
            }
        }
        finally
        {
            _processingTabCloses = false;

            if (_pendingTabCloses.Count > 0)
                _ = ProcessPendingTabClosesAsync();
        }
    }

    private async Task CloseTabAsync(TabViewItem tab)
    {
        if (tab.Tag is not BrowserTab browserTab ||
            browserTab.IsClosed)
        {
            return;
        }

        TabNavigationSnapshot? snapshot =
            CaptureNavigationSnapshot(browserTab);

        if (browserTab.WebView?.CoreWebView2 is not { } core)
        {
            FinalizeCloseTab(tab, browserTab, snapshot);
            return;
        }

        var beforeUnloadCanceled = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        browserTab.PendingCloseNavigationCanceled = beforeUnloadCanceled;

        var contentLoading =
            new TaskCompletionSource<CoreWebView2ContentLoadingEventArgs>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var navigationCompleted =
            new TaskCompletionSource<CoreWebView2NavigationCompletedEventArgs>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        ulong? closeNavigationId = null;

        // I'M ALBERT EINSTEIN
        void OnNavigationStarting(
            object sender,
            CoreWebView2NavigationStartingEventArgs args)
        {
            if (string.Equals(
                    args.Uri,
                    "about:blank",
                    StringComparison.OrdinalIgnoreCase))
            {
                closeNavigationId = args.NavigationId;
            }
        }

        void OnContentLoading(
            object sender,
            CoreWebView2ContentLoadingEventArgs args)
        {
            if (closeNavigationId == args.NavigationId)
                contentLoading.TrySetResult(args);
        }

        void OnNavigationCompleted(
            object sender,
            CoreWebView2NavigationCompletedEventArgs args)
        {
            if (closeNavigationId == args.NavigationId)
                navigationCompleted.TrySetResult(args);
        }

        core.NavigationStarting += OnNavigationStarting;
        core.ContentLoading += OnContentLoading;
        core.NavigationCompleted += OnNavigationCompleted;

        try
        {
            Debug.WriteLine(
                $"requesting closure of host tab {browserTab.ExtensionTabId}");

            core.Navigate("about:blank");

            Task outcome = await Task.WhenAny(
                contentLoading.Task,
                navigationCompleted.Task,
                beforeUnloadCanceled.Task);

            if (outcome == beforeUnloadCanceled.Task)
            {
                Debug.WriteLine(
                    $"tab close canceled by user for host tab " +
                    $"{browserTab.ExtensionTabId}");

                return;
            }

            if (outcome == navigationCompleted.Task)
            {
                CoreWebView2NavigationCompletedEventArgs result =
                    await navigationCompleted.Task;

                if (!result.IsSuccess)
                {
                    Debug.WriteLine(
                        $"tab close navigation failed for host tab " +
                        $"{browserTab.ExtensionTabId}");

                    return;
                }
            }
            else
            {
                CoreWebView2ContentLoadingEventArgs result =
                    await contentLoading.Task;

                if (result.IsErrorPage)
                {
                    CoreWebView2NavigationCompletedEventArgs completedResult =
                        await navigationCompleted.Task;

                    if (!completedResult.IsSuccess)
                    {
                        Debug.WriteLine(
                            $"tab close navigation failed for host tab " +
                            $"{browserTab.ExtensionTabId}");

                        return;
                    }
                }
            }

            if (!browserTab.IsClosed)
                FinalizeCloseTab(tab, browserTab, snapshot);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(
                $"failed to close host tab {browserTab.ExtensionTabId}: {ex}");
        }
        finally
        {
            core.NavigationStarting -= OnNavigationStarting;
            core.ContentLoading -= OnContentLoading;
            core.NavigationCompleted -= OnNavigationCompleted;

            if (ReferenceEquals(
                    browserTab.PendingCloseNavigationCanceled,
                    beforeUnloadCanceled))
            {
                browserTab.PendingCloseNavigationCanceled = null;
            }

            if (!browserTab.IsClosed)
                browserTab.IsClosePending = false;
        }
    }

    private void FinalizeCloseTab(
        TabViewItem tab,
        BrowserTab browserTab,
        TabNavigationSnapshot? snapshot)
    {
        Debug.WriteLine(
            $"closing host tab {browserTab.ExtensionTabId}; " +
            $"has web view: {browserTab.WebView is not null}.");

        browserTab.IsClosed = true;
        browserTab.IsClosePending = false;
        browserTab.PdfResponse = null;
        if (browserTab.Content is PdfViewer pdfViewer)
            pdfViewer.Dispose();

        if (ReferenceEquals(_addressBarFocusTab, browserTab))
            _addressBarFocusTab = null;

        if (snapshot is not null)
        {
            PushClosedTab(new ClosedTab(
                snapshot,
                [.. browserTab.NavigationHistory],
                browserTab.NavigationHistoryIndex,
                MainTabView.TabItems.IndexOf(tab)));
        }

        if (IsPresentedTabContent(browserTab.Content) ||
            IsPresentedTabContent(browserTab.ErrorPage))
        {
            PresentTabContent(null);
        }

        bool hadWebView = browserTab.WebView is WebView2;

        if (browserTab.WebView is WebView2 webView)
        {
            CleanupWebViewTracking(webView);

            browserTab.WebView = null;
            RemoveWebViewFromTabHost(webView);
            webView.Tag = null;
            webView.Close();
        }

        foreach (IDisposable page in browserTab.InternalPages.Values
             .OfType<IDisposable>()
             .Distinct())
        {
            page.Dispose();
        }

        if (browserTab.InternalPages.Count == 0 &&
            !hadWebView &&
            browserTab.Content is IDisposable disposable &&
            !ReferenceEquals(browserTab.Content, browserTab.HistoryPage))
        {
            disposable.Dispose();
        }

        _extensionTabMap.Remove(browserTab.ExtensionTabId);
        _browserTabs.Remove(tab);
        MainTabView.TabItems.Remove(tab);

        browserTab.Content = new Grid();
        browserTab.HistoryPage = null;
        browserTab.HistoryPageUri = null;
        browserTab.ErrorPage = null;
        browserTab.InternalPages.Clear();
        browserTab.NavigationHistory.Clear();

        tab.Tag = null;
        tab.Header = null;

        if (MainTabView.Resources["TabContextMenu"] is MenuFlyout menu &&
            menu.Items
                .OfType<MenuFlyoutItem>()
                .FirstOrDefault(item => item.Tag as string == "reopen")
                is MenuFlyoutItem reopenItem)
        {
            reopenItem.IsEnabled = _closedTabs.Count > 0;
        }

        if (MainTabView.TabItems.Count == 0)
            CloseBrowserWindow();
    }

    private void MainTabView_SelectionChanged(
        object sender, SelectionChangedEventArgs e)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        OnTabSelectionChanged(sender, e);
        System.Diagnostics.Debug.WriteLine(
            $"HANDLER {timer.ElapsedMilliseconds} ms");
    }

    private void OnTabSelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (_addressBarFocusTab is BrowserTab previousFocusTab &&
            !ReferenceEquals(previousFocusTab, SelectedTab))
        {
            SaveAddressBarSelection(previousFocusTab);
        }

        SyncFindPanelWithSelectedTab();

        int selectionVersion = ++_addressBarTabSelectionVersion;

        ++_addressBarFocusVersion;

        _addressBarBlurCancellation?.Cancel();
        _addressBarBlurCancellation = null;

        _addressBarSuppressLostFocus = true;

        foreach (TabViewItem removedTab in e.RemovedItems.OfType<TabViewItem>())
        {
            if (removedTab.Tag is not BrowserTab previousTab ||
                ReferenceEquals(SelectedTab, previousTab))
            {
                continue;
            }

            previousTab.LastDeactivatedUtc = DateTime.UtcNow;

            if (previousTab.WebView is not WebView2 previousWebView)
                continue;

            previousWebView.Visibility = Visibility.Collapsed;
            _ = UpdateBackgroundTabMemoryAsync(previousTab);
        }

        UpdateTabTitles();

        RefreshNavigationHistoryFlyouts();

        if (SelectedTab is not BrowserTab tab)
        {
            QueueAddressBarTabSwitchCompletion(selectionVersion);
            return;
        }

        if (tab.WasDiscarded)
            RestoreDiscardedTab(tab);

        bool restoreAddressBarDraft =
            tab.AddressBarFocused &&
            (tab.AddressBarDraft is not null || tab.Content is StartPage);

        if (restoreAddressBarDraft)
            SetAddressBarTextWithoutSavingSelection(tab.AddressBarDraft ?? string.Empty);

        if (tab.WebView is WebView2 webView)
        {
            if (webView.CoreWebView2 is { } resumeCore)
            {
                if (resumeCore.IsSuspended)
                    resumeCore.Resume();

                SetTabMemoryTarget(resumeCore, low: false);
            }

            webView.Visibility = tab.ErrorPage is null && ReferenceEquals(tab.Content, webView)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        PresentTabContent(tab.ErrorPage ?? tab.Content);

        if (!restoreAddressBarDraft)
            MoveFocusAwayFromAddressBar(tab);

        if (ZoomTeachingTip.IsOpen)
            ZoomTeachingTip.IsOpen = false;

        if (tab.WebView is WebView2 selectedWebView)
        {
            if (ReferenceEquals(tab.Content, tab.HistoryPage) &&
                tab.HistoryPage is not null)
            {
                if (!restoreAddressBarDraft)
                {
                    if (tab.Content is StartPage)
                        ClearAddressBarForStartPage();
                    else if (tab.HistoryPageUri is string internalUri &&
                             Uri.TryCreate(internalUri, UriKind.Absolute, out Uri? uri))
                        UpdateAddressBar(uri, force: true);
                }

                LoadingProgressBar.Visibility = Visibility.Collapsed;
                UpdateAudioButton();

                UpdateNavigationButtons();
                UpdateZoomControls(100);
                RestoreDefaultToolbarBackground();
            }
            else
            {
                if (!restoreAddressBarDraft)
                    UpdateAddressBar(selectedWebView, force: true);

                UpdateLoadingUI(selectedWebView);
                UpdateAudioButton();
                UpdateNavigationButtons();
                UpdateZoomControls(GetSelectedZoomPercentage());

                _ = RefreshFingerprintingProtectionAsync(tab);

                if (tab.ErrorPage is null && ReferenceEquals(tab.Content, selectedWebView) &&
                    selectedWebView.CoreWebView2 is { } core)
                {
                    _ = UpdateThemeColorFromPageAsync(
                        selectedWebView,
                        core);
                }
                else
                {
                    RestoreDefaultToolbarBackground();
                }

                if (tab.ErrorPage is null && !restoreAddressBarDraft)
                {
                    _ = DispatcherQueue.TryEnqueue(() =>
                    {
                        if (selectionVersion == _addressBarTabSelectionVersion &&
                            ReferenceEquals(SelectedTab, tab) &&
                            ReferenceEquals(tab.WebView, selectedWebView) &&
                            !tab.AddressBarFocused &&
                            !IsAddressBarTextBoxFocused() &&
                            tab.ErrorPage is null &&
                            !ReferenceEquals(tab.Content, tab.HistoryPage))
                        {
                            selectedWebView.Focus(FocusState.Programmatic);
                        }
                    });
                }
            }
        }
        else
        {
            UpdateZoomControls(100);

            if (restoreAddressBarDraft)
            {
                UpdateNavigationButtons();
            }
            else if (ReferenceEquals(tab.Content, tab.HistoryPage) &&
                     tab.HistoryPage is not null &&
                     tab.HistoryPage is not StartPage &&
                     tab.HistoryPageUri is string internalUri &&
                     Uri.TryCreate(internalUri, UriKind.Absolute, out Uri? uri))
            {
                UpdateAddressBar(uri, force: true);
                UpdateNavigationButtons();
            }
            else
            {
                ClearAddressBarForStartPage();
                BackButton.IsEnabled = false;
                ForwardButton.IsEnabled = false;
            }

            LoadingProgressBar.Visibility = Visibility.Collapsed;
            UpdateAudioButton();
            RestoreDefaultToolbarBackground();
        }

        if (restoreAddressBarDraft)
        {
            ++_addressBarAnimationVersion;

            _addressBarFocused = true;
            _addressBarAnimating = false;

            QueueAddressBarFocusRestore(tab, selectionVersion);
        }
        else
        {
            _addressBarFocusTab = null;

            ++_addressBarAnimationVersion;
            _addressBarFocused = false;
            _addressBarAnimating = false;
            ResetAddressBarTextTranslation(false);
            UpdateUnfocusedTranslation();

            QueueAddressBarTabSwitchCompletion(selectionVersion);
        }
    }

    private void MoveFocusAwayFromAddressBar(BrowserTab tab)
    {
        if (!IsAddressBarTextBoxFocused())
            return;

        bool movedFocus =
            tab.ErrorPage is null &&
            tab.WebView is WebView2 webView &&
            ReferenceEquals(tab.Content, webView) &&
            webView.Focus(FocusState.Programmatic);

        if (!movedFocus &&
            !MainTabView.Focus(FocusState.Programmatic))
        {
            tab.TabItem.Focus(FocusState.Programmatic);
        }
    }

    private void QueueAddressBarFocusRestore(
        BrowserTab tab,
        int selectionVersion)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (selectionVersion != _addressBarTabSelectionVersion)
                return;

            if (!ReferenceEquals(SelectedTab, tab) ||
                !tab.AddressBarFocused)
            {
                _addressBarSuppressLostFocus = false;
                return;
            }

            bool hadSavedSelection = tab.AddressBarSelectionSaved;
            int savedStart = tab.AddressBarSelectionStart;
            int savedLength = tab.AddressBarSelectionLength;
            string? draftAtRestore = tab.AddressBarDraft;

            void ApplySavedSelection()
            {
                tab.AddressBarSelectionStart = savedStart;
                tab.AddressBarSelectionLength = savedLength;
                tab.AddressBarSelectionSaved = hadSavedSelection;

                RestoreAddressBarSelection(
                    tab,
                    tab.AddressBarDraft?.Length ?? 0,
                    tab.Content is StartPage ? 0 : AddressBar.Text.Length);
            }

            BeginAddressBarProgrammaticUpdate();

            SetAddressBarTextWithoutSavingSelection(
                GetAddressBarFocusedText(tab));

            FocusAddressBarOnRequest();
            _addressBarFocusTab = tab;
            tab.AddressBarFocused = true;

            FindAddressBarTextHost();
            ResetAddressBarTextTranslation(true);

            ApplySavedSelection();

            DispatcherQueue.TryEnqueue(() =>
            {
                if (selectionVersion != _addressBarTabSelectionVersion)
                    return;

                if (ReferenceEquals(SelectedTab, tab) &&
                    tab.AddressBarFocused &&
                    IsAddressBarTextBoxFocused() &&
                    ReferenceEquals(tab.AddressBarDraft, draftAtRestore))
                {
                    BeginAddressBarProgrammaticUpdate();
                    ApplySavedSelection();
                }

                _addressBarSuppressLostFocus = false;
            });
        });
    }

    private void QueueAddressBarTabSwitchCompletion(int selectionVersion)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (selectionVersion == _addressBarTabSelectionVersion)
                _addressBarSuppressLostFocus = false;
        });
    }

    private TabViewItem CreateNewTab(
        string url,
        bool initializeNavigation = true)
    {
        var tab = new TabViewItem
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };

        var header = CreateTabHeader(
            out var title,
            out var progressRing,
            out var audioButton,
            out var favicon);

        tab.Header = header;

        var webView = new WebView2();

        int extensionTabId = _nextExtensionTabId++;

        var browserTab = new BrowserTab(
            extensionTabId,
            tab,
            webView,
            title,
            progressRing,
            audioButton,
            favicon,
            webView);

        tab.Tag = browserTab;
        browserTab.LastKnownUrl = url;

        _browserTabs[tab] = browserTab;
        ApplyTabTitle(browserTab);
        _extensionTabMap[extensionTabId] = browserTab;

        webView.Tag = browserTab;

        ConfigureTabAudioButton(browserTab);

        ConfigureWebView(
            browserTab,
            webView,
            title,
            progressRing,
            audioButton,
            favicon,
            url,
            initializeNavigation);

        return tab;
    }

    private TabViewItem CreateDiscardedTab(string url, string? title = null)
    {
        var tab = new TabViewItem
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };

        var header = CreateTabHeader(
            out var titleBlock,
            out var progressRing,
            out var audioButton,
            out var favicon);

        titleBlock.Text = !string.IsNullOrWhiteSpace(title)
            ? title
            : Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
                ? uri.Host
                : url;

        progressRing.IsActive = false;
        progressRing.Visibility = Visibility.Collapsed;
        audioButton.Visibility = Visibility.Collapsed;

        tab.Header = header;

        var browserTab = new BrowserTab(
            _nextExtensionTabId++,
            tab,
            new Grid(),
            titleBlock,
            progressRing,
            audioButton,
            favicon)
        {
            LastKnownUrl = url,
            WasDiscarded = true,
            IsInitializing = false
        };

        tab.Tag = browserTab;

        _browserTabs[tab] = browserTab;
        ApplyTabTitle(browserTab);
        _extensionTabMap[browserTab.ExtensionTabId] = browserTab;

        ConfigureTabAudioButton(browserTab);

        return tab;
    }

    private void RestoreDiscardedTab(BrowserTab tab)
    {
        if (!tab.WasDiscarded ||
            string.IsNullOrWhiteSpace(tab.LastKnownUrl))
        {
            return;
        }

        string url = tab.LastKnownUrl;
        var webView = new WebView2();

        if (tab.NavigationHistoryIndex >= 0 &&
            tab.NavigationHistoryIndex < tab.NavigationHistory.Count)
        {
            tab.PendingHistoryNavigationIndex = tab.NavigationHistoryIndex;
            tab.PendingHistoryNavigationPreviousIndex = tab.NavigationHistoryIndex;
        }

        tab.Content = webView;
        tab.WebView = webView;
        tab.ErrorPage = null;
        tab.WasDiscarded = false;
        tab.IsInitializing = true;

        webView.Tag = tab;

        ConfigureWebView(
            tab,
            webView,
            tab.Title,
            tab.ProgressRing,
            tab.AudioButton,
            tab.Favicon,
            url);

        Debug.WriteLine(
            $"restoring discarded tab {tab.ExtensionTabId}: {url}");
    }

    private void AddNewTab(
        TabViewItem tab,
        bool autoSelect,
        bool forceAfterCurrent = false)
    {
        ApplyTitleTabWidthLimits(tab);
        string position =
            ApplicationData.Current.LocalSettings.Values["NewTabPosition"] as string
            ?? "AfterCurrent";

        var timer = System.Diagnostics.Stopwatch.StartNew();

        if ((forceAfterCurrent || position == "AfterCurrent") &&
            MainTabView.SelectedItem is TabViewItem currentTab &&
            MainTabView.TabItems.IndexOf(currentTab) is int index and >= 0)
        {
            MainTabView.TabItems.Insert(index + 1, tab);
        }
        else
        {
            MainTabView.TabItems.Add(tab);
        }

        long insertMs = timer.ElapsedMilliseconds;

        if (autoSelect)
            MainTabView.SelectedItem = tab;

        System.Diagnostics.Debug.WriteLine(
            $"TAB insert={insertMs} ms, select={timer.ElapsedMilliseconds - insertMs} ms");
    }

    private void AddNewTabAtIndex(
        TabViewItem tab,
        bool autoSelect,
        int index)
    {
        ApplyTitleTabWidthLimits(tab);
        index = Math.Clamp(index, 0, MainTabView.TabItems.Count);

        MainTabView.TabItems.Insert(index, tab);

        if (autoSelect)
            MainTabView.SelectedItem = tab;
    }

    private void ApplyTabTitle(BrowserTab tab)
    {
        tab.Title.Visibility =
            !_compactTabWidth || ReferenceEquals(SelectedTab, tab)
                ? Visibility.Visible
                : Visibility.Collapsed;
    }

    private void UpdateTabTitles()
    {
        foreach (BrowserTab tab in _browserTabs.Values)
            ApplyTabTitle(tab);
    }

    private static Grid CreateTabHeader(
        out TextBlock title,
        out ProgressRing progressRing,
        out Button audioButton,
        out Image favicon)
    {
        var grid = new Grid();

        grid.ColumnDefinitions.Add(new ColumnDefinition
        {
            Width = new GridLength(16)
        });

        grid.ColumnDefinitions.Add(new ColumnDefinition
        {
            Width = new GridLength(8)
        });

        grid.ColumnDefinitions.Add(new ColumnDefinition
        {
            Width = new GridLength(1, GridUnitType.Star)
        });

        grid.ColumnDefinitions.Add(new ColumnDefinition
        {
            Width = GridLength.Auto
        });

        var iconGrid = new Grid
        {
            Width = 16,
            Height = 16
        };

        favicon = new Image
        {
            Width = 16,
            Height = 16,
            Visibility = Visibility.Collapsed
        };

        progressRing = new ProgressRing
        {
            Width = 16,
            Height = 16,
            IsActive = true
        };

        iconGrid.Children.Add(favicon);
        iconGrid.Children.Add(progressRing);

        title = new TextBlock
        {
            Text = "New Tab",
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        audioButton = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(4, 0, 0, 0),
            Style = (Style)Application.Current.Resources["TabButtonStyle"],
            Content = new FontIcon
            {
                Glyph = "\uE767",
                FontSize = 12
            },
            IsHitTestVisible = true
        };

        SetAudioButtonForeground(audioButton, muted: false);

        Grid.SetColumn(iconGrid, 0);
        Grid.SetColumn(title, 2);
        Grid.SetColumn(audioButton, 3);

        grid.Children.Add(iconGrid);
        grid.Children.Add(title);
        grid.Children.Add(audioButton);

        return grid;
    }

    private TabViewItem CreatePageTab(Type pageType)
    {
        if (!typeof(Page).IsAssignableFrom(pageType) ||
            pageType.IsAbstract)
        {
            throw new ArgumentException(
                "The specified type must be a non-abstract Page.",
                nameof(pageType));
        }

        var tab = new TabViewItem
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };

        var header = CreateTabHeader(
            out var title,
            out var progressRing,
            out var audioButton,
            out var favicon);

        title.Text = pageType switch
        {
            var t when t == typeof(SettingsPage) => LocalizerExtensions.GetLocalizedString("SettingsTitle"),
            var t when t == typeof(StartPage) => LocalizerExtensions.GetLocalizedString("StartTitle"),
            _ => pageType.Name.EndsWith("Page", StringComparison.Ordinal)
                ? pageType.Name[..^4]
                : pageType.Name
        };

        progressRing.Visibility = Visibility.Collapsed;
        audioButton.Visibility = Visibility.Collapsed;
        favicon.Visibility = Visibility.Collapsed;

        var icon = new FontIcon
        {
            Glyph = pageType switch
            {
                var t when t == typeof(StartPage) => "\uE734",
                var t when t == typeof(PageSelector) => "\uF196",
                _ => "\uE713" // settings
            },
            FontSize = 16
        };

        if (header.Children[0] is Grid iconGrid)
            iconGrid.Children.Add(icon);

        tab.Header = header;

        Page page = CreatePageInstance(pageType);

        var browserTab = new BrowserTab(
            _nextExtensionTabId++,
            tab,
            page,
            title,
            progressRing,
            audioButton,
            favicon);

        string? internalUri = GetInternalPageUri(page);

        if ((page is StartPage or SettingsPage) &&
            internalUri is not null)
        {
            browserTab.HistoryPage = page;
            browserTab.HistoryPageUri = internalUri;
            browserTab.InternalPages[internalUri] = page;
            RecordInternalNavigationHistoryEntry(
                browserTab,
                internalUri,
                pageType);
        }

        tab.Tag = browserTab;
        _browserTabs[tab] = browserTab;
        ApplyTabTitle(browserTab);

        ConfigureTabAudioButton(browserTab);

        return tab;
    }

    private static TabNavigationSnapshot? CaptureNavigationSnapshot(
        BrowserTab tab)
    {
        if (IsInternalPageDisplayed(tab) && tab.HistoryPageUri is string internalUri)
            return new InternalPageTabSnapshot(internalUri);

        if (tab.NavigationHistoryIndex >= 0 &&
            tab.NavigationHistoryIndex < tab.NavigationHistory.Count)
        {
            string currentUri = tab.NavigationHistory[tab.NavigationHistoryIndex].Uri;

            if (Uri.TryCreate(currentUri, UriKind.Absolute, out Uri? uri) &&
                TryGetInternalPageType(uri, out _))
            {
                return new InternalPageTabSnapshot(currentUri);
            }

            return new WebTabSnapshot(currentUri);
        }

        if (tab.Content is StartPage or SettingsPage &&
            GetInternalPageUri(tab.Content) is string pageUri)
        {
            return new InternalPageTabSnapshot(pageUri);
        }

        string url = tab.WebView?.Source?.AbsoluteUri ?? tab.LastKnownUrl;
        return string.IsNullOrWhiteSpace(url)
            ? null
            : new WebTabSnapshot(url);
    }

    private static void RestoreNavigationHistory(
        BrowserTab tab,
        IReadOnlyList<NavigationHistoryEntry>? entries,
        int currentIndex,
        string fallbackUri)
    {
        tab.NavigationHistory.Clear();

        if (entries is not null && entries.Count > 0)
            tab.NavigationHistory.AddRange(entries);

        if (tab.NavigationHistory.Count > MaxNavigationHistoryEntries)
        {
            int removeCount =
                tab.NavigationHistory.Count - MaxNavigationHistoryEntries;

            tab.NavigationHistory.RemoveRange(0, removeCount);
            currentIndex -= removeCount;
        }

        if (tab.NavigationHistory.Count == 0)
        {
            string title = fallbackUri;

            if (Uri.TryCreate(fallbackUri, UriKind.Absolute, out Uri? uri) &&
                TryGetInternalPageType(uri, out Type? pageType) &&
                pageType is not null)
            {
                title = LocalizerExtensions.GetLocalizedString(
                    pageType == typeof(SettingsPage) ? "SettingsTitle" : "StartTitle");
            }

            tab.NavigationHistory.Add(new NavigationHistoryEntry(
                0,
                fallbackUri,
                title));
            currentIndex = 0;
        }

        tab.NavigationHistoryIndex = Math.Clamp(
            currentIndex,
            0,
            tab.NavigationHistory.Count - 1);
    }

    private TabViewItem CreateTabFromSnapshot(
        TabNavigationSnapshot snapshot,
        IReadOnlyList<NavigationHistoryEntry>? navigationHistory = null,
        int navigationHistoryIndex = -1)
    {
        string currentUri = snapshot switch
        {
            WebTabSnapshot webTab => webTab.Url,
            InternalPageTabSnapshot internalPage => internalPage.Url,
            _ => string.Empty
        };

        if (snapshot is InternalPageTabSnapshot &&
            Uri.TryCreate(currentUri, UriKind.Absolute, out Uri? internalUri) &&
            TryGetInternalPageType(internalUri, out Type? pageType) &&
            pageType is not null)
        {
            TabViewItem internalTab = CreatePageTab(pageType);
            BrowserTab internalBrowserTab = (BrowserTab)internalTab.Tag;

            RestoreNavigationHistory(
                internalBrowserTab,
                navigationHistory,
                navigationHistoryIndex,
                currentUri);

            string selectedUri =
                internalBrowserTab.NavigationHistory[internalBrowserTab.NavigationHistoryIndex].Uri;

            if (Uri.TryCreate(selectedUri, UriKind.Absolute, out Uri? selectedInternalUri) &&
                TryGetInternalPageType(selectedInternalUri, out _))
            {
                ShowInternalHistoryEntry(internalBrowserTab, selectedUri);
            }
            else
            {
                CreateWebViewForHistoryEntry(
                    internalBrowserTab,
                    internalBrowserTab.NavigationHistoryIndex,
                    selectedUri);
            }

            return internalTab;
        }

        TabViewItem tab = CreateNewTab(currentUri, initializeNavigation: false);
        BrowserTab browserTab = (BrowserTab)tab.Tag;

        RestoreNavigationHistory(
            browserTab,
            navigationHistory,
            navigationHistoryIndex,
            currentUri);

        browserTab.PendingHistoryNavigationIndex = browserTab.NavigationHistoryIndex;
        browserTab.PendingHistoryNavigationPreviousIndex = browserTab.NavigationHistoryIndex;

        if (browserTab.WebView is WebView2 webView)
        {
            _ = InitializeWebViewAsync(
                webView,
                new Uri(browserTab.NavigationHistory[browserTab.NavigationHistoryIndex].Uri));
        }

        return tab;
    }

    private Page CreatePageInstance(Type pageType)
    {
        Page? page;

        if (pageType == typeof(StartPage))
        {
            var startPage = new StartPage(Favorites);
            startPage.FavoriteSelected += StartPage_FavoriteSelected;
            startPage.FavoriteFolderFlyoutOpening += flyout =>
                FavoriteFolderFlyout_Opening(flyout, EventArgs.Empty);
            startPage.FavoriteEditRequested += EditFavorite_Click;
            startPage.FavoriteRemoveRequested += RemoveFavorite_Click;
            page = startPage;
        }
        else
        {
            page = Activator.CreateInstance(pageType) as Page;
        }

        if (page is null)
        {
            throw new InvalidOperationException(
                $"Could not create an instance of {pageType.FullName}.");
        }

        if (page is SettingsPage settingsPage)
            ConfigureSettingsPage(settingsPage);

        return page;
    }

    private void StartPage_FavoriteSelected(FavoriteWebsite favorite)
    {
        if (SelectedTab is not BrowserTab tab ||
            !Uri.TryCreate(favorite.Url, UriKind.Absolute, out Uri? uri))
        {
            return;
        }

        Navigate(tab, uri);
    }

    private void ConfigureSettingsPage(SettingsPage settingsPage)
    {
        settingsPage.FullWebAddressChanged += (_, _) =>
        {
            if (SelectedWebView is WebView2 webView)
                UpdateAddressBar(webView);
        };

        settingsPage.SearchSuggestionsChanged += (_, _) =>
        {
            if (!AreSearchSuggestionsEnabled())
            {
                CancelSuggestionRequest();
                ClearSuggestions(AddressBar.InnerAutoSuggestBox);
                _suggestionTargets.Clear();
                _suggestionTrainingIds.Clear();
                _selectedSuggestionTarget = null;
                _suggestionWasChosen = false;
            }
        };

        settingsPage.FingerprintingProtectionChanged += async (_, _) =>
        {
            await ApplyFingerprintingProtectionAsync();
        };

        settingsPage.TrackingPreventionChanged += (_, _) =>
        {
            ApplyTrackingPrevention();
        };

        settingsPage.SearchEngineChanged += (_, _) =>
        {
            CancelSuggestionRequest();
            ClearSuggestions(AddressBar.InnerAutoSuggestBox);
            _suggestionTargets.Clear();
            _suggestionTrainingIds.Clear();
            _selectedSuggestionTarget = null;
            _suggestionWasChosen = false;
        };
    }


    private async Task LoadSettingsPageExtensionsAsync(SettingsPage settingsPage)
    {
        if (settingsPage.IsDisposed)
            return;

        try
        {
            CoreWebView2Profile profile = await GetBrowserProfileAsync();

            if (settingsPage.IsDisposed)
                return;

            await settingsPage.LoadExtensionsAsync(profile);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to load Settings page extensions: {ex}");
        }
    }

    private async Task<TabViewItem> ShowPageAsync(Type pageType)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var tab = CreatePageTab(pageType);
        long createMs = timer.ElapsedMilliseconds;

        AddNewTab(tab, true);
        System.Diagnostics.Debug.WriteLine(
            $"TIMING create={createMs} ms, add={timer.ElapsedMilliseconds - createMs} ms");

        if (tab.Tag is BrowserTab browserTab &&
            browserTab.Content is SettingsPage settingsPage)
        {
            await LoadSettingsPageExtensionsAsync(settingsPage);
        }

        return tab;
    }

    private async void SettingsButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        _ = ShowPageAsync(typeof(SettingsPage));
    }

    private async void ShowPageSelector_Click(
        object sender,
        RoutedEventArgs e)
    {
        _ = ShowPageAsync(typeof(PageSelector));
    }

    private void TabContextMenu_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem item ||
            item.Tag is not string action ||
            MainTabView.Resources["TabContextMenu"] is not MenuFlyout menu)
        {
            return;
        }

        if (action == "reopen")
        {
            ReopenClosedTab();
            return;
        }

        if (menu.Target is not TabViewItem tab)
            return;

        switch (action)
        {
            case "refresh":
                if (tab.Tag is BrowserTab browserTab &&
                    browserTab.WebView is WebView2 webView)
                {
                    webView.Reload();
                }
                else if (tab.Tag is BrowserTab { WasDiscarded: true })
                {
                    MainTabView.SelectedItem = tab;
                }
                break;

            case "hibernate":
                if (tab.Tag is BrowserTab hibernateTab)
                    DiscardTab(hibernateTab, "tab menu");
                break;

            case "hibernateOthers":
                if (tab.Tag is BrowserTab keepTab)
                    DiscardAllExcept(keepTab, "tab menu");
                break;

            case "duplicate":
                if (tab.Tag is BrowserTab duplicateTab)
                    DuplicateTab(duplicateTab);
                break;

            case "close":
                CloseTab(tab);
                break;
            case "closeForce":
                FinalizeCloseTab(tab, _browserTabs[tab], null);
                break;

            case "closeOther":
                CloseOtherTabs(tab);
                break;

            case "closeRight":
                CloseTabsToRight(tab);
                break;
        }
    }

    private void TabContextMenu_Opening(
        object sender,
        object e)
    {
        if (sender is not MenuFlyout menu)
            return;

        MenuFlyoutItem? reopenItem = menu.Items
            .OfType<MenuFlyoutItem>()
            .FirstOrDefault(item => item.Tag as string == "reopen");

        if (reopenItem is not null)
            reopenItem.IsEnabled = _closedTabs.Count > 0;
    }

    private void ReopenClosedTab()
    {
        if (_closedTabs.Count == 0)
            return;

        ClosedTab closedTab = _closedTabs.Pop();

        var tab = CreateTabFromSnapshot(
            closedTab.Navigation,
            closedTab.NavigationHistory,
            closedTab.NavigationHistoryIndex);

        int index = Math.Clamp(
            closedTab.Index,
            0,
            MainTabView.TabItems.Count);

        MainTabView.TabItems.Insert(index, tab);
        MainTabView.SelectedItem = tab;

        if (MainTabView.Resources["TabContextMenu"] is MenuFlyout menu &&
            menu.Items
                .OfType<MenuFlyoutItem>()
                .FirstOrDefault(item => item.Tag as string == "reopen")
                is MenuFlyoutItem reopenItem)
        {
            reopenItem.IsEnabled = _closedTabs.Count > 0;
        }
    }

    private void CloseOtherTabs(TabViewItem selectedTab)
    {
        MainTabView.SelectedItem = selectedTab;

        foreach (var tab in MainTabView.TabItems
                     .OfType<TabViewItem>()
                     .Where(tab => !ReferenceEquals(tab, selectedTab))
                     .ToList())
        {
            CloseTab(tab);
        }

        MainTabView.SelectedItem = selectedTab;
    }

    private void CloseTabsToRight(TabViewItem selectedTab)
    {
        int index = MainTabView.TabItems.IndexOf(selectedTab);

        if (index < 0)
            return;

        MainTabView.SelectedItem = selectedTab;

        foreach (var tab in MainTabView.TabItems
                     .OfType<TabViewItem>()
                     .Skip(index + 1)
                     .ToList())
        {
            CloseTab(tab);
        }

        MainTabView.SelectedItem = selectedTab;
    }

    private void NewTabMenuItem_Click(
        object sender,
        RoutedEventArgs e) =>
        AddNewTab(CreatePageTab(typeof(StartPage)), true);

    private void DuplicateTabMenuItem_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (SelectedTab is BrowserTab tab)
            DuplicateTab(tab);
    }

    private void DuplicateTab(BrowserTab source)
    {
        if (CaptureNavigationSnapshot(source) is not { } snapshot)
            return;

        AddNewTab(
            CreateTabFromSnapshot(
                snapshot,
                source.NavigationHistory,
                source.NavigationHistoryIndex),
            true);
    }
}
