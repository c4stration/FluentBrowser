using System;
using System.Collections.ObjectModel;
using FluentBrowser.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace FluentBrowser.Pages;

public sealed partial class CustomControlsPlayground
{
    public CustomControlsPlayground()
    {
        InitializeComponent();
    }

    private void CS_Checked(object sender, RoutedEventArgs e)
    {
        AutoCompleteTextBox.IsSuggestionCaseSensitive = true;
    }

    private void CS_Unchecked(object sender, RoutedEventArgs e)
    {
        AutoCompleteTextBox.IsSuggestionCaseSensitive = false;
    }

    private void Suffix_TextChanged(object sender, TextChangedEventArgs e)
    {
        AutoCompleteTextBox.SuggestionSuffix = (sender as TextBox)?.Text ?? string.Empty;
    }

    private void Suggestions_TextChanged(object sender, TextChangedEventArgs e)
    {
        var textBox = sender as TextBox;
        if (textBox is null)
            return;

        var suggestions = textBox.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        AutoCompleteTextBox.SuggestionsSource = new ObservableCollection<string>(suggestions);
    }

    private void FontSize_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        AutoCompleteTextBox.FontSize = e.NewValue;
    }

    private async void ShowContentDialog(object sender, RoutedEventArgs e)
    {
        var dialog = new LightDismissContentDialog
        {
            XamlRoot = XamlRoot,
            Title = TitleTextBox.Text,
            Content = ContentTextBox.Text,
            CloseButtonText = "Close",
            PrimaryButtonText = "OK",
            RequestedTheme = ActualTheme,
            Style = (Style)Application.Current.Resources["FixedContentDialogStyle"]
        };

        var dismissedOutside = false;

        dialog.DismissedByOutsideClick += (_, _) =>
        {
            dismissedOutside = true;
        };

        var result = await dialog.ShowLightDismissAsync();

        if (result is null)
            return;

        OutputTextBlock.Text = dismissedOutside
            ? "Output: Dismissed by outside click"
            : $"Output: {result}";
    }
}