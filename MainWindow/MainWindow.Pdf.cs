using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using FluentBrowser.Pages;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace FluentBrowser;

public sealed partial class MainWindow
{
    private bool _pdfSavePickerOpen;

    private async Task SavePdfAsync(PdfViewer viewer, WebView2 webView)
    {
        if (_pdfSavePickerOpen) return;
        _pdfSavePickerOpen = true;
        try
        {
            string name = webView.Source is Uri uri
                ? Path.GetFileNameWithoutExtension(Uri.UnescapeDataString(uri.AbsolutePath))
                : string.Empty;
            var picker = new FileSavePicker
            {
                SuggestedFileName = string.IsNullOrWhiteSpace(name) ? "Document" : name
            };
            picker.FileTypeChoices.Add("PDF", new List<string> { ".pdf" });
            InitializeWithWindow.Initialize(picker, GetWindowHandle());
            StorageFile? file = await picker.PickSaveFileAsync();
            if (file is not null)
                await FileIO.WriteBytesAsync(file, viewer.GetDocumentBytes());
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"PDF save failed: {ex}");
        }
        finally { _pdfSavePickerOpen = false; }
    }
}
