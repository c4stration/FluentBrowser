using CommunityToolkit.WinUI;
using FluentBrowser.Controls;
using FluentBrowser.Pages;
using FluentBrowser.Shared;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.Web.WebView2.Core;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.System;
using WinUI3Localizer;

namespace FluentBrowser;

public sealed partial class MainWindow
{
    private TextBox? _addressTextBox;
    private Thickness _addressTextBoxBasePadding;
    private ScrollViewer? _addressTextHost;

    private int _addressBarAnimationVersion;
    private int _addressBarFocusVersion;
    private int _addressBarSubmissionFocusVersion;
    private int _addressBarTabSelectionVersion;
    private WebView2? _pendingAddressBarFocusWebView;
    private BrowserTab? _addressBarFocusTab;
    private bool _addressBarFocused;
    private bool _addressBarFocusRequested;
    private bool _addressBarAnimating;
    private bool _addressBarSubmitting;
    private bool _addressBarContextFlyoutOpen;
    private CancellationTokenSource? _addressBarBlurCancellation;
    private Popup? _addressSuggestionPopup;
    private ListView? _addressSuggestionsList;
    private Uri? _pendingAddressBarUri;
    private bool _addressBarSuppressLostFocus;
    private int _addressBarProgrammaticTextUpdates;
    private bool _addressBarLosingFocusToTabView;

    private readonly HttpClient _httpClient = new();
    private readonly HistorySuggestionProvider _historySuggestionProvider = new();
    private readonly SuggestionRanker _suggestionRanker = new();
    private readonly Dictionary<string, (string GroupId, string CandidateId)> _suggestionTrainingIds =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Uri> _suggestionTargets =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly SearchSuggestionProvider _searchSuggestionProvider;

    private Uri? _selectedSuggestionTarget;
    private int _suggestionRequestVersion;
    private CancellationTokenSource? _suggestionCancellation;
    private bool _suggestionWasChosen;
    private List<SuggestionCandidate>? _favoriteSuggestionCache;
    private int _localRankingRequestVersion = -1;
    private List<SuggestionCandidate>? _localCandidatesForRequest;
    private IReadOnlyList<SuggestionRanker.RankedSuggestion>? _rankedLocalForRequest;

    private enum AddressSuggestionSection
    {
        TopHit,
        SearchSuggestions,
        History
    }

    private abstract class AddressSuggestionItem
    {
        public abstract bool IsSelectable { get; }
        public virtual string HeaderText => string.Empty;
        public virtual ImageSource? Favicon { get; set; }
        public virtual string IconGlyph => string.Empty;
        public virtual string Prefix => string.Empty;
        public virtual string Match => string.Empty;
        public virtual string Suffix => string.Empty;

        public Visibility HeaderVisibility =>
            IsSelectable ? Visibility.Collapsed : Visibility.Visible;

        public Visibility SuggestionVisibility =>
            IsSelectable ? Visibility.Visible : Visibility.Collapsed;
    }

    private sealed class AddressSuggestionHeader : AddressSuggestionItem
    {
        public AddressSuggestionHeader(string title)
        {
            Title = title;
        }

        public string Title { get; }
        public override bool IsSelectable => false;
        public override string HeaderText => Title;
    }

    private sealed class AddressSuggestionItemContainerStyleSelector : StyleSelector
    {
        private static readonly Style DisabledHeaderStyle = CreateDisabledHeaderStyle();

        protected override Style SelectStyleCore(object item, DependencyObject container) =>
            item is AddressSuggestionHeader
                ? DisabledHeaderStyle
                : null!;

