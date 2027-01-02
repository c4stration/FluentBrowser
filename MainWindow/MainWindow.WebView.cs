using FluentBrowser.Controls;
using FluentBrowser.Pages;
using FluentBrowser.Shared;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Windows.System;
using Windows.UI.Core;

using WinUI3Localizer;

namespace FluentBrowser;

public sealed class BrowserExtensionChangedEventArgs : EventArgs
{
    public string ExtensionId { get; }
    public bool IsEnabled { get; }

    public BrowserExtensionChangedEventArgs(
        string extensionId,
        bool isEnabled)
    {
        ExtensionId = extensionId;
        IsEnabled = isEnabled;
    }
}

public sealed partial class MainWindow
{
    private const string AudioPlaybackMessagePrefix = "fluentbrowser-audio:";

    private readonly TaskCompletionSource<CoreWebView2Profile>
        _browserProfileReady = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
    private CoreWebView2Profile? _browserProfile;
    private string? _browserProfilePath;
    private WebView2? _profileBootstrapWebView;

    private readonly SemaphoreSlim _extensionOperationLock = new(1, 1);

    private readonly Dictionary<WebView2, TaskCompletionSource<bool>>
        _certificateErrorDecisions = [];

    private readonly Dictionary<WebView2, string>
        _navigationUris = [];

    private readonly ObservableCollection<ExtensionListItem> _extensionItems = [];

    private readonly Dictionary<WebView2, string>
        _webViewShortcutTokens = [];

    private bool _middleClickPending;
    private InputKeyboardSource? _keyboardSource;
    public event EventHandler<BrowserExtensionChangedEventArgs>? BrowserExtensionChanged;
    public event EventHandler? BrowserExtensionsReset;

    internal const string DefaultStandardFontFamily = "Times New Roman";
    internal const string DefaultSerifFontFamily = "Times New Roman";
    internal const string DefaultSansSerifFontFamily = "Arial";
    internal const string DefaultMonospaceFontFamily = "Courier New";
    internal const string DefaultMathFontFamily = "Cambria Math";
    private static readonly string[] FontScriptCodes =
    [
        "Arab", "Armn", "Beng", "Bopo", "Cher", "Copt", "Cyrl",
        "Jpan", "Kore", "Latn", "Sara", "Syre", "Syrj", "Syrn",
        "Teng", "Thai", "Vaii", "Visp", "Xsux"
    ];
    private readonly SemaphoreSlim _webFontSettingsLock = new(1, 1);
    private readonly Dictionary<CoreWebView2, string>
        _webFontDevToolsSessions = [];

    public CoreWebView2Profile? GetBrowserProfile() =>
        _browserProfile;

    private async Task<string> GetBrowserProfilePathAsync()
    {
        await _browserProfileReady.Task;
        return _browserProfilePath ?? throw new InvalidOperationException("No browser profile path is available.");
    }

    public async Task<CoreWebView2Profile> GetBrowserProfileAsync()
    {
        await _browserProfileReady.Task;

        return GetBrowserProfile()
            ?? throw new InvalidOperationException(
                "No active WebView2 profile is available");
    }

    public async Task<IReadOnlyList<string>> GetSupportedTimezonesAsync()
    {
        await _browserProfileReady.Task;

        CoreWebView2 core = _profileBootstrapWebView?.CoreWebView2
            ?? throw new InvalidOperationException(
                "bootstrap control is not initialized");

        string result = await core.ExecuteScriptAsync("Intl.supportedValuesOf('timeZone')");

        return (JsonSerializer.Deserialize<string[]>(result) ?? [])
            .Append("UTC")
            .Distinct(StringComparer.Ordinal)
            .OrderBy(timezone => timezone, StringComparer.Ordinal)
            .ToArray();
    }

    private async Task InitializeBrowserProfileAsync()
    {
        if (_profileBootstrapWebView is not null)
            return;

        var webView = new WebView2
        {
            Width = 1,
            Height = 1,
            Opacity = 0,
            IsHitTestVisible = false,
            IsTabStop = false,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top
        };

        _profileBootstrapWebView = webView;

        Grid.SetRow(webView, 1);
        RootGrid.Children.Add(webView);

        try
        {
            await webView.EnsureCoreWebView2Async(
                App.WebViewEnvironment);

            if (_isWindowClosing)
                return;

            if (webView.CoreWebView2 is not { } core)
                return;

            CoreWebView2Profile profile = core.Profile;

            _browserProfilePath = profile.ProfilePath;
            _browserProfile = profile;

            ApplyDownloadSettings(profile);
            TrackingPreventionService.Apply(profile);

            profile.AreWebViewScriptApisEnabledForServiceWorkers = true;

            _extensionServiceWorkerBridgeInitialization ??=
                InitializeExtensionServiceWorkerBridgeAsync(profile);

            await profile.GetBrowserExtensionsAsync();

            _browserProfileReady.TrySetResult(profile);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(
                $"Failed to initialize the browser profile: {ex}");
        }
    }

    private async void ExtensionsFlyout_Opening(
        object sender,
        object e)
    {
        ShowExtensionsList();

        await RefreshExtensionsFlyoutAsync();
    }

