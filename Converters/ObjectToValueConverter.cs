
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
