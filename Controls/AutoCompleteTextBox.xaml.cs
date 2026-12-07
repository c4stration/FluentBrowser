using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Windows.Foundation;
using Windows.System;

namespace FluentBrowser.Controls;

public sealed partial class AutoCompleteTextBox : UserControl
{
    private const string ContentElementControlName = "ContentElement";

    private static readonly List<string> EmptyMatches = new();

    public static readonly DependencyProperty TextProperty =
        DependencyProperty.Register(
            nameof(Text),
            typeof(string),
            typeof(AutoCompleteTextBox),
            new PropertyMetadata(string.Empty, OnTextChanged));

    public static readonly DependencyProperty SuggestionsSourceProperty =
        DependencyProperty.Register(
            nameof(SuggestionsSource),
            typeof(IEnumerable<string>),
            typeof(AutoCompleteTextBox),
            new PropertyMetadata(null, OnSuggestionsSourceChanged));

    public static readonly DependencyProperty InlineSuggestionProperty =
        DependencyProperty.Register(
            nameof(InlineSuggestion),
            typeof(string),
            typeof(AutoCompleteTextBox),
            new PropertyMetadata(string.Empty, (d, _) =>
                ((AutoCompleteTextBox)d).UpdateInlineSuggestion()));

    public static readonly DependencyProperty IsSuggestionCaseSensitiveProperty =
        DependencyProperty.Register(
            nameof(IsSuggestionCaseSensitive),
            typeof(bool),
            typeof(AutoCompleteTextBox),
            new PropertyMetadata(false, OnFilteringPropertyChanged));

    public static readonly DependencyProperty MaxSuggestionCountProperty =
        DependencyProperty.Register(
            nameof(MaxSuggestionCount),
            typeof(int),
            typeof(AutoCompleteTextBox),
            new PropertyMetadata(8, OnFilteringPropertyChanged));

    public static readonly DependencyProperty ShowSourceSuggestionsInDropdownProperty =
        DependencyProperty.Register(
            nameof(ShowSourceSuggestionsInDropdown),
            typeof(bool),
            typeof(AutoCompleteTextBox),
            new PropertyMetadata(true, OnSourceDropdownBehaviorChanged));

    public static readonly DependencyProperty PlaceholderTextProperty =
        DependencyProperty.Register(
            nameof(PlaceholderText),
            typeof(string),
            typeof(AutoCompleteTextBox),
            new PropertyMetadata(string.Empty, OnPlaceholderTextChanged));

    public static readonly DependencyProperty TextBoxStyleProperty =
        DependencyProperty.Register(
            nameof(TextBoxStyle),
            typeof(Style),
            typeof(AutoCompleteTextBox),
            new PropertyMetadata(null, (d, e) =>
                ((AutoCompleteTextBox)d).PART_AutoSuggestBox.TextBoxStyle = e.NewValue as Style));

    public static readonly DependencyProperty ItemTemplateProperty =
        DependencyProperty.Register(
            nameof(ItemTemplate),
            typeof(DataTemplate),
            typeof(AutoCompleteTextBox),
            new PropertyMetadata(null, (d, e) =>
                ((AutoCompleteTextBox)d).PART_AutoSuggestBox.ItemTemplate = e.NewValue as DataTemplate));

    public static readonly DependencyProperty SuggestionForegroundProperty =
        DependencyProperty.Register(
            nameof(SuggestionForeground),
            typeof(Brush),
            typeof(AutoCompleteTextBox),
            new PropertyMetadata(null, (d, e) =>
            {
                if (d is AutoCompleteTextBox control)
                    control.UpdateSuggestionForeground();
            }));