    private async Task RefreshExtensionsFlyoutAsync()
    {
        try
        {
            CoreWebView2Profile profile =
                await GetBrowserProfileAsync();

            var extensions =
                await profile.GetBrowserExtensionsAsync();

            var items = new List<ExtensionListItem>();

            foreach (CoreWebView2BrowserExtension extension in extensions)
            {
                IconElement icon;

                string key =
                    $"ExtensionPath_{extension.Id}";

                string? iconPath = null;
                bool hasPopup = false;

                if (_settings.Values[key] is string extensionPath &&
                    Directory.Exists(extensionPath))
                {
                    string manifestPath =
                        Path.Combine(
                            extensionPath,
                            "manifest.json");

                    if (File.Exists(manifestPath))
                    {
                        try
                        {
                            string json =
                                await File.ReadAllTextAsync(
                                    manifestPath);

                            using JsonDocument document =
                                JsonDocument.Parse(json);

                            iconPath =
                                GetBestExtensionIconPath(
                                    extensionPath,
                                    document.RootElement);

                            hasPopup =
                                ExtensionPopupExists(
                                    extensionPath,
                                    GetExtensionPopupPath(
                                        document.RootElement));
                        }
                        catch (Exception ex)
                        {
                            Debug.WriteLine(
                                $"Failed to read extension icon: {ex}");
                        }
                    }
                }

                if (!string.IsNullOrEmpty(iconPath) &&
                    File.Exists(iconPath))
                {
                    icon = new BitmapIcon
                    {
                        UriSource = new Uri(iconPath),
                        Width = 20,
                        Height = 20,
                        ShowAsMonochrome = false
                    };
                }
                else
                {
                    icon = new FontIcon
                    {
                        Glyph = "\uF158"
                    };
                }

                var iconContainer = new Grid
                {
                    Width = 28,
                    Height = 28
                };

                iconContainer.Children.Add(icon);

                items.Add(
                    new ExtensionListItem(
                        extension.Id,
                        extension.Name,
                        extension.IsEnabled,
                        hasPopup,
                        iconContainer));
            }

            _extensionItems.Clear();

            foreach (ExtensionListItem item in items)
                _extensionItems.Add(item);

            if (!ReferenceEquals(
                ExtensionsList.ItemsSource,
                _extensionItems))
            {
                ExtensionsList.ItemsSource = _extensionItems;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine(
                $"Failed to load extensions: {ex}");
        }
    }

    public async Task SetExtensionEnabledAsync(
        string extensionId,
        bool isEnabled)
    {
        try
        {
            await _extensionOperationLock.WaitAsync();

            try
            {
                CoreWebView2Profile profile =
                    await GetBrowserProfileAsync();

                CoreWebView2BrowserExtension? extension =
                    (await profile.GetBrowserExtensionsAsync()).FirstOrDefault(
                        candidate => string.Equals(
                            candidate.Id,
                            extensionId,
                            StringComparison.Ordinal));

                if (extension is null)
                    return;

                if (extension.IsEnabled == isEnabled)
                    return;

                await extension.EnableAsync(isEnabled);

                BrowserExtensionChanged?.Invoke(
                    this,
                    new BrowserExtensionChangedEventArgs(
                        extensionId,
                        extension.IsEnabled));
            }
            finally
            {
                _extensionOperationLock.Release();
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine(
                $"Failed to set extension '{extensionId}' enabled state: {ex}");
            throw;
        }
    }

    public async Task RemoveExtensionAsync(string extensionId)
    {
        try
        {
            await _extensionOperationLock.WaitAsync();
            try
            {
                CoreWebView2Profile profile =
                    await GetBrowserProfileAsync();

                CoreWebView2BrowserExtension? extension =
                    (await profile.GetBrowserExtensionsAsync()).FirstOrDefault(
                        candidate => string.Equals(
                            candidate.Id,
                            extensionId,
                            StringComparison.Ordinal));

                if (extension is null)
                    return;

                await extension.RemoveAsync();
                _settings.Values.Remove($"ExtensionPath_{extensionId}");
            }
            finally
            {
                _extensionOperationLock.Release();
            }
        }
        finally
        {
            BrowserExtensionsReset?.Invoke(this, EventArgs.Empty);
        }
    }

    public async Task InstallExtensionAsync(string extensionPath)
    {
        try
        {
            await _extensionOperationLock.WaitAsync();
            try
            {
                CoreWebView2Profile profile =
                    await GetBrowserProfileAsync();

                profile.AreWebViewScriptApisEnabledForServiceWorkers = true;

                CoreWebView2BrowserExtension extension =
                    await profile.AddBrowserExtensionAsync(extensionPath);

                _settings.Values[$"ExtensionPath_{extension.Id}"] =
                    extensionPath;
            }
            finally
            {
                _extensionOperationLock.Release();
            }
        }
        finally
        {
            BrowserExtensionsReset?.Invoke(this, EventArgs.Empty);
        }
    }

    private void ExtensionToggle_Loaded(
        object sender,
        RoutedEventArgs e)
    {
        if (sender is not ToggleSwitch toggle)
        {
            return;
        }

        toggle.DataContextChanged -= ExtensionToggle_DataContextChanged;
        toggle.DataContextChanged += ExtensionToggle_DataContextChanged;

        SyncExtensionToggle(toggle);
    }

    private void ExtensionToggle_DataContextChanged(
        FrameworkElement sender,
        DataContextChangedEventArgs args)
    {
        if (sender is ToggleSwitch toggle)
            SyncExtensionToggle(toggle);
    }

    private void SyncExtensionToggle(ToggleSwitch toggle)
    {
        if (toggle.DataContext is not ExtensionListItem item)
            return;

        toggle.Toggled -= ExtensionToggle_Toggled;
        toggle.IsOn = item.IsEnabled;
        toggle.Toggled += ExtensionToggle_Toggled;
    }

    private async void ExtensionToggle_Toggled(
        object sender,
        RoutedEventArgs e)
    {
        if (sender is not ToggleSwitch toggle ||
            toggle.DataContext is not ExtensionListItem item)
        {
            return;
        }

        string extensionId = item.ExtensionId;
        bool requestedState = toggle.IsOn;
        bool previousState = item.IsEnabled;

        toggle.IsEnabled = false;

        try
        {
            await SetExtensionEnabledAsync(extensionId, requestedState);
            item.IsEnabled = requestedState;
        }
        catch (Exception ex)
        {
            Debug.WriteLine(
                $"Failed to toggle extension '{extensionId}': {ex}");

            toggle.Toggled -= ExtensionToggle_Toggled;
            toggle.IsOn = previousState;
            toggle.Toggled += ExtensionToggle_Toggled;
        }
        finally
        {
            toggle.IsEnabled = true;
        }
    }

    private async void ExtensionRemove_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem item ||
            item.Tag is not string extensionId)
        {
            return;
        }

        try
        {
            await RemoveExtensionAsync(extensionId);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(
                $"Failed to remove extension '{extensionId}': {ex}");
        }
    }

    public void ApplyWebTheme()
    {
        CoreWebView2Profile? profile = GetBrowserProfile();

        if (profile is null)
            return;

        string webTheme =
            _settings.Values["WebTheme"] as string
            ?? "System";

        string appTheme =
            _settings.Values["Theme"] as string
            ?? "System";

        profile.PreferredColorScheme = webTheme switch
        {
            "FollowAppTheme" => appTheme switch
            {
                "Light" => CoreWebView2PreferredColorScheme.Light,
                "Dark" => CoreWebView2PreferredColorScheme.Dark,
                _ => CoreWebView2PreferredColorScheme.Auto
            },

            "Light" => CoreWebView2PreferredColorScheme.Light,
            "Dark" => CoreWebView2PreferredColorScheme.Dark,
            _ => CoreWebView2PreferredColorScheme.Auto
        };
    }

    public async void ApplyTrackingPrevention()
    {
        CoreWebView2Profile? profile = GetBrowserProfile();
        if (profile is null)
            return;

        if (TrackingPreventionService.Apply(profile))
            return;

        for (int attempt = 1; attempt <= 3; attempt++)
        {
            await Task.Delay(
                TimeSpan.FromMilliseconds(150 * attempt));

            profile = GetBrowserProfile();
            if (profile is null)
                return;

            if (TrackingPreventionService.Apply(profile))
                return;
        }

        Debug.WriteLine("failed to apply tracking prevention level after retries");
    }

