using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WinUI3Localizer;

namespace FluentBrowser.Shared;

internal static class ColorPickerLocalization
{
    public static void Enable(ColorPicker picker)
    {
        void LanguageChanged(object? sender, LanguageChangedEventArgs e) => LocalizeLabels(picker);
        picker.Loaded += (_, _) =>
        {
            picker.ApplyTemplate();
            LocalizeLabels(picker);
            Localizer.Get().LanguageChanged -= LanguageChanged;
            Localizer.Get().LanguageChanged += LanguageChanged;
        };
        picker.Unloaded += (_, _) => Localizer.Get().LanguageChanged -= LanguageChanged;
    }

    internal static void LocalizeLabels(DependencyObject parent)
    {
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            if (child is TextBlock label)
            {
                string? key = label.Name switch
                {
                    "RedLabel" => "Red",
                    "GreenLabel" => "Green",
                    "BlueLabel" => "Blue",
                    "HueLabel" => "Hue",
                    "SaturationLabel" => "Saturation",
                    "ValueLabel" => "ColorValue",
                    _ => null
                };
                if (key is not null)
                    label.Text = LocalizerExtensions.GetLocalizedString(key);
            }
            LocalizeLabels(child);
        }
    }
}
