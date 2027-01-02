using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;

using FluentBrowser.Shared;

using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;

using PDFiumSharp;
using PDFiumSharp.Types;

using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.System;

using WinUI3Localizer;

using SelectionCanvas = Microsoft.UI.Xaml.Controls.Canvas;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;

namespace FluentBrowser.Pages;

public sealed partial class PdfViewer : IDisposable
{
    private const double PointsToDip = 96.0 / 72.0;
    private const double SelectionTolerance = 8;
    private const double SelectionDragThreshold = 4;
    private const double AutoScrollMargin = 32;

    private static readonly SolidColorBrush SelectionBrush =
        new(Windows.UI.Color.FromArgb(110, 0, 120, 215));

    private byte[]? _documentBytes;
    private string _documentTitle = string.Empty;
    private string _documentAuthor = string.Empty;
    private string _documentCreator = string.Empty;
    private string _documentProducer = string.Empty;
    private string _documentSubject = string.Empty;
    private string _documentKeywords = string.Empty;
    private string _documentCreationDate = string.Empty;
    private string _documentModDate = string.Empty;

    private bool _disposed;
    private int _pageCount;
    private int _rotation;
    private bool _loaded;

    private readonly List<ZoomPage> _zoomPages = [];
    private readonly ObservableCollection<PageThumbnail> _pageThumbnails = [];
    private bool _syncingThumbnail;

    public sealed class PageThumbnail(int number, BitmapImage image, double width, double height) : INotifyPropertyChanged
    {
        public int Number { get; } = number;
        public BitmapImage Image { get; } = image;
        public int Angle { get; private set; }
        private bool Swapped => Angle % 180 != 0;
        public double FrameHeight => 128 * (Swapped ? width / height : height / width);
        public double ImageWidth => Swapped ? FrameHeight : 128;
        public double ImageHeight => Swapped ? 128 : FrameHeight;
        public double ImageLeft => (128 - ImageWidth) / 2;
        public double ImageTop => (FrameHeight - ImageHeight) / 2;
        public event PropertyChangedEventHandler? PropertyChanged;

        public void SetRotation(int angle)
        {
            Angle = angle;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        }
    }
    private bool _pagesReady;
    private bool _refreshingImages;
    private double _zoomPercentage = 100;
    private double _strokeScale;
    private double? _requestedZoom;
    private DispatcherQueueTimer? _imageRefreshTimer;

    private int _currentPage; // zero-based
    private int? _pendingPage; // requested before it finished loading
    private double? _navigationOffset; // where page navigation last scrolled to
    private bool _updatingPageNumber;

    private readonly List<SelectionPage> _selectionPages = [];
    private (int Page, int Caret) _anchor;
    private (int Page, int Caret) _focus;
    private uint? _selectionPointerId;
    private bool _isSelecting;
    private Point _dragStart; // relative to the visible area of DocumentScroller
    private Point _dragPoint; // relative to the visible area of DocumentScroller
    private DispatcherQueueTimer? _autoScrollTimer;
    private (int Page, int Start, int End, long Deadline)? _pendingWord;
    private DispatcherQueueTimer? _wordTimer;
    private bool _followingWord;
    private (int Page, int Caret) _pressPosition;

    public event EventHandler? RenderFailed;
    public event EventHandler? RenderCompleted;
    public event EventHandler? ZoomChanged;

    public double ZoomPercentage => _zoomPercentage;
    public string SelectedText => BuildSelectedText();
    private bool HasSelection => _anchor != _focus;
    private bool _selectAllPending;

    public PdfViewer()
    {
        InitializeComponent();
        PagesItemsView.ItemsSource = _pageThumbnails;

        IsTabStop = true;
        AddHandler(UIElement.PointerPressedEvent,
            new PointerEventHandler(OnViewerPointerPressed), true);

        var copyAccelerator = new KeyboardAccelerator
        {
            Key = VirtualKey.C,
            Modifiers = VirtualKeyModifiers.Control
        };

        copyAccelerator.Invoked += (_, args) =>
        {
            if (!HasSelection)
                return;

            CopySelectionToClipboard();
            args.Handled = true;
        };

        KeyboardAccelerators.Add(copyAccelerator);

        var selectAllAccelerator = new KeyboardAccelerator
        {
            Key = VirtualKey.A,
            Modifiers = VirtualKeyModifiers.Control
        };
        selectAllAccelerator.Invoked += (_, args) =>
        {
            if (_pagesReady)
                SelectAllText();
            else
                _selectAllPending = true;

            args.Handled = true;
        };
        KeyboardAccelerators.Add(selectAllAccelerator);

        DocumentScroller.ViewChanged += (_, args) =>
        {
            SyncZoomFromScroller();
            TrackCurrentPage(args.IsIntermediate);
            UpdateDragSelection();

            if (!args.IsIntermediate)
                ScheduleImageRefresh();
        };

        Localizer.Get().LanguageChanged += OnLanguageChanged;
    }

    public string DocumentFileName { get; private set; } = string.Empty;

    public PdfViewer(byte[] documentBytes, string fileName = "") : this()
    {
        _documentBytes = documentBytes ?? throw new ArgumentNullException(nameof(documentBytes));
        DocumentFileName = fileName;
    }

    #region loading

