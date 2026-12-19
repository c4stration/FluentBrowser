using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Windows.System;

using FluentBrowser.Shared;

namespace FluentBrowser;

public sealed partial class MainWindow
{
    private int _audioButtonPressVersion;
    private bool _audioButtonLongPressTriggered;

    private readonly Dictionary<WebView2, CancellationTokenSource>
        _tabAudioCancellation = new();

    private readonly Dictionary<CoreWebView2, bool>
        _tabMediaPlayback = new();

    private bool IsTabPlayingAudio(CoreWebView2 core) =>
        core.IsDocumentPlayingAudio ||
        (_tabMediaPlayback.TryGetValue(core, out bool playing) && playing);

    private void ConfigureTabAudioButton(
        WebView2 webView,
        Button audioButton)
    {
        audioButton.Click += (_, _) =>
        {
            if (webView.CoreWebView2 is not { } core)
                return;

            core.IsMuted = !core.IsMuted;
            UpdateTabAudioButton(audioButton, core);
            UpdateAudioButton();
        };
    }

    private static void SetAudioButtonForeground(Button button, bool muted)
    {
        button.SetThemeResourceBinding(
            Control.ForegroundProperty,
            muted
                ? "TextControlButtonForeground"
                : "AccentFillColorDefaultBrush");
    }

    private void CancelTabAudio(WebView2 webView)
    {
        if (!_tabAudioCancellation.Remove(webView, out var cancellation))
            return;

        cancellation.Cancel();
        cancellation.Dispose();
    }

    private void HandleAudioStateChanged(
        WebView2 webView,
        Button audioButton)
    {
        ReplaceAudioCancellation(webView);

        if (webView.CoreWebView2 is not { } core ||
            !IsTabPlayingAudio(core))
        {
            return;
        }

        UpdateTabAudioButton(audioButton, core);
        UpdateAudioButton();
    }

    private void ReplaceAudioCancellation(WebView2 webView)
    {
        CancelTabAudio(webView);
        _tabAudioCancellation[webView] = new CancellationTokenSource();
    }

    private async Task DelayBeforeHidingAudioButtonAsync(
        WebView2 webView,
        Button audioButton,
        CoreWebView2 core)
    {
        if (!_tabAudioCancellation.TryGetValue(webView, out var cancellation))
            return;

        try
        {
            await Task.Delay(
                TimeSpan.FromSeconds(1),
                cancellation.Token);

            if (webView.CoreWebView2 is not { } currentCore ||
                !ReferenceEquals(currentCore, core))
            {
                return;
            }

            UpdateTabAudioButton(audioButton, core);
            UpdateAudioButton();
        }
        catch (OperationCanceledException) { }
    }

    private void AudioToggleButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (_audioButtonLongPressTriggered)
        {
            _audioButtonLongPressTriggered = false;
            return;
        }

        CoreWebView2? currentCore = SelectedWebView?.CoreWebView2;

