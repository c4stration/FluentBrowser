using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Data;
using System;

namespace FluentBrowser.Converters;

public sealed class ValueToVisibilityConverter : IValueConverter
{
    private readonly ObjectToValueConverter _converter = new();

    public object Convert(
        object value,
        Type targetType,
        object parameter,
        string language)
    {
        bool visible = (bool)_converter.Convert(
            value,
            typeof(bool),
            string.Empty,
            language);

        if (parameter?.ToString() == "Invert")
            visible = !visible;

        return visible
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    public object ConvertBack(
        object value,
        Type targetType,
        object parameter,
        string language)
    {
        throw new NotSupportedException();
    }
}