    private async void PdfViewer_Loaded(object sender, RoutedEventArgs e)
    {
        if (_disposed || _loaded || _documentBytes is null)
            return;

        _loaded = true;

        try
        {
            using var document = new PdfDocument(_documentBytes, 0, _documentBytes.Length, null);

            _documentTitle = PDFium.FPDF_GetMetaText(document.Handle, "Title");
            _documentAuthor = PDFium.FPDF_GetMetaText(document.Handle, "Author");
            _documentCreator = PDFium.FPDF_GetMetaText(document.Handle, "Creator");
            _documentProducer = PDFium.FPDF_GetMetaText(document.Handle, "Producer");
            _documentSubject = PDFium.FPDF_GetMetaText(document.Handle, "Subject");
            _documentKeywords = PDFium.FPDF_GetMetaText(document.Handle, "Keywords");
            _documentCreationDate = PDFium.FPDF_GetMetaText(document.Handle, "CreationDate");
            _documentModDate = PDFium.FPDF_GetMetaText(document.Handle, "ModDate");

            Debug.WriteLine(_documentCreationDate);
            Debug.WriteLine(_documentModDate);

            _pageCount = document.Pages.Count;
            UpdatePageCount();
            CurrentPageNumberBox.Maximum = Math.Max(1, _pageCount);
            ShowPageNumber(0);

            for (int index = 0; index < document.Pages.Count; index++)
            {
                using var page = document.Pages[index];

                double scale = PointsToDip * PagesPanel.XamlRoot.RasterizationScale;
                double pageWidth = page.Width * PointsToDip;
                double pageHeight = page.Height * PointsToDip;

                var imageSource = await RenderPageAsync(
                    page,
                    Math.Max(1, (int)Math.Ceiling(page.Width * scale)),
                    Math.Max(1, (int)Math.Ceiling(page.Height * scale)));

                if (_disposed)
                    return;

                PageText pageText;

                try
                {
                    pageText = ExtractPageText(page);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[pdf] text extraction failed for page {index + 1}: {ex}");
                    pageText = PageText.Empty();
                }

                AddPage(imageSource, pageText, pageWidth, pageHeight);

                if (_pendingPage is int pending)
                    ScrollToPage(pending);
            }

            _pagesReady = true;
            if (!string.IsNullOrEmpty(_findTerm))
                FindText(_findTerm, _findCase, _findWord);
            if (_selectAllPending)
                SelectAllText();
            ScheduleImageRefresh();
            RenderCompleted?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[pdf] rendering failed: {ex}");
            RenderFailed?.Invoke(this, EventArgs.Empty);
        }
    }

    private void UpdatePageCount()
    {
        NumberOfPagesText.Text = string.Format(
            LocalizerExtensions.GetLocalizedString("NumberOfTotal"),
            _pageCount
        );
    }

    private void OnLanguageChanged(
        object? sender,
        LanguageChangedEventArgs e)
    {
        UpdatePageCount();
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        Localizer.Get().LanguageChanged -= OnLanguageChanged;
        _imageRefreshTimer?.Stop();
        if (_imageRefreshTimer is not null)
            _imageRefreshTimer.Tick -= RefreshVisibleImage;
        _autoScrollTimer?.Stop();
        _wordTimer?.Stop();
        if (_wordTimer is not null)
            _wordTimer.Tick -= WordTimer_Tick;
        _imageRefreshTimer = null;
        _autoScrollTimer = null;
        _wordTimer = null;

        _documentBytes = null;
        PagesItemsView.ItemsSource = null;
        PagesPanel.Children.Clear();
        _pageThumbnails.Clear();
        _zoomPages.Clear();
        _selectionPages.Clear();
        _findCanvases.Clear();
        _findMatches.Clear();
        _findTerm = string.Empty;
        RenderCompleted = null;
        RenderFailed = null;
        ZoomChanged = null;
        FindRequested = null;
        SaveRequested = null;
        FindResultsChanged = null;
    }

    private static async Task<BitmapImage> RenderPageAsync(PdfPage page, int width, int height)
    {
        using var bitmap = new PDFiumBitmap(width, height, false);
        bitmap.Fill(new FPDF_COLOR(255, 255, 255, 255));
        page.Render(bitmap);

        using var bmpStream = bitmap.AsBmpStream(96, 96);
        using var stream = new MemoryStream();

        bmpStream.CopyTo(stream);
        stream.Position = 0;

        using var randomAccess = stream.AsRandomAccessStream();

        var image = new BitmapImage();
        await image.SetSourceAsync(randomAccess);
        return image;
    }