        private static Style CreateDisabledHeaderStyle()
        {
            var style = new Style(typeof(ListViewItem));

            style.Setters.Add(new Setter(Control.IsEnabledProperty, false));
            style.Setters.Add(new Setter(Control.VerticalContentAlignmentProperty, VerticalAlignment.Top));
            style.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 0));
            style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(16, 0, 12, 0)));

            return style;
        }
    }

    private sealed class AddressBarSuggestion : AddressSuggestionItem, INotifyPropertyChanged
    {
        private ImageSource? _favicon;

        public AddressBarSuggestion(
            string display,
            string query,
            Uri target,
            string iconGlyph,
            bool isHistory,
            bool isBookmark)
        {
            Display = display;
            Target = target;
            IconGlyph = iconGlyph;
            IsHistory = isHistory;
            IsBookmark = isBookmark;

            int matchIndex = string.IsNullOrEmpty(query)
                ? -1
                : display.IndexOf(query, StringComparison.OrdinalIgnoreCase);

            if (matchIndex < 0)
            {
                Prefix = display;
                Match = string.Empty;
                Suffix = string.Empty;
                return;
            }

            Prefix = display[..matchIndex];
            Match = display.Substring(matchIndex, query.Length);
            Suffix = display[(matchIndex + query.Length)..];
        }

        public string Display { get; }
        public override string Prefix { get; }
        public override string Match { get; }
        public override string Suffix { get; }
        public Uri Target { get; }
        public override string IconGlyph { get; }
        public bool IsHistory { get; }
        public override bool IsSelectable => true;
        public bool IsBookmark { get; }

        public override ImageSource? Favicon
        {
            get => _favicon;
            set
            {
                if (ReferenceEquals(_favicon, value))
                    return;

                _favicon = value;
                PropertyChanged?.Invoke(
                    this,
                    new PropertyChangedEventArgs(nameof(Favicon)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private bool AreSearchSuggestionsEnabled() =>
        _settings.Values["SearchSuggestions"] as bool? ?? true;

    private void ResetSuggestionSelection()
    {
        _suggestionWasChosen = false;
        _selectedSuggestionTarget = null;
    }

    private void CancelAddressBarBlur()
    {
        _addressBarBlurCancellation?.Cancel();
        _addressBarBlurCancellation = null;
    }

    private void AddressBar_Loaded(object sender, RoutedEventArgs e)
    {
        AddressBar.LosingFocus -= AddressBar_LosingFocus;
        AddressBar.LosingFocus += AddressBar_LosingFocus;

        AddressBar.GettingFocus -= AddressBar_GettingFocus;
        AddressBar.GettingFocus += AddressBar_GettingFocus;

        FindAddressBarTextHost();
        InitializeSuggestionPopup();

        if (_addressTextBox is null)
            return;

        _addressTextBoxBasePadding = _addressTextBox.Padding;
        UpdateAddressBarTextPadding();

        ApplyAddressBarAlignment();

        var deleteButton = _addressTextBox.FindDescendant<Button>(x => x.Name == "DeleteButton");

        if (deleteButton?.Parent is Grid parent)
            parent.Children.Remove(deleteButton);

        _ = LoadFrequentlyVisitedAddressSuggestionsAsync();
    }

    private async Task LoadFrequentlyVisitedAddressSuggestionsAsync()
    {
        try
        {
            string profilePath = await GetBrowserProfilePathAsync();

            IReadOnlyList<string> sites =
                await _historySuggestionProvider.GetFrequentlyVisitedSitesAsync(
                    profilePath,
                    32, // max number of suggestions to show
                    CancellationToken.None);

            if (!_isWindowClosing)
                AddressBar.SuggestionsSource = sites;
        }
        catch { }
    }

    private async void AddressBar_TextChanged(
        AutoCompleteTextBox control,
        AutoSuggestBoxTextChangedEventArgs args)
    {
        AutoSuggestBox sender = control.InnerAutoSuggestBox;

        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput ||
            _addressBarSubmitting)
            return;

        if (!IsAddressBarTextBoxFocused() &&
            !_addressBarFocusRequested &&
            !_addressBarContextFlyoutOpen)
            return;

        ResetSuggestionSelection();

        if (SelectedTab is BrowserTab tab)
        {
            tab.AddressBarDraft = sender.Text;
            tab.AddressBarFocused = true;
            _addressBarFocusTab = tab;
            QueueAddressBarSelectionSave(tab, sender.Text);
        }

        if (!AreSearchSuggestionsEnabled())
        {
            ClearSuggestionResults(sender);
            return;
        }

        ++_addressBarFocusVersion;
        CancelAddressBarBlur();

        string query = sender.Text.Trim();

        CancelSuggestionRequest();

        int requestVersion = _suggestionRequestVersion;

        using var cancellation = new CancellationTokenSource();
        _suggestionCancellation = cancellation;

        try
        {
            if (string.IsNullOrWhiteSpace(query))
            {
                ClearSuggestions(sender);
                return;
            }

            Task<IReadOnlyList<HistorySuggestion>> historyTask =
                GetHistorySuggestionsAsync(query, cancellation.Token);

            Task<IReadOnlyList<string>> searchTask =
                GetDebouncedSearchSuggestionsAsync(query, cancellation.Token);

            IReadOnlyList<HistorySuggestion> history = await historyTask;

            if (!IsCurrentSuggestionRequest(sender, query, requestVersion, cancellation))
                return;

            var historyCandidates = history.Select(item =>
                new SuggestionCandidate(
                    item.DisplayText,
                    item.TargetUri,
                    item.Score,
                    true,
                    item.Title)).ToList();

            await ApplySafariSuggestionsAsync(
                sender,
                query,
                historyCandidates,
                [],
                requestVersion,
                cancellation);

            IReadOnlyList<string> searchSuggestions = await searchTask;

            if (!IsCurrentSuggestionRequest(sender, query, requestVersion, cancellation))
                return;

            await ApplySafariSuggestionsAsync(
                sender,
                query,
                historyCandidates,
                BuildSearchSuggestionCandidates(searchSuggestions),
                requestVersion,
                cancellation);
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (ReferenceEquals(_suggestionCancellation, cancellation))
                _suggestionCancellation = null;
        }
    }

    private List<SuggestionCandidate> BuildSearchSuggestionCandidates(
        IReadOnlyList<string> searchSuggestions)
    {
        var candidates = new List<SuggestionCandidate>();

        for (int i = 0; i < searchSuggestions.Count; i++)
        {
            string suggestion = searchSuggestions[i];

            if (string.IsNullOrWhiteSpace(suggestion))
                continue;

            candidates.Add(new SuggestionCandidate(
                suggestion,
                ResolveAddressOrSearchUri(suggestion),
                4000 - i * 250,
                false));
        }

        return candidates;
    }

    private async Task<IReadOnlyList<HistorySuggestion>> GetHistorySuggestionsAsync(
        string query,
        CancellationToken cancellationToken)
    {
        try
        {
            var profileTimer = Stopwatch.StartNew();
            string profilePath = await GetBrowserProfilePathAsync()
                .WaitAsync(cancellationToken);
            TraceAutocompleteTiming(query, "profile", profileTimer.ElapsedMilliseconds);

            var providerTimer = Stopwatch.StartNew();
            IReadOnlyList<HistorySuggestion> results = await _historySuggestionProvider.GetSuggestionsAsync(
                profilePath,
                query,
                12,
                cancellationToken);
            TraceAutocompleteTiming(query, "history provider", providerTimer.ElapsedMilliseconds);
            return results;
        }
        catch (Exception)
        {
            return Array.Empty<HistorySuggestion>();
        }
    }

    private async Task<IReadOnlyList<string>> GetDebouncedSearchSuggestionsAsync(
        string query,
        CancellationToken cancellationToken)
    {
        await Task.Delay(120, cancellationToken);
        var timer = Stopwatch.StartNew();
        IReadOnlyList<string> results = await _searchSuggestionProvider
            .GetSuggestionsAsync(query, GetSearchEngine(), cancellationToken);
        TraceAutocompleteTiming(query, "search provider", timer.ElapsedMilliseconds);
        return results;
    }

    private void InitializeSuggestionPopup()
    {
        if (_addressSuggestionPopup is not null)
            return;

        AutoSuggestBox inner = AddressBar.InnerAutoSuggestBox;
        inner.ApplyTemplate();

        if (VisualTreeHelper.GetChildrenCount(inner) == 0 ||
            VisualTreeHelper.GetChild(inner, 0) is not Grid templateRoot ||
            templateRoot.Children.OfType<Popup>().FirstOrDefault() is not { } popup)
            return;

        if (popup.Child is Border suggestionContainer &&
            suggestionContainer.FindDescendant<ListView>() is { } suggestionsList)
        {
            suggestionsList.ItemContainerStyleSelector =
                new AddressSuggestionItemContainerStyleSelector();
            _addressSuggestionsList = suggestionsList;

            inner.PreviewKeyDown -= AddressSuggestionPreviewKeyDown;
            inner.PreviewKeyDown += AddressSuggestionPreviewKeyDown;
        }

        _addressSuggestionPopup = popup;
        popup.Closed += AddressSuggestionPopup_Closed;
    }

    private void AddressSuggestionPreviewKeyDown(
        object sender,
        KeyRoutedEventArgs e)
    {
        if (e.Key is not (VirtualKey.Up or VirtualKey.Down) ||
            _addressSuggestionsList is not { } list ||
            !AddressBar.InnerAutoSuggestBox.IsSuggestionListOpen)
            return;

        int direction = e.Key == VirtualKey.Down ? 1 : -1;
        int index = list.SelectedIndex;

        for (int next = index + direction;
             next >= 0 && next < list.Items.Count;
             next += direction)
        {
            if (list.Items[next] is AddressSuggestionItem { IsSelectable: true })
            {
                list.SelectedIndex = next;
                e.Handled = true;
                return;
            }
        }
    }

    private void AddressSuggestionPopup_Closed(object? sender, object e)
    {
        if (_pendingAddressBarFocusWebView is { } webView)
        {
            _pendingAddressBarFocusWebView = null;
            QueueAddressBarSubmissionFocus(webView);
        }
    }

    private void QueueAddressBarSubmissionFocus(WebView2 webView)
    {
        int focusVersion = _addressBarSubmissionFocusVersion;

        webView.DispatcherQueue.TryEnqueue(() =>
        {
            if (focusVersion != _addressBarSubmissionFocusVersion)
                return;

            ClearSuggestionResults(AddressBar.InnerAutoSuggestBox);

            if (ReferenceEquals(SelectedWebView, webView))
            {
                webView.Focus(FocusState.Programmatic);
                AnimateAddressBar(false);
            }

            _addressBarSubmitting = false;
        });
    }

    private async Task ApplySafariSuggestionsAsync(
        AutoSuggestBox sender,
        string query,
        List<SuggestionCandidate> historyCandidates,
        List<SuggestionCandidate> searchCandidates,
        int requestVersion,
        CancellationTokenSource cancellation)
    {
        if (!IsCurrentSuggestionRequest(sender, query, requestVersion, cancellation))
            return;

        bool hasCachedRanking =
            _localRankingRequestVersion == requestVersion &&
            _localCandidatesForRequest is not null &&
            _rankedLocalForRequest is not null;

        var openUris = MainTabView.TabItems
            .OfType<TabViewItem>()
            .Select(tab => (tab.Tag as BrowserTab)?.WebView?.Source)
            .OfType<Uri>()
            .ToList();

        List<SuggestionCandidate> localCandidates;
        IReadOnlyList<SuggestionRanker.RankedSuggestion> rankedLocal;

        if (hasCachedRanking)
        {
            localCandidates = _localCandidatesForRequest!;
            rankedLocal = _rankedLocalForRequest!;
        }
        else
        {
            localCandidates = new List<SuggestionCandidate>(historyCandidates);
            localCandidates.AddRange(GetFavoriteSuggestionCandidates(query));

            // Inline completion is a prefix operation. Restricting Top Hit to
            // prefix-compatible local candidates guarantees that the row and its
            // ghost text describe the same suggestion.
            List<SuggestionCandidate> topHitCandidates = localCandidates
                .Where(candidate => candidate.Display.StartsWith(
                    query, StringComparison.OrdinalIgnoreCase))
                .ToList();

            var rankingTimer = Stopwatch.StartNew();
            rankedLocal = await Task.Run(
                () => _suggestionRanker.Rank(topHitCandidates, query, openUris),
                cancellation.Token);
            TraceAutocompleteTiming(query, "local ranking", rankingTimer.ElapsedMilliseconds);

            _localRankingRequestVersion = requestVersion;
            _localCandidatesForRequest = localCandidates;
            _rankedLocalForRequest = rankedLocal;
        }

        if (!IsCurrentSuggestionRequest(sender, query, requestVersion, cancellation))
            return;

        if (rankedLocal.Count == 1 &&
            searchCandidates.Count == 0 &&
            SelectedWebView?.Source is Uri currentUri &&
            AreUrisEqual(rankedLocal[0].Target, currentUri))
        {
            ClearSuggestions(sender);
            return;
        }

        _suggestionTargets.Clear();
        _suggestionTrainingIds.Clear();

        SuggestionRanker.RankedSuggestion? topHit = rankedLocal.FirstOrDefault();
        var displayed = new List<(SuggestionCandidate Candidate, bool IsOpenTab, AddressSuggestionSection Section)>();
        var items = new List<AddressSuggestionItem>();

        if (topHit is not null)
        {
            SuggestionCandidate topHitCandidate = FindTopHitCandidate(
                localCandidates,
                topHit);

            displayed.Add((topHitCandidate, topHit.IsOpenTab, AddressSuggestionSection.TopHit));
            items.Add(CreateAddressBarSuggestion(topHitCandidate, query));
        }

        if (searchCandidates.Count > 0)
        {
            items.Add(new AddressSuggestionHeader(LocalizerExtensions.GetLocalizedString("ABSection_SearchSuggestions")));
            displayed.AddRange(searchCandidates.Select(candidate =>
                (candidate, false, AddressSuggestionSection.SearchSuggestions)));
            items.AddRange(searchCandidates.Select(candidate =>
                CreateAddressBarSuggestion(candidate, query)));
        }

        SuggestionCandidate[] remainingHistoryCandidates = historyCandidates
            .Where(candidate => topHit is null || !IsTopHitCandidate(candidate, topHit))
            .ToArray();

        if (remainingHistoryCandidates.Length > 0)
        {
            items.Add(new AddressSuggestionHeader(LocalizerExtensions.GetLocalizedString("ABSection_History")));
            displayed.AddRange(remainingHistoryCandidates.Select(candidate =>
                (candidate, false, AddressSuggestionSection.History)));
            items.AddRange(remainingHistoryCandidates.Select(candidate =>
                CreateAddressBarSuggestion(candidate, query)));
        }

        RegisterDisplayedSuggestions(displayed, query);

        AddressBar.InlineSuggestion = topHit?.Display ?? string.Empty;

        string textAtUpdate = sender.Text;
        (int Start, int Length)? selection = CaptureAddressBarSelection();

        var uiTimer = Stopwatch.StartNew();
        sender.ItemsSource = items;

        sender.IsSuggestionListOpen = items.Count > 0;
        TraceAutocompleteTiming(query, "suggestion UI", uiTimer.ElapsedMilliseconds);

        _ = LoadAddressBarSuggestionFaviconsAsync(
            items.OfType<AddressBarSuggestion>());

        RestoreAddressBarSelectionAfterSuggestionUpdate(
            sender,
            textAtUpdate,
            selection,
            query,
            requestVersion,
            cancellation);
    }

    private static SuggestionCandidate FindTopHitCandidate(
        IEnumerable<SuggestionCandidate> localCandidates,
        SuggestionRanker.RankedSuggestion topHit) =>
        localCandidates
            .Where(candidate => IsTopHitCandidate(candidate, topHit))
            .OrderByDescending(candidate => candidate.Score)
            .First();

    private static bool IsTopHitCandidate(
        SuggestionCandidate candidate,
        SuggestionRanker.RankedSuggestion topHit) =>
        string.Equals(candidate.Display, topHit.Display, StringComparison.OrdinalIgnoreCase) &&
        AreUrisEqual(candidate.Target, topHit.Target);

    private static bool AreUrisEqual(Uri first, Uri second) =>
        Uri.Compare(
            first,
            second,
            UriComponents.AbsoluteUri,
            UriFormat.Unescaped,
            StringComparison.OrdinalIgnoreCase) == 0;

    private static AddressBarSuggestion CreateAddressBarSuggestion(
        SuggestionCandidate candidate,
        string query) =>
        new(
            candidate.Display,
            query,
            candidate.Target,
            LooksLikeWebsiteSuggestion(candidate.Display)
                ? "\uE774"
                : candidate.IsHistory
                    ? "\uE81C"
                    : "\uE721",
            candidate.IsHistory,
            candidate.IsBookmark);

    private List<SuggestionCandidate> GetFavoriteSuggestionCandidates(string query)
    {
        var timer = Stopwatch.StartNew();
        _favoriteSuggestionCache ??= BuildFavoriteSuggestionCache();

        List<SuggestionCandidate> candidates = _favoriteSuggestionCache
            .Where(candidate =>
                candidate.Display.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                candidate.Target.AbsoluteUri.Contains(query, StringComparison.OrdinalIgnoreCase))
            .ToList();

        TraceAutocompleteTiming(query, "favorite candidates", timer.ElapsedMilliseconds);
        return candidates;
    }

    private List<SuggestionCandidate> BuildFavoriteSuggestionCache()
    {
        var candidates = new List<SuggestionCandidate>();

        foreach (FavoriteWebsite favorite in EnumerateFavorites(Favorites))
        {
            if (favorite.IsFolder ||
                !Uri.TryCreate(favorite.Url, UriKind.Absolute, out Uri? target) ||
                !IsHttpUri(target))
            {
                continue;
            }

            string display = string.IsNullOrWhiteSpace(favorite.Name)
                ? favorite.Url
                : favorite.Name;

            candidates.Add(new SuggestionCandidate(
                display,
                target,
                5000,
                false,
                favorite.Name,
                IsBookmark: true));
        }

        return candidates;
    }

    private void InvalidateFavoriteSuggestionCache() =>
        _favoriteSuggestionCache = null;

    private static void TraceAutocompleteTiming(
        string query,
        string stage,
        long elapsedMilliseconds) =>
        Debug.WriteLine($"autocomplete {stage}: {elapsedMilliseconds} ms ({query})");

    private static IEnumerable<FavoriteWebsite> EnumerateFavorites(
        IEnumerable<FavoriteWebsite> favorites)
    {
        foreach (FavoriteWebsite favorite in favorites)
        {
            yield return favorite;

            if (favorite.IsFolder)
            {
                foreach (FavoriteWebsite child in EnumerateFavorites(
                    favorite.ContainedFavorites))
                {
                    yield return child;
                }
            }
        }
    }

    private void RegisterDisplayedSuggestions(
        IEnumerable<(SuggestionCandidate Candidate, bool IsOpenTab, AddressSuggestionSection Section)> displayed,
        string query)
    {
        string groupId = Guid.NewGuid().ToString("N");
        string normalizedQuery = query.Trim().ToLowerInvariant();
        int position = 0;

        foreach ((SuggestionCandidate candidate, bool isOpenTab, _) in displayed)
        {
            _suggestionTargets[candidate.Display] = candidate.Target;

            string display = candidate.Display.ToLowerInvariant();
            string host = candidate.Target.Host.ToLowerInvariant();
            string title = (candidate.Title ?? string.Empty).ToLowerInvariant();
            string candidateId = Guid.NewGuid().ToString("N");

            _suggestionTrainingIds[candidate.Display] = (groupId, candidateId);

            _ = SuggestionTrainingLogger.LogImpressionAsync(
                new SuggestionImpression
                {
                    GroupId = groupId,
                    CandidateId = candidateId,
                    Query = query,
                    Display = candidate.Display,
                    Uri = candidate.Target.AbsoluteUri,
                    BaseScore = (float)candidate.Score,
                    IsHistory = candidate.IsHistory ? 1f : 0f,
                    IsOpenTab = isOpenTab ? 1f : 0f,
                    DisplayLength = candidate.Display.Length,
                    QueryLength = normalizedQuery.Length,
                    ExactMatch = display == normalizedQuery ? 1f : 0f,
                    PrefixMatch = display.StartsWith(normalizedQuery, StringComparison.Ordinal) ? 1f : 0f,
                    HostPrefix = !string.IsNullOrEmpty(normalizedQuery) &&
                        host.StartsWith(normalizedQuery, StringComparison.Ordinal) ? 1f : 0f,
                    TitleContains = !string.IsNullOrEmpty(normalizedQuery) &&
                        title.Contains(normalizedQuery, StringComparison.Ordinal) ? 1f : 0f,
                    Position = position++,
                    Timestamp = DateTimeOffset.UtcNow
                });
        }
    }

    private async Task LoadAddressBarSuggestionFaviconsAsync(
        IEnumerable<AddressBarSuggestion> suggestions)
    {
        AddressBarSuggestion[] websiteSuggestions = suggestions
            .Where(s => (s.IsHistory || LooksLikeWebsiteSuggestion(s.Display)) &&
                IsHttpUri(s.Target))
            .ToArray();

        try
        {
            var timer = Stopwatch.StartNew();
            await Task.WhenAll(websiteSuggestions.Select(async suggestion =>
            {
                suggestion.Favicon = await GetFavoriteFavicon32Async(
                    suggestion.Target);
            }));
            TraceAutocompleteTiming("visible suggestions", "favicon loading", timer.ElapsedMilliseconds);
        }
        catch { }
    }

    private static bool LooksLikeWebsiteSuggestion(string display) =>
        TryCreateAddressUri(display, out Uri? uri) &&
        uri is not null &&
        IsHttpUri(uri);

    private void CancelSuggestionRequest()
    {
        ++_suggestionRequestVersion;
        _suggestionCancellation?.Cancel();
        _suggestionCancellation = null;
    }

    private void ClearSuggestionResults(AutoSuggestBox sender)
    {
        CancelSuggestionRequest();
        ClearSuggestions(sender);
        AddressBar.InlineSuggestion = string.Empty;
        _suggestionTargets.Clear();
        _suggestionTrainingIds.Clear();
    }

    private bool IsCurrentSuggestionRequest(
        AutoSuggestBox sender,
        string query,
        int requestVersion,
        CancellationTokenSource cancellation) =>
        AreSearchSuggestionsEnabled() &&
        requestVersion == _suggestionRequestVersion &&
        !cancellation.IsCancellationRequested &&
        string.Equals(
            sender.Text.Trim(),
            query,
            StringComparison.Ordinal);

    private static void ClearSuggestions(AutoSuggestBox sender)
    {
        if (sender.ItemsSource is not null)
            sender.ItemsSource = null;

        if (sender.IsSuggestionListOpen)
            sender.IsSuggestionListOpen = false;
    }

    private void ClearAddressBarForStartPage()
    {
        ++_addressBarFocusVersion;
        ++_addressBarSubmissionFocusVersion;
        CancelAddressBarBlur();

        _pendingAddressBarUri = null;
        _addressBarSubmitting = false;
        bool keepAddressBarFocus =
            IsAddressBarTextBoxFocused() &&
            _addressBarFocusTab is BrowserTab focusedTab &&
            ReferenceEquals(focusedTab, SelectedTab) &&
            focusedTab.AddressBarFocused;

        _addressBarFocused = keepAddressBarFocus;
        _addressBarAnimating = false;

        if (!keepAddressBarFocus)
            _addressBarFocusTab = null;

        ++_addressBarAnimationVersion;

        SetAddressBarTextWithoutSavingSelection(string.Empty);
        ResetAddressBarTextTranslation(keepAddressBarFocus);
    }

    private void ClearAddressBarEditingState(BrowserTab tab)
    {
        tab.AddressBarDraft = null;
        tab.AddressBarFocused = false;
        tab.AddressBarSelectionStart = 0;
        tab.AddressBarSelectionLength = 0;
        tab.AddressBarSelectionSaved = false;
        _addressBarFocusTab = null;
    }

    private void ResetAddressBarForNavigationFromInternalPage(
        BrowserTab tab,
        Uri target)
    {
        CancelAddressBarBlur();
        CancelSuggestionRequest();
        ClearSuggestions(AddressBar.InnerAutoSuggestBox);
        ResetSuggestionSelection();
        ClearAddressBarEditingState(tab);
        MoveFocusAwayFromAddressBar(tab);
        UpdateAddressBar(target, force: true);
        AnimateAddressBar(false);
    }

    private string GetSearchEngine() =>
        _settings.Values["SearchEngine"] as string
        ?? "Google";

    private Uri CreateSearchUri(string text) =>
        _searchSuggestionProvider.CreateSearchUri(text, GetSearchEngine());

    private Uri ResolveAddressOrSearchUri(string text) =>
        TryCreateAddressUri(text, out Uri? addressUri) && addressUri is not null
            ? addressUri
            : CreateSearchUri(text);

    private Uri ResolveAddressBarTarget(
        string text,
        AddressBarSuggestion? chosenSuggestion)
    {
        if (chosenSuggestion is not null)
            return chosenSuggestion.Target;

        if (_suggestionWasChosen && _selectedSuggestionTarget is Uri selectedTarget)
            return selectedTarget;

        if (TryCreateAddressUri(text, out Uri? addressUri) && addressUri is not null)
            return addressUri;

        if (_suggestionTargets.TryGetValue(text, out Uri? suggestedTarget) &&
            suggestedTarget is not null)
        {
            return suggestedTarget;
        }

        return CreateSearchUri(text);
    }

    private void AddressBar_SuggestionChosen(
        AutoCompleteTextBox control,
        AutoSuggestBoxSuggestionChosenEventArgs args)
    {
        if (args.SelectedItem is not AddressBarSuggestion suggestion)
            return;

        _selectedSuggestionTarget = suggestion.Target;
        _suggestionWasChosen = true;
    }

    private void AddressBar_QuerySubmitted(
        AutoCompleteTextBox control,
        AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        AutoSuggestBox sender = control.InnerAutoSuggestBox;

        if (args.ChosenSuggestion is AddressSuggestionHeader)
        {
            ClearSuggestions(sender);
            return;
        }

        AddressBarSuggestion? chosenSuggestion =
            args.ChosenSuggestion as AddressBarSuggestion;

        string text = args.QueryText.Trim();

        if (string.IsNullOrWhiteSpace(text) && chosenSuggestion is null)
        {
            ResetSuggestionSelection();
            ClearSuggestionResults(sender);
            return;
        }

        Uri target = ResolveAddressBarTarget(text, chosenSuggestion);

        if (chosenSuggestion is not null)
            LogSuggestionClick(chosenSuggestion);

        SubmitAddressBarTarget(target);
    }

    private void LogSuggestionClick(AddressBarSuggestion suggestion)
    {
        if (!_suggestionTrainingIds.TryGetValue(
                suggestion.Display,
                out var trainingId))
            return;

        _ = SuggestionTrainingLogger.LogClickAsync(
            new SuggestionClick
            {
                GroupId = trainingId.GroupId,
                CandidateId = trainingId.CandidateId,
                Timestamp = DateTimeOffset.UtcNow
            });
    }

    private void SubmitAddressBarText(string text)
    {
        text = text.Trim();

        if (text.Length == 0)
            return;

        SubmitAddressBarTarget(ResolveAddressOrSearchUri(text));
    }

    private void SubmitAddressBarTarget(Uri target)
    {
        ++_addressBarFocusVersion;
        ++_addressBarSubmissionFocusVersion;
        CancelAddressBarBlur();

        _addressBarSubmitting = true;
        ResetSuggestionSelection();

        WebView2? webViewToFocus = SelectedTab?.WebView;
        bool isInternalTarget = IsInternalPageUri(target);
        bool isOnInternalPage = SelectedTab is BrowserTab selectedTab &&
            ReferenceEquals(selectedTab.Content, selectedTab.HistoryPage);
        bool isOnCustomPage = SelectedTab is BrowserTab customPageTab &&
            customPageTab.Content is StartPage or SettingsPage;

        bool waitForSuggestionPopupClose =
            !isOnInternalPage &&
            !isInternalTarget &&
            webViewToFocus is not null &&
            _addressSuggestionPopup?.IsOpen == true;

        _pendingAddressBarFocusWebView =
            waitForSuggestionPopupClose ? webViewToFocus : null;

        ClearSuggestionResults(AddressBar.InnerAutoSuggestBox);

        if (SelectedTab is not BrowserTab tab)
        {
            _addressBarSubmitting = false;
            return;
        }

        ClearAddressBarEditingState(tab);

        if (tab.WebView is WebView2 webView &&
            !ReferenceEquals(tab.Content, tab.HistoryPage) &&
            !isInternalTarget)
        {
            UpdateAddressBar(target, force: true);
            _pendingAddressBarUri = target;

            Navigate(tab, target);

            if (!waitForSuggestionPopupClose)
                QueueAddressBarSubmissionFocus(webView);
        }
        else
        {
            Navigate(tab, target);

            if (isOnCustomPage &&
                !isInternalTarget &&
                tab.WebView is WebView2 replacementWebView)
            {
                QueueAddressBarSubmissionFocus(replacementWebView);
            }
            else
            {
                _addressBarSubmitting = false;
            }
        }
    }

    private void AddressBar_LosingFocus(
        UIElement sender,
        Microsoft.UI.Xaml.Input.LosingFocusEventArgs e)
    {
        _addressBarLosingFocusToTabView =
            e.NewFocusedElement is DependencyObject target &&
            IsWithinElementTree(target, MainTabView);

        if (_addressBarLosingFocusToTabView &&
            _addressBarFocusTab is BrowserTab tab &&
            ReferenceEquals(tab, SelectedTab))
        {
            SaveAddressBarSelection(tab);
        }
    }

    private static bool IsWithinElementTree(
        DependencyObject element,
        DependencyObject ancestor)
    {
        DependencyObject? current = element;

        while (current is not null)
        {
            if (ReferenceEquals(current, ancestor))
                return true;

            current = VisualTreeHelper.GetParent(current);
        }

        return false;
    }

    // use for every DELIBERATE programmatic focus of the address bar
    private void FocusAddressBarOnRequest()
    {
        _addressBarFocusRequested = true;

        try
        {
            AddressBar.Focus(FocusState.Programmatic);
        }
        finally
        {
            _addressBarFocusRequested = false;
        }
    }

    private void AddressBar_GettingFocus(
        UIElement sender,
        GettingFocusEventArgs e)
    {
        if (e.OldFocusedElement is DependencyObject old &&
            IsWithinElementTree(old, AddressBar))
            return;

        if (e.FocusState != FocusState.Programmatic)
            return;

        if (_addressBarFocusRequested)
            return;

        if (!e.TryCancel() &&
            SelectedTab is BrowserTab tab &&
            tab.ErrorPage is null &&
            ReferenceEquals(tab.Content, tab.WebView) &&
            tab.WebView is WebView2 wv)
        {
            e.TrySetNewFocusedElement(wv);
        }
    }

    private void AddressBar_GotFocus(object sender, RoutedEventArgs e)
    {
        if (_addressBarSubmitting)
            return;

        if (!_addressBarFocusRequested &&
            AddressBar.FocusState == FocusState.Programmatic &&
            SelectedTab is BrowserTab { AddressBarFocused: false } spuriousTab)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (ReferenceEquals(SelectedTab, spuriousTab) &&
                    !spuriousTab.AddressBarFocused)
                {
                    MoveFocusAwayFromAddressBar(spuriousTab);
                }
            });
            return;
        }

        _ = LoadFrequentlyVisitedAddressSuggestionsAsync();

        ++_addressBarFocusVersion;
        CancelAddressBarBlur();

        BrowserTab? focusedTab = SelectedTab;
        _addressBarFocusTab = focusedTab;

        if (focusedTab is not null)
            focusedTab.AddressBarFocused = true;

        if (focusedTab is BrowserTab tab &&
            tab.AddressBarDraft is string draft)
        {
            RestoreAddressBarDraft(tab, draft);
            return;
        }

        CancelSuggestionRequest();

        if (focusedTab is BrowserTab currentTab &&
            !ReferenceEquals(currentTab.Content, currentTab.HistoryPage) &&
            currentTab.WebView?.Source is Uri uri)
        {
            SetAddressBarTextWithoutSavingSelection(GetDisplayUri(uri));
        }

        FindAddressBarTextHost();

        if (focusedTab is BrowserTab selectedTab)
        {
            RestoreAddressBarSelection(
                selectedTab,
                0,
                _addressTextBox?.Text.Length ?? 0);
        }
        else
        {
            _addressTextBox?.SelectAll();
        }

        AnimateAddressBar(true);
    }

    private void RestoreAddressBarDraft(BrowserTab tab, string draft)
    {
        SetAddressBarTextWithoutSavingSelection(draft);

        ++_addressBarAnimationVersion;
        _addressBarFocused = true;
        _addressBarAnimating = false;

        FindAddressBarTextHost();
        ResetAddressBarTextTranslation(true);
        RestoreAddressBarSelection(tab, draft.Length, 0);
    }

    private async void AddressBar_LostFocus(object sender, RoutedEventArgs e)
    {
        bool losingFocusToTabView = _addressBarLosingFocusToTabView;
        _addressBarLosingFocusToTabView = false;

        BrowserTab? focusTab = _addressBarFocusTab;

        if (_addressBarSubmitting || _addressBarSuppressLostFocus)
            return;

        if (focusTab is null)
            return;

        if (!losingFocusToTabView)
            SaveAddressBarSelection(focusTab);

        int focusVersion = _addressBarFocusVersion;
        int selectionVersion = _addressBarTabSelectionVersion;

        CancelAddressBarBlur();

        var cancellation = new CancellationTokenSource();
        _addressBarBlurCancellation = cancellation;

        try
        {
            if (losingFocusToTabView)
                await Task.Delay(100, cancellation.Token);
            else
                await Task.Yield();

            if (!CanFinishAddressBarBlur(
                    focusTab,
                    focusVersion,
                    selectionVersion,
                    cancellation))
                return;

            ClearAddressBarEditingState(focusTab);

            CancelSuggestionRequest();
            ClearSuggestions(AddressBar.InnerAutoSuggestBox);

            if (focusTab.Content is StartPage)
            {
                ClearAddressBarForStartPage();
                return;
            }

            if (TryGetHistoryPageUri(focusTab, out Uri historyUri))
            {
                UpdateAddressBar(historyUri, force: true);
                AnimateAddressBar(false);
                return;
            }

            if (focusTab.WebView is WebView2 webView &&
                ReferenceEquals(SelectedWebView, webView))
            {
                if (_pendingAddressBarUri is not null)
                    UpdateAddressBar(_pendingAddressBarUri, force: true);
                else
                    UpdateAddressBar(webView, force: true);
            }

            AnimateAddressBar(false);
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (ReferenceEquals(_addressBarBlurCancellation, cancellation))
                _addressBarBlurCancellation = null;

            cancellation.Dispose();
        }
    }

    private bool CanFinishAddressBarBlur(
        BrowserTab focusTab,
        int focusVersion,
        int selectionVersion,
        CancellationTokenSource cancellation) =>
        !_suggestionWasChosen &&
        _selectedSuggestionTarget is null &&
        focusVersion == _addressBarFocusVersion &&
        selectionVersion == _addressBarTabSelectionVersion &&
        !cancellation.IsCancellationRequested &&
        !_addressBarSuppressLostFocus &&
        ReferenceEquals(focusTab, SelectedTab) &&
        ReferenceEquals(focusTab, _addressBarFocusTab) &&
        !_addressBarContextFlyoutOpen &&
        !IsAddressBarTextBoxFocused() &&
        (_addressBarSubmitting || !AddressBar.InnerAutoSuggestBox.IsSuggestionListOpen);

    private void SetAddressBarTextWithoutSavingSelection(string text)
    {
        BeginAddressBarProgrammaticUpdate();
        AddressBar.Text = text;
    }

    private void BeginAddressBarProgrammaticUpdate()
    {
        _addressBarProgrammaticTextUpdates++;

        if (!AddressBar.DispatcherQueue.TryEnqueue(() =>
                _addressBarProgrammaticTextUpdates--))
        {
            _addressBarProgrammaticTextUpdates--;
        }
    }

    private string GetAddressBarFocusedText(BrowserTab tab)
    {
        if (tab.AddressBarDraft is string draft)
            return draft;

        if (tab.Content is StartPage)
            return string.Empty;

        if (TryGetHistoryPageUri(tab, out Uri historyUri))
        {
            return IsSettingsPageUri(historyUri)
                ? string.Empty
                : GetDisplayUri(historyUri);
        }

        if (tab.WebView?.Source is Uri uri)
            return GetDisplayUri(uri);

        return AddressBar.Text;
    }

    private void AddressBarTextBox_SelectionChanged(
        object sender,
        RoutedEventArgs e)
    {
        if (sender is not TextBox textBox ||
            _addressBarProgrammaticTextUpdates > 0 ||
            textBox.FocusState == FocusState.Unfocused ||
            _addressBarFocusTab is not BrowserTab tab ||
            !ReferenceEquals(tab, SelectedTab))
            return;

        SaveAddressBarSelection(tab);
    }

    private void SaveAddressBarSelection(BrowserTab tab)
    {
        FindAddressBarTextHost();

        if (_addressTextBox is null)
            return;

        var (selectionStart, selectionLength) = NormalizeSelection(
            _addressTextBox.Text.Length,
            _addressTextBox.SelectionStart,
            _addressTextBox.SelectionLength);

        tab.AddressBarSelectionStart = selectionStart;
        tab.AddressBarSelectionLength = selectionLength;
        tab.AddressBarSelectionSaved = true;
    }

    private static (int Start, int Length) NormalizeSelection(
        int textLength,
        int start,
        int length)
    {
        int clampedStart = Math.Clamp(start, 0, textLength);
        return (clampedStart, Math.Clamp(length, 0, textLength - clampedStart));
    }

    private void QueueAddressBarSelectionSave(BrowserTab tab, string textAtInput)
    {
        AddressBar.DispatcherQueue.TryEnqueue(
            Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
            () =>
            {
                if (ReferenceEquals(SelectedTab, tab) &&
                    ReferenceEquals(_addressBarFocusTab, tab) &&
                    string.Equals(AddressBar.Text, textAtInput, StringComparison.Ordinal) &&
                    IsAddressBarTextBoxFocused())
                {
                    SaveAddressBarSelection(tab);
                }
            });
    }

    private (int Start, int Length)? CaptureAddressBarSelection()
    {
        FindAddressBarTextHost();

        if (_addressTextBox is null ||
            _addressTextBox.FocusState == FocusState.Unfocused)
        {
            return null;
        }

        return (_addressTextBox.SelectionStart, _addressTextBox.SelectionLength);
    }

    private void RestoreAddressBarSelectionAfterSuggestionUpdate(
        AutoSuggestBox sender,
        string textAtUpdate,
        (int Start, int Length)? selection,
        string query,
        int requestVersion,
        CancellationTokenSource cancellation)
    {
        if (selection is not { } savedSelection)
            return;

        sender.DispatcherQueue.TryEnqueue(
            Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
            () =>
            {
                if (!IsCurrentSuggestionRequest(
                        sender,
                        query,
                        requestVersion,
                        cancellation) ||
                    !string.Equals(
                        sender.Text,
                        textAtUpdate,
                        StringComparison.Ordinal) ||
                    _addressTextBox is null ||
                    _addressTextBox.FocusState == FocusState.Unfocused)
                    return;

                var (start, length) = NormalizeSelection(
                    _addressTextBox.Text.Length,
                    savedSelection.Start,
                    savedSelection.Length);

                _addressTextBox.Select(start, length);

                if (SelectedTab is BrowserTab tab &&
                    ReferenceEquals(_addressBarFocusTab, tab))
                {
                    SaveAddressBarSelection(tab);
                }
            });
    }

    private bool IsAddressBarTextBoxFocused()
    {
        FindAddressBarTextHost();

        return _addressTextBox is not null &&
            _addressTextBox.FocusState != FocusState.Unfocused;
    }

    private void RestoreAddressBarSelection(
        BrowserTab tab,
        int defaultStart,
        int defaultLength)
    {
        FindAddressBarTextHost();

        if (_addressTextBox is null)
            return;

        int textLength = _addressTextBox.Text.Length;
        var (start, length) = tab.AddressBarSelectionSaved
            ? NormalizeSelection(
                textLength,
                tab.AddressBarSelectionStart,
                tab.AddressBarSelectionLength)
            : NormalizeSelection(
                textLength,
                defaultStart,
                defaultLength);

        _addressTextBox.Select(start, length);
        SaveAddressBarSelection(tab);
    }

    private void FindAddressBarTextHost()
    {
        if (_addressTextBox is null)
        {
            _addressTextBox = AddressBar.FindDescendant<TextBox>();

            if (_addressTextBox is null)
                return;

            InitializeAddressTextBox(_addressTextBox);
        }

        if (_addressTextHost is not null)
            return;

        _addressTextHost = _addressTextBox.FindDescendant<ScrollViewer>();

        if (_addressTextHost is null)
            return;

        InitializeAddressTextHost(_addressTextBox, _addressTextHost);
    }

    private void InitializeAddressTextBox(TextBox textBox)
    {
        textBox.SelectionChanged += AddressBarTextBox_SelectionChanged;

        if (textBox.ContextFlyout is not { } contextFlyout)
            return;

        contextFlyout.Opening += (_, _) => _addressBarContextFlyoutOpen = true;
        contextFlyout.Closed += (_, _) => _addressBarContextFlyoutOpen = false;
    }

    private void InitializeAddressTextHost(TextBox textBox, ScrollViewer host)
    {
        textBox.ContextFlyout = CreateAddressBarContextMenu(textBox);

        ElementCompositionPreview.SetIsTranslationEnabled(host, true);
        host.IsHitTestVisible = false;
        host.SizeChanged += (_, _) => UpdateUnfocusedTranslation();
        textBox.TextChanged += (_, _) => UpdateUnfocusedTranslation();
        textBox.KeyDown += AddressBarTextBox_KeyDown;
    }

    private MenuFlyout CreateAddressBarContextMenu(TextBox textBox)
    {
        var menu = new MenuFlyout();

        var cutItem = Helpers.CreateContextMenuItem(
            LocalizerExtensions.GetLocalizedString("Cut"),
            "\uE8C6",
            (_, _) => textBox.CutSelectionToClipboard(),
            "Ctrl+X");

        var copyItem = Helpers.CreateContextMenuItem(
            LocalizerExtensions.GetLocalizedString("Copy"),
            "\uE8C8",
            (_, _) => textBox.CopySelectionToClipboard(),
            "Ctrl+C");

        var pasteItem = Helpers.CreateContextMenuItem(
            LocalizerExtensions.GetLocalizedString("Paste"),
            "\uE77F",
            (_, _) =>
            {
                textBox.PasteFromClipboard();

                if (SelectedTab is not BrowserTab tab)
                    return;

                tab.AddressBarDraft = textBox.Text;
                tab.AddressBarFocused = true;
                _addressBarFocusTab = tab;

                SaveAddressBarSelection(tab);
                FocusAddressBarOnRequest();
            },
            "Ctrl+V");

        string? pasteAndGoText = null;

        var pasteAndGoItem = Helpers.CreateContextMenuItem(
            string.Format(
                LocalizerExtensions.GetLocalizedString("PasteAndGo"),
                string.Empty),
            (string)Application.Current.Resources["PasteAndGo"],
            (_, _) =>
            {
                if (pasteAndGoText is { Length: > 0 } text)
                    SubmitAddressBarText(text);
            });

        var selectAllItem = Helpers.CreateContextMenuItem(
            LocalizerExtensions.GetLocalizedString("SelectAll"),
            "",
            (_, _) => textBox.SelectAll(),
            "Ctrl+A");

        menu.Items.Add(cutItem);
        menu.Items.Add(copyItem);
        menu.Items.Add(pasteItem);
        menu.Items.Add(pasteAndGoItem);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(selectAllItem);

        menu.Opening += async (_, _) =>
        {
            cutItem.Text = LocalizerExtensions.GetLocalizedString("Cut");
            copyItem.Text = LocalizerExtensions.GetLocalizedString("Copy");
            pasteItem.Text = LocalizerExtensions.GetLocalizedString("Paste");
            selectAllItem.Text = LocalizerExtensions.GetLocalizedString("SelectAll");

            cutItem.IsEnabled = textBox.SelectionLength > 0;
            copyItem.IsEnabled = textBox.SelectionLength > 0;
            selectAllItem.IsEnabled = textBox.Text.Length > 0;

            pasteAndGoText = null;
            pasteAndGoItem.IsEnabled = false;
            _addressBarContextFlyoutOpen = true;

            try
            {
                var clipboard = Clipboard.GetContent();
                string clipboardText = clipboard.Contains(StandardDataFormats.Text)
                    ? GetFirstLine(await clipboard.GetTextAsync())
                    : string.Empty;
                bool isUrl = TryCreateAddressUri(clipboardText, out _);

                pasteAndGoText = clipboardText.Length > 0
                    ? clipboardText
                    : null;

                pasteAndGoItem.IsEnabled = pasteAndGoText is not null;
                pasteAndGoItem.Text = string.Format(
                    LocalizerExtensions.GetLocalizedString(
                        isUrl ? "PasteAndGo" : "PasteAndSearch"),
                    TruncateWithEllipsis(
                        isUrl
                            ? Helpers.ShortenUrl(clipboardText)
                            : clipboardText,
                        MaxPasteAndGoLabelLength));
            }
            catch
            {
                pasteAndGoItem.Text = string.Format(
                    LocalizerExtensions.GetLocalizedString("PasteAndSearch"),
                    string.Empty);
            }
        };

        menu.Closed += (_, _) => _addressBarContextFlyoutOpen = false;

        return menu;
    }

    public void ApplyAddressBarAlignment()
    {
        FindAddressBarTextHost();

        if (_addressTextBox is null)
            return;

        ApplyAddressBarTextDirection();
        UpdateAddressBarTextPadding();

        if (_addressTextHost is null)
            return;

        if (IsAddressBarCenterAligned())
        {
            UpdateUnfocusedTranslation();
            return;
        }

        ++_addressBarAnimationVersion;
        _addressBarAnimating = false;
        ResetAddressBarTextTranslation(_addressBarFocused);
    }

    private void ApplyAddressBarTextDirection()
    {
        FlowDirection direction = RootGrid.FlowDirection;

        if (_addressTextBox is not null)
        {
            _addressTextBox.FlowDirection = direction;
            _addressTextBox.TextAlignment = TextAlignment.Left;
            _addressTextBox.HorizontalTextAlignment = TextAlignment.Left;
        }

        if (_addressTextHost is not null)
            _addressTextHost.FlowDirection = direction;
    }

    private void ResetAddressBarTextTranslation(bool isHitTestVisible)
    {
        if (_addressTextHost is null)
            return;

        var visual = ElementCompositionPreview.GetElementVisual(_addressTextHost);
        visual.StopAnimation("Translation");
        SetAddressBarTranslation(visual, 0);

        _addressTextHost.ChangeView(0, null, null, true);
        _addressTextHost.IsHitTestVisible = isHitTestVisible;
    }

    private static void SetAddressBarTranslation(Visual visual, float x) =>
        visual.Properties.InsertVector3("Translation", new Vector3(x, 0, 0));

    private bool IsAddressBarCenterAligned() =>
        string.Equals(
            _settings.Values["AddressBarAlignment"] as string ?? "Center",
            "Center",
            StringComparison.OrdinalIgnoreCase);

    private void AddressBarTextBox_KeyDown(
        object sender,
        KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            HandleAddressBarEscape();
            return;
        }

        if (e.Key == VirtualKey.Space &&
            _selectedSuggestionTarget is Uri target &&
            SelectedTab is BrowserTab tab)
        {
            e.Handled = true;
            SubmitSelectedSuggestion(tab, target);
        }
    }

    private void HandleAddressBarEscape()
    {
        ClearSuggestionResults(AddressBar.InnerAutoSuggestBox);
        ResetSuggestionSelection();

        if (SelectedTab is BrowserTab escapeTab)
        {
            escapeTab.AddressBarDraft = null;
            escapeTab.AddressBarFocused = true;
            escapeTab.AddressBarSelectionStart = 0;
            escapeTab.AddressBarSelectionLength = 0;
            escapeTab.AddressBarSelectionSaved = false;
            _addressBarFocusTab = escapeTab;

            SetAddressBarTextForTab(escapeTab);
        }

        FindAddressBarTextHost();
        _addressTextBox?.SelectAll();

        if (SelectedTab is BrowserTab selectedTab)
        {
            selectedTab.AddressBarFocused = true;
            _addressBarFocusTab = selectedTab;
            SaveAddressBarSelection(selectedTab);
        }
    }

    private void SetAddressBarTextForTab(BrowserTab tab)
    {
        if (tab.Content is StartPage)
            ClearAddressBarForStartPage();
        else if (TryGetHistoryPageUri(tab, out Uri historyUri))
            SetAddressBarTextWithoutSavingSelection(GetDisplayUri(historyUri));
        else if (tab.WebView?.Source is Uri uri)
            SetAddressBarTextWithoutSavingSelection(GetDisplayUri(uri));
        else
            SetAddressBarTextWithoutSavingSelection(string.Empty);
    }

    private void SubmitSelectedSuggestion(BrowserTab tab, Uri target)
    {
        ResetSuggestionSelection();
        ClearSuggestionResults(AddressBar.InnerAutoSuggestBox);
        ClearAddressBarEditingState(tab);
        Navigate(tab, target);
    }

    private void AnimateAddressBar(bool focused)
    {
        FindAddressBarTextHost();

        if (_addressTextBox is null || _addressTextHost is null)
            return;

        if (!IsAddressBarCenterAligned())
        {
            _addressBarFocused = focused;
            ++_addressBarAnimationVersion;
            _addressBarAnimating = false;
            ResetAddressBarTextTranslation(focused);
            return;
        }

        if (string.IsNullOrEmpty(_addressTextBox.Text))
        {
            _addressBarFocused = focused;
            UpdateUnfocusedTranslation();
            return;
        }

        if (_addressBarFocused == focused)
            return;

        _addressBarFocused = focused;
        _addressBarAnimating = true;

        _addressTextHost.IsHitTestVisible = focused;

        var visual = ElementCompositionPreview.GetElementVisual(
            _addressTextHost);
        var compositor = visual.Compositor;
        int version = ++_addressBarAnimationVersion;

        AddressBar.UpdateLayout();
        _addressTextBox.UpdateLayout();
        _addressTextHost.UpdateLayout();

        double available =
            _addressTextBox.ActualWidth
            - _addressTextBox.Padding.Left
            - _addressTextBox.Padding.Right;

        double textWidth = MeasureAddressTextWidth();

        if (available <= 0 || textWidth >= available - 8)
        {
            ResetAddressBarTextTranslation(focused);
            _addressBarAnimating = false;
            return;
        }

        float center = CalculateAddressBarCenterTranslation();
        float startX = focused ? center : 0;
        float targetX = focused ? 0 : center;

        visual.StopAnimation("Translation");
        SetAddressBarTranslation(visual, startX);

        var animation = compositor.CreateVector3KeyFrameAnimation();
        animation.Target = "Translation";
        animation.InsertKeyFrame(
            1f,
            new Vector3(targetX, 0, 0),
            CompositionEasingFunction.CreateExponentialEasingFunction(
                compositor,
                CompositionEasingFunctionMode.Out,
                7f));
        animation.Duration = TimeSpan.FromMilliseconds(350);

        var batch = compositor.CreateScopedBatch(
            CompositionBatchTypes.Animation);

        visual.StartAnimation("Translation", animation);

        batch.Completed += (_, _) =>
        {
            if (version != _addressBarAnimationVersion)
                return;

            SetAddressBarTranslation(visual, targetX);

            _addressTextHost.IsHitTestVisible = focused;
            _addressBarAnimating = false;

            if (!focused)
            {
                _addressTextHost.ChangeView(0, null, null, true);
                UpdateUnfocusedTranslation();
            }
        };

        batch.End();
    }

    private void UpdateUnfocusedTranslation()
    {
        if (_addressTextHost is null || _addressTextBox is null)
            return;

        var visual = ElementCompositionPreview.GetElementVisual(
            _addressTextHost);

        if (string.IsNullOrEmpty(_addressTextBox.Text))
        {
            ++_addressBarAnimationVersion;
            ResetAddressBarTextTranslation(_addressBarFocused);
            _addressBarAnimating = false;
            return;
        }

        if (_addressBarFocused || _addressBarAnimating)
            return;

        if (!IsAddressBarCenterAligned())
        {
            ResetAddressBarTextTranslation(false);
            return;
        }

        visual.StopAnimation("Translation");
        SetAddressBarTranslation(visual, CalculateAddressBarCenterTranslation());

        _addressTextHost.IsHitTestVisible = false;
    }

    private float CalculateAddressBarCenterTranslation() =>
        (float)CalculateCenterOffset();

    private double CalculateCenterOffset()
    {
        if (_addressTextBox is null)
            return 0;

        double textWidth = MeasureAddressTextWidth();
        double centeredTextX =
            (_addressTextBox.ActualWidth - textWidth) / 2;

        return centeredTextX - _addressTextBox.Padding.Left;
    }

    private double MeasureAddressTextWidth()
    {
        if (_addressTextBox is null || string.IsNullOrEmpty(_addressTextBox.Text))
            return 0;

        var measurer = new TextBlock
        {
            Text = _addressTextBox.Text,
            FontFamily = _addressTextBox.FontFamily,
            FontSize = _addressTextBox.FontSize,
            FontWeight = _addressTextBox.FontWeight,
            FontStyle = _addressTextBox.FontStyle,
            CharacterSpacing = _addressTextBox.CharacterSpacing,
            TextWrapping = TextWrapping.NoWrap
        };

        measurer.Measure(new Size(
            double.PositiveInfinity,
            double.PositiveInfinity));

        return measurer.DesiredSize.Width;
    }

    private static bool TryGetHistoryPageUri(BrowserTab tab, out Uri uri)
    {
        if (ReferenceEquals(tab.Content, tab.HistoryPage) &&
            tab.HistoryPageUri is string internalUri &&
            Uri.TryCreate(internalUri, UriKind.Absolute, out Uri? parsedUri) &&
            parsedUri is not null)
        {
            uri = parsedUri;
            return true;
        }

        uri = null!;
        return false;
    }

    private static bool IsSettingsPageUri(Uri uri) =>
        string.Equals(
            uri.Scheme,
            "fluentbrowser",
            StringComparison.OrdinalIgnoreCase) &&
        string.Equals(
            uri.Host,
            "settings",
            StringComparison.OrdinalIgnoreCase);

    private bool IsSelectedTabAddressBarEditing =>
        SelectedTab is BrowserTab { AddressBarFocused: true, AddressBarDraft: not null };

    private void UpdateAddressBar(WebView2 webView, bool force = false)
    {
        if (IsSelectedTabAddressBarEditing)
            return;

        if (SelectedTab?.Content is StartPage)
        {
            ClearAddressBarForStartPage();
            return;
        }

        if (SelectedTab is BrowserTab tab &&
            TryGetHistoryPageUri(tab, out Uri historyUri))
        {
            UpdateAddressBar(historyUri, force);
            return;
        }

        if (webView.Source is Uri uri)
            UpdateAddressBar(uri, force);
    }

    private void UpdateAddressBar(Uri uri, bool force = false)
    {
        if (IsSelectedTabAddressBarEditing)
            return;

        if (SelectedTab is BrowserTab historyTab &&
            TryGetHistoryPageUri(historyTab, out Uri historyUri) &&
            IsSettingsPageUri(historyUri))
        {
            _pendingAddressBarUri = null;
            SetAddressBarTextWithoutSavingSelection(string.Empty);
            return;
        }

        bool addressBarFocused =
            SelectedTab is BrowserTab selectedTab &&
            selectedTab.AddressBarFocused &&
            ReferenceEquals(_addressBarFocusTab, selectedTab) &&
            _addressTextBox?.FocusState != FocusState.Unfocused;

        if (!force && addressBarFocused)
            return;

        if (force || _pendingAddressBarUri is not null)
            _pendingAddressBarUri = null;

        SetAddressBarTextWithoutSavingSelection(
            addressBarFocused
                ? GetDisplayUri(uri)
                : GetAddressName(uri));
    }

    private static string GetDisplayUri(Uri uri) =>
        uri.GetComponents(
            UriComponents.AbsoluteUri,
            UriFormat.SafeUnescaped);

    private string GetAddressName(Uri uri)
    {
        bool fullWebAddress =
            _settings.Values["FullWebAddress"] as bool? ?? false;

        if (fullWebAddress || !IsHttpUri(uri))
            return GetDisplayUri(uri);

        string host = uri.Host;

        return host.StartsWith(
                "www.",
                StringComparison.OrdinalIgnoreCase)
            ? host[4..]
            : host;
    }

    private const int MaxPasteAndGoLabelLength = 50;

    private static string GetFirstLine(string text)
    {
        text = text.Trim();

        int lineEnd = text.IndexOfAny(new[] { '\r', '\n' });

        return lineEnd < 0
            ? text
            : text[..lineEnd].TrimEnd();
    }

    private static string TruncateWithEllipsis(string text, int maxLength)
    {
        if (text.Length <= maxLength)
            return text;

        int length = maxLength;

        // let's not cut a surrogate pair in half...
        if (char.IsHighSurrogate(text[length - 1]))
            length--;

        return text[..length] + "...";
    }

    private static bool IsHttpUri(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttp ||
        uri.Scheme == Uri.UriSchemeHttps;

    private static bool IsSupportedAddressUri(Uri uri) =>
        uri.IsAbsoluteUri;

    private static bool TryCreateAddressUri(string text, out Uri? uri)
    {
        uri = null;

        if (string.IsNullOrWhiteSpace(text))
            return false;

        text = text.Trim();

        if (Uri.TryCreate(text, UriKind.Absolute, out Uri? absolute) &&
            absolute is not null &&
            IsSupportedAddressUri(absolute))
        {
            uri = absolute;
            return true;
        }

        int separator = text.IndexOfAny(new[] { '/', '\\' });

        string hostPart = separator >= 0
            ? text[..separator]
            : text;

        if (string.IsNullOrWhiteSpace(hostPart) ||
            hostPart.Contains(' ') ||
            !hostPart.Contains('.'))
        {
            return false;
        }

        if (!Uri.TryCreate(
                $"https://{text}",
                UriKind.Absolute,
                out Uri? domainUri) ||
            domainUri is null ||
            !IsHttpUri(domainUri) ||
            string.IsNullOrWhiteSpace(domainUri.Host))
        {
            return false;
        }

        uri = domainUri;
        return true;
    }

    private void SetAddressBarTrailingButtonVisible(Button button, bool visible)
    {
        var items = AddressBarTrailingButtons.Items;
        bool inList = items.Contains(button);

        if (visible)
        {
            if (inList)
                return;

            int refreshIndex = items.IndexOf(RefreshButton);
            if (refreshIndex >= 0)
                items.Insert(refreshIndex, button);
            else
                items.Add(button);
        }
        else if (inList)
        {
            items.Remove(button);
        }

        UpdateAddressBarTextPadding();
    }

    private void UpdateAddressBarTextPadding()
    {
        if (_addressTextBox is null)
            return;

        Thickness padding = _addressTextBoxBasePadding;
        double trailingPadding =
            (AddressBarTrailingButtons.Items.Count + 1) * 32;

        _addressTextBox.Padding = new Thickness(
            padding.Left,
            padding.Top,
            trailingPadding,
            padding.Bottom);
    }
}
