using CommunityToolkit.WinUI;
using FluentBrowser.Shared;
using FluentBrowser.Pages;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.Web.WebView2.Core;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Windows.System;

namespace FluentBrowser;

public sealed partial class MainWindow
{
    private sealed class TabFindState
    {
        public bool IsPanelVisible { get; set; }
        public string Term { get; set; } = string.Empty;
        public bool IsCaseSensitive { get; set; }
        public bool IsMatchWord { get; set; }
        public int MatchCount { get; set; }
        public int ActiveIndex { get; set; }
    }

    private readonly HashSet<WebView2> _findEventWebViews = [];

    private Storyboard? _findPanelAnimation;
    private double _findPanelOpenStartPoint;
    private bool _suppressFindTextChange;
    private bool _isFindOnPageBoxFocused;

    private static bool IsCustomPageDisplayed(BrowserTab tab) =>
        tab.Content is not PdfViewer && (
        tab.ErrorPage is not null ||
        tab.Content is not WebView2 ||
        !ReferenceEquals(tab.Content, tab.WebView) ||
        IsInternalPageDisplayed(tab));

    private void UpdatePdfFindState(BrowserTab tab, PdfViewer viewer)
    {
        tab.Find.MatchCount = viewer.MatchCount;
        tab.Find.ActiveIndex = viewer.ActiveMatchIndex;
        UpdateFindUIForTab(tab, tab.Find);
    }

    private void NavigatePdfFind(BrowserTab tab, bool previous)
    {
        if (tab.Content is not PdfViewer viewer) return;
        if (previous) viewer.FindPrevious();
        else viewer.FindNext();
        UpdatePdfFindState(tab, viewer);
    }

    private void SuppressFindForCustomPage(BrowserTab tab)
    {
        if (!IsCustomPageDisplayed(tab))
            return;

        tab.Find.IsPanelVisible = false;
        tab.Find.MatchCount = 0;
        tab.Find.ActiveIndex = 0;

        _ = StopFindAsync(tab);

        if (!ReferenceEquals(SelectedTab, tab))
            return;

        SetFindPanelVisibilityImmediate(false);
        ApplyFindStateToUI(tab.Find);
        FindCountTextBlock.Visibility = Visibility.Collapsed;
    }

    private void FindMenuItem_Click(object sender, RoutedEventArgs e) =>
        ShowFindOnPage();

    private Storyboard CreateFindPanelAnimation(
        double from,
        double to,
        EasingMode easingMode)
    {
        var animation = new DoubleAnimation
        {
            From = from,
            To = to,
            Duration = new Duration(TimeSpan.FromMilliseconds(300)),
            EasingFunction = new ExponentialEase
            {
                EasingMode = easingMode,
                Exponent = 6
            }
        };

        Storyboard.SetTarget(animation, FindPanelTransform);
        Storyboard.SetTargetProperty(animation, "Y");

        var storyboard = new Storyboard();
        storyboard.Children.Add(animation);

        return storyboard;
    }

    private void SetFindPanelVisibilityImmediate(bool visible)
    {
        _findPanelAnimation?.Stop();
        _findPanelAnimation = null;
        FindPanelTransform.Y = 0;

        if (!visible)
        {
            FindPanel.Visibility = Visibility.Collapsed;
            return;
        }

        FindPanel.Visibility = Visibility.Visible;
        FindPanel.Measure(new Windows.Foundation.Size(
            double.PositiveInfinity,
            double.PositiveInfinity));

        if (FindPanel.DesiredSize.Height > 0)
            _findPanelOpenStartPoint = -FindPanel.DesiredSize.Height;
    }

    private void OpenFindPanel(bool animate = true)
    {
        if (!animate ||
            (FindPanel.Visibility == Visibility.Visible &&
            _findPanelAnimation is null))
        {
            if (!animate)
                SetFindPanelVisibilityImmediate(true);

            return;
        }

        FindPanel.Visibility = Visibility.Visible;

        FindPanel.Measure(new Windows.Foundation.Size(
            double.PositiveInfinity,
            double.PositiveInfinity));

        _findPanelOpenStartPoint = -FindPanel.DesiredSize.Height;
        FindPanelTransform.Y = _findPanelOpenStartPoint;

        var animation = CreateFindPanelAnimation(
            _findPanelOpenStartPoint,
            0,
            EasingMode.EaseOut);

        _findPanelAnimation = animation;

        animation.Completed += (_, _) =>
        {
            if (!ReferenceEquals(_findPanelAnimation, animation))
                return;

            animation.Stop();
            FindPanelTransform.Y = 0;
            _findPanelAnimation = null;
        };

        animation.Begin();
    }

