using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;

namespace FluentBrowser.Shared;

public static class FolderIconColors
{
    public static readonly DependencyProperty UseDefaultProperty = DependencyProperty.RegisterAttached(
        "UseDefault", typeof(object), typeof(FolderIconColors),
        new PropertyMetadata(null, (d, e) =>
        {
            if (d is not FontIcon icon) return;
            if (e.NewValue is true)
                icon.SetThemeResourceBinding(IconElement.ForegroundProperty, "TextFillColorPrimaryBrush");
            else
                icon.SetBinding(IconElement.ForegroundProperty, new Binding { Path = new PropertyPath("FolderColorBrush") });
        }));

    public static object? GetUseDefault(DependencyObject obj) => obj.GetValue(UseDefaultProperty);
    public static void SetUseDefault(DependencyObject obj, object? value) => obj.SetValue(UseDefaultProperty, value);

    public static void Apply(FontIcon icon, FavoriteWebsite folder)
    {
        if (folder.DefaultColors)
            icon.SetThemeResourceBinding(IconElement.ForegroundProperty, "TextFillColorPrimaryBrush");
        else
            icon.Foreground = folder.FolderColorBrush;
    }
}
