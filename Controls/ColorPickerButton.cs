using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

using System;

using Windows.Foundation;
using Windows.UI;

using NativeColorPicker = Microsoft.UI.Xaml.Controls.ColorPicker;
using NativeMenuFlyout = Microsoft.UI.Xaml.Controls.MenuFlyout;

namespace FluentBrowser.Controls;

public partial class ColorPickerButton : DropDownButton
{
    public NativeColorPicker ColorPicker { get; private set; } = null!;

    public event EventHandler<ColorPickerButtonColorChangedEventArgs>? ColorChanged;

    public Style? ColorPickerStyle
    {
        get => (Style?)GetValue(ColorPickerStyleProperty);
        set => SetValue(ColorPickerStyleProperty, value);
    }

    public static readonly DependencyProperty ColorPickerStyleProperty =
        DependencyProperty.Register(
            nameof(ColorPickerStyle),
            typeof(Style),
            typeof(ColorPickerButton),
            new PropertyMetadata(null, ColorPickerStyleChanged));

    public Style? MenuFlyoutPresenterStyle
    {
        get => (Style?)GetValue(MenuFlyoutPresenterStyleProperty);
        set => SetValue(MenuFlyoutPresenterStyleProperty, value);
    }

    public static readonly DependencyProperty MenuFlyoutPresenterStyleProperty =
        DependencyProperty.Register(
            nameof(MenuFlyoutPresenterStyle),
            typeof(Style),
            typeof(ColorPickerButton),
            new PropertyMetadata(null, MenuFlyoutPresenterStyleChanged));

    public Color SelectedColor
    {
        get => (Color)GetValue(SelectedColorProperty);
        set => SetValue(SelectedColorProperty, value);
    }

    public static readonly DependencyProperty SelectedColorProperty =
        DependencyProperty.Register(
            nameof(SelectedColor),
            typeof(Color),
            typeof(ColorPickerButton),
            new PropertyMetadata(default(Color), SelectedColorChanged));

    public ColorPickerButton()
    {
        DefaultStyleKey = typeof(ColorPickerButton);
    }

    protected override void OnApplyTemplate()
    {
        if (ColorPicker is not null)
        {
            ColorPicker.ColorChanged -= ColorPicker_ColorChanged;
        }

        base.OnApplyTemplate();

        ColorPicker = new NativeColorPicker
        {
            Style = ColorPickerStyle ??
                (Style)Application.Current.Resources["FixedColorPickerStyle"],
            Color = SelectedColor
        };

        ColorPicker.ColorChanged += ColorPicker_ColorChanged;

        NativeMenuFlyout? menuFlyout = Flyout as NativeMenuFlyout;

        if (menuFlyout is null)
        {
            menuFlyout = new NativeMenuFlyout
            {
                Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft
            };

            Flyout = menuFlyout;
        }

        menuFlyout.MenuFlyoutPresenterStyle = MenuFlyoutPresenterStyle;

        ContentMenuFlyoutItem? colorPickerItem = null;

        foreach (var item in menuFlyout.Items)
        {
            if (item is ContentMenuFlyoutItem contentItem)
            {
                colorPickerItem = contentItem;
                break;
            }
        }

        if (colorPickerItem is null)
        {
            colorPickerItem = new ContentMenuFlyoutItem
            {
                MinWidth = 400
            };

            menuFlyout.Items.Add(colorPickerItem);
        }
        else if (colorPickerItem.MinWidth < 400)
        {
            colorPickerItem.MinWidth = 400;
        }

        colorPickerItem.Content = ColorPicker;
    }

    private static void ColorPickerStyleChanged(
        DependencyObject d,
        DependencyPropertyChangedEventArgs e)
    {
        if (d is ColorPickerButton instance && instance.ColorPicker is not null)
        {
            instance.ColorPicker.Style = (Style?)e.NewValue ??
                (Style)Application.Current.Resources["FixedColorPickerStyle"];
        }
    }

    private static void MenuFlyoutPresenterStyleChanged(
        DependencyObject d,
        DependencyPropertyChangedEventArgs e)
    {
        if (d is ColorPickerButton instance &&
            instance.Flyout is NativeMenuFlyout menuFlyout)
        {
            menuFlyout.MenuFlyoutPresenterStyle = (Style?)e.NewValue;
        }
    }

    private static void SelectedColorChanged(
        DependencyObject d,
        DependencyPropertyChangedEventArgs e)
    {
        if (d is ColorPickerButton instance)
        {
            if (instance.ColorPicker is not null)
            {
                instance.ColorPicker.Color = instance.SelectedColor;
            }

            instance.ColorChanged?.Invoke(
                instance,
                new ColorPickerButtonColorChangedEventArgs(
                    (Color)e.OldValue,
                    (Color)e.NewValue));
        }
    }

    private void ColorPicker_ColorChanged(
        NativeColorPicker sender,
        ColorChangedEventArgs args)
    {
        SelectedColor = args.NewColor;
    }
}

public sealed class ColorPickerButtonColorChangedEventArgs : EventArgs
{
    public Color OldColor { get; }
    public Color NewColor { get; }

    public ColorPickerButtonColorChangedEventArgs(Color oldColor, Color newColor)
    {
        OldColor = oldColor;
        NewColor = newColor;
    }
}