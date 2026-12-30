using CommunityToolkit.WinUI.Controls;
using FluentBrowser.Controls;
using FluentBrowser.Shared;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Windows.Globalization;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using WinRT.Interop;
using WinUI3Localizer;

namespace FluentBrowser.Pages;

public sealed class CustomSiteItem : System.ComponentModel.INotifyPropertyChanged
{
    private IconElement _icon = new FontIcon { Glyph = "\uE774" };

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    public IconElement Icon
    {
        get => _icon;
        private set
        {
            _icon = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Icon)));
        }
    }

    public async Task LoadCachedIconAsync()
    {
        if (App.MainWindow is MainWindow window &&
            Uri.TryCreate(Url, UriKind.Absolute, out Uri? uri) &&
            await window.GetCachedPageFaviconAsync(uri) is { } bitmap)
        {
            Icon = new ImageIcon { Source = bitmap };
        }
    }
    public string Url { get; set; } = string.Empty;
    public string Header { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
}

public sealed partial class SettingsPage : Page, IDisposable
{
    private readonly ObservableCollection<CustomSiteItem> _customSites = new();

    private const string ExtensionTabsCompatibilityShim = """
        (() => {
          const tabs = chrome.tabs;
          if (!tabs) return;

          tabs.remove = (tabIds, callback) => {
            const ids = Array.isArray(tabIds) ? tabIds : [tabIds];
            const closeTabs = Promise.all(ids.map((tabId) =>
              tabs.update(tabId, {
                url: `https://tabs.fluentbrowser.invalid/close-tab/${encodeURIComponent(tabId)}`
              })
            )).then(() => undefined);

            if (typeof callback === "function") {
              closeTabs.then(() => callback(), () => callback());
              return undefined;
            }

            return closeTabs;
          };
        })();
        """;

    private string? _faviconCacheDescriptionTemplate;

    private readonly ApplicationDataContainer _settings;
    private MainWindow? _mainWindow;
    private bool _isDisposed;
    private bool _deferredContentLoadStarted;
    public bool IsDisposed => _isDisposed;
    private bool _loadingSettings;
    public event EventHandler? FullWebAddressChanged;
    public event EventHandler? SearchSuggestionsChanged;
    public event EventHandler? SearchEngineChanged;
    public event EventHandler? FingerprintingProtectionChanged;
    public event EventHandler? TrackingPreventionChanged;
    private readonly SemaphoreSlim _extensionLoadLock = new(1, 1);
    private int _extensionLoadVersion;
    internal static readonly List<WeakReference> Instances = new();

    private static readonly Lazy<Task<string[]>> InstalledFontFamiliesTask =
        new(() => Task.Run(GetInstalledFontFamilies));
    private static readonly Lazy<Task<string[]>> InstalledMathFontFamiliesTask =
        new(() => Task.Run(GetInstalledMathFontFamilies));
    private const uint MathTableTag = 0x4854414D;

    public SettingsPage()
    {
        InitializeComponent();
        Loaded += SettingsPage_Loaded;

        if (App.MainWindow is MainWindow window)
        {
            _mainWindow = window;
            _mainWindow.FaviconCacheChanged += MainWindow_FaviconCacheChanged;
            _mainWindow.BrowserExtensionChanged +=
                MainWindow_BrowserExtensionChanged;

            _mainWindow.BrowserExtensionsReset +=
                MainWindow_BrowserExtensionsReset;
        }

        _settings = ApplicationData.Current.LocalSettings;

        _loadingSettings = true;

        AddExtensionButton.Click += AddExtensionButton_Click;
        FingerprintingProtectionToggleSwitch.Toggled +=
            FingerprintingProtectionToggleSwitch_Toggled;

        LoadTheme();
        LoadWebTheme();
        LoadBackdropMaterial();
        LoadLanguage();
        LoadTextDirection(ResolveLanguage(
            _settings.Values["Language"] as string ?? "System"));
        LoadTabWidth();
        LoadAddressBarAlignment();
        LoadNewTabPosition();
        LoadFullWebAddress();
        LoadFingerprintingProtection();
        LoadCanvasProtection();
        LoadAudioProtection();
        LoadHardwareConcurrencyProtection();
        LoadGeometryProtection();
        LoadBrowserIdentity();
        LoadTrackingPrevention();
        LoadCustomSites();
        LoadStartupBehavior();
        LoadSearchSuggestions();
        LoadSearchEngine();
        LoadThemeColorTint();
        LoadDownloadLocation();
        LoadAskEveryDownload();
        LoadAllShortcuts();
        LoadVersion();

        CustomSitesListView.ItemsSource = _customSites;
        CustomSitesListView.DragItemsCompleted += CustomSitesListView_DragItemsCompleted;

        Localizer.Get().LanguageChanged += OnLanguageChanged;

        _loadingSettings = false;

        UpdateSystemLanguageInfoBar();
        _ = LoadTimezonesAsync();

        Instances.Add(new WeakReference(this));

        /*MathFontPreviewControl.MathML = """
            <math xmlns="http://www.w3.org/1998/Math/MathML" display="block">
              <semantics>
                <mrow>
                  <mover accent="true">
                    <mi>f</mi>
                    <mo>^</mo>
                  </mover>
                  <mo>(</mo>
                  <mi>x</mi>
                  <mo>)</mo>
                  <mo>=</mo>
                  <munderover>
                    <mo>∑</mo>
                    <mrow>
                      <mi>k</mi>
                      <mo>=</mo>
                      <mn>0</mn>
                    </mrow>
                    <mi>n</mi>
                  </munderover>
                  <mfrac>
                    <mrow>
                      <mi>n</mi>
                      <mo>!</mo>
                    </mrow>
                    <mrow>
                      <mi>k</mi>
                      <mo>!</mo>
                      <mo>(</mo>
                      <mi>n</mi>
                      <mo>−</mo>
                      <mi>k</mi>
                      <mo>)</mo>
                      <mo>!</mo>
                    </mrow>
                  </mfrac>
                  <msup>
                    <mi>a</mi>
                    <mrow>
                      <mi>n</mi>
                      <mo>−</mo>
                      <mi>k</mi>
                    </mrow>
                  </msup>
                  <msup>
                    <mi>b</mi>
                    <mi>k</mi>
                  </msup>
                  <mo>+</mo>
                  <mfrac>
                    <mrow>
                      <msqrt>
                        <mrow>
                          <msup>
                            <mi>x</mi>
                            <mn>2</mn>
                          </msup>
                          <mo>+</mo>
                          <msup>
                            <mi>y</mi>
                            <mn>2</mn>
                          </msup>
                        </mrow>
                      </msqrt>
                    </mrow>
                    <mrow>
                      <mn>1</mn>
                      <mo>+</mo>
                      <mi>x</mi>
                    </mrow>
                  </mfrac>
                  <mo>+</mo>
                  <munder>
                    <mo>∫</mo>
                    <mn>0</mn>
                  </munder>
                  <msup>
                    <mi>e</mi>
                    <mrow>
                      <mo>−</mo>
                      <mi>t</mi>
                    </mrow>
                  </msup>
                  <mi>d</mi>
                  <mi>t</mi>
                  <mo>+</mo>
                  <menclose notation="box">
                    <mrow>
                      <msub>
                        <mi>x</mi>
                        <mn>1</mn>
                      </msub>
                      <mo>+</mo>
                      <msubsup>
                        <mi>x</mi>
                        <mn>2</mn>
                        <mn>3</mn>
                      </msubsup>
                    </mrow>
                  </menclose>
                </mrow>
                <annotation encoding="application/x-tex">
                  f(x) = sum_{k=0}^{n} binom(n,k) a^{n-k} b^k
                  + sqrt(x^2+y^2)/(1+x) + integral_0^infinity e^{-t} dt
                  + (x_1 + x_2^3)
                </annotation>
              </semantics>
            </math>
            """;*/

        var available = Localizer.Get().GetAvailableLanguages();
        Debug.WriteLine("Available languages: " + string.Join(", ", available));
    }

    private async void SettingsPage_Loaded(object sender, RoutedEventArgs e)
    {
        if (_deferredContentLoadStarted || _isDisposed)
            return;

        _deferredContentLoadStarted = true;

        await Task.Yield();

        if (_isDisposed)
            return;

        _ = LoadInstalledFontsAsync();
        _ = LoadFaviconCacheDescriptionAsync();
    }

    public void Dispose()
    {
        if (_isDisposed)
            return;

        _isDisposed = true;
        _extensionLoadVersion++;
        Loaded -= SettingsPage_Loaded;

        AddExtensionButton.Click -= AddExtensionButton_Click;
        CustomSitesListView.DragItemsCompleted -=
            CustomSitesListView_DragItemsCompleted;
        CustomSitesListView.ItemsSource = null;
        _customSites.Clear();

        NewTabShortcutControl.ShortcutChanged -=
            NewTabShortcutControl_ShortcutChanged;
        CloseTabShortcutControl.ShortcutChanged -=
            CloseTabShortcutControl_ShortcutChanged;
        ReopenTabShortcutControl.ShortcutChanged -=
            ReopenTabShortcutControl_ShortcutChanged;
        FocusAddressBarShortcutControl.ShortcutChanged -=
            FocusAddressBarShortcutControl_ShortcutChanged;
        ReloadShortcutControl.ShortcutChanged -=
            ReloadShortcutControl_ShortcutChanged;
        RightTabShortcutControl.ShortcutChanged -=
            RightTabShortcutControl_ShortcutChanged;
        LeftTabShortcutControl.ShortcutChanged -=
            LeftTabShortcutControl_ShortcutChanged;
        FindOnPageShortcutControl.ShortcutChanged -=
            FindOnPageShortcutControl_ShortcutChanged;

        Localizer.Get().LanguageChanged -= OnLanguageChanged;

        NewTabShortcutControl.Dispose();
        CloseTabShortcutControl.Dispose();
        ReopenTabShortcutControl.Dispose();
        FocusAddressBarShortcutControl.Dispose();
        ReloadShortcutControl.Dispose();
        RightTabShortcutControl.Dispose();
        LeftTabShortcutControl.Dispose();
        FindOnPageShortcutControl.Dispose();

        ExtensionsExpander.Items.Clear();

        if (_mainWindow is not null)
        {
            _mainWindow.FaviconCacheChanged -= MainWindow_FaviconCacheChanged;
            _mainWindow.BrowserExtensionChanged -=
                MainWindow_BrowserExtensionChanged;
            _mainWindow.BrowserExtensionsReset -=
                MainWindow_BrowserExtensionsReset;

            _mainWindow = null;
        }

        FullWebAddressChanged = null;
        SearchSuggestionsChanged = null;
        SearchEngineChanged = null;
        FingerprintingProtectionChanged = null;
    }