    public static readonly DependencyProperty SuggestionPrefixProperty =
        DependencyProperty.Register(
            nameof(SuggestionPrefix),
            typeof(string),
            typeof(AutoCompleteTextBox),
            new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty SuggestionSuffixProperty =
        DependencyProperty.Register(
            nameof(SuggestionSuffix),
            typeof(string),
            typeof(AutoCompleteTextBox),
            new PropertyMetadata(string.Empty));

    private INotifyCollectionChanged? _observableSuggestionsSource;
    private bool _isUpdatingText;

    private readonly TextBlock _suggestionText = new();
    private readonly Run _typedRun;
    private readonly Run _suggestionRun = new();
    private TextBox? _innerTextBox;
    private ScrollViewer? _innerContentElement;
    private bool _isGhostInitialized;
    private string _currentSuggestion = string.Empty;
    private string _shownTyped = string.Empty;
    private string _shownRest = string.Empty;

    private bool _isTextEditPending;
    private bool _isNavigatingSuggestions;

    private readonly Microsoft.UI.Dispatching.DispatcherQueueHandler _runInlineUpdate;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueHandler _flushRefresh;
    private bool _inlineUpdateQueued;
    private int _refreshQueued;

    private bool _cacheValid;
    private string _cacheQuery = string.Empty;
    private List<string> _cacheMatches = EmptyMatches;
    private bool _cacheComplete;

    private List<string>? _shownMatches;

    public AutoCompleteTextBox()
    {
        InitializeComponent();

        _suggestionText.Style =
            (Style)Resources["InlineSuggestionTextStyle"];

        _typedRun = new Run
        {
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.Transparent)
        };
        _runInlineUpdate = RunQueuedInlineUpdate;
        _flushRefresh = FlushQueuedRefresh;

        PART_AutoSuggestBox.TextChanged += InnerAutoSuggestBox_TextChanged;
        PART_AutoSuggestBox.SuggestionChosen += InnerAutoSuggestBox_SuggestionChosen;
        PART_AutoSuggestBox.QuerySubmitted += InnerAutoSuggestBox_QuerySubmitted;

        Loaded += (_, _) => TryInitializeInlineSuggestion();
    }

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public IEnumerable<string>? SuggestionsSource
    {
        get => (IEnumerable<string>?)GetValue(SuggestionsSourceProperty);
        set => SetValue(SuggestionsSourceProperty, value);
    }

    /// <summary>
    /// Gets or sets the host-selected inline completion. When source suggestions
    /// are not shown in the dropdown, this is the sole source of ghost text.
    /// </summary>
    public string InlineSuggestion
    {
        get => (string)GetValue(InlineSuggestionProperty);
        set => SetValue(InlineSuggestionProperty, value);
    }

    public bool IsSuggestionCaseSensitive
    {
        get => (bool)GetValue(IsSuggestionCaseSensitiveProperty);
        set => SetValue(IsSuggestionCaseSensitiveProperty, value);
    }

    public int MaxSuggestionCount
    {
        get => (int)GetValue(MaxSuggestionCountProperty);
        set => SetValue(MaxSuggestionCountProperty, value);
    }

    /// <summary>
    /// Gets or sets whether <see cref="SuggestionsSource"/> supplies dropdown
    /// items as well as inline completions. Set this to <see langword="false"/>
    /// when the host supplies its own asynchronous dropdown results.
    /// </summary>
    public bool ShowSourceSuggestionsInDropdown
    {
        get => (bool)GetValue(ShowSourceSuggestionsInDropdownProperty);
        set => SetValue(ShowSourceSuggestionsInDropdownProperty, value);
    }

    public string PlaceholderText
    {
        get => (string)GetValue(PlaceholderTextProperty);
        set => SetValue(PlaceholderTextProperty, value);
    }

    public Style? TextBoxStyle
    {
        get => (Style?)GetValue(TextBoxStyleProperty);
        set => SetValue(TextBoxStyleProperty, value);
    }

    public DataTemplate? ItemTemplate
    {
        get => (DataTemplate?)GetValue(ItemTemplateProperty);
        set => SetValue(ItemTemplateProperty, value);
    }

    public Brush? SuggestionForeground
    {
        get => (Brush?)GetValue(SuggestionForegroundProperty);
        set => SetValue(SuggestionForegroundProperty, value);
    }

    public string SuggestionPrefix
    {
        get => (string)GetValue(SuggestionPrefixProperty);
        set => SetValue(SuggestionPrefixProperty, value);
    }

    public string SuggestionSuffix
    {
        get => (string)GetValue(SuggestionSuffixProperty);
        set => SetValue(SuggestionSuffixProperty, value);
    }

    public AutoSuggestBox InnerAutoSuggestBox => PART_AutoSuggestBox;

    public event TypedEventHandler<AutoCompleteTextBox, AutoSuggestBoxTextChangedEventArgs>? TextChanged;

