using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

using PDFiumSharp;
using PDFiumSharp.Enums;

using WinUI3Localizer;

using FluentBrowser.Shared;

using SelectionCanvas = Microsoft.UI.Xaml.Controls.Canvas;

namespace FluentBrowser.Pages;

public sealed partial class PdfViewer
{
    private readonly List<SelectionCanvas> _findCanvases = [];
    private readonly List<(int Page, int Start, int Count)> _findMatches = [];
    private int _activeMatch = -1;
    private string _findTerm = "";
    private bool _findCase, _findWord;

    public event EventHandler? FindRequested;
    public event EventHandler? SaveRequested;
    public event EventHandler? FindResultsChanged;
    public int MatchCount => _findMatches.Count;
    public int ActiveMatchIndex => _activeMatch + 1;
    public bool IsFindOpen { set => FindButton.IsChecked = value; }
    public byte[] GetDocumentBytes() => _documentBytes is null ? [] : (byte[])_documentBytes.Clone();

    private void FindButton_Click(object sender, RoutedEventArgs e) => FindRequested?.Invoke(this, EventArgs.Empty);
    private void SaveButton_Click(object sender, RoutedEventArgs e) => SaveRequested?.Invoke(this, EventArgs.Empty);

    private async void InfoButton_Click(object sender, RoutedEventArgs e)
    {
        // i hate dealing with xaml in code
        static StackPanel CreateMetadataField(string label, string value)
        {
            return new StackPanel
            {
                Children =
                {
                    new TextBlock
                    {
                        Text = LocalizerExtensions.GetLocalizedString(label),
                        Foreground = (SolidColorBrush)Application.Current.Resources["TextFillColorSecondaryBrush"],
                        Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"]
                    },
                    new TextBlock
                    {
                        Text = value,
                        IsTextSelectionEnabled = true,
                        TextWrapping = TextWrapping.Wrap
                    }
                }
            };
        }

        var content = new CommunityToolkit.WinUI.Controls.WrapPanel
        {
            HorizontalSpacing = 16,
            VerticalSpacing = 12,

            Children =
            {
                CreateMetadataField("FileName", DocumentFileName),
                CreateMetadataField("FileSize", Helpers.FormatFileSize(_documentBytes?.LongLength ?? 0))
            }
        };

        if (!string.IsNullOrEmpty(_documentTitle))
            content.Children.Add(CreateMetadataField("Title", _documentTitle));

        if (!string.IsNullOrEmpty(_documentAuthor))
            content.Children.Add(CreateMetadataField("DocAuthor", _documentAuthor));

        if (!string.IsNullOrEmpty(_documentCreator))
            content.Children.Add(CreateMetadataField("DocCreator", _documentCreator));

        if (!string.IsNullOrEmpty(_documentProducer))
            content.Children.Add(CreateMetadataField("DocProducer", _documentProducer));

        if (!string.IsNullOrEmpty(_documentSubject))
            content.Children.Add(CreateMetadataField("Subject", _documentSubject));

        if (!string.IsNullOrEmpty(_documentKeywords))
            content.Children.Add(CreateMetadataField("Keywords", _documentKeywords));

        if (TryParsePdfDate(_documentCreationDate, out var creationDate))
            content.Children.Add(CreateMetadataField(
                "CreationDate",
                Helpers.FormatDate(creationDate.ToLocalTime().ToString("O", CultureInfo.InvariantCulture)) ?? string.Empty));

        if (TryParsePdfDate(_documentModDate, out var modificationDate))
            content.Children.Add(CreateMetadataField(
                "ModDate",
                Helpers.FormatDate(modificationDate.ToLocalTime().ToString("O", CultureInfo.InvariantCulture)) ?? string.Empty));

        var dialog = new ContentDialog
        {
            Title = LocalizerExtensions.GetLocalizedString("DocProperties"),
            Content = content,
            XamlRoot = XamlRoot,
            CloseButtonText = "OK",
            Style = (Style)Application.Current.Resources["FixedContentDialogStyle"]
        };

        await dialog.ShowAsync();
    }

