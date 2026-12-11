
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Shapes;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace FluentBrowser.Controls;

public sealed class LightDismissContentDialog : ContentDialog
{
    private static int _isDialogShowing;

    private Rectangle? _smokeLayerBackground;

    public event EventHandler? DismissedByOutsideClick;

    public async Task<ContentDialogResult?> ShowLightDismissAsync()
    {
        if (Interlocked.CompareExchange(ref _isDialogShowing, 1, 0) != 0)
            return null;

        try
        {
            return await ShowAsync();
        }
        finally
        {
            Volatile.Write(ref _isDialogShowing, 0);
        }
    }

    protected override void OnApplyTemplate()
    {
        if (_smokeLayerBackground is not null)
        {
            _smokeLayerBackground.PointerReleased -= OnOutsidePointerReleased;
            _smokeLayerBackground = null;
        }

        base.OnApplyTemplate();

        if (GetTemplateChild("SmokeLayerBackground") is Rectangle smokeLayerBackground)
        {
            _smokeLayerBackground = smokeLayerBackground;
            _smokeLayerBackground.IsHitTestVisible = true;
            _smokeLayerBackground.PointerReleased += OnOutsidePointerReleased;
        }
    }

    private void OnOutsidePointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (e.GetCurrentPoint(_smokeLayerBackground).Properties.IsLeftButtonPressed)
            return;

        e.Handled = true;

        DismissedByOutsideClick?.Invoke(this, EventArgs.Empty);
        Hide();
    }
}