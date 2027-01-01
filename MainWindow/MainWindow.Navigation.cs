using FluentBrowser.Pages;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using WinUI3Localizer;

namespace FluentBrowser;

public sealed partial class MainWindow
{
    private readonly Dictionary<WebView2, DownloadNavigation>
        _downloadNavigations = [];

    private sealed class DownloadNavigation(ulong navigationId)
    {
        public ulong NavigationId { get; } = navigationId;

        public bool DownloadStarted { get; set; }
    }

    private void BackButton_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedTab is not BrowserTab tab)
            return;

        if (tab.WebView is WebView2 webView &&
            (ReferenceEquals(tab.Content, webView) || tab.Content is FluentBrowser.Pages.PdfViewer) &&
            webView.CoreWebView2 is { CanGoBack: true } core)
        {
            core.GoBack();
            webView.Focus(FocusState.Programmatic);
            return;
        }

        NavigateToHistoryIndex(tab, tab.NavigationHistoryIndex - 1);
    }

    private void BackButton_ContextRequested(UIElement sender, ContextRequestedEventArgs e)
    {
        e.Handled = true;

        if (sender is FrameworkElement button &&
            button.Resources["BackButtonFlyout"] is MenuFlyout flyout)
        {
            RefreshNavigationHistoryFlyouts();
            flyout.ShowAt(button, new FlyoutShowOptions
            {
                Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft
            });
        }
    }

    private void BackButton_ContextCanceled(UIElement sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement button &&
            button.Resources["BackButtonFlyout"] is MenuFlyout flyout)
        {
            flyout.Hide();
        }
    }

    private void ForwardButton_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedTab is not BrowserTab tab)
            return;

        if (tab.WebView is WebView2 webView &&
            (ReferenceEquals(tab.Content, webView) || tab.Content is FluentBrowser.Pages.PdfViewer) &&
            webView.CoreWebView2 is { CanGoForward: true } core)
        {
            core.GoForward();
            webView.Focus(FocusState.Programmatic);
            return;
        }

        NavigateToHistoryIndex(tab, tab.NavigationHistoryIndex + 1);
    }

    private void ForwardButton_ContextRequested(UIElement sender, ContextRequestedEventArgs e)
    {
        e.Handled = true;

        if (sender is FrameworkElement button &&
            button.Resources["ForwardButtonFlyout"] is MenuFlyout flyout)
        {
            RefreshNavigationHistoryFlyouts();
            flyout.ShowAt(button, new FlyoutShowOptions
            {
                Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft
            });
        }
    }

    private void ForwardButton_ContextCanceled(UIElement sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement button &&
            button.Resources["ForwardButtonFlyout"] is MenuFlyout flyout)
        {
            flyout.Hide();
        }
    }

    private void RefreshButton_Click(object sender, RoutedEventArgs e) =>
        SelectedWebView?.Reload();

    private void Navigate(BrowserTab tab, Uri uri)
    {
        tab.PendingHistoryNavigationIndex = null;
        tab.PendingHistoryNavigationPreviousIndex = null;

        if (TryGetInternalPageType(uri, out Type? pageType))
        {
            NavigateToInternalPage(tab, pageType);
            return;
        }

        if (tab.HistoryPage is not null &&
            ReferenceEquals(tab.Content, tab.HistoryPage))
        {
            if (tab.WebView is WebView2)
                ReplaceRetainedInternalPageWebView(tab, uri);
            else
                ConvertInternalTabToWeb(tab, uri);

            return;
        }

        if (tab.WebView is not WebView2 webView)
        {
            ConvertInternalTabToWeb(tab, uri);
            return;
        }

        if (webView.CoreWebView2 is { } core)
            core.Navigate(uri.AbsoluteUri);
        else
            webView.Source = uri;

        webView.Focus(FocusState.Programmatic);
    }

    private static bool IsInternalPageUri(Uri uri) =>
        TryGetInternalPageType(uri, out _);

    private static bool TryGetInternalPageType(Uri uri, out Type? pageType)
    {
        pageType = null;

        if (!string.Equals(
                uri.Scheme,
                "fluentbrowser",
                StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (string.Equals(
                uri.Host,
                "settings",
                StringComparison.OrdinalIgnoreCase))
        {
            pageType = typeof(SettingsPage);
            return true;
        }

        if (string.Equals(
                uri.Host,
                "start",
                StringComparison.OrdinalIgnoreCase))
        {
            pageType = typeof(StartPage);
            return true;
        }

        return false;
    }

    private static string? GetInternalPageUri(FrameworkElement page) => page switch
    {
        SettingsPage => "fluentbrowser://settings",
        StartPage => "fluentbrowser://start",
        _ => null
    };

    private void NavigateToInternalPage(BrowserTab tab, Type? pageType)
    {
        if (pageType is null)
            return;

        string targetUri = pageType == typeof(SettingsPage)
            ? "fluentbrowser://settings"
            : "fluentbrowser://start";

        if (tab.HistoryPage is not null &&
            ReferenceEquals(tab.Content, tab.HistoryPage) &&
            string.Equals(
                tab.HistoryPageUri,
                targetUri,
                StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (tab.HistoryPage is null &&
            tab.Content is not WebView2 &&
            tab.Content is IDisposable disposable)
        {
            disposable.Dispose();
        }

        bool createdPage = false;

        if (!tab.InternalPages.TryGetValue(
                targetUri,
                out FrameworkElement? page))
        {
            page = CreatePageInstance(pageType);
            tab.InternalPages[targetUri] = page;
            createdPage = true;
        }

        RecordInternalNavigationHistoryEntry(tab, targetUri, pageType);

        tab.HistoryPage = page;
        tab.HistoryPageUri = targetUri;
        tab.PendingHistoryNavigationIndex = null;
        tab.PendingHistoryNavigationPreviousIndex = null;
        tab.ErrorPage = null;
        tab.Content = page;

        if (createdPage && page is StartPage)
        {
            tab.AddressBarFocused = true;
            tab.AddressBarSelectionStart = 0;
            tab.AddressBarSelectionLength = 0;
            tab.AddressBarSelectionSaved = false;
        }

        if (createdPage && page is SettingsPage settingsPage)
            _ = LoadSettingsPageExtensionsAsync(settingsPage);

        PresentInternalPage(tab);
    }

    private void RecordInternalNavigationHistoryEntry(
        BrowserTab tab,
        string uri,
        Type pageType)
    {
        string title = LocalizerExtensions.GetLocalizedString(
            pageType == typeof(SettingsPage) ? "SettingsTitle" : "StartTitle");
        AppendNavigationHistoryEntry(
            tab, uri, title);
        RefreshNavigationHistoryFlyouts();
    }

    private void PresentInternalPage(BrowserTab tab)
    {
        if (tab.HistoryPage is not FrameworkElement page)
            return;

        if (tab.WebView is WebView2 webView)
        {
            if (webView.Source is Uri currentUri && IsHttpUri(currentUri))
                tab.LastKnownUrl = currentUri.AbsoluteUri;

            CleanupWebViewTracking(webView);
            RemoveWebViewFromTabHost(webView);
            webView.Tag = null;
            webView.Close();
            tab.WebView = null;
        }

        tab.Content = page;
        tab.ErrorPage = null;
        SuppressFindForCustomPage(tab);
        ApplyInternalPageTabHeader(tab, page);

        if (!ReferenceEquals(SelectedTab, tab))
            return;

        PresentTabContent(page);

        if (page is StartPage)
        {
            ClearAddressBarForStartPage();

            if (tab.AddressBarFocused)
            {
                QueueAddressBarFocusRestore(
                    tab,
                    _addressBarTabSelectionVersion);
            }
        }
        else if (tab.HistoryPageUri is string internalUri &&
                 Uri.TryCreate(internalUri, UriKind.Absolute, out Uri? uri))
        {
            UpdateAddressBar(uri, force: true);
        }

        LoadingProgressBar.Visibility = Visibility.Collapsed;
        UpdateAudioButton();
        UpdateNavigationButtons();
        UpdateZoomControls(100);
        RestoreDefaultToolbarBackground();
    }

    private void ShowInternalHistoryEntry(
        BrowserTab tab,
        string targetUri)
    {
        if (!Uri.TryCreate(
                targetUri,
                UriKind.Absolute,
                out Uri? uri) ||
            !TryGetInternalPageType(uri, out Type? pageType) ||
            pageType is null)
        {
            return;
        }

        bool createdPage = false;

        if (!tab.InternalPages.TryGetValue(
                uri.AbsoluteUri,
                out FrameworkElement? page))
        {
            page = CreatePageInstance(pageType);
            tab.InternalPages[uri.AbsoluteUri] = page;
            createdPage = true;
        }

        tab.HistoryPage = page;
        tab.HistoryPageUri = uri.AbsoluteUri;
        tab.Content = page;
        tab.ErrorPage = null;

        if (createdPage && page is StartPage)
        {
            tab.AddressBarFocused = true;
            tab.AddressBarSelectionStart = 0;
            tab.AddressBarSelectionLength = 0;
            tab.AddressBarSelectionSaved = false;
        }

        if (createdPage && page is SettingsPage settingsPage)
            _ = LoadSettingsPageExtensionsAsync(settingsPage);

        PresentInternalPage(tab);
    }

    private void ApplyInternalPageTabHeader(BrowserTab tab, FrameworkElement page)
    {
        tab.Title.Text = page switch
        {
            SettingsPage => LocalizerExtensions.GetLocalizedString("SettingsTitle"),
            StartPage => LocalizerExtensions.GetLocalizedString("StartTitle"),
            _ => page.GetType().Name
        };

        tab.ProgressRing.IsActive = false;
        tab.ProgressRing.Visibility = Visibility.Collapsed;
        tab.AudioButton.Visibility = Visibility.Collapsed;
        tab.Favicon.Source = null;
        tab.Favicon.Visibility = Visibility.Collapsed;

        if (tab.TabItem.Header is Grid header &&
            header.Children.Count > 0 &&
            header.Children[0] is Grid iconGrid)
        {
            var icons = iconGrid.Children.OfType<FontIcon>();

            FontIcon? pageIcon = icons.FirstOrDefault(
                icon => icon.Glyph is not ("\uE774" or "\uE8A5"))
                ?? icons.FirstOrDefault();

            if (pageIcon is null)
            {
                pageIcon = new FontIcon { FontSize = 16 };
                iconGrid.Children.Add(pageIcon);
            }

            pageIcon.Glyph = page switch
            {
                StartPage => "\uE734",
                SettingsPage => "\uE713",
                _ => "\uE713"
            };

            foreach (var icon in iconGrid.Children.OfType<FontIcon>())
            {
                icon.Visibility = ReferenceEquals(icon, pageIcon)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
        }
    }

    public void OpenNewTab(
        string url,
        bool autoSelect = true,
        int? insertIndex = null)
    {
        var tab = CreateNewTab(url);

        if (insertIndex is int index)
            AddNewTabAtIndex(tab, autoSelect, index);
        else
            AddNewTab(tab, autoSelect);
    }

    private void UpdateNavigationButtons()
    {
        if (SelectedTab is BrowserTab tab &&
            tab.NavigationHistory.Count > 0 &&
            tab.NavigationHistoryIndex >= 0 &&
            tab.NavigationHistoryIndex < tab.NavigationHistory.Count)
        {
            BackButton.IsEnabled = tab.NavigationHistoryIndex > 0;
            ForwardButton.IsEnabled =
                tab.NavigationHistoryIndex < tab.NavigationHistory.Count - 1;
            return;
        }

        BackButton.IsEnabled = SelectedWebView?.CanGoBack == true;
        ForwardButton.IsEnabled = SelectedWebView?.CanGoForward == true;
    }

    private void UpdateLoadingUI(WebView2 webView)
    {
        if (!IsDisplayedWebView(webView))
        {
            HideLoadingProgress();
            VisualStateManager.GoToState(
                RefreshButton,
                "NotLoading",
                false);
            return;
        }

        bool loading = _loadingWebViews.Contains(webView);

        if (webView.Tag is BrowserTab tab &&
            ReferenceEquals(tab.WebView, webView) &&
            !IsInternalPageDisplayed(tab))
        {
            tab.ProgressRing.IsActive = loading;
            tab.ProgressRing.Visibility = loading
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        bool shouldShowProgress = loading ||
            (_loadProgressTrackers.TryGetValue(
                webView,
                out var tracker) &&
             tracker.ShouldShowProgress);

        if (shouldShowProgress)
            ShowLoadingProgress(webView);
        else
            HideLoadingProgress();

        VisualStateManager.GoToState(
            RefreshButton,
            loading ? "Loading" : "NotLoading",
            false);
    }

    private void UpdateLoadingState(
        WebView2 webView,
        bool isLoading)
    {
        if (!IsDisplayedWebView(webView))
            return;

        if (isLoading)
            ShowLoadingProgress(webView);
        else
            HideLoadingProgress();

        VisualStateManager.GoToState(
            RefreshButton,
            isLoading ? "Loading" : "NotLoading",
            true);
    }

    private void RegisterNavigationEvents(
        BrowserTab tab,
        WebView2 webView,
        TextBlock title,
        ProgressRing progressRing,
        Image favicon)
    {
        webView.NavigationStarting += (_, args) =>
        {
            if (tab.IsClosePending)
                return;

            Debug.WriteLine(
                $"Tab {tab.ExtensionTabId} navigation starting: {args.Uri}");

            ResetPdfViewer(tab, webView);
            RecordNavigationStarting(tab, args);
            tab.LastKnownUrl = args.Uri;
            tab.IsInitializing = false;

            _navigationUris[webView] = args.Uri;
            _downloadNavigations[webView] = new DownloadNavigation(
                args.NavigationId);

            if (_certificateErrorDecisions.Remove(
                    webView,
                    out TaskCompletionSource<bool>? decision))
            {
                decision.TrySetResult(false);
            }

            tab.ErrorPage = null;

            if (IsDisplayedWebView(webView))
                PresentTabContent(tab.Content);

            _loadingWebViews.Add(webView);
            BeginLoadingProgress(webView);

            if (IsDisplayedWebView(webView) &&
                Uri.TryCreate(
                    args.Uri,
                    UriKind.Absolute,
                    out Uri? uri))
            {
                UpdateAddressBar(uri);
            }

            if (!ReferenceEquals(tab.Content, tab.HistoryPage))
            {
                favicon.Source = null;
                favicon.Visibility = Visibility.Collapsed;

                UpdateDefaultFavicon(tab, false);

                progressRing.IsActive = true;
                progressRing.Visibility = Visibility.Visible;
            }

            UpdateLoadingState(webView, true);
        };

        webView.NavigationCompleted += async (_, args) =>
        {
            try
            {
                if (tab.IsClosed ||
                    tab.IsClosePending ||
                    !ReferenceEquals(tab.WebView, webView))
                {
                    return;
                }

                if (!IsTrackedNavigation(webView, args.NavigationId))
                    return;

                CompletePdfNavigation(tab, webView, args.IsSuccess);

                bool isPotentialDownload =
                    !args.IsSuccess &&
                    args.WebErrorStatus ==
                        CoreWebView2WebErrorStatus.ConnectionAborted;

                if (!isPotentialDownload)
                {
                    CompleteNavigationHistoryEntry(
                        tab,
                        webView.CoreWebView2,
                        args.NavigationId,
                        args.IsSuccess,
                        args.WebErrorStatus,
                        discardEntry: false);
                }

                _loadingWebViews.Remove(webView);

                CompleteLoadingProgress(
                    webView,
                    !args.IsSuccess && !isPotentialDownload);

                progressRing.IsActive = false;
                progressRing.Visibility = Visibility.Collapsed;

                if (!args.IsSuccess)
                {
                    if (args.WebErrorStatus ==
                        CoreWebView2WebErrorStatus.OperationCanceled)
                    {
                        tab.ErrorPage = null;
                    }
                    else if (isPotentialDownload)
                    {
                        await Task.Delay(500);

                        if (tab.IsClosed ||
                            !ReferenceEquals(tab.WebView, webView))
                        {
                            return;
                        }

                        if (!IsTrackedNavigation(
                                webView,
                                args.NavigationId))
                        {
                            return;
                        }

                        bool isDownload = IsDownloadNavigation(
                            webView,
                            args.NavigationId);

                        CompleteNavigationHistoryEntry(
                            tab,
                            webView.CoreWebView2,
                            args.NavigationId,
                            args.IsSuccess,
                            args.WebErrorStatus,
                            discardEntry: isDownload);

                        if (isDownload)
                        {
                            tab.ErrorPage = null;
                        }
                        else if (args.HttpStatusCode == 0)
                        {
                            CompleteLoadingProgress(
                                webView,
                                hasError: true);

                            ShowNavigationErrorPage(
                                tab,
                                webView,
                                args.WebErrorStatus);
                        }

                        RemoveDownloadNavigation(
                            webView,
                            args.NavigationId);
                    }
                    else if (args.HttpStatusCode == 0)
                    {
                        ShowNavigationErrorPage(
                            tab,
                            webView,
                            args.WebErrorStatus);

                        RemoveDownloadNavigation(
                            webView,
                            args.NavigationId);
                    }
                }
                else if (webView.CoreWebView2 is { } core)
                {
                    RemoveDownloadNavigation(
                        webView,
                        args.NavigationId);

                    _tabMediaPlayback.Remove(core);
                    CancelTabAudio(webView);
                    UpdateTabAudioButton(tab.AudioButton, core);
                    UpdateAudioButton();

                    tab.ErrorPage = null;

                    bool isDisplayed = IsDisplayedWebView(webView);

                    webView.Visibility = isDisplayed
                        ? Visibility.Visible
                        : Visibility.Collapsed;

                    if (isDisplayed)
                        PresentTabContent(tab.Content);

                    if (!string.IsNullOrWhiteSpace(core.Source))
                        tab.LastKnownUrl = core.Source;

                    if (!ReferenceEquals(tab.Content, tab.HistoryPage))
                        tab.Title.Text = core.DocumentTitle;

                    if (string.IsNullOrWhiteSpace(core.FaviconUri))
                    {
                        favicon.Source = null;
                        favicon.Visibility = Visibility.Collapsed;

                        UpdateDefaultFavicon(tab, true);
                    }
                    else
                    {
                        try
                        {
                            await UpdateFaviconAsync(tab);
                        }
                        catch (TaskCanceledException)
                        {
                            Debug.WriteLine(
                                $"Favicon update canceled for tab " +
                                $"{tab.ExtensionTabId}.");
                        }
                        catch (Exception ex)
                        {
                            Debug.WriteLine(
                                $"Favicon update failed for tab " +
                                $"{tab.ExtensionTabId}: {ex}");
                        }
                    }

                    if (isDisplayed)
                    {
                        try
                        {
                            await UpdateThemeColorFromPageAsync(
                                webView,
                                core);
                        }
                        catch (TaskCanceledException)
                        {
                            Debug.WriteLine(
                                $"Theme color update canceled for tab " +
                                $"{tab.ExtensionTabId}.");
                        }
                        catch (Exception ex)
                        {
                            Debug.WriteLine(
                                $"Theme color update failed for tab " +
                                $"{tab.ExtensionTabId}: {ex}");
                        }
                    }
                }

                if (tab.IsClosed ||
                    !ReferenceEquals(tab.WebView, webView))
                {
                    return;
                }

                if (!IsDisplayedWebView(webView))
                {
                    await UpdateBackgroundTabMemoryAsync(tab);
                    return;
                }

                VisualStateManager.GoToState(
                    RefreshButton,
                    "NotLoading",
                    true);

                UpdateNavigationButtons();
                UpdateAddressBar(webView);

                if (args.IsSuccess &&
                    !IsCustomPageDisplayed(tab) &&
                    tab.Find.IsPanelVisible &&
                    FindPanel.Visibility == Visibility.Visible &&
                    !string.IsNullOrEmpty(tab.Find.Term))
                {
                    await StartOrUpdateFindAsync(tab);
                }
            }
            catch (TaskCanceledException)
            {
                Debug.WriteLine(
                    $"NavigationCompleted task canceled for tab " +
                    $"{tab.ExtensionTabId}.");
            }
            catch (Exception ex)
            {
                Debug.WriteLine(
                    $"NavigationCompleted failed for tab " +
                    $"{tab.ExtensionTabId}: {ex}");
            }
        };
    }

    private void RecordNavigationStarting(
        BrowserTab tab,
        CoreWebView2NavigationStartingEventArgs args)
    {
        if (args.IsRedirected)
        {
            if (tab.PendingNavigationId == args.NavigationId &&
                tab.PendingNavigationEntryId is byte redirectedEntryId)
            {
                int redirectedIndex = tab.NavigationHistory.FindIndex(
                    entry => entry.Id == redirectedEntryId);

                if (redirectedIndex >= 0)
                {
                    NavigationHistoryEntry entry =
                        tab.NavigationHistory[redirectedIndex];
                    tab.NavigationHistory[redirectedIndex] = entry with
                    {
                        Uri = args.Uri
                    };
                }
            }

            RefreshNavigationHistoryFlyouts();
            return;
        }

        int previousIndex = tab.NavigationHistoryIndex;
        int? requestedHistoryIndex = tab.PendingHistoryNavigationIndex;
        int? requestedPreviousIndex = tab.PendingHistoryNavigationPreviousIndex;
        bool createdEntry = false;
        int entryIndex;

        tab.PendingHistoryNavigationIndex = null;
        tab.PendingHistoryNavigationPreviousIndex = null;
        tab.PendingDiscardedForwardEntries = null;

        if (requestedHistoryIndex is int requestedIndex &&
            requestedIndex >= 0 &&
            requestedIndex < tab.NavigationHistory.Count)
        {
            entryIndex = requestedIndex;
            tab.NavigationHistoryIndex = entryIndex;
            previousIndex = requestedPreviousIndex ?? previousIndex;
        }
        else if (args.NavigationKind == CoreWebView2NavigationKind.BackOrForward)
        {
            entryIndex = FindNearestNavigationHistoryEntry(
                tab,
                args.Uri,
                tab.NavigationHistoryIndex);

            if (entryIndex >= 0)
            {
                tab.NavigationHistoryIndex = entryIndex;
            }
            else
            {
                tab.PendingDiscardedForwardEntries = tab.NavigationHistory
                    .Skip(tab.NavigationHistoryIndex + 1)
                    .ToArray();

                int removedOldest =
                    AppendNavigationHistoryEntry(tab, args.Uri, args.Uri);

                if (removedOldest > 0)
                {
                    previousIndex = previousIndex >= removedOldest
                        ? previousIndex - removedOldest
                        : -1;
                }

                entryIndex = tab.NavigationHistoryIndex;
                createdEntry = true;
            }
        }
        else if (args.NavigationKind == CoreWebView2NavigationKind.Reload &&
                 tab.NavigationHistoryIndex >= 0 &&
                 tab.NavigationHistoryIndex < tab.NavigationHistory.Count)
        {
            entryIndex = tab.NavigationHistoryIndex;
        }
        else
        {
            tab.PendingDiscardedForwardEntries = tab.NavigationHistory
                .Skip(tab.NavigationHistoryIndex + 1)
                .ToArray();

            int removedOldest =
                AppendNavigationHistoryEntry(tab, args.Uri, args.Uri);

            if (removedOldest > 0)
            {
                previousIndex = previousIndex >= removedOldest
                    ? previousIndex - removedOldest
                    : -1;
            }

            entryIndex = tab.NavigationHistoryIndex;
            createdEntry = true;
        }

        tab.WebViewNavigationHistoryStartIndex ??= entryIndex;

        tab.PendingNavigationId = args.NavigationId;
        tab.PendingNavigationEntryId =
            entryIndex >= 0 && entryIndex < tab.NavigationHistory.Count
                ? tab.NavigationHistory[entryIndex].Id
                : null;
        tab.PendingNavigationPreviousIndex = previousIndex;
        tab.PendingNavigationCreatedEntry = createdEntry;

        RefreshNavigationHistoryFlyouts();
        UpdateNavigationButtons();
    }

    private static void ResetWebViewNavigationHistoryTracking(BrowserTab tab)
    {
        tab.WebViewNavigationHistoryStartIndex = null;
        tab.NavigationHistorySyncVersion++;

        for (int i = 0; i < tab.NavigationHistory.Count; i++)
        {
            NavigationHistoryEntry entry = tab.NavigationHistory[i];

            if (entry.WebViewHistoryEntryId is not null)
            {
                tab.NavigationHistory[i] = entry with
                {
                    WebViewHistoryEntryId = null
                };
            }
        }
    }

    private async Task SynchronizeNavigationHistoryAsync(
        BrowserTab tab,
        WebView2 webView,
        CoreWebView2 core)
    {
        if (tab.IsClosed ||
            tab.IsClosePending ||
            !ReferenceEquals(tab.WebView, webView) ||
            tab.WebViewNavigationHistoryStartIndex is not int startIndex)
        {
            return;
        }

        int syncVersion = ++tab.NavigationHistorySyncVersion;

        try
        {
            string historyJson =
                await core.CallDevToolsProtocolMethodAsync(
                    "Page.getNavigationHistory",
                    "{}");

            if (tab.IsClosed ||
                tab.IsClosePending ||
                !ReferenceEquals(tab.WebView, webView) ||
                syncVersion != tab.NavigationHistorySyncVersion)
            {
                return;
            }

            using JsonDocument document = JsonDocument.Parse(historyJson);
            JsonElement root = document.RootElement;
            int currentNativeIndex = root.GetProperty("currentIndex").GetInt32();
            JsonElement nativeEntriesElement = root.GetProperty("entries");

            if (nativeEntriesElement.ValueKind != JsonValueKind.Array ||
                nativeEntriesElement.GetArrayLength() == 0 ||
                currentNativeIndex < 0 ||
                currentNativeIndex >= nativeEntriesElement.GetArrayLength())
            {
                return;
            }

            var nativeEntries = nativeEntriesElement
                .EnumerateArray()
                .Select(entry => new
                {
                    Id = entry.GetProperty("id").GetInt64(),
                    Uri = entry.GetProperty("url").GetString() ?? string.Empty,
                    Title = entry.GetProperty("title").GetString() ?? string.Empty
                })
                .ToArray();

            long currentNativeEntryId = nativeEntries[currentNativeIndex].Id;

            bool hasPreviousSnapshot = tab.NavigationHistory.Any(
                entry => entry.WebViewHistoryEntryId is not null);

            bool isNewNativeEntry =
                hasPreviousSnapshot &&
                !tab.NavigationHistory.Any(
                    entry => entry.WebViewHistoryEntryId == currentNativeEntryId);

            bool isRestoringExistingHistoryEntry =
                tab.PendingNavigationId is not null &&
                !tab.PendingNavigationCreatedEntry;

            if (isNewNativeEntry && !isRestoringExistingHistoryEntry)
            {
                int firstDiscardedIndex = startIndex + currentNativeIndex + 1;

                if (firstDiscardedIndex < tab.NavigationHistory.Count)
                {
                    tab.NavigationHistory.RemoveRange(
                        firstDiscardedIndex,
                        tab.NavigationHistory.Count - firstDiscardedIndex);
                }
            }

            for (int i = 0; i < nativeEntries.Length; i++)
            {
                int historyIndex = startIndex + i;

                if (historyIndex < 0)
                    continue;

                var nativeEntry = nativeEntries[i];
                string title = string.IsNullOrWhiteSpace(nativeEntry.Title)
                    ? nativeEntry.Uri
                    : nativeEntry.Title;

                if (historyIndex < tab.NavigationHistory.Count)
                {
                    NavigationHistoryEntry existingEntry =
                        tab.NavigationHistory[historyIndex];

                    bool sameEntry =
                        existingEntry.WebViewHistoryEntryId == nativeEntry.Id;

                    bool sameUri = string.Equals(
                        existingEntry.Uri,
                        nativeEntry.Uri,
                        StringComparison.OrdinalIgnoreCase);

                    byte entryId = sameEntry || sameUri
                        ? existingEntry.Id
                        : AllocateNavigationHistoryEntryId(tab, existingEntry.Id);

                    tab.NavigationHistory[historyIndex] =
                        new NavigationHistoryEntry(
                            entryId,
                            nativeEntry.Uri,
                            title)
                        {
                            WebViewHistoryEntryId = nativeEntry.Id
                        };
                }
                else if (historyIndex == tab.NavigationHistory.Count)
                {
                    if (tab.NavigationHistory.Count >= MaxNavigationHistoryEntries)
                    {
                        RemoveOldestNavigationHistoryEntries(tab, 1);
                        startIndex--;
                        historyIndex--;
                    }

                    tab.NavigationHistory.Add(
                        new NavigationHistoryEntry(
                            AllocateNavigationHistoryEntryId(tab),
                            nativeEntry.Uri,
                            title)
                        {
                            WebViewHistoryEntryId = nativeEntry.Id
                        });
                }
                else
                {
                    return;
                }
            }

            int currentHistoryIndex = startIndex + currentNativeIndex;

            if (currentHistoryIndex < 0 ||
                currentHistoryIndex >= tab.NavigationHistory.Count)
            {
                return;
            }

            tab.NavigationHistoryIndex = currentHistoryIndex;
            tab.LastKnownUrl = nativeEntries[currentNativeIndex].Uri;

            if (IsDisplayedWebView(webView) &&
                ReferenceEquals(SelectedTab, tab) &&
                Uri.TryCreate(
                    tab.LastKnownUrl,
                    UriKind.Absolute,
                    out Uri? currentUri))
            {
                UpdateAddressBar(currentUri, force: true);
            }

            RefreshNavigationHistoryFlyouts();
            UpdateNavigationButtons();
        }
        catch (Exception ex)
        {
            Debug.WriteLine(
                $"Failed to synchronize navigation history for tab " +
                $"{tab.ExtensionTabId}: {ex}");
        }
    }

    private static int FindNearestNavigationHistoryEntry(
        BrowserTab tab,
        string uri,
        int currentIndex)
    {
        if (tab.NavigationHistory.Count == 0)
            return -1;

        for (int distance = 1; distance < tab.NavigationHistory.Count; distance++)
        {
            int previous = currentIndex - distance;
            if (previous >= 0 &&
                string.Equals(
                    tab.NavigationHistory[previous].Uri,
                    uri,
                    StringComparison.OrdinalIgnoreCase))
            {
                return previous;
            }

            int next = currentIndex + distance;
            if (next < tab.NavigationHistory.Count &&
                string.Equals(
                    tab.NavigationHistory[next].Uri,
                    uri,
                    StringComparison.OrdinalIgnoreCase))
            {
                return next;
            }
        }

        return -1;
    }

    private void CompleteNavigationHistoryEntry(
        BrowserTab tab,
        CoreWebView2? core,
        ulong navigationId,
        bool isSuccess,
        CoreWebView2WebErrorStatus webErrorStatus,
        bool discardEntry)
    {
        if (tab.PendingNavigationId != navigationId)
            return;

        byte? entryId = tab.PendingNavigationEntryId;
        int entryIndex = entryId is byte id
            ? tab.NavigationHistory.FindIndex(entry => entry.Id == id)
            : -1;

        if (!isSuccess &&
            (webErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled ||
             discardEntry))
        {
            if (tab.PendingNavigationCreatedEntry && entryIndex >= 0)
            {
                tab.NavigationHistory.RemoveAt(entryIndex);

                if (tab.PendingDiscardedForwardEntries is { Length: > 0 } discarded)
                    tab.NavigationHistory.InsertRange(entryIndex, discarded);
            }

            tab.NavigationHistoryIndex = tab.PendingNavigationPreviousIndex;
        }
        else if (isSuccess && core is not null && entryIndex >= 0)
        {
            NavigationHistoryEntry entry = tab.NavigationHistory[entryIndex];
            string uri = string.IsNullOrWhiteSpace(core.Source)
                ? entry.Uri
                : core.Source;

            tab.NavigationHistory[entryIndex] = entry with
            {
                Uri = uri,
                Title = string.IsNullOrWhiteSpace(core.DocumentTitle)
                    ? entry.Title
                    : core.DocumentTitle
            };
        }

        tab.PendingNavigationId = null;
        tab.PendingNavigationEntryId = null;
        tab.PendingNavigationPreviousIndex = -1;
        tab.PendingNavigationCreatedEntry = false;
        tab.PendingDiscardedForwardEntries = null;

        RefreshNavigationHistoryFlyouts();
        UpdateNavigationButtons();
    }

    private void UpdateCurrentNavigationHistoryTitle(
        BrowserTab tab,
        CoreWebView2 core)
    {
        if (tab.NavigationHistoryIndex < 0 ||
            tab.NavigationHistoryIndex >= tab.NavigationHistory.Count)
        {
            return;
        }

        NavigationHistoryEntry entry =
            tab.NavigationHistory[tab.NavigationHistoryIndex];
        tab.NavigationHistory[tab.NavigationHistoryIndex] = entry with
        {
            Title = string.IsNullOrWhiteSpace(core.DocumentTitle)
                ? entry.Title
                : core.DocumentTitle
        };

        RefreshNavigationHistoryFlyouts();
    }

    private static int AppendNavigationHistoryEntry(
        BrowserTab tab,
        string uri,
        string title)
    {
        if (tab.NavigationHistoryIndex + 1 < tab.NavigationHistory.Count)
            tab.NavigationHistory.RemoveRange(
                tab.NavigationHistoryIndex + 1,
                tab.NavigationHistory.Count - tab.NavigationHistoryIndex - 1);

        int removedOldest = 0;

        if (tab.NavigationHistory.Count >= MaxNavigationHistoryEntries)
            removedOldest = RemoveOldestNavigationHistoryEntries(tab, 1);

        tab.NavigationHistory.Add(new NavigationHistoryEntry(
            AllocateNavigationHistoryEntryId(tab),
            uri,
            string.IsNullOrWhiteSpace(title) ? uri : title));
        tab.NavigationHistoryIndex = tab.NavigationHistory.Count - 1;
        return removedOldest;
    }

    private static int RemoveOldestNavigationHistoryEntries(
        BrowserTab tab,
        int count)
    {
        count = Math.Min(count, tab.NavigationHistory.Count);

        if (count <= 0)
            return 0;

        tab.NavigationHistory.RemoveRange(0, count);

        if (tab.NavigationHistoryIndex >= 0)
        {
            tab.NavigationHistoryIndex = Math.Max(
                -1,
                tab.NavigationHistoryIndex - count);
        }

        if (tab.WebViewNavigationHistoryStartIndex is int startIndex)
            tab.WebViewNavigationHistoryStartIndex = startIndex - count;

        if (tab.PendingHistoryNavigationIndex is int pendingIndex)
        {
            tab.PendingHistoryNavigationIndex = pendingIndex >= count
                ? pendingIndex - count
                : null;
        }

        if (tab.PendingHistoryNavigationPreviousIndex is int pendingPreviousIndex)
        {
            tab.PendingHistoryNavigationPreviousIndex =
                pendingPreviousIndex >= count
                    ? pendingPreviousIndex - count
                    : null;
        }

        if (tab.PendingNavigationPreviousIndex >= count)
            tab.PendingNavigationPreviousIndex -= count;
        else if (tab.PendingNavigationPreviousIndex >= 0)
            tab.PendingNavigationPreviousIndex = -1;

        return count;
    }

    private static byte AllocateNavigationHistoryEntryId(
        BrowserTab tab,
        byte? ignoredId = null)
    {
        Span<bool> used = stackalloc bool[MaxNavigationHistoryEntries];
        used.Clear();

        foreach (NavigationHistoryEntry entry in tab.NavigationHistory)
        {
            if (ignoredId is byte ignored && entry.Id == ignored)
                continue;

            used[entry.Id] = true;
        }

        for (int id = 0; id <= byte.MaxValue; id++)
        {
            if (!used[id])
                return (byte)id;
        }

        throw new InvalidOperationException(
            "Navigation history entry limit exceeded.");
    }

    private void RefreshNavigationHistoryFlyouts()
    {
        if (BackButton.Resources["BackButtonFlyout"] is not MenuFlyout backFlyout ||
            ForwardButton.Resources["ForwardButtonFlyout"] is not MenuFlyout forwardFlyout)
            return;

        backFlyout.Items.Clear();
        forwardFlyout.Items.Clear();
        if (SelectedTab is not BrowserTab tab ||
            tab.NavigationHistoryIndex < 0 ||
            tab.NavigationHistoryIndex >= tab.NavigationHistory.Count)
        {
            return;
        }

        foreach (NavigationHistoryEntry entry in tab.NavigationHistory
                     .Take(tab.NavigationHistoryIndex).Reverse().Take(12))
            backFlyout.Items.Add(CreateNavigationHistoryFlyoutItem(tab, entry));

        foreach (NavigationHistoryEntry entry in tab.NavigationHistory
                     .Skip(tab.NavigationHistoryIndex + 1).Take(12))
            forwardFlyout.Items.Add(CreateNavigationHistoryFlyoutItem(tab, entry));
    }

    private MenuFlyoutItem CreateNavigationHistoryFlyoutItem(
        BrowserTab tab,
        NavigationHistoryEntry entry)
    {
        string title = entry.Title;
        var item = new MenuFlyoutItem
        {
            Text = title,
            Tag = entry.Id
        };

        if (Uri.TryCreate(entry.Uri, UriKind.Absolute, out Uri? entryUri) &&
            TryGetInternalPageType(entryUri, out Type? pageType) &&
            pageType is not null)
        {
            title = LocalizerExtensions.GetLocalizedString(
                pageType == typeof(SettingsPage) ? "SettingsTitle" : "StartTitle");
            item.Text = title;
            item.Icon = new SymbolIcon(
                pageType == typeof(StartPage)
                    ? Symbol.OutlineStar
                    : Symbol.Setting);
        }
        else
        {
            item.Icon = CreateDefaultFavicon();

            if (entryUri is not null)
                _ = LoadNavigationHistoryFlyoutFaviconAsync(item, entryUri);
        }

        item.Click += (_, _) => NavigateToHistoryFlyoutEntry(tab, entry.Id);
        return item;
    }

    private async Task LoadNavigationHistoryFlyoutFaviconAsync(
        MenuFlyoutItem item,
        Uri pageUri)
    {
        if (pageUri.Scheme != Uri.UriSchemeHttp &&
            pageUri.Scheme != Uri.UriSchemeHttps)
        {
            return;
        }

        try
        {
            await EnsureFaviconIndexLoadedAsync();

            string host = GetFaviconHost(pageUri);

            if (!_faviconUrisByHost.TryGetValue(host, out string? faviconUri))
                return;

            if (!TryGetCachedFavicon(faviconUri, out BitmapImage? bitmap) ||
                bitmap is null)
            {
                bitmap = await LoadFaviconFromDiskAsync(faviconUri);

                if (bitmap is null)
                    return;

                CacheFavicon(faviconUri, bitmap);
            }

            item.Icon = new ImageIcon
            {
                Width = 16,
                Height = 16,
                Source = bitmap
            };
        }
        catch (Exception ex)
        {
            Debug.WriteLine(
                $"Failed to load navigation history favicon: {ex}");
        }
    }

    private void NavigateToHistoryFlyoutEntry(
        BrowserTab tab,
        byte entryId)
    {
        int index = tab.NavigationHistory.FindIndex(entry => entry.Id == entryId);
        NavigateToHistoryIndex(tab, index);
    }

    private void NavigateToHistoryIndex(BrowserTab tab, int targetIndex)
    {
        if (tab.IsClosed ||
            tab.IsClosePending ||
            targetIndex < 0 ||
            targetIndex >= tab.NavigationHistory.Count ||
            targetIndex == tab.NavigationHistoryIndex)
        {
            return;
        }

        NavigationHistoryEntry targetEntry = tab.NavigationHistory[targetIndex];
        if (!Uri.TryCreate(
                targetEntry.Uri,
                UriKind.Absolute,
                out Uri? targetUri))
        {
            return;
        }

        int previousIndex = tab.NavigationHistoryIndex;

        if (TryGetInternalPageType(targetUri, out _))
        {
            tab.NavigationHistoryIndex = targetIndex;
            tab.PendingHistoryNavigationIndex = null;
            tab.PendingHistoryNavigationPreviousIndex = null;
            ShowInternalHistoryEntry(tab, targetEntry.Uri);
            RefreshNavigationHistoryFlyouts();
            UpdateNavigationButtons();
            return;
        }

        WebView2? webView = tab.WebView as WebView2;

        if (webView is not null &&
            ReferenceEquals(tab.Content, webView) &&
            webView.CoreWebView2 is { } core &&
            targetEntry.WebViewHistoryEntryId is long nativeEntryId)
        {
            tab.NavigationHistoryIndex = targetIndex;
            _ = NavigateToWebViewHistoryEntryAsync(
                tab,
                webView,
                core,
                nativeEntryId,
                targetIndex,
                previousIndex,
                targetEntry.Uri);

            RefreshNavigationHistoryFlyouts();
            UpdateNavigationButtons();
            return;
        }

        if (webView is not null &&
            ReferenceEquals(tab.Content, webView))
        {
            tab.NavigationHistoryIndex = targetIndex;
            tab.PendingHistoryNavigationIndex = targetIndex;
            tab.PendingHistoryNavigationPreviousIndex = previousIndex;

            if (webView.Source is Uri currentUri &&
                Uri.Compare(
                    currentUri,
                    targetUri,
                    UriComponents.AbsoluteUri,
                    UriFormat.SafeUnescaped,
                    StringComparison.OrdinalIgnoreCase) == 0)
                webView.Reload();
            else
                webView.Source = targetUri;

            webView.Focus(FocusState.Programmatic);
        }
        else
        {
            tab.PendingHistoryNavigationPreviousIndex = previousIndex;
            CreateWebViewForHistoryEntry(tab, targetIndex, targetEntry.Uri);
        }

        RefreshNavigationHistoryFlyouts();
        UpdateNavigationButtons();
    }

    private async Task NavigateToWebViewHistoryEntryAsync(
        BrowserTab tab,
        WebView2 webView,
        CoreWebView2 core,
        long nativeEntryId,
        int targetIndex,
        int previousIndex,
        string targetUri)
    {
        try
        {
            await core.CallDevToolsProtocolMethodAsync(
                "Page.navigateToHistoryEntry",
                JsonSerializer.Serialize(new
                {
                    entryId = nativeEntryId
                }));
        }
        catch (Exception ex)
        {
            Debug.WriteLine(
                $"Failed to navigate to WebView history entry for tab " +
                $"{tab.ExtensionTabId}: {ex}");

            if (tab.IsClosed ||
                tab.IsClosePending ||
                !ReferenceEquals(tab.WebView, webView) ||
                !Uri.TryCreate(
                    targetUri,
                    UriKind.Absolute,
                    out Uri? uri))
            {
                return;
            }

            tab.NavigationHistoryIndex = previousIndex;
            tab.PendingHistoryNavigationIndex = targetIndex;
            tab.PendingHistoryNavigationPreviousIndex = previousIndex;
            webView.Source = uri;
        }
    }

    private bool IsDownloadNavigation(WebView2 webView, ulong navigationId) =>
        _downloadNavigations.TryGetValue(
            webView,
            out DownloadNavigation? navigation) &&
        navigation.NavigationId == navigationId &&
        navigation.DownloadStarted;

    private bool IsTrackedNavigation(WebView2 webView, ulong navigationId) =>
        _downloadNavigations.TryGetValue(
            webView,
            out DownloadNavigation? navigation) &&
        navigation.NavigationId == navigationId;

    private void RemoveDownloadNavigation(WebView2 webView, ulong navigationId)
    {
        if (_downloadNavigations.TryGetValue(
                webView,
                out DownloadNavigation? navigation) &&
            navigation.NavigationId == navigationId)
        {
            _downloadNavigations.Remove(webView);
        }
    }

    private void ShowNavigationErrorPage(
        BrowserTab tab,
        WebView2 webView,
        CoreWebView2WebErrorStatus errorStatus)
    {
        if (ReferenceEquals(tab.Content, tab.HistoryPage))
            return;

        string url =
            _navigationUris.TryGetValue(
                webView,
                out string? navigationUrl)
                    ? navigationUrl
                    : webView.Source?.AbsoluteUri ?? string.Empty;

        tab.ErrorPage = new CantOpenPage(errorStatus, url);
        SuppressFindForCustomPage(tab);

        if (tab.ErrorPage is CantOpenPage errorPage)
        {
            errorPage.ContinueRequested += (_, _) =>
            {
                if (_certificateErrorDecisions.TryGetValue(
                        webView,
                        out TaskCompletionSource<bool>? decision))
                {
                    decision.TrySetResult(true);
                }
            };
        }

        webView.Visibility = Visibility.Collapsed;

        if (IsDisplayedWebView(webView))
        {
            PresentTabContent(tab.ErrorPage);
            RestoreDefaultToolbarBackground();
        }
    }

    private void ConfigureNewWindowHandling(CoreWebView2 core)
    {
        core.NewWindowRequested += async (_, args) =>
        {
            var deferral = args.GetDeferral();

            try
            {
                Debug.WriteLine(
                    $"New window requested: {args.Uri}, " +
                    $"middle click: {_middleClickPending}");

                var newTab = CreateNewTab(
                    "about:blank",
                    initializeNavigation: false);

                AddNewTab(
                    newTab,
                    autoSelect: !_middleClickPending,
                    forceAfterCurrent: true);

                int hostTabId = newTab.Tag is BrowserTab createdTab
                    ? createdTab.ExtensionTabId
                    : 0;

                Debug.WriteLine(
                    $"Creating host tab {hostTabId} for requested window " +
                    $"'{args.Uri}'.");

                if (newTab.Tag is BrowserTab
                    {
                        WebView: WebView2 newWebView
                    })
                {
                    try
                    {
                        await newWebView.EnsureCoreWebView2Async(
                            App.WebViewEnvironment);

                        await EnableLoadProgressTrackingAsync(
                            newWebView);

                        if (newWebView.CoreWebView2 is { } newCore)
                        {
                            await _fingerprintingProtection.AttachAsync(
                                newCore);

                            args.NewWindow = newCore;

                            Debug.WriteLine(
                                $"Bound requested window '{args.Uri}' " +
                                $"to host tab {hostTabId}.");
                        }
                        else
                        {
                            Debug.WriteLine(
                                $"Failed to initialize host tab " +
                                $"{hostTabId} for '{args.Uri}'.");
                            args.Handled = true;
                        }
                    }
                    catch (TaskCanceledException)
                    {
                        Debug.WriteLine(
                            $"New window initialization canceled for " +
                            $"host tab {hostTabId}.");
                        args.Handled = true;
                    }
                }
            }
            catch (TaskCanceledException)
            {
                Debug.WriteLine(
                    $"New window request canceled: {args.Uri}");
                args.Handled = true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine(
                    $"Failed to host new window: {ex}");
                args.Handled = true;
            }
            finally
            {
                _middleClickPending = false;
                deferral.Complete();
            }
        };
    }

}