    public event TypedEventHandler<AutoCompleteTextBox, AutoSuggestBoxSuggestionChosenEventArgs>? SuggestionChosen;

    public event TypedEventHandler<AutoCompleteTextBox, AutoSuggestBoxQuerySubmittedEventArgs>? QuerySubmitted;

    public void RefreshSuggestions()
    {
        if (!DispatcherQueue.HasThreadAccess)
        {
            DispatcherQueue.TryEnqueue(RefreshSuggestions);
            return;
        }

        InvalidateCache();
        RefreshSuggestionsCore(updateInlineSuggestion: true);
    }

    private void RefreshSuggestionsCore(bool updateInlineSuggestion)
    {
        string query = Text ?? string.Empty;

        if (SuggestionsSource is null || !ShowSourceSuggestionsInDropdown)
        {
            if (_shownMatches is not null)
                ClearSuggestions();
        }
        else if (query.Length == 0 || MaxSuggestionCount <= 0)
        {
            ClearSuggestions();
        }
        else
        {
            List<string> matches = GetMatches(query);

            if (matches.Count > 0)
            {
                if (!ReferenceEquals(matches, _shownMatches))
                {
                    PART_AutoSuggestBox.ItemsSource = matches;
                    _shownMatches = matches;
                }

                bool shouldOpen = PART_AutoSuggestBox.FocusState != FocusState.Unfocused;

                if (PART_AutoSuggestBox.IsSuggestionListOpen != shouldOpen)
                    PART_AutoSuggestBox.IsSuggestionListOpen = shouldOpen;
            }
            else
            {
                ClearSuggestions();
            }
        }

        if (updateInlineSuggestion)
            UpdateInlineSuggestion();
    }

    public bool FocusTextBox(FocusState focusState = FocusState.Programmatic) =>
        PART_AutoSuggestBox.Focus(focusState);


    private void InvalidateCache()
    {
        _cacheValid = false;
        _cacheQuery = string.Empty;
        _cacheMatches = EmptyMatches;
        _cacheComplete = false;
    }

    private List<string> GetMatches(string query)
    {
        if (query.Length == 0 || SuggestionsSource is null)
            return EmptyMatches;

        if (_cacheValid && string.Equals(query, _cacheQuery, StringComparison.Ordinal))
            return _cacheMatches;

        int limit = Math.Max(MaxSuggestionCount, 1);

        StringComparison comparison = IsSuggestionCaseSensitive
            ? StringComparison.Ordinal
            : StringComparison.OrdinalIgnoreCase;

        IEnumerable<string?> pool = SuggestionsSource;

        if (_cacheValid &&
            _cacheComplete &&
            _cacheQuery.Length > 0 &&
            query.StartsWith(_cacheQuery, comparison))
        {
            pool = _cacheMatches;
        }

        var matches = new List<string>(Math.Min(limit, 16));

        foreach (string? suggestion in pool)
        {
            if (string.IsNullOrWhiteSpace(suggestion) ||
                !suggestion.StartsWith(query, comparison) ||
                string.Equals(suggestion, query, comparison))
            {
                continue;
            }

            matches.Add(suggestion);

            if (matches.Count >= limit)
                break;
        }

        _cacheQuery = query;
        _cacheMatches = matches;
        _cacheComplete = matches.Count < limit;
        _cacheValid = true;

        return matches;
    }

    private static void OnTextChanged(
        DependencyObject sender,
        DependencyPropertyChangedEventArgs args)
    {
        var control = (AutoCompleteTextBox)sender;

        if (control._isUpdatingText)
            return;

        control._isNavigatingSuggestions = false;

        string text = (string?)args.NewValue ?? string.Empty;

        if (!string.Equals(
                control.PART_AutoSuggestBox.Text,
                text,
                StringComparison.Ordinal))
        {
            control._isUpdatingText = true;

            try
            {
                control.PART_AutoSuggestBox.Text = text;
            }
            finally
            {
                control._isUpdatingText = false;
            }
        }

        control.RefreshSuggestionsCore(updateInlineSuggestion: true);
    }

