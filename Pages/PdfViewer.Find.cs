using System;
using System.Collections.Generic;
using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using PDFiumSharp;
using PDFiumSharp.Enums;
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
            using var document = new PdfDocument(_documentBytes);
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