    private void AddPage(BitmapImage imageSource, PageText pageText, double width, double height)
    {
        var image = new Image
        {
            Source = imageSource,
            Width = width,
            Height = height,
            Stretch = Stretch.Fill
        };

        var selectionCanvas = new SelectionCanvas
        {
            Width = width,
            Height = height,
            IsHitTestVisible = false
        };

        var selectionLayer = new SelectionGrid
        {
            FlowDirection = FlowDirection.LeftToRight,
            Width = width,
            Height = height,
            Background = new SolidColorBrush(Colors.Transparent),
            HorizontalAlignment = HorizontalAlignment.Center
        };

        var findCanvas = new SelectionCanvas { Width = width, Height = height, IsHitTestVisible = false };
        _findCanvases.Add(findCanvas);
        selectionLayer.Children.Add(findCanvas);
        selectionLayer.Children.Add(selectionCanvas);

        var pageContainer = new Grid
        {
            Width = width,
            Height = height,
            HorizontalAlignment = HorizontalAlignment.Center
        };

        pageContainer.Children.Add(image);
        pageContainer.Children.Add(selectionLayer);
        var rotationHost = new SelectionCanvas { Width = width, Height = height, HorizontalAlignment = HorizontalAlignment.Center };
        rotationHost.Children.Add(pageContainer);
        var border = new Border
        {
            UseLayoutRounding = false,
            BorderThickness = new Thickness(1 / (XamlRoot.RasterizationScale * DocumentScroller.ZoomFactor)), // is there a more efficient way to get the reciprocal of a number or just simply make the stroke of something stay static? this is called a lot anyway
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = rotationHost
        };
        border.SetThemeResourceBinding(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");

        _zoomPages.Add(new ZoomPage(pageContainer, image, border, width, height));
        ApplyPageRotation(_zoomPages[^1], rotationHost);
        var thumbnail = new PageThumbnail(_zoomPages.Count, imageSource, width, height);
        thumbnail.SetRotation(_rotation * 90);
        _pageThumbnails.Add(thumbnail);
        if (_pageThumbnails.Count == 1)
            ShowPageNumber(0);
        AddSelectionPage(selectionLayer, selectionCanvas, pageText);
        PagesPanel.Children.Add(border);
    }

    #endregion

    #region zoom

    public void SetZoomPercentage(double percentage)
    {
        if (!double.IsFinite(percentage))
            return;

        percentage = Math.Clamp(Math.Round(percentage, MidpointRounding.AwayFromZero), 25, 500);

        if (percentage == _zoomPercentage)
            return;

        _requestedZoom = percentage;
        _zoomPercentage = percentage;

        bool changed = DocumentScroller.ChangeView(
            null, null, (float)(percentage / 100), disableAnimation: true);

        if (!changed)
        {
            _requestedZoom = null;
            SyncZoomFromScroller();
        }

        ScheduleImageRefresh();
        ZoomChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SyncZoomFromScroller()
    {
        double strokeScale = DocumentScroller.ZoomFactor * (XamlRoot?.RasterizationScale ?? 1);
        if (strokeScale > 0 && Math.Abs(strokeScale - _strokeScale) > 0.0001)
        {
            _strokeScale = strokeScale;
            foreach (var page in _zoomPages)
                page.Border.BorderThickness = new Thickness(1 / strokeScale);
        }

        double actual = Math.Round(DocumentScroller.ZoomFactor * 100, MidpointRounding.AwayFromZero);

        if (_requestedZoom is double requested && Math.Abs(actual - requested) > 0.5)
            return;

        _requestedZoom = null;

        if (actual == _zoomPercentage)
            return;

        _zoomPercentage = actual;
        ZoomChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ScheduleImageRefresh()
    {
        if (!_pagesReady || _requestedZoom is null &&
            _zoomPercentage <= 100 && !_zoomPages.Exists(p => p.RenderScale > 1))
            return;

        if (_imageRefreshTimer is null)
        {
            _imageRefreshTimer = DispatcherQueue.CreateTimer();
            _imageRefreshTimer.Interval = TimeSpan.FromMilliseconds(200);
            _imageRefreshTimer.Tick += RefreshVisibleImage;
        }

        _imageRefreshTimer.Stop();
        _imageRefreshTimer.Start();
    }

    private async void RefreshVisibleImage(DispatcherQueueTimer sender, object args)
    {
        sender.Stop();

        if (_refreshingImages || _documentBytes is null || XamlRoot is null)
            return;

        _requestedZoom = null;
        SyncZoomFromScroller();
        _refreshingImages = true;

        try
        {
            for (int i = 0; i < _zoomPages.Count; i++)
            {
                var page = _zoomPages[i];
                double dpi = XamlRoot.RasterizationScale;
                double baseWidth = page.Width * dpi, baseHeight = page.Height * dpi;
                double cap = Math.Min(8192 / Math.Max(baseWidth, baseHeight),
                    Math.Sqrt(16_000_000 / (baseWidth * baseHeight)));
                double scale = Math.Min(Math.Max(1, _zoomPercentage / 100), cap);

                if (Math.Abs(page.RenderScale - scale) < 0.001)
                    continue;

                var transform = page.Border.TransformToVisual(DocumentScroller);
                var origin = transform.TransformPoint(new Point(0, 0));
                var end = transform.TransformPoint(new Point(page.Border.ActualWidth, page.Border.ActualHeight));

                if (origin.Y > DocumentScroller.ViewportHeight ||
                    end.Y < 0 || origin.X > DocumentScroller.ViewportWidth || end.X < 0)
                    continue;

                using var document = new PdfDocument(_documentBytes, 0, _documentBytes.Length, null);
                using var pdfPage = document.Pages[i];

                var image = await RenderPageAsync(
                    pdfPage,
                    Math.Max(1, (int)Math.Ceiling(baseWidth * scale)),
                    Math.Max(1, (int)Math.Ceiling(baseHeight * scale)));

                if (_disposed)
                    return;

                page.Image.Source = image;

                sender.Start();
                break;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[pdf] zoom rendering failed: {ex}");
        }
        finally
        {
            _refreshingImages = false;
        }
    }

    #endregion

    #region page navigation

    private void CurrentPageNumberBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_updatingPageNumber || _pageCount == 0)
            return;

        if (double.IsNaN(args.NewValue))
        {
            ShowPageNumber(_currentPage);
            return;
        }

        int index = (int)Math.Clamp(Math.Round(args.NewValue), 1, _pageCount) - 1;
        ShowPageNumber(index);
        ScrollToPage(index);
    }

    private void ShowPageNumber(int index)
    {
        _currentPage = index;

        _updatingPageNumber = true;
        CurrentPageNumberBox.Value = index + 1;
        _updatingPageNumber = false;
        if (index < _pageThumbnails.Count && !ReferenceEquals(PagesItemsView.SelectedItem, _pageThumbnails[index]))
        {
            _syncingThumbnail = true;
            try { PagesItemsView.Select(index); }
            finally { _syncingThumbnail = false; }
        }
    }

    private void ShowPagesGrid(object sender, RoutedEventArgs e)
    {
        PagesGrid.Visibility = Visibility.Visible;
    }

    private void HidePagesGrid(object sender, RoutedEventArgs e)
    {
        PagesGrid.Visibility = Visibility.Collapsed;
    }

    private void PagesItemsView_SelectionChanged(ItemsView sender, ItemsViewSelectionChangedEventArgs args)
    {
        if (_syncingThumbnail || sender.SelectedItem is not PageThumbnail page)
            return;

        int index = page.Number - 1;
        if (index == _currentPage)
            return;

        ShowPageNumber(index);
        ScrollToPage(index);
    }

    private void ScrollToPage(int index)
    {
        if (_zoomPages.Count < Math.Min(index + 2, _pageCount))
        {
            _pendingPage = index;
            return;
        }

        _pendingPage = null;
        DocumentScroller.UpdateLayout();

        double target = Math.Clamp(
            DocumentScroller.VerticalOffset + PageCenter(index) - DocumentScroller.ViewportHeight / 2,
            0,
            DocumentScroller.ScrollableHeight);

        _navigationOffset = target;
        if (!DocumentScroller.ChangeView(null, target, null, disableAnimation: false))
            _navigationOffset = null;
    }

    private double PageCenter(int index)
    {
        var page = _zoomPages[index].Border;

        return page.TransformToVisual(DocumentScroller)
            .TransformPoint(new Point(0, page.ActualHeight / 2)).Y;
    }

    private void TrackCurrentPage(bool isIntermediate)
    {
        if (_pendingPage.HasValue || _zoomPages.Count == 0)
            return;

        // Keep the requested indicator through every intermediate animation frame.
        if (_navigationOffset is double offset)
        {
            if (isIntermediate)
                return;

            _navigationOffset = null;
            if (Math.Abs(DocumentScroller.VerticalOffset - offset) < 1)
                return;
        }

        int last = _zoomPages.Count - 1;
        int index = Math.Min(_currentPage, last);

        if (DocumentScroller.VerticalOffset < 1)
        {
            index = 0;
        }
        else if (DocumentScroller.VerticalOffset > DocumentScroller.ScrollableHeight - 1)
        {
            index = last;
        }
        else
        {
            double middle = DocumentScroller.ViewportHeight / 2;

            // Scrolling down: the next page's midpoint has passed the middle of the view.
            while (index < last && PageCenter(index + 1) <= middle)
                index++;

            // Scrolling up: the same rule for the previous page.
            while (index > 0 && PageCenter(index - 1) >= middle)
                index--;
        }

        ShowPageNumber(index);
    }

    #endregion

    #region text extraction

    private const string LooseBox = "FPDFText_GetLooseCharBox";

    [DllImport("pdfium_x64", EntryPoint = LooseBox, CallingConvention = CallingConvention.Cdecl)]
    private static extern int LooseBoxX64(FPDF_TEXTPAGE page, int index, out FS_RECTF rect);

    [DllImport("pdfium_x86", EntryPoint = LooseBox, CallingConvention = CallingConvention.Cdecl)]
    private static extern int LooseBoxX86(FPDF_TEXTPAGE page, int index, out FS_RECTF rect);

    [DllImport("pdfium_ARM64", EntryPoint = LooseBox, CallingConvention = CallingConvention.Cdecl)]
    private static extern int LooseBoxArm64(FPDF_TEXTPAGE page, int index, out FS_RECTF rect);

    private static bool TryGetLooseCharBox(FPDF_TEXTPAGE page, int index, out FS_RECTF rect) =>
        RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => LooseBoxX64(page, index, out rect) != 0,
            Architecture.X86 => LooseBoxX86(page, index, out rect) != 0,
            _ => LooseBoxArm64(page, index, out rect) != 0
        };

    private static PageText ExtractPageText(PdfPage page)
    {
        var textPage = PDFium.FPDFText_LoadPage(page.Handle);

        if (textPage.IsNull)
            return PageText.Empty();

        try
        {
            int characterCount = PDFium.FPDFText_CountChars(textPage);

            if (characterCount <= 0)
                return PageText.Empty();

            string text = PDFium.FPDFText_GetText(textPage, 0, characterCount);

            var boxes = new TextRect[characterCount];

            for (int i = 0; i < characterCount; i++)
            {
                if (!TryGetLooseCharBox(textPage, i, out var rect) ||
                    rect.Right <= rect.Left || rect.Top <= rect.Bottom)
                    continue;

                boxes[i] = new TextRect(
                    rect.Left * PointsToDip,
                    (page.Height - rect.Top) * PointsToDip,
                    (rect.Right - rect.Left) * PointsToDip,
                    (rect.Top - rect.Bottom) * PointsToDip);
            }

            var line = new List<int>();

            for (int i = 0; i < boxes.Length; i++)
            {
                if (i < text.Length && text[i] is '\r' or '\n')
                {
                    NormalizeLine(boxes, line);
                    continue;
                }

                var box = boxes[i];

                if (box.Width <= 0 || box.Height <= 0)
                    continue;

                if (line.Count > 0 && box.X + box.Width < boxes[line[^1]].X)
                    NormalizeLine(boxes, line);

                line.Add(i);
            }

            NormalizeLine(boxes, line);

            return new PageText(text, boxes);
        }
        finally
        {
            PDFium.FPDFText_ClosePage(textPage);
        }
    }

    private static void NormalizeLine(TextRect[] boxes, List<int> line)
    {
        if (line.Count == 0)
            return;

        double top = double.MaxValue;
        double bottom = double.MinValue;

        foreach (int i in line)
        {
            top = Math.Min(top, boxes[i].Y);
            bottom = Math.Max(bottom, boxes[i].Y + boxes[i].Height);
        }

        foreach (int i in line)
            boxes[i] = boxes[i] with { Y = top, Height = bottom - top };

        line.Clear();
    }

    #endregion

    #region selection

    private void OnViewerPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var viewportPoint = e.GetCurrentPoint(DocumentScroller).Position;
        bool inViewport = viewportPoint.X >= 0 && viewportPoint.Y >= 0 &&
            viewportPoint.X < DocumentScroller.ViewportWidth &&
            viewportPoint.Y < DocumentScroller.ViewportHeight;

        if (inViewport)
        {
            foreach (var page in _selectionPages)
            {
                var point = e.GetCurrentPoint(page.Layer).Position;
                if (point.X >= 0 && point.Y >= 0 &&
                    point.X < page.Layer.Width && point.Y < page.Layer.Height)
                    return;
            }
        }

        CancelPendingWord();
        if (HasSelection)
            ClearSelection();
    }