    private static bool TryParsePdfDate(string? value, out DateTimeOffset result)
    {
        result = default;

        if (string.IsNullOrWhiteSpace(value))
            return false;

        value = value.Trim().TrimEnd('\0');

        if (value.StartsWith("D:", StringComparison.Ordinal))
            value = value[2..];

        int zoneIndex = value.Length;

        for (int i = 0; i < value.Length; i++)
        {
            if (value[i] is '+' or '-' or 'Z')
            {
                zoneIndex = i;
                break;
            }
        }

        var date = value.AsSpan(0, zoneIndex);
        var zone = value.AsSpan(zoneIndex);

        if (date.Length is not (4 or 6 or 8 or 10 or 12 or 14))
            return false;

        if (!IsAsciiDigits(date))
            return false;

        int year = int.Parse(date[..4], CultureInfo.InvariantCulture);
        int month = date.Length >= 6
            ? int.Parse(date.Slice(4, 2), CultureInfo.InvariantCulture) : 1;
        int day = date.Length >= 8
            ? int.Parse(date.Slice(6, 2), CultureInfo.InvariantCulture) : 1;
        int hour = date.Length >= 10
            ? int.Parse(date.Slice(8, 2), CultureInfo.InvariantCulture) : 0;
        int minute = date.Length >= 12
            ? int.Parse(date.Slice(10, 2), CultureInfo.InvariantCulture) : 0;
        int second = date.Length >= 14
            ? int.Parse(date.Slice(12, 2), CultureInfo.InvariantCulture) : 0;

        var offset = TimeSpan.Zero;

        if (!zone.IsEmpty && zone[0] != 'Z')
        {
            if ((zone[0] != '+' && zone[0] != '-') ||
                zone.Length < 4 || zone[3] != '\'')
                return false;

            var hoursText = zone.Slice(1, 2);
            if (!IsAsciiDigits(hoursText))
                return false;

            int offsetHours = int.Parse(hoursText, CultureInfo.InvariantCulture);
            int offsetMinutes = 0;

            var minutesText = zone[4..];

            if (minutesText.Length == 3 && minutesText[2] == '\'')
                minutesText = minutesText[..2];

            if (!minutesText.IsEmpty)
            {
                if (minutesText.Length != 2 || !IsAsciiDigits(minutesText))
                    return false;

                offsetMinutes = int.Parse(minutesText, CultureInfo.InvariantCulture);
            }

            if (offsetMinutes > 59 ||
                offsetHours > 14 ||
                (offsetHours == 14 && offsetMinutes != 0))
                return false;

            offset = new TimeSpan(offsetHours, offsetMinutes, 0);

            if (zone[0] == '-')
                offset = -offset;
        }
        else if (!zone.IsEmpty && !zone.SequenceEqual("Z") && !zone.SequenceEqual("Z00'00'"))
            return false;

        try
        {
            result = new DateTimeOffset(
                year, month, day, hour, minute, second, offset);

            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static bool IsAsciiDigits(ReadOnlySpan<char> value)
    {
        foreach (char c in value)
        {
            if (c < '0' || c > '9')
                return false;
        }

        return true;
    }

    public void FindText(string term, bool matchCase, bool matchWord)
    {
        _findTerm = term;
        _findCase = matchCase;
        _findWord = matchWord;
        if (!_pagesReady) return;
        CollectMatches(reverse: false);
        _activeMatch = _findMatches.Count > 0 ? 0 : -1;
        ShowFindMatches();
    }

    private void CollectMatches(bool reverse)
    {
        _findMatches.Clear();
        if (_documentBytes is null || string.IsNullOrEmpty(_findTerm))
            return;

        try
        {
            using var document = new PdfDocument(_documentBytes, 0, _documentBytes.Length, null);
            SearchFlags flags = 0;
            if (_findCase) flags |= SearchFlags.MatchCase;
            if (_findWord) flags |= SearchFlags.MatchWholeWord;
            for (int n = 0; n < document.Pages.Count; n++)
            {
                int i = reverse ? document.Pages.Count - 1 - n : n;
                using var page = document.Pages[i];
                var text = PDFium.FPDFText_LoadPage(page.Handle);
                if (text.IsNull) continue;
                try
                {
                    var search = PDFium.FPDFText_FindStart(text, _findTerm, flags,
                        reverse ? PDFium.FPDFText_CountChars(text) : 0);
                    if (search.IsNull) continue;
                    try
                    {
                        while (reverse ? PDFium.FPDFText_FindPrev(search) : PDFium.FPDFText_FindNext(search))
                            _findMatches.Add((i, PDFium.FPDFText_GetSchResultIndex(search),
                                PDFium.FPDFText_GetSchCount(search)));
                    }
                    finally { PDFium.FPDFText_FindClose(search); }
                }
                finally { PDFium.FPDFText_ClosePage(text); }
            }
            if (reverse) _findMatches.Reverse();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"PDF search failed: {ex}");
            _findMatches.Clear();
        }
    }

    public void FindNext()
    {
        if (MatchCount == 0) return;
        _activeMatch = (_activeMatch + 1) % MatchCount;
        ShowFindMatches();
    }

    public void FindPrevious()
    {
        if (MatchCount == 0) return;
        int next = (_activeMatch - 1 + MatchCount) % MatchCount;
        CollectMatches(reverse: true);
        _activeMatch = Math.Min(next, MatchCount - 1);
        ShowFindMatches();
    }

    public void StopFind() => FindText("", false, false);

    private static readonly SolidColorBrush FindBrush = new(Windows.UI.Color.FromArgb(120, 255, 195, 0));
    private static readonly SolidColorBrush ActiveFindBrush = new(Windows.UI.Color.FromArgb(170, 255, 115, 0));

    private void ShowFindMatches()
    {
        foreach (var canvas in _findCanvases) canvas.Children.Clear();
        for (int i = 0; i < MatchCount; i++)
        {
            var match = _findMatches[i];
            if (match.Page >= _selectionPages.Count) continue;
            foreach (var rect in _selectionPages[match.Page].Text.GetRangeRects(match.Start, match.Count))
            {
                var highlight = new Rectangle
                {
                    Width = rect.Width, Height = rect.Height,
                    Fill = i == _activeMatch ? ActiveFindBrush : FindBrush,
                    IsHitTestVisible = false
                };
                SelectionCanvas.SetLeft(highlight, rect.X);
                SelectionCanvas.SetTop(highlight, rect.Y);
                _findCanvases[match.Page].Children.Add(highlight);
                if (i == _activeMatch)
                {
                    var point = _selectionPages[match.Page].Layer.TransformToVisual(DocumentScroller)
                        .TransformPoint(new Windows.Foundation.Point(rect.X, rect.Y));
                    DocumentScroller.ChangeView(null, Math.Max(0,
                        DocumentScroller.VerticalOffset + point.Y - DocumentScroller.ViewportHeight / 3), null, true);
                }
            }
        }
        FindResultsChanged?.Invoke(this, EventArgs.Empty);
    }
}