    private void ConfigureWebView(
        BrowserTab tab,
        WebView2 webView,
        TextBlock title,
        ProgressRing progressRing,
        Button audioButton,
        Image favicon,
        string url,
        bool initializeNavigation = true)
    {
        InitializeThemeHandling();
        ResetWebViewNavigationHistoryTracking(tab);

        RegisterNavigationEvents(
                    tab,
            webView,
            title,
            progressRing,
            favicon);

        webView.AllowDrop = true;

        webView.CoreWebView2Initialized += async (_, _) =>
        {
            if (webView.CoreWebView2 is not { } core)
                return;

            _ = _fingerprintingProtection.AttachAsync(core);

            ApplyDownloadSettings(core.Profile);
            TrackingPreventionService.Apply(core.Profile);

            core.Settings.IsWebMessageEnabled = true;
            core.Settings.IsBuiltInErrorPageEnabled = false;

            if (webView.Tag is BrowserTab pdfTab)
                _ = InitializePdfDetectionAsync(core, pdfTab, webView);

            core.WebResourceResponseReceived += (_, args) =>
            {
#if DEBUG
                if (webView.Tag is BrowserTab debugTab && ReferenceEquals(SelectedTab, debugTab))
                {
                    var headers = args.Response.Headers;
                    debugTab.DebugContentType = headers.Contains("Content-Type") ? headers.GetHeader("Content-Type") : "...";
                    UpdatePdfDebugText(debugTab);
                }
#endif
                if (webView.Tag is BrowserTab tab)
                    ObservePdfResponse(tab, webView, args);
            };

            ConfigureLoadProgressTracking(webView, core);

            core.ContentLoading += async (_, args) =>
            {
                if (webView.Tag is BrowserTab tab && ReferenceEquals(tab.WebView, webView) &&
                    IsTrackedNavigation(webView, args.NavigationId))
                {
                    CompletePdfNavigation(tab, webView, !args.IsErrorPage);
                }

                await ApplyWebFontFamiliesAsync(core);
            };

            core.Profile.AreWebViewScriptApisEnabledForServiceWorkers =
                true;

            _extensionServiceWorkerBridgeInitialization ??=
                InitializeExtensionServiceWorkerBridgeAsync(
                    core.Profile);

            RegisterCertificateHandling(webView, core);

            core.Settings.AreDefaultScriptDialogsEnabled = false;

            core.DocumentTitleChanged += (_, _) =>
            {
                if (!tab.IsClosed &&
                    !tab.IsClosePending &&
                    !ReferenceEquals(tab.Content, tab.HistoryPage))
                {
                    tab.Title.Text = core.DocumentTitle;
                    UpdateCurrentNavigationHistoryTitle(tab, core);
                }
            };

            if (webView.Tag is BrowserTab coreTab)
            {
                InitializeWebViewCore(
                    coreTab,
                    webView,
                    audioButton,
                    favicon);

                EnsureFindEventsHooked(coreTab);
            }

            await InitializeZoomHandlingAsync(webView);
        };

        webView.PointerPressed += (_, args) =>
        {
            if (args.Pointer.PointerDeviceType !=
                PointerDeviceType.Mouse)
            {
                return;
            }

            var point = args.GetCurrentPoint(webView);

            if (point.Properties.IsMiddleButtonPressed)
                _middleClickPending = true;
        };

        webView.DefaultBackgroundColor =
            GetDefaultWebViewBackgroundColor();

        if (initializeNavigation)
            _ = InitializeWebViewAsync(webView, url);
    }

#if DEBUG
    private void UpdatePdfDebugText(BrowserTab tab)
    {
        if (ReferenceEquals(SelectedTab, tab))
            DebugTextBlock.Text = $"IsPdfDocument: {tab.IsPdfDocument}\nContent-Type: {tab.DebugContentType}";
    }
#endif