        bool altPressed =
            (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu) &
             Windows.UI.Core.CoreVirtualKeyStates.Down) != 0;

        if (altPressed)
        {
            if (currentCore is not null)
                MuteOtherPlayingTabs(currentCore);
            else
                MuteAllPlayingTabs();

            UpdateAudioButton();
            return;
        }

        if (currentCore is not null &&
            (IsTabPlayingAudio(currentCore) || currentCore.IsMuted))
            currentCore.IsMuted = !currentCore.IsMuted;
        else
            ToggleOtherTabAudio();

        UpdateAudioButton();
    }

    private void AudioToggleButton_PointerPressed(
        object sender,
        Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (e.GetCurrentPoint(AudioToggleButton)
                .Properties
                .PointerUpdateKind != PointerUpdateKind.LeftButtonPressed)
        {
            return;
        }

        int version = ++_audioButtonPressVersion;
        _audioButtonLongPressTriggered = false;

        _ = HandleAudioButtonHoldAsync(version);
    }

    private void AudioToggleButton_PointerReleased(
        object sender,
        Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e) =>
        ++_audioButtonPressVersion;

    private void AudioToggleButton_PointerCanceled(
        object sender,
        Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e) =>
        ++_audioButtonPressVersion;

    private void AudioToggleButton_PointerCaptureLost(
        object sender,
        Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e) =>
        ++_audioButtonPressVersion;

    private async Task HandleAudioButtonHoldAsync(int version)
    {
        await Task.Delay(500);

        if (version != _audioButtonPressVersion)
        {
            return;
        }

        _audioButtonLongPressTriggered = true;
        ShowAudioMenu();
    }

    private void ShowAudioMenu()
    {
        CoreWebView2? currentCore = SelectedWebView?.CoreWebView2;

        var menu = new MenuFlyout();
        bool currentPlaying = currentCore is not null &&
            IsTabPlayingAudio(currentCore);

        var playingTabs = MainTabView.TabItems
            .OfType<TabViewItem>()
            .Where(tab =>
                tab.Tag is BrowserTab browserTab &&
                browserTab.WebView is WebView2 webView &&
                webView.CoreWebView2 is { } core &&
                IsTabPlayingAudio(core))
            .ToList();

        foreach (var tab in playingTabs)
        {
            if (tab.Tag is not BrowserTab browserTab ||
                browserTab.WebView is not WebView2 webView ||
                webView.CoreWebView2 is not { } core)
            {
                continue;
            }

            var item = new MenuFlyoutItem
            {
                Text = GetTabAudioTitle(tab, core),
                Icon = new FontIcon { Glyph = "\uE767" }
            };

            item.Click += (_, _) =>
            {
                MainTabView.SelectedItem = tab;
                UpdateAudioButton();
            };

            menu.Items.Add(item);
        }

        if (playingTabs.Count > 0)
            menu.Items.Add(new MenuFlyoutSeparator());

        if (currentCore is not null && currentPlaying)
        {
            menu.Items.Add(
                Helpers.CreateContextMenuItem(
                    "Mute This Tab",
                    "\uE74F",
                    (_, _) =>
                    {
                        currentCore.IsMuted = true;
                        UpdateAudioButton();
                    }));

            menu.Items.Add(
                Helpers.CreateContextMenuItem(
                    "Mute Other Tabs",
                    "\uE74F",
                    (_, _) =>
                    {
                        MuteOtherPlayingTabs(currentCore);
                        UpdateAudioButton();
                    }));
        }
        else if (playingTabs.Count > 0)
        {
            menu.Items.Add(
                Helpers.CreateContextMenuItem(
                    "Mute All Tabs",
                    "\uE74F",
                    (_, _) =>
                    {
                        MuteAllPlayingTabs();
                        UpdateAudioButton();
                    }));
        }

        if (menu.Items.Count > 0)
            menu.ShowAt(AudioToggleButton);
    }

    private IEnumerable<(WebView2 WebView, CoreWebView2 Core)> GetTabCores()
    {
        foreach (var tab in MainTabView.TabItems.OfType<TabViewItem>())
        {
            if (tab.Tag is BrowserTab browserTab &&
                browserTab.WebView is WebView2 webView &&
                webView.CoreWebView2 is { } core)
            {
                yield return (webView, core);
            }
        }
    }

    private void MuteAllPlayingTabs()
    {
        foreach (var (_, core) in GetTabCores())
        {
            if (IsTabPlayingAudio(core))
                core.IsMuted = true;
        }
    }

    private void ToggleOtherTabAudio()
    {
        var audioTabs = GetTabCores()
            .Where(x => IsTabPlayingAudio(x.Core) || x.Core.IsMuted)
            .ToList();

        if (audioTabs.Count == 0)
            return;

        bool unmute = audioTabs.All(x => x.Core.IsMuted);

        foreach (var (_, core) in audioTabs)
            core.IsMuted = !unmute;
    }

    private void MuteOtherPlayingTabs(CoreWebView2 currentCore)
    {
        foreach (var (_, core) in GetTabCores())
        {
            if (!ReferenceEquals(core, currentCore) &&
                IsTabPlayingAudio(core))
            {
                core.IsMuted = true;
            }
        }
    }

    private static string GetTabAudioTitle(
        TabViewItem tab,
        CoreWebView2 core)
    {
        if (!string.IsNullOrWhiteSpace(core.DocumentTitle))
            return core.DocumentTitle;

        return Uri.TryCreate(
                core.Source,
                UriKind.Absolute,
                out Uri? uri)
            ? uri.Host
            : "Untitled Tab";
    }

    private void UpdateAudioButton()
    {
        CoreWebView2? currentCore = SelectedWebView?.CoreWebView2;

        var audioTabs = GetTabCores()
            .Where(x => IsTabPlayingAudio(x.Core) || x.Core.IsMuted)
            .ToList();

        bool allAudioMuted =
            audioTabs.Count > 0 &&
            audioTabs.All(x => x.Core.IsMuted);

        bool muted = currentCore?.IsMuted == true ||
            (currentCore is null || !IsTabPlayingAudio(currentCore)) &&
            allAudioMuted;
        bool show = audioTabs.Count > 0 || currentCore?.IsMuted == true;

        SetAddressBarTrailingButtonVisible(AudioToggleButton, show);

        SetAudioButtonForeground(AudioToggleButton, muted);

        if (!show)
            return;

        AudioToggleButton.Content = muted ? "\uE74F" : "\uE767";
    }

    private void UpdateTabAudioButton(
        Button button,
        CoreWebView2 core)
    {
        bool visible = IsTabPlayingAudio(core) || core.IsMuted;

        button.Visibility = visible
            ? Visibility.Visible
            : Visibility.Collapsed;

        if (button.Content is FontIcon icon)
            icon.Glyph = core.IsMuted ? "\uE74F" : "\uE767";

        SetAudioButtonForeground(button, core.IsMuted);
    }

    private void ConfigureMediaAndPageHandlers(
        BrowserTab tab,
        WebView2 webView,
        CoreWebView2 core,
        Button audioButton,
        Image favicon)
    {
        core.IsDocumentPlayingAudioChanged += async (_, _) =>
        {
            HandleAudioStateChanged(
                webView,
                audioButton);

            if (!IsTabPlayingAudio(core))
            {
                await DelayBeforeHidingAudioButtonAsync(
                    webView,
                    audioButton,
                    core);
            }
        };

        core.IsMutedChanged += (_, _) =>
        {
            UpdateTabAudioButton(
                audioButton,
                core);
            // The address-bar toggle represents the aggregate audio state, so
            // a background tab changing mute state can change its icon too.
            UpdateAudioButton();
        };

        core.ContainsFullScreenElementChanged += (_, _) =>
            UpdateFullscreenState(webView);

        core.ContextMenuRequested += (_, args) =>
            ShowWebViewContextMenu(
                webView,
                args);

        core.FaviconChanged += async (_, _) =>
        {
            await UpdateFaviconAsync(tab);
            if (core.Source == tab.LastKnownUrl)
                UpdateCurrentNavigationHistoryTitle(tab, core);
        };

        core.HistoryChanged += (_, _) =>
        {
            if (ReferenceEquals(
                    SelectedWebView,
                    webView))
            {
                UpdateNavigationButtons();
            }
        };

        core.WindowCloseRequested += (_, _) =>
        {
            System.Diagnostics.Debug.WriteLine(
                $"Window close requested for host tab {tab.ExtensionTabId}: " +
                $"{core.Source}");

            if (!tab.IsClosed)
                CloseTab(tab.TabItem);
        };

        UpdateTabAudioButton(audioButton, core);
    }
}
