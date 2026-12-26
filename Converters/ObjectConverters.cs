using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Data;
using System;
using System.Collections;
using System.Globalization;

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

        if (parameter?.ToString() == "invert")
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
    public object Convert(
        object value,
        Type targetType,
        object parameter,
        string language)
    {
        if (parameter is not string condition ||
            value is not FlowDirection direction)
        {
            return DependencyProperty.UnsetValue;
        }

        string[] options = condition.Split(':', 2);

        if (options.Length != 2)
            return DependencyProperty.UnsetValue;

        string result = (direction == FlowDirection.RightToLeft
            ? options[0]
            : options[1]).Trim();

        if (targetType == typeof(double))
        {
            return double.TryParse(
                result,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out double width)
                    ? width
                    : DependencyProperty.UnsetValue;
        }

        return result;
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

public sealed class BooleanToValueConverter : IValueConverter
{
    public object Convert(
        object value,
        Type targetType,
        object parameter,
        string language)
    {
        if (value is not bool boolean)
            return DependencyProperty.UnsetValue;

        return parameter?.ToString() == "number"
            ? boolean ? 1 : 0
            : boolean ? "true" : "false";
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