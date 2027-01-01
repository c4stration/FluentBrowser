using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FluentBrowser;

public sealed partial class MainWindow
{
    private readonly Grid _tabContentHost = new();
    private readonly ContentPresenter _internalContentPresenter = new()
    {
        Visibility = Visibility.Collapsed
    };
    private FrameworkElement? _presentedTabContent;

    private void InitializeTabContentHost()
    {
        _tabContentHost.Children.Add(_internalContentPresenter);
        CurrentTabContent.Content = _tabContentHost;
    }

    private void PresentTabContent(FrameworkElement? content)
    {
        ChromeSeparator.Visibility = content is Pages.PdfViewer
            ? Visibility.Collapsed
            : Visibility.Visible;

        // WebViews stay parented for fast tab switches. Only the presented one may be visible.
        foreach (var child in _tabContentHost.Children)
        {
            if (child is WebView2 hostedWebView && !ReferenceEquals(hostedWebView, content))
                hostedWebView.Visibility = Visibility.Collapsed;
        }

        if (ReferenceEquals(_presentedTabContent, content))
            return;

        // Keep live WebView2 controls parented while switching tabs or showing a page.
        if (_presentedTabContent is WebView2 previousWebView)
            previousWebView.Visibility = Visibility.Collapsed;
        else
        {
            _internalContentPresenter.Visibility = Visibility.Collapsed;
            _internalContentPresenter.Content = null;
        }

        _presentedTabContent = content;

        if (content is WebView2 webView)
        {
            if (!_tabContentHost.Children.Contains(webView))
                _tabContentHost.Children.Insert(0, webView);

            webView.Visibility = Visibility.Visible;
        }
        else if (content is not null)
        {
            _internalContentPresenter.Content = content;
            _internalContentPresenter.Visibility = Visibility.Visible;
        }
    }

    private bool IsPresentedTabContent(FrameworkElement? content) =>
        content is not null && ReferenceEquals(_presentedTabContent, content);

    private void RemoveWebViewFromTabHost(WebView2 webView)
    {
        if (IsPresentedTabContent(webView))
            PresentTabContent(null);

        _tabContentHost.Children.Remove(webView);
    }
}