    private void OnLanguageChanged(
        object? sender,
        LanguageChangedEventArgs e)
    {
        LoadVersion();
    }

    private async void MainWindow_BrowserExtensionsReset(
        object? sender,
        EventArgs e)
    {
        if (_isDisposed || _mainWindow is null)
            return;

        try
        {
            await LoadExtensionsAsync(
                await _mainWindow.GetBrowserProfileAsync());
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to refresh extensions: {ex}");
        }
    }

    private void MainWindow_BrowserExtensionsChanged(
        object? sender,
        BrowserExtensionChangedEventArgs e)
    {
        if (_isDisposed)
            return;

        foreach (object item in ExtensionsExpander.Items)
        {
            if (item is not SettingsCard card ||
                card.Content is not ToggleSwitch toggle ||
                toggle.Tag is not string extensionId)
            {
                continue;
            }

            if (!string.Equals(
                    extensionId,
                    e.ExtensionId,
                    StringComparison.Ordinal))
            {
                continue;
            }

            toggle.Toggled -= ExtensionToggle_Toggled;
            toggle.IsOn = e.IsEnabled;
            toggle.Toggled += ExtensionToggle_Toggled;

            break;
        }
    }

    private void MainWindow_BrowserExtensionChanged(
        object? sender,
        BrowserExtensionChangedEventArgs e)
    {
        if (_isDisposed)
            return;

        foreach (object item in ExtensionsExpander.Items)
        {
            if (item is not SettingsCard card ||
                card.Content is not ToggleSwitch toggle ||
                toggle.Tag is not string extensionId)
            {
                continue;
            }

            if (!string.Equals(
                    extensionId,
                    e.ExtensionId,
                    StringComparison.Ordinal))
            {
                continue;
            }

            toggle.Toggled -= ExtensionToggle_Toggled;
            toggle.IsOn = e.IsEnabled;
            toggle.Toggled += ExtensionToggle_Toggled;

            break;
        }
    }

    private async Task LoadTimezonesAsync()
    {
        TimezoneComboBox.Text = _settings.Values[FingerprintingProtectionService.TimezoneSettingName] as string ?? FingerprintingProtectionService.DefaultTimezoneId;

        if (_mainWindow is null)
            return;

        try
        {
            List<string> timezones =
                (await _mainWindow.GetSupportedTimezonesAsync()).ToList();

            if (_isDisposed)
                return;

            string selected = _settings.Values[FingerprintingProtectionService.TimezoneSettingName] as string ?? FingerprintingProtectionService.DefaultTimezoneId;

            string? match = timezones.FirstOrDefault(timezone =>
                string.Equals(
                    timezone,
                    selected,
                    StringComparison.OrdinalIgnoreCase));

            if (match is null)
            {
                timezones.Insert(0, selected);
                match = selected;
            }

            bool wasLoading = _loadingSettings;
            _loadingSettings = true;

            try
            {
                TimezoneComboBox.ItemsSource = timezones;
                TimezoneComboBox.SelectedItem = match;
            }
            finally
            {
                _loadingSettings = wasLoading;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to load timezones: {ex}");
        }
    }

    private void TimezoneComboBox_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (_loadingSettings ||
            TimezoneComboBox.SelectedItem is not string timezone)
        {
            return;
        }

        SaveTimezone(timezone);
    }

    private void TimezoneComboBox_TextSubmitted(
        ComboBox sender,
        ComboBoxTextSubmittedEventArgs e)
    {
        e.Handled = true;

        if (_loadingSettings)
            return;

        string typed = e.Text.Trim();
        string? match =
            (sender.ItemsSource as IEnumerable<string>)?.FirstOrDefault(
                candidate => string.Equals(
                    candidate,
                    typed,
                    StringComparison.OrdinalIgnoreCase));

        if (match is null)
        {
            sender.Text = _settings.Values[FingerprintingProtectionService.TimezoneSettingName] as string ?? FingerprintingProtectionService.DefaultTimezoneId;
            return;
        }

        sender.SelectedItem = match;
        sender.Text = match;
        SaveTimezone(match);
    }

    private void SaveTimezone(string timezone)
    {
        timezone = timezone.Trim();

        if (string.Equals(
                _settings.Values[FingerprintingProtectionService.TimezoneSettingName] as string ?? FingerprintingProtectionService.DefaultTimezoneId,
                timezone,
                StringComparison.Ordinal))
        {
            return;
        }

        _settings.Values[FingerprintingProtectionService.TimezoneSettingName] = timezone;
        FingerprintingProtectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void LoadTabWidth()
    {
        string width =
            _settings.Values["TabWidth"] as string
            ?? "Equal";

        TabWidthComboBox.SelectedIndex = width switch
        {
            "Equal" => 0,
            "Title" => 1,
            "Compact" => 2,
            _ => 0
        };

        TitleTabMinWidthBox.Value = _settings.Values["TitleTabMinWidth"] is double min ? min : 100;
        TitleTabMaxWidthBox.Value = _settings.Values["TitleTabMaxWidth"] is double max ? max : 240;
        TabWidth.IsExpander = TabWidthComboBox.SelectedIndex == 1;
    }

    private void TitleTabWidthBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_loadingSettings || !double.IsFinite(args.NewValue))
            return;

        string key = ReferenceEquals(sender, TitleTabMinWidthBox) ? "TitleTabMinWidth" : "TitleTabMaxWidth";
        _settings.Values[key] = args.NewValue;