    private void HideFindPanel(bool animate = true)
    {
        if (!animate ||
            FindPanel.Visibility == Visibility.Collapsed)
        {
            if (!animate)
                SetFindPanelVisibilityImmediate(false);

            return;
        }

        _findPanelAnimation?.Stop();

        FindPanelTransform.Y = 0;

        var animation = CreateFindPanelAnimation(
            0,
            _findPanelOpenStartPoint,
            EasingMode.EaseIn);

        _findPanelAnimation = animation;

        animation.Completed += (_, _) =>
        {
            if (!ReferenceEquals(_findPanelAnimation, animation))
                return;

            animation.Stop();

            FindPanel.Visibility = Visibility.Collapsed;
            FindPanelTransform.Y = 0;
            _findPanelAnimation = null;
        };

        animation.Begin();
    }

    private void SyncFindPanelWithSelectedTab()
    {
        if (SelectedTab is not BrowserTab tab)
        {
            SetFindPanelVisibilityImmediate(false);
            ApplyFindStateToUI(null);
            return;
        }

        TabFindState state = tab.Find;

        if (IsCustomPageDisplayed(tab))
        {
            SuppressFindForCustomPage(tab);
            return;
        }

        if (state.IsPanelVisible)
            OpenFindPanel(animate: false);
        else
            HideFindPanel(animate: false);

        ApplyFindStateToUI(state);
        if (tab.Content is PdfViewer viewer)
            viewer.IsFindOpen = state.IsPanelVisible;
    }

    private void ApplyFindStateToUI(TabFindState? state)
    {
        bool previousSuppress = _suppressFindTextChange;
        _suppressFindTextChange = true;

        try
        {
            string term = state?.Term ?? string.Empty;

            if (!string.Equals(
                    FindOnPageBox.Text,
                    term,
                    StringComparison.Ordinal))
            {
                FindOnPageBox.Text = term;
            }

            FindMatchCaseItem.IsChecked = state?.IsCaseSensitive ?? false;
            FindMatchWordItem.IsChecked = state?.IsMatchWord ?? false;

            FindCountTextBlock.Margin = _isFindOnPageBoxFocused
                ? new Thickness(0, 0, 84, 0)
                : new Thickness(0, 0, 50, 0);
            FindCountTextBlock.Visibility =
                string.IsNullOrEmpty(term)
                    ? Visibility.Collapsed
                    : Visibility.Visible;

            UpdateFindCount(state);
            UpdateFindNavigationButtons(state);
            FindStatusBox.Text = string.Empty;
        }
        finally
        {
            _suppressFindTextChange = previousSuppress;
        }
    }

    private void ShowFindOnPage()
    {
        BrowserTab? tab = SelectedTab;

        if (tab is null)
        {
            SetFindPanelVisibilityImmediate(false);
            return;
        }

        if (IsCustomPageDisplayed(tab))
        {
            SuppressFindForCustomPage(tab);
            return;
        }

        if (_findPanelAnimation is not null)
        {
            return;
        }

        tab.Find.IsPanelVisible = true;
        if (tab.Content is PdfViewer viewer)
            viewer.IsFindOpen = true;
        EnsureFindEventsHooked(tab);
        ApplyFindStateToUI(tab.Find);
        OpenFindPanel();

        _ = DispatcherQueue.TryEnqueue(async () =>
        {
            FindOnPageBox.Focus(FocusState.Programmatic);

            if (FindOnPageBox.FindDescendant<TextBox>() is TextBox textBox)
            {
                textBox.Focus(FocusState.Programmatic);
                textBox.SelectAll();
            }

            await StartOrUpdateFindAsync(tab);
        });
    }

    private void CloseFind_Click(object sender, RoutedEventArgs e) =>
        CloseFindOnPage();

    private void CloseFindOnPage()
    {
        if (_findPanelAnimation is not null)
        {
            return;
        }

        BrowserTab? tab = SelectedTab;

        if (tab is not null)
            tab.Find.IsPanelVisible = false;
        if (tab?.Content is PdfViewer viewer)
            viewer.IsFindOpen = false;

        HideFindPanel();
        _ = StopFindAsync(tab, preserveStatus: true);
    }