    private static void OnSuggestionsSourceChanged(
        DependencyObject sender,
        DependencyPropertyChangedEventArgs args)
    {
        var control = (AutoCompleteTextBox)sender;

        if (control._observableSuggestionsSource is not null)
        {
            control._observableSuggestionsSource.CollectionChanged -=
                control.SuggestionsSource_CollectionChanged;
        }

        control._observableSuggestionsSource =
            args.NewValue as INotifyCollectionChanged;

        if (control._observableSuggestionsSource is not null)
        {
            control._observableSuggestionsSource.CollectionChanged +=
                control.SuggestionsSource_CollectionChanged;
        }

        control.InvalidateCache();
        control.RefreshSuggestionsCore(updateInlineSuggestion: true);
    }

    private static void OnFilteringPropertyChanged(
        DependencyObject sender,
        DependencyPropertyChangedEventArgs args)
    {
        var control = (AutoCompleteTextBox)sender;
        control.InvalidateCache();
        control.RefreshSuggestionsCore(updateInlineSuggestion: true);
    }

    private static void OnSourceDropdownBehaviorChanged(
        DependencyObject sender,
        DependencyPropertyChangedEventArgs args)
    {
        var control = (AutoCompleteTextBox)sender;

        if (!(bool)args.NewValue && control._shownMatches is not null)
            control.ClearSuggestions();

        control.RefreshSuggestionsCore(updateInlineSuggestion: true);
    }

    private static void OnPlaceholderTextChanged(
        DependencyObject sender,
        DependencyPropertyChangedEventArgs args)
    {
        var control = (AutoCompleteTextBox)sender;
        control.PART_AutoSuggestBox.PlaceholderText =
            (string?)args.NewValue ?? string.Empty;
    }

    private void InnerAutoSuggestBox_TextChanged(
        AutoSuggestBox sender,
        AutoSuggestBoxTextChangedEventArgs args)
    {
        if (!_isUpdatingText)
        {
            bool isUserInput = args.Reason == AutoSuggestionBoxTextChangeReason.UserInput;

            if (isUserInput)
                _isNavigatingSuggestions = false;

            if (!string.Equals(Text, sender.Text, StringComparison.Ordinal))
            {
                _isUpdatingText = true;

                try
                {
                    SetValue(TextProperty, sender.Text);
                }
                finally
                {
                    _isUpdatingText = false;
                }
            }

            if (isUserInput)
                RefreshSuggestionsCore(updateInlineSuggestion: false);
        }

        TextChanged?.Invoke(this, args);
    }

    private void InnerAutoSuggestBox_SuggestionChosen(
        AutoSuggestBox sender,
        AutoSuggestBoxSuggestionChosenEventArgs args)
    {
        if (args.SelectedItem is string suggestion)
            SetTextFromSuggestion(suggestion);

        SuggestionChosen?.Invoke(this, args);
    }

    private void InnerAutoSuggestBox_QuerySubmitted(
        AutoSuggestBox sender,
        AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        if (args.ChosenSuggestion is string suggestion)
            SetTextFromSuggestion(suggestion);

        _isNavigatingSuggestions = false;

        ClearSuggestions();
        UpdateInlineSuggestion();
        QuerySubmitted?.Invoke(this, args);
    }

    private void SetTextFromSuggestion(string suggestion)
    {
        _isUpdatingText = true;

        try
        {
            SetValue(TextProperty, suggestion);

            if (!string.Equals(PART_AutoSuggestBox.Text, suggestion, StringComparison.Ordinal))
                PART_AutoSuggestBox.Text = suggestion;
        }
        finally
        {
            _isUpdatingText = false;
        }
    }

    private void SuggestionsSource_CollectionChanged(
        object? sender,
        NotifyCollectionChangedEventArgs args)
    {
        if (Interlocked.Exchange(ref _refreshQueued, 1) == 0 &&
            !DispatcherQueue.TryEnqueue(_flushRefresh))
        {
            Volatile.Write(ref _refreshQueued, 0);
        }
    }

    private void FlushQueuedRefresh()
    {
        Volatile.Write(ref _refreshQueued, 0);
        InvalidateCache();
        RefreshSuggestionsCore(updateInlineSuggestion: true);
    }

    private void ClearSuggestions()
    {
        if (_shownMatches is not null)
        {
            PART_AutoSuggestBox.ItemsSource = null;
            _shownMatches = null;
        }

        if (PART_AutoSuggestBox.IsSuggestionListOpen)
            PART_AutoSuggestBox.IsSuggestionListOpen = false;
    }


