using Microsoft.UI.Xaml.Data;
using System;

namespace FluentBrowser.Converters;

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