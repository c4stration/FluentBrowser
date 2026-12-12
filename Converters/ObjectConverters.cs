using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Data;
using System;
using System.Collections;

namespace FluentBrowser.Converters;

public sealed class ObjectToValueConverter : IValueConverter
{
    public object Convert(
        object value,
        Type targetType,
        object parameter,
        string language)
    {
        return value switch
        {
            bool boolean => boolean,
            string text => !string.IsNullOrEmpty(text),
            ICollection collection => collection.Count > 0,
            _ => value is not null
        };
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

public sealed class ConditionalConverter : IValueConverter
{
    private readonly ObjectToValueConverter _converter = new();

    public object Convert(
        object value,
        Type targetType,
        object parameter,
        string language)
    {
        if (parameter is not string condition)
            return string.Empty;

        string[] options = condition.Split(':', 2);

        if (options.Length != 2)
            return string.Empty;

        bool result = (bool)_converter.Convert(
            value,
            typeof(bool),
            string.Empty,
            language);

        return (result ? options[0] : options[1]).Trim();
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