    private async Task InitializePdfDetectionAsync(CoreWebView2 core, BrowserTab tab, WebView2 webView)
    {
        try
        {
            tab.FrameNavigatedReceiver = core.GetDevToolsProtocolEventReceiver("Page.frameNavigated");
            tab.FrameNavigatedReceiver.DevToolsProtocolEventReceived += (_, args) =>
            {
                if (tab.IsClosed || !ReferenceEquals(tab.WebView, webView))
                    return;

                using var document = JsonDocument.Parse(args.ParameterObjectAsJson);
                var frame = document.RootElement.GetProperty("frame");
                if (frame.TryGetProperty("parentId", out var parentId) && parentId.ValueKind != JsonValueKind.Null)
                    return;

                tab.PdfFrameVersion++;
                UpdatePdfState(tab, webView, frame);
            };

            await core.CallDevToolsProtocolMethodAsync("Page.enable", "{}");
            int version = tab.PdfFrameVersion;
            string result = await core.CallDevToolsProtocolMethodAsync("Page.getFrameTree", "{}");
            using var document = JsonDocument.Parse(result);
            if (!tab.IsClosed && ReferenceEquals(tab.WebView, webView) && version == tab.PdfFrameVersion)
                UpdatePdfState(tab, webView, document.RootElement.GetProperty("frameTree").GetProperty("frame"));
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"PDF detection initialization failed: {ex}");
        }
    }

    private static bool IsPdfMimeType(string? mimeType) =>
        string.Equals(mimeType?.Split(';')[0].Trim(), "application/pdf", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(mimeType?.Split(';')[0].Trim(), "text/pdf", StringComparison.OrdinalIgnoreCase);

    private void UpdatePdfState(BrowserTab tab, WebView2 webView, JsonElement frame)
    {
        string? mimeType = frame.TryGetProperty("mimeType", out var value) &&
            value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        tab.IsPdfDocument = IsPdfMimeType(mimeType) || tab.PdfResponseIsPdf;
#if DEBUG
        UpdatePdfDebugText(tab);
#endif
        if (tab.IsPdfDocument)
            _ = ShowPdfDocumentAsync(tab, webView);
    }

    private void ObservePdfResponse(BrowserTab tab, WebView2 webView, CoreWebView2WebResourceResponseReceivedEventArgs args)
    {
        if (tab.IsClosed || !ReferenceEquals(tab.WebView, webView) ||
            !Uri.TryCreate(tab.LastKnownUrl, UriKind.Absolute, out var pageUri) ||
            !Uri.TryCreate(args.Request.Uri, UriKind.Absolute, out var responseUri) ||
            !pageUri.Equals(responseUri) || args.Response.StatusCode != 200)
            return;

        var headers = args.Response.Headers;
        tab.PdfResponse = args.Response;
        tab.PdfResponseIsPdf = headers.Contains("Content-Type") && IsPdfMimeType(headers.GetHeader("Content-Type"));
        tab.IsPdfDocument |= tab.PdfResponseIsPdf;
#if DEBUG
        UpdatePdfDebugText(tab);
#endif
        _ = ShowPdfDocumentAsync(tab, webView);
    }

    private async Task ShowPdfDocumentAsync(BrowserTab tab, WebView2 webView)
    {
        if (!tab.IsPdfDocument || tab.PdfLoadStarted ||
            (tab.PdfResponse is null && !(Uri.TryCreate(tab.LastKnownUrl, UriKind.Absolute, out var localUri) && localUri.IsFile)))
            return;

        tab.PdfLoadStarted = true;
        int version = tab.PdfNavigationVersion;
        bool viewerCreated = false;
        try
        {
            if (!Uri.TryCreate(tab.LastKnownUrl, UriKind.Absolute, out var documentUri))
                return;

            byte[] bytes = [];
            try
            {
                using var responseStream = tab.PdfResponse is { } response ? await response.GetContentAsync() : null;
                if (responseStream is not null)
                {
                    responseStream.Seek(0);
                    using Stream content = responseStream.AsStreamForRead();
                    bytes = await Task.Run(async () =>
                    {
                        using var memory = new MemoryStream();
                        await content.CopyToAsync(memory);
                        return memory.ToArray();
                    });
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Could not read the WebView PDF response: {ex.Message}");
            }

            if (tab.IsClosed || version != tab.PdfNavigationVersion)
                return;

            if (!IsCompletePdf(bytes))
            {
                Debug.WriteLine($"WebView PDF response was incomplete or not a PDF ({bytes.Length} bytes).");
                if (documentUri.IsFile)
                    bytes = await File.ReadAllBytesAsync(documentUri.LocalPath);
                else if (documentUri.Scheme is "http" or "https")
                    bytes = await _httpClient.GetByteArrayAsync(documentUri);
                else
                    return;
            }

            if (!IsCompletePdf(bytes))
            {
                Debug.WriteLine($"PDF download was incomplete or not a PDF ({bytes.Length} bytes).");
                return;
            }
            if (tab.IsClosed || version != tab.PdfNavigationVersion ||
                !ReferenceEquals(tab.WebView, webView) || !tab.IsPdfDocument || bytes.Length == 0)
                return;

            var viewer = new PdfViewer(bytes, System.IO.Path.GetFileName(Uri.UnescapeDataString(documentUri.AbsolutePath)));
            viewer.FindRequested += (_, _) =>
            {
                if (!ReferenceEquals(SelectedTab, tab) || !ReferenceEquals(tab.Content, viewer)) return;
                if (tab.Find.IsPanelVisible) CloseFindOnPage();
                else ShowFindOnPage();
            };
            viewer.FindResultsChanged += (_, _) => UpdatePdfFindState(tab, viewer);
            viewer.SaveRequested += async (_, _) => await SavePdfAsync(viewer, webView);
            viewer.ZoomChanged += (_, _) =>
            {
                if (ReferenceEquals(SelectedTab, tab) && ReferenceEquals(tab.Content, viewer))
                    UpdateZoomControls(viewer.ZoomPercentage);
            };
            viewer.RenderCompleted += (_, _) =>
            {
                if (!ReferenceEquals(tab.Content, viewer))
                    return;

                if (_loadProgressTrackers.TryGetValue(webView, out var tracker))
                {
                    tracker.CompleteNavigation(hasError: false);
                    tracker.HideCompletedProgress();
                }

                if (ReferenceEquals(SelectedTab, tab))
                    HideLoadingProgress();
            };
            viewer.RenderFailed += (_, _) =>
            {
                if (ReferenceEquals(tab.Content, viewer))
                {
                    tab.IsPdfDocument = false;
                    RestoreWebViewAfterPdf(tab, webView);
                }
            };
            tab.Content = viewer;
            viewerCreated = true;
            if (ReferenceEquals(SelectedTab, tab))
            {
                PresentTabContent(viewer);
                UpdateZoomControls(viewer.ZoomPercentage);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Could not load PDF in the viewer: {ex}");
        }
        finally
        {
            if (!viewerCreated && !tab.IsClosed && version == tab.PdfNavigationVersion)
            {
                tab.IsPdfDocument = false;
                RestoreWebViewAfterPdf(tab, webView);
            }
        }
    }

    private static bool IsCompletePdf(byte[] bytes)
    {
        ReadOnlySpan<byte> data = bytes;
        return data[..Math.Min(data.Length, 1024)].IndexOf("%PDF-"u8) >= 0 &&
            data[Math.Max(0, data.Length - 8192)..].IndexOf("%%EOF"u8) >= 0;
    }
    private void ResetPdfViewer(BrowserTab tab, WebView2 webView)
    {
        tab.PdfNavigationVersion++;
        tab.IsPdfDocument = false;
        tab.PdfLoadStarted = false;
        tab.PdfResponse = null;
        tab.PdfResponseIsPdf = false;
#if DEBUG
        tab.DebugContentType = "...";
        UpdatePdfDebugText(tab);
#endif
        tab.PdfNavigationPending = true;
        // Keep the current PDF visible until the new content starts loading.
    }

    private void CompletePdfNavigation(BrowserTab tab, WebView2 webView, bool success)
    {
        if (!tab.PdfNavigationPending)
            return;

        tab.PdfNavigationPending = false;
        if (!success || !tab.IsPdfDocument)
            RestoreWebViewAfterPdf(tab, webView);
    }

    private void RestoreWebViewAfterPdf(BrowserTab tab, WebView2 webView)
    {
        if (tab.PdfNavigationPending || tab.Content is not PdfViewer)
            return;

        tab.Content = webView;
        if (ReferenceEquals(SelectedTab, tab))
            PresentTabContent(webView);
    }

    private void InitializeKeyboardHandling()
    {
        if (RootGrid.XamlRoot is null)
            return;

        _keyboardSource = InputKeyboardSource.GetForIsland(
            RootGrid.XamlRoot.ContentIsland);

        _keyboardSource.KeyDown += OnKeyboardSourceKeyDown;
    }

    private void OnKeyboardSourceKeyDown(
        InputKeyboardSource sender,
        Microsoft.UI.Input.KeyEventArgs args)
    {
        VirtualKey key = args.VirtualKey;

        CoreVirtualKeyStates ctrlState =
            InputKeyboardSource.GetKeyStateForCurrentThread(
                VirtualKey.Control);

        CoreVirtualKeyStates shiftState =
            InputKeyboardSource.GetKeyStateForCurrentThread(
                VirtualKey.Shift);

        CoreVirtualKeyStates altState =
            InputKeyboardSource.GetKeyStateForCurrentThread(
                VirtualKey.Menu);

        bool ctrl = (ctrlState & CoreVirtualKeyStates.Down) != 0;
        bool shift = (shiftState & CoreVirtualKeyStates.Down) != 0;
        bool alt = (altState & CoreVirtualKeyStates.Down) != 0;

        if (TryHandleShortcut(key, ctrl, shift, alt))
            args.Handled = true;
    }

    private string GetConfiguredFontFamily(
        string settingKey,
        string defaultFontFamily)
    {
        string? fontFamily = _settings.Values[settingKey] as string;

        return string.IsNullOrWhiteSpace(fontFamily)
            ? defaultFontFamily
            : fontFamily;
    }

    public async Task ApplyWebFontFamiliesToAllTabsAsync()
    {
        foreach (BrowserTab tab in _browserTabs.Values.ToArray())
        {
            if (tab.WebView?.CoreWebView2 is { } core)
                await ApplyWebFontFamiliesAsync(
                    core,
                    replaceExistingSession: true);
        }
    }

    private async Task ApplyWebFontFamiliesAsync(
        CoreWebView2 core,
        bool replaceExistingSession = false)
    {
        await _webFontSettingsLock.WaitAsync();

        try
        {
            if (_webFontDevToolsSessions.TryGetValue(
                    core,
                    out string? existingSessionId))
            {
                if (!replaceExistingSession)
                    return;

                _webFontDevToolsSessions.Remove(core);

                try
                {
                    await core.CallDevToolsProtocolMethodAsync(
                        "Target.detachFromTarget",
                        JsonSerializer.Serialize(new
                        {
                            sessionId = existingSessionId
                        }));
                }
                catch (Exception ex)
                {
                    Debug.WriteLine(
                        $"failed to replace the web font devtools session: {ex}");
                }
            }

            var fontFamilies = new Dictionary<string, string>
            {
                ["standard"] = GetConfiguredFontFamily(
                    "StandardFont",
                    DefaultStandardFontFamily),
                ["serif"] = GetConfiguredFontFamily(
                    "SerifFont",
                    DefaultSerifFontFamily),
                ["sansSerif"] = GetConfiguredFontFamily(
                    "SansSerifFont",
                    DefaultSansSerifFontFamily),
                ["fixed"] = GetConfiguredFontFamily(
                    "MonospaceFont",
                    DefaultMonospaceFontFamily),
                ["math"] = GetConfiguredFontFamily(
                    "MathFont",
                    DefaultMathFontFamily)
            };

            string parameters = JsonSerializer.Serialize(new
            {
                fontFamilies,
                forScripts = FontScriptCodes.Select(script => new
                {
                    script,
                    fontFamilies
                })
            });

            bool createdSession = !_webFontDevToolsSessions.TryGetValue(
                core,
                out string? sessionId);

            if (createdSession)
            {
                string targetInfoJson =
                    await core.CallDevToolsProtocolMethodAsync(
                        "Target.getTargetInfo",
                        "{}");

                using JsonDocument targetInfo =
                    JsonDocument.Parse(targetInfoJson);

                string targetId = targetInfo.RootElement
                    .GetProperty("targetInfo")
                    .GetProperty("targetId")
                    .GetString()
                    ?? throw new InvalidOperationException("The WebView2 target ID was not returned.");

                string attachResultJson =
                    await core.CallDevToolsProtocolMethodAsync(
                        "Target.attachToTarget",
                        JsonSerializer.Serialize(new
                        {
                            targetId,
                            flatten = true
                        }));

                using JsonDocument attachResult =
                    JsonDocument.Parse(attachResultJson);

                sessionId = attachResult.RootElement
                    .GetProperty("sessionId")
                    .GetString();

                if (string.IsNullOrWhiteSpace(sessionId))
                    throw new InvalidOperationException("The WebView2 DevTools session ID was not returned.");
            }

            await core.CallDevToolsProtocolMethodForSessionAsync(
                sessionId,
                "Page.setFontFamilies",
                parameters);

            if (createdSession)
                _webFontDevToolsSessions[core] = sessionId!;
        }
        catch (Exception ex)
        {
            _webFontDevToolsSessions.Remove(core);
            Debug.WriteLine($"failed to apply web font families: {ex}");
        }
        finally
        {
            _webFontSettingsLock.Release();
        }
    }

    private Task InitializeWebViewAsync(
        WebView2 webView,
        string url) =>
        InitializeWebViewAsync(webView, new Uri(url));

    private async Task InitializeWebViewAsync(
        WebView2 webView,
        Uri uri)
    {
        await webView.EnsureCoreWebView2Async(
            App.WebViewEnvironment);

        if (webView.CoreWebView2 is { } core)
        {
            await _fingerprintingProtection.AttachAsync(core);

            await ConfigureWebMessageHandlingAsync(webView, core);
        }

        await EnableLoadProgressTrackingAsync(webView);

        webView.Source = uri;
    }

    private void InitializeWebViewCore(
        BrowserTab tab,
        WebView2 webView,
        Button audioButton,
        Image favicon)
    {
        if (webView.CoreWebView2 is not { } core)
            return;

        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.Settings.AreDefaultScriptDialogsEnabled = false;

        ConfigureDownloadHandlers(core, webView);
        ConfigureDiagnostics(core);
        ConfigureStatusBarHandling(core);
        ConfigureScriptDialogHandling(core, webView);
        ConfigureScreenCaptureHandling(core, webView);
        ConfigureNewWindowHandling(core);
        ConfigureMediaAndPageHandlers(
            tab,
            webView,
            core,
            audioButton,
            favicon);
        ConfigurePermissionHandling(core, webView);
        ConfigureNotificationHandling(core);
    }

    private async Task ConfigureWebMessageHandlingAsync(
        WebView2 webView,
        CoreWebView2 core)
    {
        core.WebMessageReceived += (sender, args) =>
        {
            string message = args.TryGetWebMessageAsString();

            if ((message == $"{AudioPlaybackMessagePrefix}true" ||
                 message == $"{AudioPlaybackMessagePrefix}false") &&
                webView.Tag is BrowserTab tab)
            {
                bool playing =
                    message == $"{AudioPlaybackMessagePrefix}true";

                _tabMediaPlayback[core] = playing;

                if (playing)
                {
                    CancelTabAudio(webView);
                    UpdateTabAudioButton(tab.AudioButton, core);
                    UpdateAudioButton();
                }
                else
                {
                    ReplaceAudioCancellation(webView);
                    _ = DelayBeforeHidingAudioButtonAsync(
                        webView,
                        tab.AudioButton,
                        core);
                }

                return;
            }

            if (ReferenceEquals(SelectedWebView, webView) &&
                _webViewShortcutTokens.TryGetValue(
                    webView,
                    out string? token) &&
                message.StartsWith(
                    $"fluentbrowser-shortcut:{token}:",
                    StringComparison.Ordinal))
            {
                TryHandleWebViewShortcut(
                    message[("fluentbrowser-shortcut:".Length +
                             token.Length + 1)..]);
            }
        };

        string token = Guid.NewGuid().ToString("N");
        _webViewShortcutTokens[webView] = token;

        await core.AddScriptToExecuteOnDocumentCreatedAsync(
            BuildWebViewShortcutBridgeScript(token));

        await core.AddScriptToExecuteOnDocumentCreatedAsync(
            BuildAudioMonitorScript());

        Windows.UI.Color accentColor =
            ((Microsoft.UI.Xaml.Media.SolidColorBrush)
                Application.Current.Resources[
                    "AccentFillColorSelectedTextBackgroundBrush"])
            .Color;

        await core.AddScriptToExecuteOnDocumentCreatedAsync(
            BuildSelectionColorScript(accentColor));
    }

    private static string BuildAudioMonitorScript() =>
        BrowserScriptLoader.Load("Scripts.Browser.audio-monitor.js")
            .Replace(
                "__AUDIO_PLAYBACK_MESSAGE_PREFIX__",
                JsonSerializer.Serialize(AudioPlaybackMessagePrefix),
                StringComparison.Ordinal);

    private static string BuildSelectionColorScript(
        Windows.UI.Color accentColor)
    {
        string background =
            $"rgba({accentColor.R}, {accentColor.G}, {accentColor.B}, 1)";

        return BrowserScriptLoader.Load("Scripts.Browser.selection-color.js")
            .Replace(
                "__SELECTION_BACKGROUND__",
                JsonSerializer.Serialize(background),
                StringComparison.Ordinal);
    }

    private bool TryHandleWebViewShortcut(string shortcut)
    {
        return shortcut switch
        {
            "new-tab" => TryInvokeConfigurable(Enums.BrowserShortcut.NewTab),
            "close-tab" => TryInvokeConfigurable(Enums.BrowserShortcut.CloseTab),
            "reopen-tab" => TryInvokeConfigurable(Enums.BrowserShortcut.ReopenTab),
            "focus-address" => TryInvokeConfigurable(Enums.BrowserShortcut.FocusAddressBar),
            "reload" => TryInvokeConfigurable(Enums.BrowserShortcut.Reload),
            "next-tab" => TryInvokeConfigurable(Enums.BrowserShortcut.NextTab),
            "previous-tab" => TryInvokeConfigurable(Enums.BrowserShortcut.PreviousTab),
            "find-on-page" => TryInvokeConfigurable(Enums.BrowserShortcut.FindOnPage),
            "hard-reload" => TryHandleShortcut(
                VirtualKey.R, ctrl: true, shift: true, alt: false),
            "reload-f5" => TryHandleShortcut(
                VirtualKey.F5, ctrl: false, shift: false, alt: false),
            "zoom-in" => TryHandleShortcut(
                (VirtualKey)187, ctrl: true, shift: false, alt: false),
            "zoom-out" => TryHandleShortcut(
                (VirtualKey)189, ctrl: true, shift: false, alt: false),
            "zoom-reset" => TryHandleShortcut(
                VirtualKey.Number0, ctrl: true, shift: false, alt: false),
            "back" => TryHandleShortcut(
                VirtualKey.Left, ctrl: false, shift: false, alt: true),
            "forward" => TryHandleShortcut(
                VirtualKey.Right, ctrl: false, shift: false, alt: true),
            "duplicate-tab" => TryHandleShortcut(
                VirtualKey.D, ctrl: true, shift: true, alt: false),
            "dev-tools" => TryHandleShortcut(
                VirtualKey.F12, ctrl: false, shift: false, alt: false),
            "dev-tools-inspect" => TryHandleShortcut(
                VirtualKey.I, ctrl: true, shift: true, alt: false),
            "view-source" => TryHandleShortcut(
                VirtualKey.U, ctrl: true, shift: false, alt: false),
            "print" => TryHandleShortcut(
                VirtualKey.P, ctrl: true, shift: false, alt: false),
            "fullscreen" => HandleFullscreenShortcut(),
            _ => false
        };
    }

    private bool TryInvokeConfigurable(Enums.BrowserShortcut action)
    {
        if (_shortcuts[action].Keys.Count == 0)
            return false;

        InvokeShortcut(action);
        return true;
    }

    private bool HandleFullscreenShortcut()
    {
        ToggleBrowserFullscreen();
        return true;
    }

    private void RefreshWebViewShortcuts()
    {
        foreach (var pair in _webViewShortcutTokens)
        {
            WebView2 webView = pair.Key;
            string token = pair.Value;

            if (webView.CoreWebView2 is null)
                continue;

            _ = webView.CoreWebView2.ExecuteScriptAsync(
                BuildWebViewShortcutBridgeScript(token));
        }
    }

    private string BuildWebViewShortcutBridgeScript(string token)
    {
        string script =
            BrowserScriptLoader.Load("Scripts.Browser.shortcut-bridge.js");

        return script
            .Replace("__TOKEN__", JsonSerializer.Serialize(token), StringComparison.Ordinal)
            .Replace("__NEW_TAB_CONDITION__", BuildJsMatchCondition(Enums.BrowserShortcut.NewTab), StringComparison.Ordinal)
            .Replace("__CLOSE_TAB_CONDITION__", BuildJsMatchCondition(Enums.BrowserShortcut.CloseTab), StringComparison.Ordinal)
            .Replace("__REOPEN_TAB_CONDITION__", BuildJsMatchCondition(Enums.BrowserShortcut.ReopenTab), StringComparison.Ordinal)
            .Replace("__FOCUS_ADDRESS_CONDITION__", BuildJsMatchCondition(Enums.BrowserShortcut.FocusAddressBar), StringComparison.Ordinal)
            .Replace("__RELOAD_CONDITION__", BuildJsMatchCondition(Enums.BrowserShortcut.Reload), StringComparison.Ordinal)
            .Replace("__NEXT_TAB_CONDITION__", BuildJsMatchCondition(Enums.BrowserShortcut.NextTab), StringComparison.Ordinal)
            .Replace("__PREVIOUS_TAB_CONDITION__", BuildJsMatchCondition(Enums.BrowserShortcut.PreviousTab), StringComparison.Ordinal)
            .Replace("__FIND_ON_PAGE_CONDITION__", BuildJsMatchCondition(Enums.BrowserShortcut.FindOnPage), StringComparison.Ordinal);
    }

    private string BuildJsMatchCondition(Enums.BrowserShortcut action)
    {
        HotkeySettings settings = _shortcuts[action];

        if (settings.Keys.Count == 0)
            return "false";

        bool wantCtrl = settings.Keys.Any(IsControlKey);
        bool wantShift = settings.Keys.Any(IsShiftKey);
        bool wantAlt = settings.Keys.Any(IsAltKey);
        bool wantWin = settings.Keys.Any(IsWindowsKey);

        VirtualKey? primary = settings.Keys
            .Where(k => !IsModifier(k))
            .Cast<VirtualKey?>()
            .FirstOrDefault();

        if (primary is null)
            return "false";

        string code = VirtualKeyToJsCode(primary.Value);

        return
            $"ctrl === {(wantCtrl ? "true" : "false")} && " +
            $"shift === {(wantShift ? "true" : "false")} && " +
            $"alt === {(wantAlt ? "true" : "false")} && " +
            $"meta === {(wantWin ? "true" : "false")} && " +
            $"code === \"{code}\"";
    }

    private static string VirtualKeyToJsCode(VirtualKey key)
    {
        if (key >= VirtualKey.A && key <= VirtualKey.Z)
            return "Key" + key;

        if (key >= VirtualKey.Number0 && key <= VirtualKey.Number9)
            return "Digit" + ((int)key - (int)VirtualKey.Number0);

        if (key >= VirtualKey.F1 && key <= VirtualKey.F24)
            return key.ToString();

        return key switch
        {
            VirtualKey.Tab => "Tab",
            VirtualKey.Enter => "Enter",
            VirtualKey.Escape => "Escape",
            VirtualKey.Space => "Space",
            VirtualKey.Left => "ArrowLeft",
            VirtualKey.Right => "ArrowRight",
            VirtualKey.Up => "ArrowUp",
            VirtualKey.Down => "ArrowDown",
            VirtualKey.Home => "Home",
            VirtualKey.End => "End",
            VirtualKey.PageUp => "PageUp",
            VirtualKey.PageDown => "PageDown",
            VirtualKey.Insert => "Insert",
            VirtualKey.Delete => "Delete",
            VirtualKey.Back => "Backspace",
            VirtualKey.Add => "NumpadAdd",
            VirtualKey.Subtract => "NumpadSubtract",
            (VirtualKey)187 => "Equal",
            (VirtualKey)189 => "Minus",
            _ => key.ToString()
        };
    }

    private void ConfigureDiagnostics(CoreWebView2 core)
    {
        core.ProcessFailed += (_, args) => // debug
        {
            Debug.WriteLine(
                $"WebView2 process failed: " +
                $"Kind={args.ProcessFailedKind}, " +
                $"Reason={args.Reason}");
        };
    }



    private void ConfigurePermissionHandling(
        CoreWebView2 core,
        WebView2 webView)
    {
        core.PermissionRequested += async (_, args) =>
        {
            var (title, message) = args.PermissionKind switch
            {
                CoreWebView2PermissionKind.Notifications =>
                    ("NotificationRequestTitle", "NotificationRequestMessage"),

                CoreWebView2PermissionKind.Microphone =>
                    ("MicrophoneRequestTitle", "MicrophoneRequestMessage"),

                CoreWebView2PermissionKind.Camera =>
                    ("CameraRequestTitle", "CameraRequestMessage"),

                CoreWebView2PermissionKind.Geolocation =>
                    ("LocationRequestTitle", "LocationRequestMessage"),

                _ => (null, null)
            };

            if (title is null || message is null)
                return;

            var deferral = args.GetDeferral();

            try
            {
                var messageBlock = new TextBlock
                {
                    Text = string.Format(
                        LocalizerExtensions.GetLocalizedString(message),
                        args.Uri),
                    TextWrapping = TextWrapping.Wrap
                };

                var dialog = new LightDismissContentDialog
                {
                    Title = LocalizerExtensions.GetLocalizedString(title),
                    Content = messageBlock,

                    PrimaryButtonText = LocalizerExtensions.GetLocalizedString("Allow"),
                    CloseButtonText = LocalizerExtensions.GetLocalizedString("Block"),

                    DefaultButton = ContentDialogButton.Primary,
                    XamlRoot = webView.XamlRoot,
                    RequestedTheme = RootGrid.RequestedTheme,
                    Style = (Style)Application.Current.Resources["FixedContentDialogStyle"],
                };

                var respondedWithButton = false;

                dialog.PrimaryButtonClick += (_, _) => respondedWithButton = true;
                dialog.CloseButtonClick += (_, _) => respondedWithButton = true;

                var result = await dialog.ShowAsync();

                args.State = result == ContentDialogResult.Primary
                    ? CoreWebView2PermissionState.Allow
                    : CoreWebView2PermissionState.Deny;

                args.SavesInProfile = respondedWithButton;
            }
            finally
            {
                deferral.Complete();
            }
        };
    }

    private void ConfigureNotificationHandling(CoreWebView2 core)
    {
        core.NotificationReceived += (_, args) =>
        {
            args.Handled = true;

            var notification = args.Notification;

            var builder = new AppNotificationBuilder()
                .AddArgument("url", args.SenderOrigin)
                .AddText(notification.Title)
                .AddText(notification.Body);

            static Uri? GetUri(string? value) =>
                Uri.TryCreate(value, UriKind.Absolute, out var uri) ? uri : null;

            if (GetUri(notification.IconUri) is { } iconUri)
                builder.SetAppLogoOverride(iconUri);

            if (GetUri(notification.BodyImageUri) is { } heroUri)
                builder.SetHeroImage(heroUri);

            var appNotification = builder.BuildNotification();

            AppNotificationManager.Default.Show(appNotification);
            notification.ReportShown();
        };
    }

    private void ConfigureStatusBarHandling(CoreWebView2 core)
    {
        core.StatusBarTextChanged += (_, _) =>
        {
            string text = core.StatusBarText;

            if (!string.IsNullOrEmpty(text))
            {
                StatusBar.Text = text;
                StatusBarBorder.Opacity = 1;
            }
            else
            {
                StatusBarBorder.Opacity = 0;
            }
        };
    }

    private void ConvertInternalTabToWeb(
        BrowserTab tab,
        Uri target)
    {
        if (tab.Content is StartPage or SettingsPage)
        {
            string? internalUri = GetInternalPageUri(tab.Content);

            tab.HistoryPage = tab.Content;
            tab.HistoryPageUri = internalUri;

            if (internalUri is not null)
            {
                tab.InternalPages[internalUri] = tab.Content;

            }
        }
        else
        {
            tab.HistoryPage = null;
            tab.HistoryPageUri = null;
            tab.InternalPages.Clear();

            if (tab.Content is IDisposable disposable)
                disposable.Dispose();
        }

        var webView = new WebView2();

        tab.Content = webView;
        tab.ErrorPage = null;
        tab.WebView = webView;
        tab.WasDiscarded = false;
        tab.IsInitializing = true;
        tab.LastKnownUrl = target.AbsoluteUri;

        webView.Tag = tab;

        ConfigureWebView(
            tab,
            webView,
            tab.Title,
            tab.ProgressRing,
            tab.AudioButton,
            tab.Favicon,
            target.AbsoluteUri,
            initializeNavigation: false);

        if (ReferenceEquals(SelectedTab, tab))
        {
            PresentTabContent(webView);
            webView.Visibility = Visibility.Visible;
            ResetAddressBarForNavigationFromInternalPage(tab, target);
        }

        _ = InitializeWebViewAsync(
            webView,
            target);
    }

    private void CreateWebViewForHistoryEntry(
        BrowserTab tab,
        int targetIndex,
        string targetUri)
    {
        if (!Uri.TryCreate(targetUri, UriKind.Absolute, out Uri? target) ||
            IsInternalPageUri(target))
        {
            return;
        }

        var webView = new WebView2
        {
            Tag = tab,
            Visibility = ReferenceEquals(SelectedTab, tab)
                ? Visibility.Visible
                : Visibility.Collapsed
        };

        int previousIndex = tab.PendingHistoryNavigationPreviousIndex
            ?? tab.NavigationHistoryIndex;
        tab.NavigationHistoryIndex = targetIndex;
        tab.PendingHistoryNavigationIndex = targetIndex;
        tab.PendingHistoryNavigationPreviousIndex = previousIndex;
        tab.Content = webView;
        tab.ErrorPage = null;
        tab.WebView = webView;
        tab.WasDiscarded = false;
        tab.IsInitializing = true;
        tab.LastKnownUrl = target.AbsoluteUri;

        ConfigureWebView(
            tab,
            webView,
            tab.Title,
            tab.ProgressRing,
            tab.AudioButton,
            tab.Favicon,
            target.AbsoluteUri,
            initializeNavigation: false);

        if (ReferenceEquals(SelectedTab, tab))
        {
            PresentTabContent(webView);
            UpdateAddressBar(target, force: true);
        }

        _ = InitializeWebViewAsync(webView, target);
    }

    private void ReplaceRetainedInternalPageWebView(
        BrowserTab tab,
        Uri target)
    {
        if (tab.WebView is not WebView2 previousWebView)
        {
            ConvertInternalTabToWeb(tab, target);
            return;
        }

        CleanupWebViewTracking(previousWebView);
        RemoveWebViewFromTabHost(previousWebView);
        previousWebView.Tag = null;
        previousWebView.Close();

        tab.PendingHistoryNavigationIndex = null;
        tab.PendingHistoryNavigationPreviousIndex = null;
        tab.ErrorPage = null;
        tab.WasDiscarded = false;
        tab.IsInitializing = true;
        tab.LastKnownUrl = target.AbsoluteUri;

        var webView = new WebView2
        {
            Tag = tab,
            Visibility = ReferenceEquals(SelectedTab, tab)
                ? Visibility.Visible
                : Visibility.Collapsed
        };

        tab.Content = webView;
        tab.WebView = webView;

        ConfigureWebView(
            tab,
            webView,
            tab.Title,
            tab.ProgressRing,
            tab.AudioButton,
            tab.Favicon,
            target.AbsoluteUri,
            initializeNavigation: false);

        if (ReferenceEquals(SelectedTab, tab))
        {
            PresentTabContent(webView);
            ResetAddressBarForNavigationFromInternalPage(tab, target);
        }

        _ = InitializeWebViewAsync(webView, target);
    }

    private static string? GetBestExtensionIconPath(
        string extensionPath,
        JsonElement manifest)
    {
        int[] preferredSizes = { 32, 48, 16, 64, 128, 24, 20 };

        if (TryGetIconFromObject(
                manifest,
                "icons",
                preferredSizes,
                extensionPath,
                out string? path))
        {
            return path;
        }

        foreach (string key in new[]
        {
        "action",
        "browser_action",
        "page_action"
    })
        {
            if (!manifest.TryGetProperty(
                    key,
                    out JsonElement action))
            {
                continue;
            }

            if (action.TryGetProperty(
                    "default_icon",
                    out JsonElement defaultIcon))
            {
                if (defaultIcon.ValueKind == JsonValueKind.String)
                {
                    string? rel = defaultIcon.GetString();

                    if (!string.IsNullOrWhiteSpace(rel))
                    {
                        string full =
                            Path.Combine(extensionPath, rel);

                        if (File.Exists(full))
                            return full;
                    }
                }
                else if (TryGetIconFromObject(
                             action,
                             "default_icon",
                             preferredSizes,
                             extensionPath,
                             out path))
                {
                    return path;
                }
            }
        }

        return null;
    }

    private static bool TryGetIconFromObject(
        JsonElement parent,
        string propertyName,
        int[] preferredSizes,
        string extensionPath,
        out string? fullPath)
    {
        fullPath = null;

        if (!parent.TryGetProperty(
                propertyName,
                out JsonElement icons) ||
            icons.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        foreach (int size in preferredSizes)
        {
            if (!icons.TryGetProperty(
                    size.ToString(),
                    out JsonElement iconEl))
            {
                continue;
            }

            string? rel = iconEl.GetString();

            if (string.IsNullOrWhiteSpace(rel))
                continue;

            string candidate =
                Path.Combine(extensionPath, rel);

            if (File.Exists(candidate))
            {
                fullPath = candidate;
                return true;
            }
        }

        foreach (JsonProperty prop in icons.EnumerateObject())
        {
            string? rel = prop.Value.GetString();

            if (string.IsNullOrWhiteSpace(rel))
                continue;

            string candidate =
                Path.Combine(extensionPath, rel);

            if (File.Exists(candidate))
            {
                fullPath = candidate;
                return true;
            }
        }

        return false;
    }
}

public sealed class ExtensionListItem : System.ComponentModel.INotifyPropertyChanged
{
    public string ExtensionId { get; }
    public string Name { get; }
    public bool HasPopup { get; }

    private bool _isEnabled;

    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (_isEnabled == value)
                return;

            _isEnabled = value;

            PropertyChanged?.Invoke(
                this,
                new System.ComponentModel.PropertyChangedEventArgs(
                    nameof(IsEnabled)));
        }
    }

    public UIElement Icon { get; }

    public event System.ComponentModel.PropertyChangedEventHandler?
        PropertyChanged;

    public ExtensionListItem(
        string extensionId,
        string name,
        bool isEnabled,
        bool hasPopup,
        UIElement icon)
    {
        ExtensionId = extensionId;
        Name = name;
        _isEnabled = isEnabled;
        HasPopup = hasPopup;
        Icon = icon;
    }
}