        if (App.MainWindow is MainWindow window)
            window.ApplyTitleTabWidthLimits();
    }

    private void LoadAddressBarAlignment()
    {
        string alignment =
            _settings.Values["AddressBarAlignment"] as string
            ?? "Center";

        AddressBarAlignmentComboBox.SelectedIndex = alignment switch
        {
            "LeftOrRight" => 0,
            "Center" => 1,
            _ => 1
        };
    }

    private void LoadBackdropMaterial()
    {
        string material =
            _settings.Values["BackdropMaterial"] as string
            ?? "Mica";

        BackdropMaterialComboBox.SelectedIndex = material switch
        {
            "Mica" => 0,
            "MicaAlt" => 1,
            "Acrylic" => 2,
            _ => 0
        };
    }

    private void LoadVersion()
    {
        var version = Package.Current.Id.Version;

        VersionTextBlock.Text = string.Format(
            LocalizerExtensions.GetLocalizedString("AppVersion"),
            $"{version.Major}.{version.Minor}.{version.Build}"
        );
    }

    private void LoadTheme()
    {
        string theme =
            _settings.Values["Theme"] as string
            ?? "System";

        ThemeComboBox.SelectedIndex = theme switch
        {
            "Light" => 1,
            "Dark" => 2,
            _ => 0
        };

        App.ApplyTheme(theme);
    }

    private void ThemeComboBox_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (_loadingSettings || ThemeComboBox.SelectedIndex < 0)
            return;

        string theme = ThemeComboBox.SelectedIndex switch
        {
            1 => "Light",
            2 => "Dark",
            _ => "System"
        };

        _settings.Values["Theme"] = theme;

        if (App.MainWindow is MainWindow window)
        {
            window.DispatcherQueue.TryEnqueue(() =>
            {
                App.ApplyTheme(theme);
                window.ApplyWebTheme();
            });
        }
    }

    private void BackdropMaterialComboBox_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (_loadingSettings || BackdropMaterialComboBox.SelectedIndex < 0)
            return;

        string material = BackdropMaterialComboBox.SelectedIndex switch
        {
            0 => "Mica",
            1 => "MicaAlt",
            2 => "Acrylic",
            _ => "Mica"
        };

        _settings.Values["BackdropMaterial"] = material;

        App.ApplyBackdropMaterial(material);
    }

    private void TextDirComboBox_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (_loadingSettings || TextDirComboBox.SelectedIndex < 0)
            return;

        string direction = TextDirComboBox.SelectedIndex switch
        {
            0 => "LeftToRight",
            1 => "RightToLeft",
            _ => "RightToLeft"
        };

        _settings.Values["TextDirection"] = direction;

        UpdateAddressBarAlignmentOptionText();

        string language =
            _settings.Values["Language"] as string
            ?? "System";

        string resolvedLanguage = ResolveLanguage(language);

        App.ApplyFlowDirection(
            resolvedLanguage,
            direction == "RightToLeft"
                ? FlowDirection.RightToLeft
                : FlowDirection.LeftToRight);

        if (App.MainWindow is MainWindow window)
            window.ApplyAddressBarAlignment();
    }

    private void LoadLanguage()
    {
        string language =
            _settings.Values["Language"] as string
            ?? "System";

        LanguageComboBox.SelectedIndex = language switch
        {
            "ar" => 1,
            "zh-CN" => 2,
            "zh-TW" => 3,
            "de-DE" => 4,
            "en-US" => 5,
            "en-GB" => 6,
            "he" => 7,
            "ru-RU" => 8,
            "uk-UA" => 9,
            "ja-JP" => 10,
            "ko-KR" => 11,
            "ro-RO" => 12,
            "th" => 13,
            "en-UWU" => 14,
            "en-LOL" => 15,
            _ => 0
        };
    }

    private void LoadTextDirection(string language)
    {
        bool isRtlLanguage = App.IsRtlLanguage(language);

        TextDirectionCard.Visibility = isRtlLanguage
            ? Visibility.Visible
            : Visibility.Collapsed;

        if (!isRtlLanguage)
        {
            TextDirComboBox.SelectedIndex = 0;
            UpdateAddressBarAlignmentOptionText();
            return;
        }

        string direction =
            _settings.Values["TextDirection"] as string
            ?? "RightToLeft";

        TextDirComboBox.SelectedIndex = direction switch
        {
            "LeftToRight" => 0,
            "RightToLeft" => 1,
            _ => 1
        };

        UpdateAddressBarAlignmentOptionText();
    }

    private void UpdateAddressBarAlignmentOptionText()
    {
        string key = TextDirComboBox.SelectedIndex == 1
            ? "RightAlignment"
            : "LeftAlignment";

        LeftOrRightAlignment.Content =
            LocalizerExtensions.GetLocalizedString(key);

        RefreshSelectedComboBoxContent(AddressBarAlignmentComboBox);
    }

    private static void RefreshSelectedComboBoxContent(ComboBox comboBox)
    {
        if (comboBox.SelectedIndex < 0)
            return;

        _ = comboBox.ApplyTemplate();

        ContentPresenter? contentPresenter = FindDescendant<ContentPresenter>(
            comboBox,
            presenter => presenter.Name == "ContentPresenter");

        if (contentPresenter is null ||
            comboBox.ContainerFromIndex(comboBox.SelectedIndex)
                is not ComboBoxItem selectedItem)
        {
            return;
        }

        // WinUI caches the closed ComboBox's content in this presenter. The
        // Left/Right label is selected dynamically, after WinUI3Localizer has
        // completed its own ComboBox refresh, so update that cache explicitly.
        contentPresenter.Content = selectedItem.Content;
        contentPresenter.ContentTemplate = selectedItem.ContentTemplate;
        contentPresenter.ContentTemplateSelector =
            selectedItem.ContentTemplateSelector;
    }

    private static T? FindDescendant<T>(
        DependencyObject dependencyObject,
        Func<T, bool> predicate)
        where T : DependencyObject
    {
        int childCount = VisualTreeHelper.GetChildrenCount(dependencyObject);

        for (int i = 0; i < childCount; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(
                dependencyObject,
                i);

            if (child is T match && predicate(match))
                return match;

            T? descendant = FindDescendant(child, predicate);

            if (descendant is not null)
                return descendant;
        }

        return null;
    }

    private async void LanguageComboBox_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (_loadingSettings || LanguageComboBox.SelectedIndex < 0)
            return;

        string language = LanguageComboBox.SelectedIndex switch
        {
            1 => "ar",
            2 => "zh-CN",
            3 => "zh-TW",
            4 => "de-DE",
            5 => "en-US",
            6 => "en-GB",
            7 => "he",
            8 => "ru-RU",
            9 => "uk-UA",
            10 => "ja-JP",
            11 => "ko-KR",
            12 => "ro-RO",
            13 => "th",
            14 => "en-UWU",
            15 => "en-LOL",
            _ => "System"
        };

        _settings.Values["Language"] = language;

        string resolvedLanguage = ResolveLanguage(language);

        await Localizer.Get().SetLanguage(resolvedLanguage);

        _ = LoadFaviconCacheDescriptionAsync();
        LoadTextDirection(resolvedLanguage);

        if (App.IsRtlLanguage(resolvedLanguage))
        {
            string direction =
                _settings.Values["TextDirection"] as string
                ?? "RightToLeft";

            App.ApplyFlowDirection(
                resolvedLanguage,
                direction == "RightToLeft"
                    ? FlowDirection.RightToLeft
                    : FlowDirection.LeftToRight);
        }
        else
        {
            App.ApplyFlowDirection(resolvedLanguage);
        }

        if (App.MainWindow is MainWindow window)
            window.ApplyAddressBarAlignment();

        UpdateSystemLanguageInfoBar();
    }

    private void TabWidthComboBox_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (_loadingSettings || TabWidthComboBox.SelectedIndex < 0)
            return;

        string width = TabWidthComboBox.SelectedIndex switch
        {
            0 => "Equal",
            1 => "Title",
            2 => "Compact",
            _ => "Equal"
        };

        TabWidth.IsExpander = TabWidthComboBox.SelectedIndex == 1;

        _settings.Values["TabWidth"] = width;

        if (App.MainWindow is MainWindow window)
            window.ApplyTabWidth(width);
    }

    private static string ResolveLanguage(string language)
    {
        if (language != "System")
            return language;

        var available = Localizer.Get().GetAvailableLanguages()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (string preferred in ApplicationLanguages.Languages)
        {
            if (available.Contains(preferred))
                return preferred;
        }

        foreach (string preferred in ApplicationLanguages.Languages)
        {
            string preferredBase = preferred.Split('-')[0];

            if (preferredBase.Equals("en", StringComparison.OrdinalIgnoreCase)
                && available.Contains("en-US"))
            {
                return "en-US";
            }

            foreach (string avail in Localizer.Get().GetAvailableLanguages())
            {
                if (avail.StartsWith("en-UWU", StringComparison.OrdinalIgnoreCase) ||
                    avail.StartsWith("en-LOL", StringComparison.OrdinalIgnoreCase))
                    continue;

                string availBase = avail.Split('-')[0];
                if (preferredBase.Equals(availBase, StringComparison.OrdinalIgnoreCase))
                    return avail;
            }
        }

        return available.Contains("en-US") ? "en-US" : "en-US";
    }

    private bool IsSystemLanguageAvailable()
    {
        var available = Localizer.Get()
            .GetAvailableLanguages()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (string preferred in ApplicationLanguages.Languages)
        {
            if (available.Contains(preferred))
                return true;

            string preferredBase = preferred.Split('-')[0];

            foreach (string language in available)
            {
                if (language.Equals("en-UWU", StringComparison.OrdinalIgnoreCase) ||
                    language.Equals("en-LOL", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string languageBase = language.Split('-')[0];

                if (preferredBase.Equals(languageBase, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }

        return false;
    }

    private void UpdateSystemLanguageInfoBar()
    {
        string language =
            _settings.Values["Language"] as string
            ?? "System";

        SystemLanguageUnavailableInfoBar.IsOpen =
            language == "System" && !IsSystemLanguageAvailable();
    }

    private void LoadFullWebAddress()
    {
        FullWebAddressToggle.IsOn =
            _settings.Values["FullWebAddress"] as bool? ?? false;
    }

    private void FullWebAddressToggle_Toggled(
        object sender,
        RoutedEventArgs e)
    {
        if (_loadingSettings)
            return;

        _settings.Values["FullWebAddress"] =
            FullWebAddressToggle.IsOn;

        FullWebAddressChanged?.Invoke(this, EventArgs.Empty);
    }

    private void LoadFingerprintingProtection()
    {
        FingerprintingProtectionToggleSwitch.IsOn =
            FingerprintingProtectionService.GetEnabled();
    }

    private void FingerprintingProtectionToggleSwitch_Toggled(
        object sender,
        RoutedEventArgs e)
    {
        if (_loadingSettings)
            return;

        _settings.Values[FingerprintingProtectionService.SettingName] =
            FingerprintingProtectionToggleSwitch.IsOn;

        FingerprintingProtectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void LoadCanvasProtection()
    {
        CanvasProtectionToggle.IsOn =
            FingerprintingProtectionService.GetCanvasProtectionEnabled();
    }

    private void CanvasProtectionToggle_Toggled(
        object sender,
        RoutedEventArgs e)
    {
        if (_loadingSettings)
            return;

        _settings.Values[FingerprintingProtectionService.CanvasProtectionSettingName] =
            CanvasProtectionToggle.IsOn;

        FingerprintingProtectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void LoadAudioProtection()
    {
        AudioProtectionToggle.IsOn =
            FingerprintingProtectionService.GetAudioProtectionEnabled();
    }

    private void AudioProtectionToggle_Toggled(
        object sender,
        RoutedEventArgs e)
    {
        if (_loadingSettings)
            return;

        _settings.Values[FingerprintingProtectionService.AudioProtectionSettingName] =
            AudioProtectionToggle.IsOn;

        FingerprintingProtectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void LoadHardwareConcurrencyProtection()
    {
        HardwareConcurrencyProtectionToggle.IsOn =
            FingerprintingProtectionService.GetHardwareConcurrencyProtectionEnabled();
    }

    private void HardwareConcurrencyProtectionToggle_Toggled(
        object sender,
        RoutedEventArgs e)
    {
        if (_loadingSettings)
            return;

        _settings.Values[FingerprintingProtectionService.HardwareConcurrencyProtectionSettingName] =
            HardwareConcurrencyProtectionToggle.IsOn;

        FingerprintingProtectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void LoadGeometryProtection()
    {
        GeometryProtectionToggle.IsOn =
            FingerprintingProtectionService.GetGeometryProtectionEnabled();
    }

    private void GeometryProtectionToggle_Toggled(
        object sender,
        RoutedEventArgs e)
    {
        if (_loadingSettings)
            return;

        _settings.Values[FingerprintingProtectionService.GeometryProtectionSettingName] =
            GeometryProtectionToggle.IsOn;

        FingerprintingProtectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void LoadBrowserIdentity()
    {
        BrowserIdentityComboBox.SelectedIndex =
            FingerprintingProtectionService.GetBrowserIdentity() ==
                FingerprintingProtectionService.ChromeBrowserIdentity
                    ? 1
                    : 0;
    }

    private void BrowserIdentityComboBox_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (_loadingSettings || BrowserIdentityComboBox.SelectedIndex < 0)
            return;

        _settings.Values[FingerprintingProtectionService.BrowserIdentitySettingName] =
            BrowserIdentityComboBox.SelectedIndex == 1
                ? FingerprintingProtectionService.ChromeBrowserIdentity
                : FingerprintingProtectionService.EdgeBrowserIdentity;

        FingerprintingProtectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void LoadTrackingPrevention()
    {
        TrackingPreventionComboBox.SelectedIndex = TrackingPreventionService.GetLevel() switch
        {
            TrackingPreventionService.None => 0,
            TrackingPreventionService.Basic => 1,
            TrackingPreventionService.Strict => 3,
            _ => 2
        };
    }

    private void TrackingPreventionComboBox_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (_loadingSettings || TrackingPreventionComboBox.SelectedIndex < 0)
            return;

        string level = TrackingPreventionComboBox.SelectedIndex switch
        {
            0 => TrackingPreventionService.None,
            1 => TrackingPreventionService.Basic,
            3 => TrackingPreventionService.Strict,
            _ => TrackingPreventionService.Balanced
        };

        _settings.Values[TrackingPreventionService.SettingName] = level;
        TrackingPreventionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void LoadSearchSuggestions()
    {
        SearchSuggestionsToggle.IsOn =
            _settings.Values["SearchSuggestions"] as bool? ?? true;
    }

    private void SearchSuggestionsToggle_Toggled(
        object sender,
        RoutedEventArgs e)
    {
        if (_loadingSettings)
            return;

        bool enabled = SearchSuggestionsToggle.IsOn;

        _settings.Values["SearchSuggestions"] = enabled;

        SearchSuggestionsChanged?.Invoke(this, EventArgs.Empty);
    }

    private async Task<string?> GetExtensionStringAsync(
        string extensionPath,
        JsonElement manifest,
        string propertyName)
    {
        if (!manifest.TryGetProperty(
                propertyName,
                out JsonElement value))
        {
            return null;
        }

        string? text = value.GetString();

        if (string.IsNullOrWhiteSpace(text))
            return null;

        if (!text.StartsWith("__MSG_") ||
            !text.EndsWith("__"))
        {
            return text;
        }

        string messageName = text[6..^2];

        string? defaultLocale = null;

        if (manifest.TryGetProperty(
                "default_locale",
                out JsonElement localeElement))
        {
            defaultLocale = localeElement.GetString();
        }

        if (string.IsNullOrWhiteSpace(defaultLocale))
            return null;

        string? message = await ReadExtensionMessageAsync(
            extensionPath,
            messageName,
            defaultLocale);

        return message ?? text;
    }

    private async Task<string?> ReadExtensionMessageAsync(
        string extensionPath,
        string messageName,
        string defaultLocale)
    {
        var locales = new List<string>();

        foreach (string language in ApplicationLanguages.Languages)
        {
            string full = language;
            string baseLanguage = language.Split('-')[0];

            if (!locales.Contains(full, StringComparer.OrdinalIgnoreCase))
                locales.Add(full);

            if (!locales.Contains(baseLanguage, StringComparer.OrdinalIgnoreCase))
                locales.Add(baseLanguage);
        }

        if (!locales.Contains(
                defaultLocale,
                StringComparer.OrdinalIgnoreCase))
        {
            locales.Add(defaultLocale);
        }

        foreach (string locale in locales)
        {
            string messagesPath = Path.Combine(
                extensionPath,
                "_locales",
                locale,
                "messages.json");

            if (!File.Exists(messagesPath))
                continue;

            try
            {
                string json =
                    await File.ReadAllTextAsync(messagesPath);

                using JsonDocument document =
                    JsonDocument.Parse(json);

                if (!document.RootElement.TryGetProperty(
                        messageName,
                        out JsonElement message))
                {
                    continue;
                }

                if (message.TryGetProperty(
                        "message",
                        out JsonElement messageValue))
                {
                    return messageValue.GetString();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"Failed to read extension locale '{locale}': {ex}");
            }
        }

        return null;
    }

    private static string? GetBestExtensionIconPath(string extensionPath, JsonElement manifest)
    {
        int[] preferredSizes = { 32, 48, 16, 64, 128, 24, 20 };

        if (TryGetIconFromObject(manifest, "icons", preferredSizes, extensionPath, out string? path))
            return path;

        foreach (string key in new[] { "action", "browser_action", "page_action" })
        {
            if (!manifest.TryGetProperty(key, out JsonElement action))
                continue;

            if (action.TryGetProperty("default_icon", out JsonElement defaultIcon))
            {
                if (defaultIcon.ValueKind == JsonValueKind.String)
                {
                    string? rel = defaultIcon.GetString();
                    if (!string.IsNullOrWhiteSpace(rel))
                    {
                        string full = Path.Combine(extensionPath, rel);
                        if (File.Exists(full))
                            return full;
                    }
                }
                else if (TryGetIconFromObject(action, "default_icon", preferredSizes, extensionPath, out path))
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

        if (!parent.TryGetProperty(propertyName, out JsonElement icons) ||
            icons.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        foreach (int size in preferredSizes)
        {
            if (icons.TryGetProperty(size.ToString(), out JsonElement iconEl))
            {
                string? rel = iconEl.GetString();
                if (string.IsNullOrWhiteSpace(rel))
                    continue;

                string candidate = Path.Combine(extensionPath, rel);
                if (File.Exists(candidate))
                {
                    fullPath = candidate;
                    return true;
                }
            }
        }

        foreach (JsonProperty prop in icons.EnumerateObject())
        {
            string? rel = prop.Value.GetString();
            if (string.IsNullOrWhiteSpace(rel))
                continue;

            string candidate = Path.Combine(extensionPath, rel);
            if (File.Exists(candidate))
            {
                fullPath = candidate;
                return true;
            }
        }

        return false;
    }

    public async Task LoadExtensionsAsync(CoreWebView2Profile? profile)
    {
        if (_isDisposed || profile is null)
            return;

        int loadVersion = Interlocked.Increment(ref _extensionLoadVersion);

        await _extensionLoadLock.WaitAsync();

        try
        {
            if (_isDisposed || loadVersion != _extensionLoadVersion)
                return;

            var extensions = await profile.GetBrowserExtensionsAsync();

            if (_isDisposed || loadVersion != _extensionLoadVersion)
                return;

            var cards = new List<SettingsCard>();

            foreach (var extension in extensions)
            {
                if (_isDisposed || loadVersion != _extensionLoadVersion)
                    return;

                string? description = null;
                string key = $"ExtensionPath_{extension.Id}";
                string? iconPath = null;
                IconElement headerIcon;

                if (_settings.Values[key] is string extensionPath &&
                    Directory.Exists(extensionPath))
                {
                    string manifestPath = Path.Combine(extensionPath, "manifest.json");
                    if (File.Exists(manifestPath))
                    {
                        try
                        {
                            string json = await File.ReadAllTextAsync(manifestPath);

                            if (_isDisposed || loadVersion != _extensionLoadVersion)
                                return;

                            using JsonDocument document = JsonDocument.Parse(json);
                            description = await GetExtensionStringAsync(
                                extensionPath,
                                document.RootElement,
                                "description");

                            if (_isDisposed || loadVersion != _extensionLoadVersion)
                                return;

                            iconPath = GetBestExtensionIconPath(extensionPath, document.RootElement);
                        }
                        catch (Exception ex)
                        {
                            Debug.WriteLine($"Failed to read extension manifest: {ex}");
                        }
                    }
                }

                if (!string.IsNullOrEmpty(iconPath) && File.Exists(iconPath))
                {
                    headerIcon = new BitmapIcon
                    {
                        UriSource = new Uri(iconPath),
                        ShowAsMonochrome = false
                    };
                }
                else
                {
                    headerIcon = new FontIcon { Glyph = "\uF158" };
                }

                var toggle = new ToggleSwitch
                {
                    IsOn = extension.IsEnabled,
                    Tag = extension.Id,
                };
                Uids.SetUid(toggle, "General_ToggleSwitch");
                toggle.Toggled += ExtensionToggle_Toggled;

                var card = new SettingsCard
                {
                    Header = extension.Name,
                    Description = description ?? extension.Id,
                    Content = toggle,
                    HeaderIcon = headerIcon
                };

                var removeItem = new MenuFlyoutItem
                {
                    Text = "Remove",
                    Tag = extension.Id,
                    Icon = new FontIcon { Glyph = "\uE738" }
                };
                removeItem.Click += ExtensionRemove_Click;

                card.ContextFlyout = new MenuFlyout
                {
                    Items = { removeItem }
                };

                cards.Add(card);
            }

            if (_isDisposed || loadVersion != _extensionLoadVersion)
                return;

            ExtensionsExpander.Items = cards.Cast<object>().ToList();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to load extensions: {ex}");
        }
        finally
        {
            _extensionLoadLock.Release();
        }
    }

    private async void ExtensionToggle_Toggled(
        object sender,
        RoutedEventArgs e)
    {
        if (sender is not ToggleSwitch toggle ||
            toggle.Tag is not string extensionId ||
            _mainWindow is null)
        {
            return;
        }

        toggle.IsEnabled = false;

        try
        {
            await _mainWindow.SetExtensionEnabledAsync(
                extensionId,
                toggle.IsOn);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(
                $"Failed to toggle extension '{extensionId}': {ex}");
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
            item.Tag is not string extensionId ||
            App.MainWindow is not MainWindow window)
        {
            return;
        }

        try
        {
            await window.RemoveExtensionAsync(extensionId);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(
                $"Failed to remove extension '{extensionId}': {ex}");
        }
    }

    private async void AddExtensionButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button)
            return;

        button.IsEnabled = false;

        try
        {
            if (App.MainWindow is not MainWindow window)
                return;

            var picker = new FolderPicker();
            picker.FileTypeFilter.Add("*");
            InitializeWithWindow.Initialize(picker, window.GetWindowHandle());

            StorageFolder? folder = await picker.PickSingleFolderAsync();
            if (folder is null)
                return;

            try
            {
                string compatibleExtensionPath =
                    CreateCompatibleExtensionCopy(folder.Path);

                await window.InstallExtensionAsync(compatibleExtensionPath);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Failed to install extension: {ex}");
            }
        }
        finally
        {
            button.IsEnabled = true;
        }
    }

    private static string CreateCompatibleExtensionCopy(string sourcePath)
    {
        byte[] pathHash = SHA256.HashData(
            Encoding.UTF8.GetBytes(sourcePath));

        string cacheRoot = Path.Combine(
            ApplicationData.Current.LocalFolder.Path,
            "ExtensionCompatibility");

        string destinationPath = Path.Combine(
            cacheRoot,
            Convert.ToHexString(pathHash));

        CopyDirectory(sourcePath, destinationPath);
        PrependExtensionTabsCompatibilityShim(destinationPath);

        return destinationPath;
    }

    private static void CopyDirectory(string sourcePath, string destinationPath)
    {
        Directory.CreateDirectory(destinationPath);

        foreach (string sourceFile in Directory.EnumerateFiles(sourcePath))
        {
            string destinationFile = Path.Combine(
                destinationPath,
                Path.GetFileName(sourceFile));

            File.Copy(sourceFile, destinationFile, overwrite: true);
        }

        foreach (string sourceDirectory in Directory.EnumerateDirectories(sourcePath))
        {
            string destinationDirectory = Path.Combine(
                destinationPath,
                Path.GetFileName(sourceDirectory));

            CopyDirectory(sourceDirectory, destinationDirectory);
        }
    }

    private static void PrependExtensionTabsCompatibilityShim(
        string extensionPath)
    {
        string manifestPath = Path.Combine(extensionPath, "manifest.json");

        using JsonDocument manifest = JsonDocument.Parse(
            File.ReadAllText(manifestPath));

        if (!manifest.RootElement.TryGetProperty(
                "background",
                out JsonElement background))
        {
            return;
        }

        string? scriptPath = null;

        if (background.TryGetProperty(
                "service_worker",
                out JsonElement serviceWorker) &&
            serviceWorker.ValueKind == JsonValueKind.String)
        {
            scriptPath = serviceWorker.GetString();
        }
        else if (background.TryGetProperty(
                     "scripts",
                     out JsonElement scripts) &&
                 scripts.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement script in scripts.EnumerateArray())
            {
                if (script.ValueKind == JsonValueKind.String)
                {
                    scriptPath = script.GetString();
                    break;
                }
            }
        }

        if (string.IsNullOrWhiteSpace(scriptPath))
            return;

        string extensionRoot = Path.GetFullPath(extensionPath) +
            Path.DirectorySeparatorChar;

        string fullScriptPath = Path.GetFullPath(Path.Combine(
            extensionPath,
            scriptPath.Replace('/', Path.DirectorySeparatorChar)));

        if (!fullScriptPath.StartsWith(
                extensionRoot,
                StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(fullScriptPath))
        {
            throw new InvalidOperationException(
                "The extension background script must be inside its folder.");
        }

        File.WriteAllText(
            fullScriptPath,
            ExtensionTabsCompatibilityShim + Environment.NewLine +
            File.ReadAllText(fullScriptPath));
    }

    private void NewTabPositionComboBox_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (_loadingSettings || NewTabPositionComboBox.SelectedIndex < 0)
            return;

        string position = NewTabPositionComboBox.SelectedIndex switch
        {
            0 => "AfterLast",
            1 => "AfterCurrent",
            _ => "AfterLast"
        };

        _settings.Values["NewTabPosition"] = position;
    }

    private void LoadNewTabPosition()
    {
        string position =
            _settings.Values["NewTabPosition"] as string
            ?? "AfterLast";

        NewTabPositionComboBox.SelectedIndex = position switch
        {
            "AfterLast" => 0,
            "AfterCurrent" => 1,
            _ => 0
        };
    }

    private async void ChooseDownloadFolderButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (sender is not Button button)
            return;

        button.IsEnabled = false;

        try
        {
            if (App.MainWindow is not MainWindow window)
                return;

            var picker = new FolderPicker();

            picker.FileTypeFilter.Add("*");

            InitializeWithWindow.Initialize(
                picker,
                window.GetWindowHandle());

            StorageFolder? folder =
                await picker.PickSingleFolderAsync();

            if (folder is null)
                return;

            string path = folder.Path;

            _settings.Values["DownloadFolder"] = path;

            UpdateDownloadLocationDescription(path);

            if (window.GetBrowserProfile() is CoreWebView2Profile profile)
            {
                try
                {
                    profile.DefaultDownloadFolderPath = path;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine(
                        $"Failed to set download folder: {ex}");
                }
            }
        }
        finally
        {
            button.IsEnabled = true;
        }
    }

    private void AskEveryDownload_Toggled(
        object sender,
        RoutedEventArgs e)
    {
        if (_loadingSettings)
            return;

        _settings.Values["AskEveryDownload"] =
            AskEveryDownloadToggle.IsOn;
    }

    private void LoadDownloadLocation()
    {
        string? path =
            _settings.Values["DownloadFolder"] as string;

        if (string.IsNullOrWhiteSpace(path) &&
            App.MainWindow is MainWindow window &&
            window.GetBrowserProfile() is CoreWebView2Profile profile)
        {
            path = profile.DefaultDownloadFolderPath;
        }

        if (!string.IsNullOrWhiteSpace(path))
        {
            _settings.Values["DownloadFolder"] = path;
            UpdateDownloadLocationDescription(path);
        }
    }

    private void LoadAskEveryDownload()
    {
        AskEveryDownloadToggle.IsOn =
            _settings.Values["AskEveryDownload"] as bool? ?? false;
    }

    private void UpdateDownloadLocationDescription(string path)
    {
        DownloadLocationCard.Description = path;
    }

    private async void ClearFaviconCacheButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (App.MainWindow is not MainWindow window)
            return;

        ClearFaviconCacheText.Opacity = 0;

        await Task.Delay(200);

        ClearFaviconCacheProgressRing.IsActive = true;

        window.ClearFaviconCache();

        _ = UpdateFaviconCacheDescriptionAsync();

        await Task.Delay(400); // for visual feedback

        ClearFaviconCacheProgressRing.IsActive = false;
        ClearFaviconCacheText.Opacity = 1;
    }

    private void LoadThemeColorTint()
    {
        ThemeColorTintToggleSwitch.IsOn =
            _settings.Values["ThemeColorTint"] as bool? ?? true;
    }

    private async void ThemeColorTintToggleSwitch_Toggled(
        object sender,
        RoutedEventArgs e)
    {
        if (_loadingSettings)
            return;

        bool enabled = ThemeColorTintToggleSwitch.IsOn;

        _settings.Values["ThemeColorTint"] = enabled;

        if (App.MainWindow is MainWindow window)
            await window.ApplyThemeColorTintAsync(enabled);
    }

    private void WebThemeComboBox_SelectionChanged(
    object sender,
    SelectionChangedEventArgs e)
    {
        if (_loadingSettings || WebThemeComboBox.SelectedIndex < 0)
            return;

        string theme = WebThemeComboBox.SelectedIndex switch
        {
            1 => "FollowAppTheme",
            2 => "Light",
            3 => "Dark",
            _ => "System"
        };

        _settings.Values["WebTheme"] = theme;

        if (App.MainWindow is MainWindow window)
            window.ApplyWebTheme();
    }

    private void LoadWebTheme()
    {
        string theme =
            _settings.Values["WebTheme"] as string
            ?? "System";

        WebThemeComboBox.SelectedIndex = theme switch
        {
            "FollowAppTheme" => 1,
            "Light" => 2,
            "Dark" => 3,
            _ => 0
        };
    }

    private void LoadSearchEngine()
    {
        string engine =
            _settings.Values["SearchEngine"] as string
            ?? "Google";

        SearchEngineComboBox.SelectedIndex = engine switch
        {
            "Bing" => 0,
            "Google" => 1,
            "Yahoo" => 2,
            "DuckDuckGo" => 3,
            _ => 1
        };
    }

    private void SearchEngineComboBox_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (_loadingSettings || SearchEngineComboBox.SelectedIndex < 0)
            return;

        string engine = SearchEngineComboBox.SelectedIndex switch
        {
            0 => "Bing",
            1 => "Google",
            2 => "Yahoo",
            3 => "DuckDuckGo",
            _ => "Google"
        };

        _settings.Values["SearchEngine"] = engine;

        SearchEngineChanged?.Invoke(this, EventArgs.Empty);
    }

    private async Task LoadFaviconCacheDescriptionAsync()
    {
        _faviconCacheDescriptionTemplate =
            FaviconCacheCard.Description?.ToString();

        await UpdateFaviconCacheDescriptionAsync();
    }

    private async Task UpdateFaviconCacheDescriptionAsync()
    {
        if (string.IsNullOrEmpty(_faviconCacheDescriptionTemplate))
            return;

        int totalBytes = 0; // assuming the max size one 32x32 favicon can contain is 4096 bytes, 512 favicons would be 2MB, so int is fine
        ushort fileCount = 0; // browser caches up to 512 favicons so ushort

        if (Directory.Exists(Paths.FaviconCache))
        {
            try
            {
                foreach (string file in Directory.EnumerateFiles(
                    Paths.FaviconCache,
                    "*.png",
                    SearchOption.AllDirectories))
                {
                    fileCount++;

                    try
                    {
                        totalBytes += (int)new FileInfo(file).Length;
                    }
                    catch { }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"failed to calculate favicon cache size: {ex}");
            }
        }

        if (_isDisposed)
            return;

        string itemCount = Helpers.FormatMessage("MF_ItemsFormat", fileCount);

        FaviconCacheCard.Description = Helpers.FormatMessage(
            "FaviconCache.Description",
            Helpers.FormatFileSize(totalBytes),
            itemCount);
    }

    private void MainWindow_FaviconCacheChanged(
        object? sender,
        EventArgs e)
    {
        _ = UpdateFaviconCacheDescriptionAsync();
    }

    private void LoadAllShortcuts()
    {
        NewTabShortcutControl.HotkeySettings =
            LoadHotkeySettings("NewTabShortcut", DefaultNewTabShortcut());
        CloseTabShortcutControl.HotkeySettings =
            LoadHotkeySettings("CloseTabShortcut", DefaultCloseTabShortcut());
        ReopenTabShortcutControl.HotkeySettings =
            LoadHotkeySettings("ReopenTabShortcut", DefaultReopenTabShortcut());
        FocusAddressBarShortcutControl.HotkeySettings =
            LoadHotkeySettings("FocusAddressBarShortcut", DefaultFocusAddressBarShortcut());
        ReloadShortcutControl.HotkeySettings =
            LoadHotkeySettings("ReloadShortcut", DefaultReloadShortcut());
        RightTabShortcutControl.HotkeySettings =
            LoadHotkeySettings("RightTabShortcut", DefaultNextTabShortcut());
        LeftTabShortcutControl.HotkeySettings =
            LoadHotkeySettings("LeftTabShortcut", DefaultPreviousTabShortcut());
        FindOnPageShortcutControl.HotkeySettings =
            LoadHotkeySettings("FindOnPageShortcut", DefaultFindOnPageShortcut());
    }

    private void NewTabShortcutControl_ShortcutChanged(object? sender, EventArgs e) =>
        ApplyShortcutFromControl(sender, "NewTabShortcut", Enums.BrowserShortcut.NewTab);

    private void CloseTabShortcutControl_ShortcutChanged(object? sender, EventArgs e) =>
        ApplyShortcutFromControl(sender, "CloseTabShortcut", Enums.BrowserShortcut.CloseTab);

    private void ReopenTabShortcutControl_ShortcutChanged(object? sender, EventArgs e) =>
        ApplyShortcutFromControl(sender, "ReopenTabShortcut", Enums.BrowserShortcut.ReopenTab);

    private void FocusAddressBarShortcutControl_ShortcutChanged(object? sender, EventArgs e) =>
        ApplyShortcutFromControl(sender, "FocusAddressBarShortcut", Enums.BrowserShortcut.FocusAddressBar);

    private void ReloadShortcutControl_ShortcutChanged(object? sender, EventArgs e) =>
        ApplyShortcutFromControl(sender, "ReloadShortcut", Enums.BrowserShortcut.Reload);

    private void RightTabShortcutControl_ShortcutChanged(object? sender, EventArgs e) =>
        ApplyShortcutFromControl(sender, "RightTabShortcut", Enums.BrowserShortcut.NextTab);

    private void LeftTabShortcutControl_ShortcutChanged(object? sender, EventArgs e) =>
        ApplyShortcutFromControl(sender, "LeftTabShortcut", Enums.BrowserShortcut.PreviousTab);

    private void FindOnPageShortcutControl_ShortcutChanged(object? sender, EventArgs e) =>
        ApplyShortcutFromControl(sender, "FindOnPageShortcut", Enums.BrowserShortcut.FindOnPage);

    private void ApplyShortcutFromControl(
        object? sender,
        string settingsKey,
        Enums.BrowserShortcut action)
    {
        if (sender is not ShortcutControl control ||
            control.HotkeySettings is null)
        {
            return;
        }

        SaveHotkeySettings(settingsKey, control.HotkeySettings);

        if (App.MainWindow is MainWindow window)
            window.ApplyShortcut(action, control.HotkeySettings);
    }

    private static HotkeySettings DefaultNewTabShortcut() =>
        new() { Keys = [VirtualKey.Control, VirtualKey.T] };

    private static HotkeySettings DefaultCloseTabShortcut() =>
        new() { Keys = [VirtualKey.Control, VirtualKey.W] };

    private static HotkeySettings DefaultReopenTabShortcut() =>
        new() { Keys = [VirtualKey.Control, VirtualKey.Shift, VirtualKey.T] };

    private static HotkeySettings DefaultFocusAddressBarShortcut() =>
        new() { Keys = [VirtualKey.Control, VirtualKey.L] };

    private static HotkeySettings DefaultReloadShortcut() =>
        new() { Keys = [VirtualKey.Control, VirtualKey.R] };

    private static HotkeySettings DefaultNextTabShortcut() =>
        new() { Keys = [VirtualKey.Control, VirtualKey.Tab] };

    private static HotkeySettings DefaultPreviousTabShortcut() =>
        new() { Keys = [VirtualKey.Control, VirtualKey.Shift, VirtualKey.Tab] };

    private static HotkeySettings DefaultFindOnPageShortcut() =>
        new() { Keys = [VirtualKey.Control, VirtualKey.F] };

    private HotkeySettings LoadHotkeySettings(
        string key,
        HotkeySettings fallback)
    {
        if (!_settings.Values.ContainsKey(key))
            return CloneHotkeySettings(fallback);

        if (_settings.Values[key] is not string stored)
            return CloneHotkeySettings(fallback);

        if (string.IsNullOrWhiteSpace(stored))
            return new HotkeySettings();

        try
        {
            var keys = new List<VirtualKey>();

            foreach (string part in stored.Split(
                         ',',
                         StringSplitOptions.RemoveEmptyEntries |
                         StringSplitOptions.TrimEntries))
            {
                if (int.TryParse(part, out int value) &&
                    Enum.IsDefined(typeof(VirtualKey), value))
                {
                    keys.Add((VirtualKey)value);
                }
            }

            return new HotkeySettings { Keys = keys };
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to load hotkey '{key}': {ex}");
            return CloneHotkeySettings(fallback);
        }
    }

    private void SaveHotkeySettings(string key, HotkeySettings settings)
    {
        _settings.Values[key] = settings.Keys.Count == 0
            ? string.Empty
            : string.Join(',', settings.Keys.Select(k => (int)k));
    }

    private static HotkeySettings CloneHotkeySettings(
        HotkeySettings settings) =>
        new()
        {
            Keys = [.. settings.Keys]
        };

    private void StartupBehaviorComboBox_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (_loadingSettings ||
            StartupBehaviorComboBox.SelectedIndex < 0)
        {
            return;
        }

        string behavior =
            StartupBehaviorComboBox.SelectedIndex switch
            {
                0 => "ContinueSession",
                1 => "NewTab",
                2 => "CustomSites",
                _ => "ContinueSession"
            };

        StartupBehavior.IsExpander = StartupBehaviorComboBox.SelectedIndex == 2;

        _settings.Values["StartupBehavior"] = behavior;
    }

    private void LoadStartupBehavior()
    {
        string behavior =
            _settings.Values["StartupBehavior"] as string
            ?? "ContinueSession";

        StartupBehaviorComboBox.SelectedIndex =
            behavior switch
            {
                "ContinueSession" => 0,
                "NewTab" => 1,
                "CustomSites" => 2,
                _ => 0
            };

        StartupBehavior.IsExpander = StartupBehaviorComboBox.SelectedIndex == 2;
    }

    private void LoadCustomSites()
    {
        _customSites.Clear();

        try
        {
            foreach (string url in CustomSitesStorage.Load())
            {
                if (!string.IsNullOrWhiteSpace(url))
                    _customSites.Add(CreateCustomSiteItem(url));
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to load custom sites: {ex}");
        }
    }

    private void SaveCustomSites()
    {
        var urls = _customSites
            .Select(s => s.Url)
            .Where(u => !string.IsNullOrWhiteSpace(u))
            .ToList();

        CustomSitesStorage.Save(urls);
    }

    private static CustomSiteItem CreateCustomSiteItem(string url)
    {
        string header = url;
        string description = url;

        if (Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
        {
            header = string.IsNullOrWhiteSpace(uri.Host)
                ? url
                : uri.Host;
            description = uri.AbsoluteUri;
        }

        var item = new CustomSiteItem
        {
            Url = url,
            Header = header,
            Description = description
        };
        _ = item.LoadCachedIconAsync();
        return item;
    }

    private async void AddCustomSiteButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        AddCustomSiteButton.IsEnabled = false;

        try
        {
            var urlBox = new TextBox
            {
                PlaceholderText = LocalizerExtensions.GetLocalizedString("EnterURLPlaceholderText"),
                Header = "URL",
                Width = 360
            };

            var dialog = new ContentDialog
            {
                Title = LocalizerExtensions.GetLocalizedString("AddWebsiteTitle"),
                Content = urlBox,
                PrimaryButtonText = LocalizerExtensions.GetLocalizedString("Add.Content"),
                CloseButtonText = LocalizerExtensions.GetLocalizedString("Cancel"),
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = XamlRoot,

                RequestedTheme = ActualTheme,
                Style = (Style)Application.Current.Resources["FixedContentDialogStyle"],
            };

            ContentDialogResult result = await dialog.ShowAsync();
            if (result != ContentDialogResult.Primary)
                return;

            string input = urlBox.Text?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(input))
                return;

            if (!System.Text.RegularExpressions.Regex.IsMatch(input, @"^[A-Za-z][A-Za-z0-9+.-]*:"))
                input = "https://" + input;

            if (!Uri.TryCreate(input, UriKind.Absolute, out Uri? uri))
            {
                var errorDialog = new ContentDialog
                {
                    Title = LocalizerExtensions.GetLocalizedString("InvalidURL"),
                    Content = LocalizerExtensions.GetLocalizedString("InvalidURLDescription"),
                    CloseButtonText = "OK",
                    XamlRoot = XamlRoot,

                    RequestedTheme = ActualTheme,
                    Style = (Style)Application.Current.Resources["FixedContentDialogStyle"],
                };

                await errorDialog.ShowAsync();
                return;
            }

            string absoluteUrl = uri.AbsoluteUri;

            if (_customSites.Any(s =>
                    string.Equals(
                        s.Url,
                        absoluteUrl,
                        StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }

            _customSites.Add(CreateCustomSiteItem(absoluteUrl));
            SaveCustomSites();
        }
        finally
        {
            AddCustomSiteButton.IsEnabled = true;
        }
    }

    private void RemoveCustomSiteButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (sender is not Button button ||
            button.Tag is not CustomSiteItem item)
        {
            return;
        }

        _customSites.Remove(item);
        SaveCustomSites();
    }

    private void CustomSitesListView_DragItemsCompleted(
        ListViewBase sender,
        DragItemsCompletedEventArgs args)
    {
        SaveCustomSites();
    }

    private void AddressBarAlignmentComboBox_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (_loadingSettings ||
            AddressBarAlignmentComboBox.SelectedIndex < 0)
        {
            return;
        }

        string alignment = AddressBarAlignmentComboBox.SelectedIndex switch
        {
            0 => "LeftOrRight",
            1 => "Center",
            _ => "Center"
        };

        _settings.Values["AddressBarAlignment"] = alignment;

        if (App.MainWindow is MainWindow window)
            window.ApplyAddressBarAlignment();
    }

    private static string GetDefaultFontFamily(string settingKey) =>
        settingKey switch
        {
            "StandardFont" =>
                global::FluentBrowser.MainWindow.DefaultStandardFontFamily,
            "SerifFont" =>
                global::FluentBrowser.MainWindow.DefaultSerifFontFamily,
            "SansSerifFont" =>
                global::FluentBrowser.MainWindow.DefaultSansSerifFontFamily,
            "MonospaceFont" =>
                global::FluentBrowser.MainWindow.DefaultMonospaceFontFamily,
            "MathFont" =>
                global::FluentBrowser.MainWindow.DefaultMathFontFamily,
            _ => throw new ArgumentOutOfRangeException(nameof(settingKey))
        };

    private async Task LoadInstalledFontsAsync()
    {
        string[] fonts = await InstalledFontFamiliesTask.Value;

        if (_isDisposed)
            return;

        StandardFontComboBox.ItemsSource = fonts;
        SerifFontComboBox.ItemsSource = fonts;
        SansSerifFontComboBox.ItemsSource = fonts;
        MonospaceFontComboBox.ItemsSource = fonts;

        LoadFontSelection(
            StandardFontComboBox,
            StandardFontPreviewTextBlock,
            "StandardFont");
        LoadFontSelection(
            SerifFontComboBox,
            SerifFontPreviewTextBlock,
            "SerifFont");
        LoadFontSelection(
            SansSerifFontComboBox,
            SansSerifFontPreviewTextBlock,
            "SansSerifFont");
        LoadFontSelection(
            MonospaceFontComboBox,
            MonospaceFontPreviewTextBlock,
            "MonospaceFont");

        LoadMathFontSelection();
        _ = LoadInstalledMathFontsAsync();
    }

    private static string[] GetInstalledFontFamilies() =>
        CanvasTextFormat.GetSystemFontFamilies(ApplicationLanguages.Languages)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(font => font, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();

    private async Task LoadInstalledMathFontsAsync()
    {
        try
        {
            string[] fonts = await InstalledMathFontFamiliesTask.Value;

            if (_isDisposed)
                return;

            bool wasLoadingSettings = _loadingSettings;
            _loadingSettings = true;

            try
            {
                MathFontComboBox.ItemsSource = fonts;
                LoadMathFontSelection();
            }
            finally
            {
                _loadingSettings = wasLoadingSettings;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to load mathematical fonts: {ex}");
        }
    }

    private void LoadMathFontSelection()
    {
        string fontName = _settings.Values["MathFont"] as string
            ?? GetDefaultFontFamily("MathFont");

        UpdateFontResetButtonVisibility("MathFont", fontName);

        MathFontComboBox.SelectedItem = MathFontComboBox.Items.Contains(fontName)
            ? fontName
            : null;
        MathFontComboBox.Text = fontName;
        //MathFontPreviewControl.MathFontFamily = fontName;
    }

    private static string[] GetInstalledMathFontFamilies()
    {
        var mathFonts = new List<string>();

        IDWriteFactoryNative? factory = null;
        IDWriteFontCollectionNative? collection = null;

        try
        {
            Guid factoryId = typeof(IDWriteFactoryNative).GUID;

            Marshal.ThrowExceptionForHR(
                DWriteCreateFactory(0, ref factoryId, out factory));

            Marshal.ThrowExceptionForHR(
                factory.GetSystemFontCollection(out collection, true));

            uint familyCount = collection.GetFontFamilyCount();

            for (uint i = 0; i < familyCount; i++)
            {
                IDWriteFontFamilyNative? family = null;
                IDWriteLocalizedStringsNative? names = null;

                try
                {
                    if (collection.GetFontFamily(i, out family) < 0)
                        continue;

                    if (family.GetFamilyNames(out names) < 0)
                        continue;

                    string? familyName = GetFontFamilyName(names);

                    if (!string.IsNullOrWhiteSpace(familyName) &&
                        HasMathTable(family))
                    {
                        mathFonts.Add(familyName);
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Failed to inspect font family: {ex}");
                }
                finally
                {
                    ReleaseComObject(names);
                    ReleaseComObject(family);
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to enumerate mathematical fonts: {ex}");
        }
        finally
        {
            ReleaseComObject(collection);
            ReleaseComObject(factory);
        }

        return mathFonts
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(font => font, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    private static string? GetFontFamilyName(
        IDWriteLocalizedStringsNative names)
    {
        if (names.GetCount() == 0)
            return null;

        uint nameIndex = 0;

        foreach (string language in ApplicationLanguages.Languages)
        {
            if (names.FindLocaleName(
                    language,
                    out uint index,
                    out bool exists) >= 0 &&
                exists)
            {
                nameIndex = index;
                break;
            }
        }

        if (names.GetStringLength(nameIndex, out uint length) < 0 ||
            length == 0 ||
            length >= int.MaxValue)
        {
            return null;
        }

        var name = new StringBuilder((int)length + 1);

        return names.GetString(nameIndex, name, length + 1) >= 0
            ? name.ToString()
            : null;
    }

    private static bool HasMathTable(IDWriteFontFamilyNative family)
    {
        uint fontCount = family.GetFontCount();

        for (uint i = 0; i < fontCount; i++)
        {
            IDWriteFontNative? font = null;
            IDWriteFontFaceNative? face = null;

            try
            {
                if (family.GetFont(i, out font) < 0)
                    continue;

                if (font.CreateFontFace(out face) < 0)
                    continue;

                int result = face.TryGetFontTable(
                    MathTableTag,
                    out _,
                    out _,
                    out IntPtr tableContext,
                    out bool exists);

                if (result >= 0 && exists)
                {
                    face.ReleaseFontTable(tableContext);
                    return true;
                }
            }
            finally
            {
                ReleaseComObject(face);
                ReleaseComObject(font);
            }
        }

        return false;
    }

    private static void ReleaseComObject(object? value)
    {
        if (value is not null && Marshal.IsComObject(value))
            Marshal.ReleaseComObject(value);
    }

    [DllImport("dwrite.dll", ExactSpelling = true)]
    private static extern int DWriteCreateFactory(
    uint factoryType,
    [In] ref Guid iid,
    [MarshalAs(UnmanagedType.Interface)]
    out IDWriteFactoryNative factory);

    [ComImport]
    [Guid("B859EE5A-D838-4B5B-A2E8-1ADC7D93DB48")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDWriteFactoryNative
    {
        [PreserveSig]
        int GetSystemFontCollection(
            [MarshalAs(UnmanagedType.Interface)]
        out IDWriteFontCollectionNative collection,
            [MarshalAs(UnmanagedType.Bool)] bool checkForUpdates);
    }

    [ComImport]
    [Guid("A84CEE02-3EEA-4EEE-A827-87C1A02A0FCC")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDWriteFontCollectionNative
    {
        [PreserveSig]
        uint GetFontFamilyCount();

        [PreserveSig]
        int GetFontFamily(
            uint index,
            [MarshalAs(UnmanagedType.Interface)]
        out IDWriteFontFamilyNative family);

        [PreserveSig]
        int FindFamilyName(
            [MarshalAs(UnmanagedType.LPWStr)] string familyName,
            out uint index,
            [MarshalAs(UnmanagedType.Bool)] out bool exists);
    }

    [ComImport]
    [Guid("DA20D8EF-812A-4C43-9802-62EC4ABD7ADD")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDWriteFontFamilyNative
    {
        [PreserveSig]
        int GetFontCollection(
            [MarshalAs(UnmanagedType.Interface)]
        out IDWriteFontCollectionNative collection);

        [PreserveSig]
        uint GetFontCount();

        [PreserveSig]
        int GetFont(
            uint index,
            [MarshalAs(UnmanagedType.Interface)]
        out IDWriteFontNative font);

        [PreserveSig]
        int GetFamilyNames(
            [MarshalAs(UnmanagedType.Interface)]
        out IDWriteLocalizedStringsNative names);
    }

    [ComImport]
    [Guid("ACD16696-8C14-4F5D-877E-FE3FC1D32737")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDWriteFontNative
    {
        [PreserveSig] int GetFontFamily(out IDWriteFontFamilyNative family);
        [PreserveSig] uint GetWeight();
        [PreserveSig] uint GetStretch();
        [PreserveSig] uint GetStyle();
        [PreserveSig] int IsSymbolFont();

        [PreserveSig]
        int GetFaceNames(out IDWriteLocalizedStringsNative names);

        [PreserveSig]
        int GetInformationalStrings(
            uint informationalStringId,
            out IDWriteLocalizedStringsNative strings,
            [MarshalAs(UnmanagedType.Bool)] out bool exists);

        [PreserveSig] uint GetSimulations();
        [PreserveSig] void GetMetrics(IntPtr metrics);

        [PreserveSig]
        int HasCharacter(
            uint unicodeValue,
            [MarshalAs(UnmanagedType.Bool)] out bool exists);

        [PreserveSig]
        int CreateFontFace(out IDWriteFontFaceNative fontFace);
    }

    [ComImport]
    [Guid("5F49804D-7024-4D43-BFA9-D25984F53849")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDWriteFontFaceNative
    {
        [PreserveSig] uint GetType();
        [PreserveSig] int GetFiles(ref uint numberOfFiles, IntPtr fontFiles);
        [PreserveSig] uint GetIndex();
        [PreserveSig] uint GetSimulations();
        [PreserveSig] int IsSymbolFont();
        [PreserveSig] void GetMetrics(IntPtr metrics);
        [PreserveSig] ushort GetGlyphCount();

        [PreserveSig]
        int GetDesignGlyphMetrics(
            IntPtr glyphIndices,
            uint glyphCount,
            IntPtr glyphMetrics,
            [MarshalAs(UnmanagedType.Bool)] bool isSideways);

        [PreserveSig]
        int GetGlyphIndices(
            IntPtr codePoints,
            uint codePointCount,
            IntPtr glyphIndices);

        [PreserveSig]
        int TryGetFontTable(
            uint openTypeTableTag,
            out IntPtr tableData,
            out uint tableSize,
            out IntPtr tableContext,
            [MarshalAs(UnmanagedType.Bool)] out bool exists);

        [PreserveSig]
        void ReleaseFontTable(IntPtr tableContext);
    }

    [ComImport]
    [Guid("08256209-099A-4B34-B86D-C22B110E7771")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDWriteLocalizedStringsNative
    {
        [PreserveSig] uint GetCount();

        [PreserveSig]
        int FindLocaleName(
            [MarshalAs(UnmanagedType.LPWStr)] string localeName,
            out uint index,
            [MarshalAs(UnmanagedType.Bool)] out bool exists);

        [PreserveSig] int GetLocaleNameLength(uint index, out uint length);

        [PreserveSig]
        int GetLocaleName(
            uint index,
            [Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder localeName,
            uint size);

        [PreserveSig] int GetStringLength(uint index, out uint length);

        [PreserveSig]
        int GetString(
            uint index,
            [Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder stringBuffer,
            uint size);
    }

    private void ResetFontButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (sender is not Button button ||
            button.Tag is not string settingKey)
        {
            return;
        }

        if (settingKey == "MathFont")
        {
            bool wasLoadingMathSettings = _loadingSettings;
            _loadingSettings = true;

            try
            {
                _settings.Values.Remove(settingKey);
                LoadMathFontSelection();
            }
            finally
            {
                _loadingSettings = wasLoadingMathSettings;
            }

            if (_mainWindow is not null)
                _ = _mainWindow.ApplyWebFontFamiliesToAllTabsAsync();

            return;
        }

        var (comboBox, previewTextBlock) = settingKey switch
        {
            "StandardFont" =>
                (StandardFontComboBox, StandardFontPreviewTextBlock),
            "SerifFont" =>
                (SerifFontComboBox, SerifFontPreviewTextBlock),
            "SansSerifFont" =>
                (SansSerifFontComboBox, SansSerifFontPreviewTextBlock),
            "MonospaceFont" =>
                (MonospaceFontComboBox, MonospaceFontPreviewTextBlock),
            _ => throw new ArgumentOutOfRangeException(nameof(button.Tag))
        };

        bool wasLoadingSettings = _loadingSettings;
        _loadingSettings = true;

        try
        {
            _settings.Values.Remove(settingKey);
            LoadFontSelection(comboBox, previewTextBlock, settingKey);
        }
        finally
        {
            _loadingSettings = wasLoadingSettings;
        }

        if (_mainWindow is not null)
            _ = _mainWindow.ApplyWebFontFamiliesToAllTabsAsync();
    }

    private void UpdateFontResetButtonVisibility(
        string settingKey,
        string fontName)
    {
        Button resetButton = settingKey switch
        {
            "StandardFont" => StandardFontResetButton,
            "SerifFont" => SerifFontResetButton,
            "SansSerifFont" => SansSerifFontResetButton,
            "MonospaceFont" => MonospaceFontResetButton,
            "MathFont" => MathFontResetButton,
            _ => throw new ArgumentOutOfRangeException(nameof(settingKey))
        };

        bool isDefault = string.Equals(
            fontName.Trim(),
            GetDefaultFontFamily(settingKey),
            StringComparison.OrdinalIgnoreCase);

        resetButton.Visibility = isDefault
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private void LoadFontSelection(
        ComboBox comboBox,
        TextBlock previewTextBlock,
        string settingKey)
    {
        string fontName = _settings.Values[settingKey] as string
            ?? string.Empty;

        if (string.IsNullOrWhiteSpace(fontName))
            fontName = GetDefaultFontFamily(settingKey);

        UpdateFontResetButtonVisibility(settingKey, fontName);

        comboBox.SelectedItem = comboBox.Items.Contains(fontName)
            ? fontName
            : null;
        comboBox.Text = fontName;

        ApplyFontPreview(comboBox, previewTextBlock);
    }

    private void MathFontComboBox_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e) =>
        UpdateMathFontSelection();

    private void MathFontComboBox_TextSubmitted(
        ComboBox sender,
        ComboBoxTextSubmittedEventArgs e) =>
        UpdateMathFontSelection(e.Text);

    private void UpdateMathFontSelection(string? submittedText = null)
    {
        if (_loadingSettings)
            return;

        string fontName = (
            submittedText
            ?? MathFontComboBox.SelectedItem as string
            ?? MathFontComboBox.Text).Trim();

        if (string.IsNullOrWhiteSpace(fontName))
        {
            _settings.Values.Remove("MathFont");
            fontName = GetDefaultFontFamily("MathFont");
            MathFontComboBox.Text = fontName;
        }
        else
        {
            _settings.Values["MathFont"] = fontName;
        }

        UpdateFontResetButtonVisibility("MathFont", fontName);
        //MathFontPreviewControl.MathFontFamily = fontName;

        if (_mainWindow is not null)
            _ = _mainWindow.ApplyWebFontFamiliesToAllTabsAsync();
    }

    private void StandardFontComboBox_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e) =>
        UpdateFontSelection(
            StandardFontComboBox,
            StandardFontPreviewTextBlock,
            "StandardFont");

    private void SerifFontComboBox_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e) =>
        UpdateFontSelection(
            SerifFontComboBox,
            SerifFontPreviewTextBlock,
            "SerifFont");

    private void SansSerifFontComboBox_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e) =>
        UpdateFontSelection(
            SansSerifFontComboBox,
            SansSerifFontPreviewTextBlock,
            "SansSerifFont");

    private void MonospaceFontComboBox_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e) =>
        UpdateFontSelection(
            MonospaceFontComboBox,
            MonospaceFontPreviewTextBlock,
            "MonospaceFont");

    private void StandardFontComboBox_TextSubmitted(
        ComboBox sender,
        ComboBoxTextSubmittedEventArgs e) =>
        UpdateFontSelection(
            sender,
            StandardFontPreviewTextBlock,
            "StandardFont",
            e.Text);

    private void SerifFontComboBox_TextSubmitted(
        ComboBox sender,
        ComboBoxTextSubmittedEventArgs e) =>
        UpdateFontSelection(
            sender,
            SerifFontPreviewTextBlock,
            "SerifFont",
            e.Text);

    private void SansSerifFontComboBox_TextSubmitted(
        ComboBox sender,
        ComboBoxTextSubmittedEventArgs e) =>
        UpdateFontSelection(
            sender,
            SansSerifFontPreviewTextBlock,
            "SansSerifFont",
            e.Text);

    private void MonospaceFontComboBox_TextSubmitted(
        ComboBox sender,
        ComboBoxTextSubmittedEventArgs e) =>
        UpdateFontSelection(
            sender,
            MonospaceFontPreviewTextBlock,
            "MonospaceFont",
            e.Text);

    private void UpdateFontSelection(
        ComboBox comboBox,
        TextBlock previewTextBlock,
        string settingKey,
        string? submittedText = null)
    {
        if (_loadingSettings)
            return;

        string fontName = (
            submittedText
            ?? comboBox.SelectedItem as string
            ?? comboBox.Text).Trim();

        if (string.IsNullOrWhiteSpace(fontName))
        {
            _settings.Values.Remove(settingKey);
            fontName = GetDefaultFontFamily(settingKey);
            comboBox.Text = fontName;
            previewTextBlock.FontFamily = new FontFamily(fontName);
        }
        else
        {
            _settings.Values[settingKey] = fontName;
            previewTextBlock.FontFamily = new FontFamily(fontName);
        }

        UpdateFontResetButtonVisibility(settingKey, fontName);

        if (_mainWindow is not null)
            _ = _mainWindow.ApplyWebFontFamiliesToAllTabsAsync();
    }

    private static void ApplyFontPreview(
        ComboBox comboBox,
        TextBlock previewTextBlock)
    {
        string fontName = (
            comboBox.SelectedItem as string
            ?? comboBox.Text).Trim();

        if (string.IsNullOrWhiteSpace(fontName))
        {
            previewTextBlock.ClearValue(TextBlock.FontFamilyProperty);
            return;
        }

        previewTextBlock.FontFamily = new FontFamily(fontName);
    }
}