    private void TryInitializeInlineSuggestion()
    {
        if (_isGhostInitialized)
            return;

        PART_AutoSuggestBox.ApplyTemplate();

        TextBox? textBox = FindDescendant<TextBox>(PART_AutoSuggestBox, null);

        if (textBox is null)
            return;

        textBox.ApplyTemplate();

        if (FindDescendant<ScrollViewer>(textBox, ContentElementControlName) is not ScrollViewer inputControl ||
            VisualTreeHelper.GetParent(inputControl) is not Grid rootGrid)
        {
            textBox.Loaded -= InnerTextBox_Loaded;
            textBox.Loaded += InnerTextBox_Loaded;
            return;
        }

        _isGhostInitialized = true;
        _innerTextBox = textBox;
        _innerContentElement = inputControl;

        InitializeSuggestionText(textBox, rootGrid, inputControl);
        RegisterInlineSuggestionEvents(textBox);
        UpdateInlineSuggestion();
    }

    private void InnerTextBox_Loaded(object sender, RoutedEventArgs e)
    {
        ((TextBox)sender).Loaded -= InnerTextBox_Loaded;
        TryInitializeInlineSuggestion();
    }

    private void InitializeSuggestionText(TextBox textBox, Grid rootGrid, ScrollViewer inputControl)
    {
        AutomationProperties.SetAccessibilityView(_suggestionText, AccessibilityView.Raw);

        _suggestionText.IsHitTestVisible = false;
        _suggestionText.TextWrapping = TextWrapping.NoWrap;
        _suggestionText.TextTrimming = TextTrimming.None;
        _suggestionText.CharacterSpacing =
        textBox.FontWeight == Microsoft.UI.Text.FontWeights.Medium ? 18 : 10; // HACK
        _suggestionText.FontFamily = new FontFamily("Segoe UI Variable Text");
        _suggestionText.FontSize = textBox.FontSize * (262d / 256d);
        _suggestionText.VerticalAlignment = VerticalAlignment.Bottom;
        _suggestionText.Visibility = Visibility.Collapsed;

        _suggestionText.Inlines.Add(_typedRun);
        _suggestionText.Inlines.Add(_suggestionRun);

        Thickness margin = inputControl.Margin;
        Thickness padding = inputControl.Padding;
        _suggestionText.Margin = new Thickness(
            margin.Left + padding.Left,
            margin.Top + padding.Top,
            margin.Right + padding.Right,
            margin.Bottom + padding.Bottom);

        Grid.SetRow(_suggestionText, Grid.GetRow(inputControl));
        Grid.SetColumn(_suggestionText, Grid.GetColumn(inputControl));
        Grid.SetRowSpan(_suggestionText, Grid.GetRowSpan(inputControl));
        Grid.SetColumnSpan(_suggestionText, Grid.GetColumnSpan(inputControl));

        int index = rootGrid.Children.IndexOf(inputControl);
        rootGrid.Children.Insert(index + 1, _suggestionText);

        UpdateSuggestionForeground();
    }

    private void UpdateSuggestionForeground()
    {
        if (SuggestionForeground is Brush foreground)
        {
            _suggestionText.Foreground = foreground;
            return;
        }

        _suggestionText.ClearValue(TextBlock.ForegroundProperty);
    }

    private void RegisterInlineSuggestionEvents(TextBox textBox)
    {
        textBox.BeforeTextChanging += InnerTextBox_BeforeTextChanging;
        textBox.TextChanged += InnerTextBox_TextChanged;
        textBox.SelectionChanged += InnerTextBox_SelectionChanged;
        textBox.GotFocus += InnerTextBox_GotFocus;
        textBox.LostFocus += InnerTextBox_LostFocus;
        textBox.PreviewKeyDown += InnerTextBox_PreviewKeyDown;
    }

    private void InnerTextBox_BeforeTextChanging(TextBox sender, TextBoxBeforeTextChangingEventArgs args) =>
        _isTextEditPending = true;