    private void AddSelectionPage(SelectionGrid layer, SelectionCanvas canvas, PageText text)
    {
        int index = _selectionPages.Count;
        _selectionPages.Add(new SelectionPage(layer, canvas, text));

        layer.PointerExited += (_, _) => layer.ShowTextCursor(false);
        layer.PointerPressed += (_, e) => OnSelectionPressed(index, e);
        layer.DoubleTapped += (_, e) => OnWordDoubleTapped(index, e);
        layer.PointerMoved += (_, e) => OnSelectionMoved(index, e);
        layer.PointerReleased += OnSelectionReleased;
        layer.PointerCaptureLost += OnSelectionCaptureLost;
        layer.ContextRequested += (_, e) => OnSelectionContextRequested(index, e);
    }

    private void OnSelectionPressed(int index, PointerRoutedEventArgs e)
    {
        var page = _selectionPages[index];
        var point = e.GetCurrentPoint(page.Layer);
        bool isMouse = e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse;

        if (isMouse && point.Properties.IsRightButtonPressed)
        {
            CancelPendingWord();

            if (HasSelection && !IsInSelection(index, point.Position))
                ClearSelection();
            return;
        }

        if (_selectionPointerId.HasValue ||
            e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Touch ||
            isMouse && !point.Properties.IsLeftButtonPressed)
            return;

        int hit = page.Text.CharIndexAt(point.Position.X, point.Position.Y, 0);

        bool onPendingWord =
            _pendingWord is { } word && Environment.TickCount64 <= word.Deadline &&
            word.Page == index && hit >= word.Start && hit < word.End &&
            _anchor == (index, word.Start) && _focus == (index, word.End);

        if (onPendingWord)
            CancelPendingWord();
        else
            ClearSelection();

        if (!page.Layer.CapturePointer(e.Pointer))
            return;

        _pressPosition = (index, page.Text.CaretIndexAt(point.Position.X, point.Position.Y));

        if (!onPendingWord)
            _anchor = _focus = _pressPosition;

        _followingWord = onPendingWord;
        _dragStart = _dragPoint = e.GetCurrentPoint(DocumentScroller).Position;
        _selectionPointerId = e.Pointer.PointerId;

        Focus(FocusState.Pointer);
        e.Handled = true;
    }