    private void EnsureFindEventsHooked(BrowserTab? tab)
    {
        if (tab?.WebView is not { } webView ||
            webView.CoreWebView2 is not { } core ||
            !_findEventWebViews.Add(webView))
        {
            return;
        }

        core.Find.MatchCountChanged += (sender, args) =>
            Find_MatchCountChanged(tab, webView, sender, args);

        core.Find.ActiveMatchIndexChanged += (sender, args) =>
            Find_ActiveMatchIndexChanged(tab, webView, sender, args);
    }

    private static bool IsFindEventCurrent(BrowserTab tab, WebView2 webView) =>
        !tab.IsClosed && ReferenceEquals(tab.WebView, webView);

    private void Find_MatchCountChanged(
        BrowserTab tab,
        WebView2 webView,
        CoreWebView2Find sender,
        object args)
    {
        if (!IsFindEventCurrent(tab, webView) ||
            !tab.Find.IsPanelVisible)
        {
            return;
        }

        TabFindState state = tab.Find;
        state.MatchCount = sender.MatchCount;

        if (state.MatchCount <= 0)
            state.ActiveIndex = 0;

        UpdateFindUIForTab(tab, state);
    }

    private void Find_ActiveMatchIndexChanged(
        BrowserTab tab,
        WebView2 webView,
        CoreWebView2Find sender,
        object args)
    {
        if (!IsFindEventCurrent(tab, webView))
            return;

        TabFindState state = tab.Find;
        state.ActiveIndex = sender.ActiveMatchIndex;

        UpdateFindUIForTab(tab, state);
    }

    private void UpdateFindUIForTab(BrowserTab tab, TabFindState state)
    {
        if (!ReferenceEquals(SelectedTab, tab))
            return;

        UpdateFindCount(state);
        UpdateFindNavigationButtons(state);
    }

    private void RefreshFindStatusFromCore(BrowserTab tab)
    {
        if (tab.WebView?.CoreWebView2 is not { } core)
            return;

        TabFindState state = tab.Find;
        state.MatchCount = core.Find.MatchCount;
        state.ActiveIndex = core.Find.ActiveMatchIndex;

        UpdateFindUIForTab(tab, state);
    }

    private void UpdateFindCount(TabFindState? state = null)
    {
        state ??= SelectedTab?.Find;

        FindCountTextBlock.Text =
            state is { MatchCount: > 0 } &&
            !string.IsNullOrEmpty(state.Term) &&
            state.ActiveIndex >= 1
                ? $"{state.ActiveIndex}/{state.MatchCount}"
                : "0/0";
    }

    private void UpdateFindNavigationButtons(TabFindState? state = null)
    {
        state ??= SelectedTab?.Find;

        bool hasMatches =
            state is { MatchCount: > 0 } &&
            !string.IsNullOrEmpty(state.Term);

        FindPreviousButton.IsEnabled = hasMatches;
        FindNextButton.IsEnabled = hasMatches;
    }

    private async Task StopFindAsync(BrowserTab? tab = null, bool preserveStatus = false)
    {
        tab ??= SelectedTab;

        if (tab?.Content is PdfViewer viewer)
            viewer.StopFind();

        if (tab?.WebView?.CoreWebView2 is { } core)
        {
            try
            {
                core.Find.Stop();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"StopFind failed: {ex}");
            }
        }

        if (tab is not null && !preserveStatus)
        {
            tab.Find.MatchCount = 0;
            tab.Find.ActiveIndex = 0;
        }

        if (!preserveStatus &&
            (tab is null || ReferenceEquals(tab, SelectedTab)))
        {
            UpdateFindCount(tab?.Find);
            UpdateFindNavigationButtons(tab?.Find);
        }

