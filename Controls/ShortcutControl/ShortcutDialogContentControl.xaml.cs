using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using WinUI3Localizer;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace FluentBrowser.Controls;

public sealed partial class ShortcutDialogContentControl : UserControl
{
    public ObservableCollection<ShortcutKey> Keys { get; } = new();

    public static readonly DependencyProperty IsErrorProperty =
        DependencyProperty.Register(
            nameof(IsError),
            typeof(bool),
            typeof(ShortcutDialogContentControl),
            new PropertyMetadata(false));

    public static readonly DependencyProperty HasConflictProperty =
        DependencyProperty.Register(
            nameof(HasConflict),
            typeof(bool),
            typeof(ShortcutDialogContentControl),
            new PropertyMetadata(false));

    public static readonly DependencyProperty ConflictMessageProperty =
        DependencyProperty.Register(
            nameof(ConflictMessage),
            typeof(string),
            typeof(ShortcutDialogContentControl),
            new PropertyMetadata(string.Empty));

    public bool IsError
    {
        get => (bool)GetValue(IsErrorProperty);
        set => SetValue(IsErrorProperty, value);
    }

    public bool HasConflict
    {
        get => (bool)GetValue(HasConflictProperty);
        set => SetValue(HasConflictProperty, value);
    }

    public string ConflictMessage
    {
        get => (string)GetValue(ConflictMessageProperty);
        set => SetValue(ConflictMessageProperty, value);
    }

    public event RoutedEventHandler? ResetClick;
    public event RoutedEventHandler? ClearClick;

    public ShortcutDialogContentControl()
    {
        InitializeComponent();

        UpdateLocalizedText();
        SetKeys(Array.Empty<ShortcutKey>());
    }

    public void UpdateLocalizedText()
    {
        string description = LocalizerExtensions.GetLocalizedString("ActivationShortcutDescription");

        DescriptionTextBlock.Text = description;
        NoKeysText.Text = description;

        ClearText.Text = LocalizerExtensions.GetLocalizedString("Clear");
        ResetText.Text = LocalizerExtensions.GetLocalizedString("Reset");

        InvalidShortcutBar.Title = LocalizerExtensions.GetLocalizedString("InvalidShortcut");
        InvalidShortcutBar.Message = LocalizerExtensions.GetLocalizedString("InvalidShortcutDescription");
    }

    public void SetKeys(IEnumerable<ShortcutKey> keys)
    {
        Keys.Clear();

        foreach (ShortcutKey key in keys)
        {
            Keys.Add(key);
        }

        bool hasKeys = Keys.Count > 0;

        KeysControl.Visibility =
            hasKeys
                ? Visibility.Visible
                : Visibility.Collapsed;

        NoKeysText.Visibility =
            hasKeys
                ? Visibility.Collapsed
                : Visibility.Visible;

        ClearBtn.Visibility =
            hasKeys
                ? Visibility.Visible
                : Visibility.Collapsed;
    }

    private void ResetBtn_Click(
        object sender,
        RoutedEventArgs e)
    {
        ResetClick?.Invoke(this, e);
    }

    private void ClearBtn_Click(
        object sender,
        RoutedEventArgs e)
    {
        ClearClick?.Invoke(this, e);
    }
}