    private void InnerTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _isTextEditPending = false;
        QueueInlineUpdate();
    }

    private void InnerTextBox_SelectionChanged(object sender, RoutedEventArgs e)
    {
        if (!_isTextEditPending)
            QueueInlineUpdate();
    }

    private void InnerTextBox_GotFocus(object sender, RoutedEventArgs e)
    {
        _isTextEditPending = false;
        UpdateInlineSuggestion();
    }

    private void InnerTextBox_LostFocus(object sender, RoutedEventArgs e)
    {
        _isTextEditPending = false;
        _isNavigatingSuggestions = false;
        DismissInlineSuggestion();
    }

    private void QueueInlineUpdate()
    {
        if (_innerTextBox is null || _inlineUpdateQueued)
            return;

        _inlineUpdateQueued = true;

        if (!_innerTextBox.DispatcherQueue.TryEnqueue(_runInlineUpdate))
            _inlineUpdateQueued = false;
    }

    private void RunQueuedInlineUpdate()
    {
        _inlineUpdateQueued = false;
        UpdateInlineSuggestion();
    }

    private void InnerTextBox_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key is VirtualKey.Up or VirtualKey.Down)
        {
            if (PART_AutoSuggestBox.IsSuggestionListOpen)
            {
                _isNavigatingSuggestions = true;
                DismissInlineSuggestion();
            }

            return;
        }

        if (_currentSuggestion.Length > 0 &&
            (e.Key is VirtualKey.Right || e.Key is VirtualKey.Tab))
        {
            AcceptInlineSuggestion();
            e.Handled = true;
        }
    }

    private void AcceptInlineSuggestion()
    {
        string suggestion = _currentSuggestion;

        DismissInlineSuggestion();

        if (suggestion.Length == 0 || _innerTextBox is null)
            return;

        SetTextFromSuggestion(suggestion);
        _innerTextBox.SelectionStart = suggestion.Length;

        ClearSuggestions();
        UpdateInlineSuggestion();
    }

    private void DismissInlineSuggestion()
    {
        _currentSuggestion = string.Empty;

        if (_suggestionText.Visibility != Visibility.Collapsed)
            _suggestionText.Visibility = Visibility.Collapsed;
    }

    private void UpdateInlineSuggestion()
    {
        if (_innerTextBox is null || _isTextEditPending)
            return;

        if (_isNavigatingSuggestions)
        {
            DismissInlineSuggestion();
            return;
        }

        string text = _innerTextBox.Text ?? string.Empty;

        if (!string.IsNullOrEmpty(text) &&
            _innerTextBox.FocusState != FocusState.Unfocused &&
            _innerTextBox.SelectionLength == 0 &&
            _innerTextBox.SelectionStart == text.Length &&
            (_innerContentElement?.ScrollableWidth ?? 0) <= 0)
        {
            ShowInlineSuggestionFor(text);
        }
        else
        {
            DismissInlineSuggestion();
        }
    }

    private void ShowInlineSuggestionFor(string text)
    {
        string inlineSuggestion = InlineSuggestion;

        if (string.IsNullOrEmpty(inlineSuggestion) &&
            ShowSourceSuggestionsInDropdown)
        {
            List<string> matches = GetMatches(text);
            inlineSuggestion = matches.Count > 0 ? matches[0] : string.Empty;
        }

        _currentSuggestion = inlineSuggestion.StartsWith(
            text,
            IsSuggestionCaseSensitive
                ? StringComparison.Ordinal
                : StringComparison.OrdinalIgnoreCase) &&
            inlineSuggestion.Length > text.Length
                ? inlineSuggestion
                : string.Empty;

        if (_currentSuggestion.Length == 0)
        {
            DismissInlineSuggestion();
            return;
        }

        if (!string.Equals(_shownTyped, text, StringComparison.Ordinal))
        {
            _typedRun.Text = text;
            _shownTyped = text;
        }

        string rest = $"{SuggestionPrefix}{_currentSuggestion[text.Length..]}{SuggestionSuffix}";

        if (!string.Equals(_shownRest, rest, StringComparison.Ordinal))
        {
            _suggestionRun.Text = rest;
            _shownRest = rest;
        }

        if (_suggestionText.Visibility != Visibility.Visible)
            _suggestionText.Visibility = Visibility.Visible;
    }

    private static T? FindDescendant<T>(DependencyObject root, string? name)
        where T : FrameworkElement
    {
        int count = VisualTreeHelper.GetChildrenCount(root);

        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);

            if (child is T match && (name is null || match.Name == name))
                return match;

            if (FindDescendant<T>(child, name) is T nested)
                return nested;
        }

        return null;
    }
}