        await Task.CompletedTask;
    }

    private async Task StartOrUpdateFindAsync(BrowserTab? tab = null)
    {
        tab ??= SelectedTab;

        if (tab?.Content is PdfViewer viewer)
        {
            viewer.FindText(tab.Find.Term, tab.Find.IsCaseSensitive, tab.Find.IsMatchWord);
            UpdatePdfFindState(tab, viewer);
            return;
        }

        if (tab is null ||
            IsCustomPageDisplayed(tab) ||
            tab.WebView?.CoreWebView2 is not { } core)
            return;

        TabFindState state = tab.Find;

        EnsureFindEventsHooked(tab);

        if (string.IsNullOrEmpty(state.Term))
        {
            await StopFindAsync(tab);
            return;
        }

        try
        {
            CoreWebView2FindOptions options =
                core.Environment.CreateFindOptions();

            options.FindTerm = state.Term;
            options.IsCaseSensitive = state.IsCaseSensitive;
            options.ShouldMatchWord = state.IsMatchWord;
            options.ShouldHighlightAllMatches = true;
            options.SuppressDefaultFindDialog = true;

            await core.Find.StartAsync(options);

            RefreshFindStatusFromCore(tab);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"StartFind failed: {ex}");
        }
    }

    private async void FindOnPageBox_TextChanged(
        AutoSuggestBox sender,
        AutoSuggestBoxTextChangedEventArgs args)
    {
        if (_suppressFindTextChange ||
            args.Reason != AutoSuggestionBoxTextChangeReason.UserInput)
        {
            return;
        }

        BrowserTab? tab = SelectedTab;

        if (tab is null || IsCustomPageDisplayed(tab))
            return;

        tab.Find.Term = sender.Text ?? string.Empty;
        tab.Find.IsPanelVisible = true;

        UpdateFindCount(tab.Find);

        await StartOrUpdateFindAsync(tab);
    }

    private void FindOnPageBox_TextPropertyChanged(
        DependencyObject sender,
        DependencyProperty dp)
    {
        if (_suppressFindTextChange)
            return;

        if (sender is AutoSuggestBox box)
        {
            FindCountTextBlock.Visibility =
                string.IsNullOrEmpty(box.Text)
                    ? Visibility.Collapsed
                    : Visibility.Visible;
        }
    }

    private async void FindOnPageBox_QuerySubmitted(
        AutoSuggestBox sender,
        AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        if (_suppressFindTextChange || SelectedTab is not BrowserTab tab)
            return;

        string term = args.QueryText ?? sender.Text ?? string.Empty;
        if (!string.Equals(tab.Find.Term, term, StringComparison.Ordinal))
        {
            tab.Find.Term = term;
            await StartOrUpdateFindAsync(tab);
        }

        if (!string.IsNullOrEmpty(term))
            FindNextButton_Click(sender, null!);
    }

    private void FindOnPageBox_GotFocus(object sender, RoutedEventArgs e)
    {
        _isFindOnPageBoxFocused = true;
        FindCountTextBlock.Margin = new Thickness(0, 0, 84, 0);
    }

    private void FindOnPageBox_LostFocus(object sender, RoutedEventArgs e)
    {
        _isFindOnPageBoxFocused = false;
        FindCountTextBlock.Margin = new Thickness(0, 0, 50, 0);
    }

    private void FindOnPageBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter &&
            (GetKeyState(VirtualKey.Shift) & 0x8000) != 0)
        {
            FindPreviousButton_Click(sender, null!);
            e.Handled = true;
        }
    }

    private void FindOnPageBox_KeyDownHandled(
        object sender,
        KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
        {
            CloseFindOnPage();
            e.Handled = true;
        }
    }

    private void FindNextButton_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedTab is not BrowserTab tab)
            return;

        if (tab.Content is PdfViewer)
        {
            NavigatePdfFind(tab, previous: false);
            return;
        }
        if (tab.WebView?.CoreWebView2 is { } core &&
            !string.IsNullOrEmpty(tab.Find.Term))
        {
            core.Find.FindNext();
            RefreshFindStatusFromCore(tab);
        }
    }

    private void FindPreviousButton_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedTab is not BrowserTab tab)
            return;

        if (tab.Content is PdfViewer)
        {
            NavigatePdfFind(tab, previous: true);
            return;
        }
        if (tab.WebView?.CoreWebView2 is { } core &&
            !string.IsNullOrEmpty(tab.Find.Term))
        {
            core.Find.FindPrevious();
            RefreshFindStatusFromCore(tab);
        }
    }

    private async void FindMatchCase_Click(object sender, RoutedEventArgs e)
    {
        if (_suppressFindTextChange || SelectedTab is not BrowserTab tab)
            return;

        if (sender is ToggleMenuFlyoutItem item)
            tab.Find.IsCaseSensitive = item.IsChecked;

        await StartOrUpdateFindAsync(tab);
    }

    private async void FindMatchWord_Click(object sender, RoutedEventArgs e)
    {
        if (_suppressFindTextChange || SelectedTab is not BrowserTab tab)
            return;

        if (sender is ToggleMenuFlyoutItem item)
            tab.Find.IsMatchWord = item.IsChecked;

        await StartOrUpdateFindAsync(tab);
    }
}
