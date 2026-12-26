using FluentBrowser.Pages;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Windows.Foundation;
using WinUI3Localizer;

namespace FluentBrowser;

public sealed partial class MainWindow
{
    private void RegisterCertificateHandling(
        WebView2 webView,
        CoreWebView2 core)
    {
        core.ServerCertificateErrorDetected += (sender, args) =>
        {
            bool isMainFrameNavigation =
                _navigationUris.TryGetValue(
                    webView,
                    out string? navigationUrl) &&
                string.Equals(
                    args.RequestUri,
                    navigationUrl,
                    StringComparison.OrdinalIgnoreCase);

            if (!isMainFrameNavigation)
            {
                args.Action =
                    CoreWebView2ServerCertificateErrorAction.Cancel;

                return;
            }

            if (webView.Tag is not BrowserTab tab)
            {
                args.Action =
                    CoreWebView2ServerCertificateErrorAction.Cancel;

                return;
            }

            if (tab.ErrorPage is not CantOpenPage errorPage)
            {
                errorPage = new CantOpenPage(
                    args.ErrorStatus,
                    args.RequestUri,
                    args.ServerCertificate);

                tab.ErrorPage = errorPage;

                errorPage.ContinueRequested += (_, _) =>
                {
                    if (_certificateErrorDecisions.TryGetValue(
                            webView,
                            out TaskCompletionSource<bool>? decision))
                    {
                        decision.TrySetResult(true);
                    }
                };

                webView.Visibility =
                    Visibility.Collapsed;

                if (ReferenceEquals(
                        SelectedWebView,
                        webView))
                {
                    PresentTabContent(errorPage);

                    RestoreDefaultToolbarBackground();
                }
            }
            else
            {
                errorPage.SetCertificate(
                    args.ErrorStatus,
                    args.RequestUri,
                    args.ServerCertificate);
            }

            Deferral deferral =
                args.GetDeferral();

            TaskCompletionSource<bool> decision =
                new(TaskCreationOptions.RunContinuationsAsynchronously);

            _certificateErrorDecisions[webView] =
                decision;

            _ = WaitForCertificateDecisionAsync(
                webView,
                args,
                decision,
                deferral);
        };
    }

    private async Task WaitForCertificateDecisionAsync(
        WebView2 webView,
        CoreWebView2ServerCertificateErrorDetectedEventArgs args,
        TaskCompletionSource<bool> decision,
        Deferral deferral)
    {
        try
        {
            bool continueToPage =
                await decision.Task;

            args.Action =
                continueToPage
                    ? CoreWebView2ServerCertificateErrorAction.AlwaysAllow
                    : CoreWebView2ServerCertificateErrorAction.Cancel;
        }
        finally
        {
            _certificateErrorDecisions.Remove(webView);

            deferral.Complete();
        }
    }

    private void ConfigureScriptDialogHandling(
        CoreWebView2 core,
        WebView2 webView)
    {
        core.ScriptDialogOpening += async (_, args) =>
        {
            var deferral = args.GetDeferral();

            bool accepted = false;

            if (args.Kind == CoreWebView2ScriptDialogKind.Beforeunload)
            {
                Debug.WriteLine("beforeunload");
            }

            try
            {
                TextBox? textBox = null;

                if (args.Kind ==
                    CoreWebView2ScriptDialogKind.Prompt)
                {
                    textBox = new TextBox
                    {
                        Text = args.DefaultText,
                        TextWrapping = TextWrapping.Wrap
                    };

                    textBox.Loaded += (_, _) =>
                    {
                        textBox.Focus(FocusState.Programmatic);
                        textBox.SelectAll();
                    };
                }

                var messageBlock = new TextBlock
                {
                    Text = args.Kind == CoreWebView2ScriptDialogKind.Beforeunload &&
                           string.IsNullOrWhiteSpace(args.Message)
                        ? LocalizerExtensions.GetLocalizedString("LeaveThisPageDescription")
                        : args.Message,
                    TextWrapping = TextWrapping.Wrap
                };

                var dialog = new ContentDialog
                {
                    Title =
                        args.Kind == CoreWebView2ScriptDialogKind.Beforeunload
                            ? LocalizerExtensions.GetLocalizedString("LeaveThisPageTitle")
                            : null,
                    Content =
                        args.Kind == CoreWebView2ScriptDialogKind.Prompt
                            ? new StackPanel
                            {
                                Spacing = 12,
                                Children = {
                                    messageBlock,
                                    textBox!
                                }
                            }
                            : messageBlock,

                    PrimaryButtonText =
                        args.Kind == CoreWebView2ScriptDialogKind.Beforeunload
                            ? LocalizerExtensions.GetLocalizedString("Leave")
                            : "OK",
                    DefaultButton = ContentDialogButton.Primary,
                    XamlRoot = webView.XamlRoot,
                    RequestedTheme = RootGrid.RequestedTheme,
                    Style = (Style)Application.Current.Resources["FixedContentDialogStyle"],
                };

                if (args.Kind is CoreWebView2ScriptDialogKind.Confirm
                    or CoreWebView2ScriptDialogKind.Prompt
                    or CoreWebView2ScriptDialogKind.Beforeunload)
                {
                    dialog.CloseButtonText = LocalizerExtensions.GetLocalizedString("Cancel");
                }

                var result = await dialog.ShowAsync();

                if (result == ContentDialogResult.Primary)
                {
                    if (args.Kind ==
                        CoreWebView2ScriptDialogKind.Prompt)
                    {
                        args.ResultText = textBox!.Text;
                    }

                    args.Accept();
                    accepted = true;
                }
            }
            finally
            {
                deferral.Complete();

                if (args.Kind == CoreWebView2ScriptDialogKind.Beforeunload &&
                    !accepted &&
                    webView.Tag is BrowserTab tab)
                {
                    tab.PendingCloseNavigationCanceled?.TrySetResult(true);
                }
            }
        };
    }

    private void ConfigureScreenCaptureHandling(
        CoreWebView2 core,
        WebView2 webView)
    {
        core.ScreenCaptureStarting += async (_, args) =>
        {
            System.Diagnostics.Debug.WriteLine("We have to wait for the WebView2 angels to implement a feature for hiding the native picker so that we could implement our own! We can only pray.");
        };
    }
}
