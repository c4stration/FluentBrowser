using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.UI;

namespace FluentBrowser.Controls;

public sealed class CheckerboardControl : Control
{
    private const string BackgroundPartName = "PART_Background";

    private static readonly Color DefaultCheckerColor =
        Color.FromArgb(0x19, 0x80, 0x80, 0x80);

    private Border? _backgroundBorder;
    private int _updateVersion;

    public static readonly DependencyProperty CheckerColorProperty =
        DependencyProperty.Register(
            nameof(CheckerColor),
            typeof(Color),
            typeof(CheckerboardControl),
            new PropertyMetadata(
                DefaultCheckerColor,
                OnCheckerboardPropertyChanged));

    public Color CheckerColor
    {
        get => (Color)GetValue(CheckerColorProperty);
        set => SetValue(CheckerColorProperty, value);
    }

    public static readonly DependencyProperty CheckerSizeProperty =
        DependencyProperty.Register(
            nameof(CheckerSize),
            typeof(int),
            typeof(CheckerboardControl),
            new PropertyMetadata(4, OnCheckerboardPropertyChanged));

    public int CheckerSize
    {
        get => (int)GetValue(CheckerSizeProperty);
        set => SetValue(CheckerSizeProperty, value);
    }

    public CheckerboardControl()
    {
        DefaultStyleKey = typeof(CheckerboardControl);

        Loaded += CheckerboardControl_Loaded;
        Unloaded += CheckerboardControl_Unloaded;
        SizeChanged += CheckerboardControl_SizeChanged;
    }

    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();

        _backgroundBorder =
            GetTemplateChild(BackgroundPartName) as Border;

        RefreshCheckerboard();
    }

    private static void OnCheckerboardPropertyChanged(
        DependencyObject sender,
        DependencyPropertyChangedEventArgs args)
    {
        if (sender is CheckerboardControl control)
        {
            control.RefreshCheckerboard();
        }
    }

    private void CheckerboardControl_Loaded(
        object sender,
        RoutedEventArgs e)
    {
        RefreshCheckerboard();
    }

    private void CheckerboardControl_Unloaded(
        object sender,
        RoutedEventArgs e)
    {
        _updateVersion++;
    }

    private void CheckerboardControl_SizeChanged(
        object sender,
        SizeChangedEventArgs e)
    {
        RefreshCheckerboard();
    }

    private void RefreshCheckerboard()
    {
        int updateVersion = ++_updateVersion;

        if (!IsLoaded || _backgroundBorder is not Border border)
        {
            return;
        }

        int width = Convert.ToInt32(border.ActualWidth);
        int height = Convert.ToInt32(border.ActualHeight);

        if (width <= 0 || height <= 0)
        {
            return;
        }

        _ = UpdateCheckerboardAsync(
            border,
            width,
            height,
            CheckerColor,
            Math.Max(1, CheckerSize),
            updateVersion);
    }

    private async Task UpdateCheckerboardAsync(
        Border border,
        int width,
        int height,
        Color checkerColor,
        int checkerSize,
        int updateVersion)
    {
        try
        {
            byte[] pixelData = await Task.Run(() =>
                CreateCheckeredBitmap(
                    width,
                    height,
                    checkerColor,
                    checkerSize));

            if (updateVersion != _updateVersion ||
                !ReferenceEquals(border, _backgroundBorder))
            {
                return;
            }

            var bitmap = new WriteableBitmap(width, height);

            using (Stream stream = bitmap.PixelBuffer.AsStream())
            {
                await stream.WriteAsync(
                    pixelData,
                    0,
                    pixelData.Length);
            }

            bitmap.Invalidate();

            if (updateVersion != _updateVersion ||
                !ReferenceEquals(border, _backgroundBorder))
            {
                return;
            }

            border.Background = new ImageBrush
            {
                ImageSource = bitmap,
                Stretch = Stretch.None
            };
        }
        catch (Exception exception)
        {
            System.Diagnostics.Debug.WriteLine(exception);
        }
    }

    private static byte[] CreateCheckeredBitmap(
        int width,
        int height,
        Color checkerColor,
        int checkerSize)
    {
        byte[] pixelData = new byte[checked(width * height * 4)];

        byte blue = (byte)(checkerColor.B * checkerColor.A / 255);
        byte green = (byte)(checkerColor.G * checkerColor.A / 255);
        byte red = (byte)(checkerColor.R * checkerColor.A / 255);

        int pixelIndex = 0;

        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                bool pixelShouldBeBlank =
                    ((x / checkerSize) + (y / checkerSize)) % 2 == 0;

                if (!pixelShouldBeBlank)
                {
                    pixelData[pixelIndex + 0] = blue;
                    pixelData[pixelIndex + 1] = green;
                    pixelData[pixelIndex + 2] = red;
                    pixelData[pixelIndex + 3] = checkerColor.A;
                }

                pixelIndex += 4;
            }
        }

        return pixelData;
    }
}