    private bool IsInSelection(int index, Point position)
    {
        var (start, end) = PageRange(index);

        return _selectionPages[index].Text.SelectionContains(
            start, end - start, position.X, position.Y);
    }

    private void OnSelectionMoved(int index, PointerRoutedEventArgs e)
    {
        var page = _selectionPages[index];
        bool dragging = _selectionPointerId == e.Pointer.PointerId;
        var local = e.GetCurrentPoint(page.Layer).Position;

        page.Layer.ShowTextCursor(
            (dragging && _isSelecting) ||
            page.Text.CharIndexAt(local.X, local.Y) >= 0);

        if (!dragging)
            return;

        _dragPoint = e.GetCurrentPoint(DocumentScroller).Position;

        if (!_isSelecting)
        {
            double dx = _dragPoint.X - _dragStart.X;
            double dy = _dragPoint.Y - _dragStart.Y;

            if (dx * dx + dy * dy < SelectionDragThreshold * SelectionDragThreshold)
                return;

            if (_followingWord)
            {
                _followingWord = false;
                _anchor = _focus = _pressPosition;
            }

            CancelPendingWord();
            _isSelecting = true;
            StartAutoScroll();
        }

        UpdateDragSelection();
        e.Handled = true;
    }

    private void OnSelectionReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_selectionPointerId != e.Pointer.PointerId)
            return;

        if (_followingWord && sender is SelectionGrid layer)
        {
            int index = _selectionPages.FindIndex(p => ReferenceEquals(p.Layer, layer));
            if (index >= 0)
            {
                var point = e.GetCurrentPoint(layer).Position;
                int hit = _selectionPages[index].Text.CharIndexAt(point.X, point.Y, 0);
                if (index == _anchor.Page && hit >= _anchor.Caret && hit < _focus.Caret)
                {
                    var (start, end) = _selectionPages[index].Text.LineAt(hit);
                    _anchor = (index, start);
                    _focus = (index, end);
                    RedrawSelection();
                }
            }
        }
        else if (_isSelecting)
        {
            _dragPoint = e.GetCurrentPoint(DocumentScroller).Position;
            UpdateDragSelection();
        }

        EndDrag();
        ((UIElement)sender).ReleasePointerCapture(e.Pointer);
        e.Handled = true;
    }

    private void OnSelectionCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (_selectionPointerId == e.Pointer.PointerId)
            EndDrag();
    }

    private void EndDrag()
    {
        _followingWord = false;
        _isSelecting = false;
        _selectionPointerId = null;
        _autoScrollTimer?.Stop();
    }

    private void OnWordDoubleTapped(int index, DoubleTappedRoutedEventArgs e)
    {
        CancelPendingWord();
        var page = _selectionPages[index];
        var point = e.GetPosition(page.Layer);
        int hit = page.Text.CharIndexAt(point.X, point.Y, 0);
        var (start, end) = page.Text.WordAt(hit);
        if (start == end)
            return;

        _anchor = (index, start);
        _focus = (index, end);
        RedrawSelection();
        _pendingWord = (index, start, end, Environment.TickCount64 + 1000);
        _wordTimer ??= DispatcherQueue.CreateTimer();
        _wordTimer.IsRepeating = false;
        _wordTimer.Interval = TimeSpan.FromSeconds(1);
        _wordTimer.Tick -= WordTimer_Tick;
        _wordTimer.Tick += WordTimer_Tick;
        _wordTimer.Start();
        e.Handled = true;
    }

    private void WordTimer_Tick(DispatcherQueueTimer sender, object args) => CancelPendingWord();

    private void CancelPendingWord()
    {
        _pendingWord = null;
        _wordTimer?.Stop();
    }

    private void UpdateDragSelection()
    {
        if (!_isSelecting)
            return;

        for (int i = 0; i < _selectionPages.Count; i++)
        {
            // Find the page by its on-screen bounds. The text layer's own
            // axes turn with the page, so its Y can't be used for this.
            var frame = _zoomPages[i].Border;
            var bounds = frame.TransformToVisual(DocumentScroller)
                .TransformBounds(new Rect(0, 0, frame.ActualWidth, frame.ActualHeight));
            bool below = _dragPoint.Y > bounds.Bottom;

            if (below && i < _selectionPages.Count - 1)
                continue;

            var page = _selectionPages[i];
            int caret;

            if (_dragPoint.Y < bounds.Top) // in the gap above this page
                caret = 0;
            else if (below) // past the last page
                caret = page.Text.Count;
            else
            {
                var local = DocumentScroller.TransformToVisual(page.Layer).TransformPoint(_dragPoint);
                caret = page.Text.CaretIndexAt(local.X, local.Y);
            }

            _focus = (i, caret);
            break;
        }

        RedrawSelection();
    }

    private void StartAutoScroll()
    {
        if (_autoScrollTimer is null)
        {
            _autoScrollTimer = DispatcherQueue.CreateTimer();
            _autoScrollTimer.Interval = TimeSpan.FromMilliseconds(30);
            _autoScrollTimer.Tick += (_, _) => AutoScroll();
        }

        _autoScrollTimer.Start();
    }

    private void AutoScroll()
    {
        double dx = EdgeDelta(_dragPoint.X, DocumentScroller.ViewportWidth);
        double dy = EdgeDelta(_dragPoint.Y, DocumentScroller.ViewportHeight);

        if (dx == 0 && dy == 0)
            return;

        DocumentScroller.ChangeView(
            DocumentScroller.HorizontalOffset + dx,
            DocumentScroller.VerticalOffset + dy,
            null,
            disableAnimation: true);
    }

    private static double EdgeDelta(double position, double length)
    {
        double past = position < AutoScrollMargin
            ? position - AutoScrollMargin
            : Math.Max(0, position - (length - AutoScrollMargin));

        return Math.Clamp(past * 0.5, -60, 60);
    }

    private ((int Page, int Caret) Start, (int Page, int Caret) End) OrderedSelection() =>
        _anchor.CompareTo(_focus) <= 0 ? (_anchor, _focus) : (_focus, _anchor);

    private (int Start, int End) PageRange(int index)
    {
        var (start, end) = OrderedSelection();

        if (index < start.Page || index > end.Page)
            return (0, 0);

        return (
            index == start.Page ? start.Caret : 0,
            index == end.Page ? end.Caret : _selectionPages[index].Text.Count);
    }

    private void RedrawSelection()
    {
        for (int i = 0; i < _selectionPages.Count; i++)
        {
            var page = _selectionPages[i];
            var range = PageRange(i);

            // Only redraw pages whose selected range has changed.
            if (range == page.Drawn)
                continue;

            page.Drawn = range;
            page.Canvas.Children.Clear();

            foreach (var rectangle in page.Text.GetRangeRects(range.Start, range.End - range.Start))
            {
                var highlight = new Rectangle
                {
                    Width = Math.Max(1, rectangle.Width),
                    Height = Math.Max(1, rectangle.Height),
                    Fill = SelectionBrush,
                    IsHitTestVisible = false
                };

                SelectionCanvas.SetLeft(highlight, rectangle.X);
                SelectionCanvas.SetTop(highlight, rectangle.Y);
                page.Canvas.Children.Add(highlight);
            }
        }
    }

    private string BuildSelectedText()
    {
        var (start, end) = OrderedSelection();
        var text = new StringBuilder();

        for (int i = start.Page; i <= end.Page && i < _selectionPages.Count; i++)
        {
            var (from, to) = PageRange(i);
            string part = _selectionPages[i].Text.GetText(from, to - from);

            if (part.Length == 0)
                continue;

            if (text.Length > 0 && text[^1] != '\n')
                text.Append("\r\n");

            text.Append(part);
        }

        return text.ToString();
    }

    private void SelectAllText()
    {
        CancelPendingWord();
        _selectAllPending = false;
        if (_selectionPages.Count == 0)
            return;

        int last = _selectionPages.Count - 1;
        _anchor = (0, 0);
        _focus = (last, _selectionPages[last].Text.Count);
        RedrawSelection();
    }

    private void SelectPageText(int index)
    {
        CancelPendingWord();
        _anchor = (index, 0);
        _focus = (index, _selectionPages[index].Text.Count);
        RedrawSelection();
    }

    private void RotatePages(int turns)
    {
        _rotation = (_rotation + turns + 4) % 4;
        foreach (var thumbnail in _pageThumbnails)
            thumbnail.SetRotation(_rotation * 90);
        for (int i = 0; i < _zoomPages.Count; i++)
            ApplyPageRotation(_zoomPages[i], (SelectionCanvas)_zoomPages[i].Border.Child);

        ScrollToPage(_currentPage);
    }

    private void ApplyPageRotation(ZoomPage page, SelectionCanvas host)
    {
        bool swapped = _rotation % 2 != 0;
        host.Width = swapped ? page.Height : page.Width;
        host.Height = swapped ? page.Width : page.Height;

        // Center the unrotated page in the host; it then rotates around that center.
        SelectionCanvas.SetLeft(page.View, (host.Width - page.Width) / 2);
        SelectionCanvas.SetTop(page.View, (host.Height - page.Height) / 2);
        page.View.RenderTransform = new RotateTransform
        {
            Angle = _rotation * 90,
            CenterX = page.Width / 2,
            CenterY = page.Height / 2
        };
    }

    private void ClearSelection()
    {
        CancelPendingWord();
        _selectAllPending = false;
        _anchor = _focus = default;
        RedrawSelection();
    }

    private void OnSelectionContextRequested(int index, ContextRequestedEventArgs args)
    {
        var (start, end) = OrderedSelection();

        if (index < start.Page || index > end.Page)
            return;

        var layer = _selectionPages[index].Layer;
        var menu = new MenuFlyout();

        if (HasSelection)
        {
            var copyItem = Helpers.CreateContextMenuItem(
                LocalizerExtensions.GetLocalizedString("Copy"),
                "\uE8C8",
                (_, _) => CopySelectionToClipboard(),
                "Ctrl+C");
            menu.Items.Add(copyItem);

            menu.Items.Add(new MenuFlyoutSeparator());
        }

        var selectAllItem = Helpers.CreateContextMenuItem(
            LocalizerExtensions.GetLocalizedString("SelectAll"),
            null,
            (_, _) => SelectAllText(),
            "Ctrl+A");
        menu.Items.Add(selectAllItem);

        var selectAllOnPageItem = Helpers.CreateContextMenuItem(
            LocalizerExtensions.GetLocalizedString("SelectAllOnPage"),
            null,
            (_, _) => SelectPageText(index));
        menu.Items.Add(selectAllOnPageItem);

        menu.Items.Add(new MenuFlyoutSeparator());

        var rotateItem = Helpers.CreateContextMenuItem<MenuFlyoutSubItem>(
            LocalizerExtensions.GetLocalizedString("Rotate"),
            (string)Application.Current.Resources["RotateRight"]);
        menu.Items.Add(rotateItem);

        var rotateCwItem = Helpers.CreateContextMenuItem(
                LocalizerExtensions.GetLocalizedString("RotateCW"),
                (string)Application.Current.Resources["RotateRight"],
                (_, _) => RotatePages(1));
        rotateItem.Items.Add(rotateCwItem);

        var rotateCcwItem = Helpers.CreateContextMenuItem(
                LocalizerExtensions.GetLocalizedString("RotateCCW"),
                (string)Application.Current.Resources["RotateLeft"],
                (_, _) => RotatePages(-1));
        rotateItem.Items.Add(rotateCcwItem);

        args.Handled = true;

        if (args.TryGetPosition(layer, out var position))
            menu.ShowAt(layer, position);
        else
            menu.ShowAt(layer);
    }

    public void CopySelectionToClipboard()
    {
        string selected = SelectedText;

        if (selected.Length == 0)
            return;

        try
        {
            var package = new DataPackage();
            package.SetText(selected);

            Clipboard.SetContent(package);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[pdf] text copy failed: {ex}");
        }
    }

    #endregion

    #region nested types

    private sealed class ZoomPage(Grid view, Image image, Border border, double width, double height)
    {
        public Border Border { get; } = border;
        public Grid View { get; } = view;
        public Image Image { get; } = image;
        public double Width { get; } = width;
        public double Height { get; } = height;
        public double RenderScale { get; set; } = 1;
    }

    private sealed class SelectionPage(SelectionGrid layer, SelectionCanvas canvas, PageText text)
    {
        public SelectionGrid Layer { get; } = layer;
        public SelectionCanvas Canvas { get; } = canvas;
        public PageText Text { get; } = text;
        public (int Start, int End) Drawn { get; set; }
    }

    private sealed partial class SelectionGrid : Grid
    {
        private static readonly InputCursor TextCursor =
            InputSystemCursor.Create(InputSystemCursorShape.IBeam);

        private bool _showsTextCursor;

        public void ShowTextCursor(bool show)
        {
            if (show == _showsTextCursor)
                return;

            _showsTextCursor = show;
            ProtectedCursor = show ? TextCursor : null;
        }
    }

    private readonly record struct TextRect(
        double X,
        double Y,
        double Width,
        double Height);

    private sealed class PageText
    {
        private readonly TextRect[] _characterBoxes;

        public string Text { get; }
        public int Count => _characterBoxes.Length;

        public PageText(string text, TextRect[] characterBoxes)
        {
            Text = text.Length == characterBoxes.Length
                ? text
                : text.Length > characterBoxes.Length
                    ? text[..characterBoxes.Length]
                    : text.PadRight(characterBoxes.Length);

            _characterBoxes = characterBoxes;
        }

        public static PageText Empty() => new(string.Empty, []);

        public (int Start, int End) WordAt(int index)
        {
            if (index < 0 || index >= Text.Length)
                return (0, 0);

            int[] elements = StringInfo.ParseCombiningCharacters(Text);
            int element = Array.BinarySearch(elements, index);
            if (element < 0)
                element = ~element - 1;

            bool IsWord(int i)
            {
                var category = CharUnicodeInfo.GetUnicodeCategory(Text, elements[i]);
                return category is UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter
                    or UnicodeCategory.TitlecaseLetter or UnicodeCategory.ModifierLetter
                    or UnicodeCategory.OtherLetter or UnicodeCategory.DecimalDigitNumber
                    or UnicodeCategory.LetterNumber or UnicodeCategory.NonSpacingMark
                    or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.ConnectorPunctuation;
            }

            if (!IsWord(element))
                return (0, 0);

            int first = element, last = element + 1;
            while (first > 0 && IsWord(first - 1))
                first--;
            while (last < elements.Length && IsWord(last))
                last++;

            return (elements[first], last < elements.Length ? elements[last] : Text.Length);
        }

        public (int Start, int End) LineAt(int index)
        {
            if (index < 0 || index >= Count)
                return (0, 0);

            bool SameLine(int a, int b)
            {
                var x = _characterBoxes[a];
                var y = _characterBoxes[b];

                double overlap = Math.Min(x.Y + x.Height, y.Y + y.Height) - Math.Max(x.Y, y.Y);
                double gap = Math.Max(0, Math.Max(x.X - y.X - y.Width, y.X - x.X - x.Width));

                return overlap >= Math.Min(x.Height, y.Height) * 0.5 &&
                       gap <= Math.Max(x.Height, y.Height) * 2;
            }

            int start = index, end = index + 1;
            int previous = index;

            for (int i = index - 1; i >= 0 && Text[i] is not ('\r' or '\n'); i--)
            {
                if (_characterBoxes[i].Height > 0)
                {
                    if (!SameLine(i, previous))
                        break;

                    previous = i;
                }

                start = i;
            }

            previous = index;

            for (int i = index + 1; i < Count && Text[i] is not ('\r' or '\n'); i++)
            {
                if (_characterBoxes[i].Height > 0)
                {
                    if (!SameLine(i, previous))
                        break;

                    previous = i;
                }

                end = i + 1;
            }

            return (start, end);
        }

        public int CharIndexAt(double x, double y, double tolerance = SelectionTolerance)
        {
            int nearest = -1;
            double nearestDistance = double.MaxValue;

            for (int i = 0; i < _characterBoxes.Length; i++)
            {
                var box = _characterBoxes[i];

                if (box.Width <= 0 || box.Height <= 0)
                    continue;

                double dx = Math.Max(0, Math.Max(box.X - x, x - box.X - box.Width));
                double dy = Math.Max(0, Math.Max(box.Y - y, y - box.Y - box.Height));
                double distance = Math.Max(dx, dy);

                if (distance == 0)
                    return i;

                if (distance <= tolerance && distance < nearestDistance)
                {
                    nearestDistance = distance;
                    nearest = i;
                }
            }

            return nearest;
        }

        public int CaretIndexAt(double x, double y)
        {
            int nearest = -1;
            double bestDy = double.MaxValue, bestDx = double.MaxValue;

            for (int i = 0; i < _characterBoxes.Length; i++)
            {
                var box = _characterBoxes[i];

                // Skip lines above the point, so a blank line leads into the text below it.
                if (box.Width <= 0 || box.Height <= 0 || box.Y + box.Height < y)
                    continue;

                double dy = Math.Max(0, box.Y - y);
                double dx = Math.Max(0, Math.Max(box.X - x, x - box.X - box.Width));

                if (dy < bestDy || (dy == bestDy && dx < bestDx))
                {
                    nearest = i;
                    bestDy = dy;
                    bestDx = dx;
                }
            }

            if (nearest < 0)
                return Count;

            var hit = _characterBoxes[nearest];
            return x > hit.X + hit.Width / 2 ? nearest + 1 : nearest;
        }

        public string GetText(int start, int count)
        {
            if (Count == 0 || count <= 0)
                return string.Empty;

            start = Math.Clamp(start, 0, Count - 1);
            count = Math.Clamp(count, 0, Count - start);

            return Text.Substring(start, count);
        }

        public List<TextRect> GetRangeRects(int start, int count)
        {
            var rectangles = new List<TextRect>();

            if (count <= 0)
                return rectangles;

            start = Math.Clamp(start, 0, Count);
            count = Math.Clamp(count, 0, Count - start);

            TextRect? current = null;

            for (int i = start; i < start + count; i++)
            {
                var box = _characterBoxes[i];

                if (box.Width <= 0 || box.Height <= 0)
                    continue;

                if (current is { } existing && VerticalOverlap(existing, box))
                {
                    double left = Math.Min(existing.X, box.X);
                    double top = Math.Min(existing.Y, box.Y);
                    double right = Math.Max(existing.X + existing.Width, box.X + box.Width);
                    double bottom = Math.Max(existing.Y + existing.Height, box.Y + box.Height);

                    current = new TextRect(left, top, right - left, bottom - top);
                }
                else
                {
                    if (current is { } completed)
                        rectangles.Add(completed);

                    current = box;
                }
            }

            if (current is { } last)
                rectangles.Add(last);

            return rectangles;
        }

        private static bool VerticalOverlap(TextRect a, TextRect b)
        {
            double overlap = Math.Min(a.Y + a.Height, b.Y + b.Height) - Math.Max(a.Y, b.Y);
            double minimumHeight = Math.Min(a.Height, b.Height);

            return minimumHeight > 0 && overlap >= minimumHeight * 0.5;
        }

        // true on highlight or gap
        public bool SelectionContains(int start, int count, double x, double y)
        {
            TextRect? previous = null;

            foreach (var rect in GetRangeRects(start, count))
            {
                if (x >= rect.X && x <= rect.X + rect.Width &&
                    y >= rect.Y && y <= rect.Y + rect.Height)
                    return true;

                if (previous is { } above &&
                    y >= above.Y + above.Height && y <= rect.Y &&
                    x >= Math.Min(above.X, rect.X) &&
                    x <= Math.Max(above.X + above.Width, rect.X + rect.Width))
                    return true;

                previous = rect;
            }

            return false;
        }
    }

    #endregion
}
