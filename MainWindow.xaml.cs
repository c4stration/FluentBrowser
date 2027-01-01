using FluentBrowser.Pages;
using FluentBrowser.Shared;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Windows.Storage;
using WinRT.Interop;
using WinUI3Localizer;

namespace FluentBrowser;

public sealed partial class MainWindow : Window
{
    private readonly ApplicationDataContainer _settings;
    private readonly AppWindow _appWindow;

    private readonly HashSet<WebView2> _loadingWebViews = new();
    private readonly Dictionary<TabViewItem, BrowserTab> _browserTabs = new();

    private BrowserTab? SelectedTab =>
        MainTabView.SelectedItem is TabViewItem tab &&
        _browserTabs.TryGetValue(tab, out var browserTab)
            ? browserTab
            : null;

    private WebView2? SelectedWebView =>
        SelectedTab?.WebView;

    public MainWindow()
    {
        InitializeComponent();
        InitializeTabContentHost();
        UpdateTabContextCloseDirectionText();

        _settings = ApplicationData.Current.LocalSettings;
        _searchSuggestionProvider = new SearchSuggestionProvider(_httpClient);

        Favorites.CollectionChanged += Favorites_CollectionChanged;
        LoadFavorites();

        _ = LoadDownloadHistoryAsync();

        ApplyBackdropMaterial(
            _settings.Values["BackdropMaterial"] as string ?? "Mica");

        ApplyTabWidth(
            _settings.Values["TabWidth"] as string ?? "Equal");

        RegisterKeyboardAccelerators();
        InitializeKeyboardHandling();

#if !DEBUG
        this.UnloadObject(DebugTextBlock);
        ShowDebugTextBlockItem.IsEnabled = false;
        ShowDebugTextBlockItem.Click += ShowDebugTextBlock_Click;
#endif

        var themeRoot =
            Content as FrameworkElement
            ?? throw new InvalidOperationException(
                "MainWindow.Content must be a FrameworkElement.");

        App.RegisterThemeRoot(themeRoot, this);

        themeRoot.ActualThemeChanged += (_, _) =>
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                _ = ApplyThemeColorTintAsync(
                    _settings.Values["ThemeColorTint"] as bool? ?? true);
            });
        };

        Localizer.Get().LanguageChanged +=
            OnLanguageChanged;

        BrowserChrome.SizeChanged += (_, _) =>
            UpdateFullscreenContentLayout();

        UpdateFullscreenContentLayout();

        MainTabView.Resources["TabViewItemHeaderBackgroundSelected"] =
            _tabViewSelectedBackgroundBrush;

        AudioToggleButton.PointerPressed += AudioToggleButton_PointerPressed;
        AudioToggleButton.PointerReleased += AudioToggleButton_PointerReleased;
        AudioToggleButton.PointerCanceled += AudioToggleButton_PointerCanceled;
        AudioToggleButton.PointerCaptureLost += AudioToggleButton_PointerCaptureLost;

        AddressBarTrailingButtons.Items.Remove(AudioToggleButton);
        AddressBarTrailingButtons.Items.Remove(ZoomButton);

        FindOnPageBox.RegisterPropertyChangedCallback(
            AutoSuggestBox.TextProperty,
            FindOnPageBox_TextPropertyChanged);

        FindOnPageBox.AddHandler(
            UIElement.KeyDownEvent,
            new KeyEventHandler(FindOnPageBox_KeyDownHandled),
            true);

        Directory.CreateDirectory(Paths.FaviconCache);
        _ = TrimFaviconDiskCacheAsync();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(DragRegion);

        var hwnd = WindowNative.GetWindowHandle(this);
        var windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(hwnd);

        _appWindow = AppWindow.GetFromWindowId(windowId);
        ApplyTitleBarTheme(
            _settings.Values["Theme"] as string ?? "System");
        InitializeFullscreenPointerTracking();
        InitializeWindowSizePersistence();

        _appWindow.Closing += MainWindow_Closing;
        Closed += MainWindow_Closed;

        InitializeTabMemoryManagement();

        RootGrid.Loaded += (_, _) => _ = InitializeBrowserProfileAsync();

        InitializeStartup();
    }

#if !DEBUG
    private void ShowDebugTextBlock_Click(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleMenuFlyoutItem item)
        {
            DebugTextBlock.Visibility = item.IsChecked
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
    }
#endif

    public nint GetWindowHandle()
    {
        return WindowNative.GetWindowHandle(this);
    }

    private void OnLanguageChanged(
        object? sender,
        LanguageChangedEventArgs e)
    {
        UpdateTabContextCloseDirectionText();

        foreach (DownloadItem item in Downloads)
            item.UpdateLocalizedStatus();

        foreach (BrowserTab tab in _browserTabs.Values)
        {
            if (tab.Content is SettingsPage)
            {
                tab.Title.Text = LocalizerExtensions.GetLocalizedString("SettingsTitle");
            }
            else if (tab.Content is StartPage)
            {
                tab.Title.Text = LocalizerExtensions.GetLocalizedString("StartTitle");
            }
        }
    }

    internal void UpdateTabContextCloseDirectionText()
    {
        string resourceKey =
            App.CurrentFlowDirection == FlowDirection.RightToLeft
                ? "TabContextCloseLeft"
                : "TabContextCloseRight";

        TabContextCloseRightMenuItem.Text =
            LocalizerExtensions.GetLocalizedString(resourceKey);
    }

    private void trainML(object sender, RoutedEventArgs e)
    {
        _ = SuggestionModelTrainer.TrainInBackgroundAsync();
    }

    private void ForceGarbageCollectionButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        ForceGarbageCollection(true);
    }

    private void ForceGarbageCollection(bool printResults = false)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        if (printResults)
        {
            Debug.WriteLine(
                $"Managed heap: {GC.GetTotalMemory(false) / 1024:N0} KB");
        }
    }
}
