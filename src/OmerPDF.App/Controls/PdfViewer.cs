using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using OmerPDF.Core;
using OmerPDF.Rendering;

namespace OmerPDF.App.Controls;

/// <summary>Lets a tool (annotations, signatures) take over mouse input on pages.</summary>
public interface IViewerInputHandler
{
    /// <summary>Return true to capture this gesture.</summary>
    bool OnMouseDown(PageView page, Point local, MouseButtonEventArgs e);
    void OnMouseMove(PageView page, Point local, MouseEventArgs e);
    void OnMouseUp(PageView page, Point local, MouseButtonEventArgs e);
    Cursor Cursor { get; }
}

/// <summary>
/// Fast virtualised PDF viewer. Only pages inside the viewport (plus one screen of buffer) have visuals
/// and bitmaps; everything else is released, so memory stays flat on 500+ page documents.
/// Rendering happens on <see cref="RenderService"/>; while zooming, existing bitmaps are stretched
/// and replaced by crisp ones as soon as they are ready. At high zoom a full-resolution tile is rendered
/// for just the visible region, so text stays sharp up to 400% without huge bitmaps.
/// The viewer is always LeftToRight: the document canvas is never mirrored in Arabic UI.
/// </summary>
public sealed class PdfViewer : Grid
{
    public static readonly double[] ZoomSteps = { 0.25, 0.33, 0.5, 0.67, 0.75, 0.9, 1, 1.1, 1.25, 1.5, 1.75, 2, 2.5, 3, 3.5, 4 };
    public const double MinZoom = 0.25, MaxZoom = 4;
    private const double Gap = 14, PageMargin = 16;
    private const long MaxBasePixels = 6_000_000; // cap for whole-page bitmaps; beyond this a detail tile is used

    private readonly ScrollViewer _scroll;
    private readonly Canvas _surface;
    private readonly Dictionary<int, PageView> _active = new();
    private readonly Stack<PageView> _pool = new();
    private Rect[] _pageRects = Array.Empty<Rect>();
    private readonly DispatcherTimer _settleTimer;
    private bool _suppressScrollEvents;

    public PdfViewer()
    {
        FlowDirection = FlowDirection.LeftToRight;
        ClipToBounds = true;
        Focusable = true;
        _surface = new Canvas { Background = Brushes.Transparent };
        _scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            CanContentScroll = false,
            Content = _surface,
            Focusable = true,
            // No PanningMode/manipulation: it swallows pointer presses and breaks text selection on touch/pen.
            // One-finger touch is promoted to mouse (pan / select); two-finger pinch is handled below.
            PanningMode = PanningMode.None,
        };
        Children.Add(_scroll);
        _scroll.ScrollChanged += OnScrollChanged;
        _scroll.PreviewMouseWheel += OnPreviewMouseWheel;
        _scroll.PreviewKeyDown += OnPreviewKeyDown;
        _surface.TouchDown += OnTouchDown;
        _surface.TouchMove += OnTouchMove;
        _surface.TouchUp += OnTouchUp;
        // viewport size is only final after layout: re-fit once the ScrollViewer has updated
        SizeChanged += (_, _) => Dispatcher.BeginInvoke(() => { if (ZoomMode != ZoomMode.Custom) ApplyZoomMode(); else Relayout(); }, DispatcherPriority.Loaded);

        _surface.MouseLeftButtonDown += OnSurfaceMouseDown;
        _surface.MouseMove += OnSurfaceMouseMove;
        _surface.MouseLeftButtonUp += OnSurfaceMouseUp;
        _surface.MouseRightButtonUp += OnSurfaceRightButtonUp;
        // if capture is lost (window deactivated mid-gesture) end the gesture cleanly
        _surface.LostMouseCapture += (_, _) =>
        {
            Trace("lost capture");
            if (_selecting) SelectionChanged?.Invoke(this, EventArgs.Empty);
            _panning = _selecting = false; _capturedHandler = null; _pressPage = null; _surface.Cursor = Cursors.Arrow;
        };

        _settleTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(120) };
        _settleTimer.Tick += (_, _) => { _settleTimer.Stop(); RequestRenders(final: true); };
    }

    // =================================================================== properties

    public PdfDocument? Document { get; private set; }
    public double Zoom { get; private set; } = 1;
    public ZoomMode ZoomMode { get; private set; } = ZoomMode.FitWidth;
    public PageLayoutMode Layout { get; private set; } = PageLayoutMode.Continuous;
    /// <summary>Right-bound book (Arabic): in two-page spread the earlier page of a pair sits on the right.</summary>
    public bool BookRightToLeft { get; private set; }
    public ReadingMode ReadingMode { get; private set; } = ReadingMode.Normal;
    public int Rotation { get; private set; }
    public int CurrentPage { get; private set; }
    public int PageCount => Document?.PageCount ?? 0;
    public IViewerInputHandler? InputHandler { get; set; }
    public ScrollViewer ScrollViewer => _scroll;

    public event EventHandler? CurrentPageChanged;
    public event EventHandler? ZoomChanged;
    public event EventHandler? SelectionChanged;
    /// <summary>Raised when a page view is attached/re-laid out, so layers (annotations) can redraw it.</summary>
    public event EventHandler<PageView>? PageViewUpdated;
    /// <summary>Right-click on a page: (page view, local point, has selection).</summary>
    public event EventHandler<(PageView Page, Point Local)>? PageContextMenu;

    public IEnumerable<PageView> ActivePages => _active.Values;

    private Brush PaperBrush => new SolidColorBrush(ColorOf(ColorFilter.PaperColor(ReadingMode)));
    private static Color ColorOf(uint rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    private double DpiScale => VisualTreeHelper.GetDpi(this).DpiScaleX;
    private double PointsToDip => 96.0 / 72.0;

    // =================================================================== document

    public void SetDocument(PdfDocument? doc, int initialPage = 0)
    {
        foreach (var pv in _active.Values) { pv.Release(); _surface.Children.Remove(pv); }
        _active.Clear();
        _pool.Clear();
        ClearSelection();
        SearchMatches = null;
        Document = doc;
        CurrentPage = Math.Clamp(initialPage, 0, Math.Max(0, PageCount - 1));
        if (ZoomMode != ZoomMode.Custom) ApplyZoomMode(); else Relayout();
        if (initialPage > 0) GoToPage(initialPage);
    }

    /// <summary>Re-render everything (after the document content changed).</summary>
    public void InvalidatePages()
    {
        foreach (var pv in _active.Values) { pv.BaseGeneration++; pv.DetailGeneration++; pv.BaseIsFinal = false; pv.BasePixelWidth = 0; }
        RequestRenders(final: true);
        foreach (var pv in _active.Values) PageViewUpdated?.Invoke(this, pv);
    }

    // =================================================================== layout

    private (double W, double H) PageSizeDip(int i)
    {
        var (w, h) = Document!.GetPageSize(i, Rotation);
        return (w * PointsToDip * Zoom, h * PointsToDip * Zoom);
    }

    private void Relayout(Point? anchorViewport = null, (int Page, double FX, double FY)? anchor = null)
    {
        if (Document == null) { _surface.Width = _surface.Height = 0; return; }
        int n = PageCount;
        if (_pageRects.Length != n) _pageRects = new Rect[n];
        double viewportW = Math.Max(100, _scroll.ViewportWidth > 0 ? _scroll.ViewportWidth : ActualWidth);
        double contentW = 0, y = PageMargin;

        if (Layout == PageLayoutMode.Continuous)
        {
            for (int i = 0; i < n; i++) contentW = Math.Max(contentW, PageSizeDip(i).W);
            double totalW = Math.Max(contentW + 2 * PageMargin, viewportW);
            for (int i = 0; i < n; i++)
            {
                var (w, h) = PageSizeDip(i);
                _pageRects[i] = new Rect((totalW - w) / 2, y, w, h);
                y += h + Gap;
            }
            _surface.Width = totalW;
            _surface.Height = y - Gap + PageMargin;
        }
        else if (Layout == PageLayoutMode.TwoPageSpread)
        {
            // Book view: cover alone, then pairs (2-3, 4-5, ...)
            var rows = new List<int[]> { new[] { 0 } };
            for (int i = 1; i < n; i += 2) rows.Add(i + 1 < n ? new[] { i, i + 1 } : new[] { i });
            foreach (var row in rows) contentW = Math.Max(contentW, row.Sum(i => PageSizeDip(i).W) + Gap * (row.Length - 1));
            double totalW = Math.Max(contentW + 2 * PageMargin, viewportW);
            foreach (var row in rows)
            {
                double rowW = row.Sum(i => PageSizeDip(i).W) + Gap * (row.Length - 1);
                double rowH = row.Max(i => PageSizeDip(i).H);
                // a lone cover sits on the outer half like a real book: right for left-bound, left for right-bound
                double x = row.Length == 1 && row[0] == 0 && n > 1
                    ? (BookRightToLeft ? totalW / 2 - Gap / 2 - PageSizeDip(0).W : totalW / 2 + Gap / 2)
                    : (totalW - rowW) / 2;
                foreach (var i in BookRightToLeft ? Enumerable.Reverse(row) : row)
                {
                    var (w, h) = PageSizeDip(i);
                    _pageRects[i] = new Rect(x, y + (rowH - h) / 2, w, h);
                    x += w + Gap;
                }
                y += rowH + Gap;
            }
            _surface.Width = totalW;
            _surface.Height = y - Gap + PageMargin;
        }
        else // SinglePage: only the current page occupies the canvas
        {
            for (int i = 0; i < n; i++) _pageRects[i] = Rect.Empty;
            var (w, h) = PageSizeDip(CurrentPage);
            double totalW = Math.Max(w + 2 * PageMargin, viewportW);
            double viewportH = _scroll.ViewportHeight > 0 ? _scroll.ViewportHeight : ActualHeight;
            double totalH = Math.Max(h + 2 * PageMargin, viewportH);
            _pageRects[CurrentPage] = new Rect((totalW - w) / 2, Math.Max(PageMargin, (totalH - h) / 2), w, h);
            _surface.Width = totalW;
            _surface.Height = totalH;
        }

        _surface.UpdateLayout();
        _scroll.UpdateLayout();
        if (anchor is { } a && anchorViewport is { } av && a.Page >= 0 && a.Page < n && !_pageRects[a.Page].IsEmpty)
        {
            var r = _pageRects[a.Page];
            _suppressScrollEvents = true;
            _scroll.ScrollToHorizontalOffset(r.X + a.FX * r.Width - av.X);
            _scroll.ScrollToVerticalOffset(r.Y + a.FY * r.Height - av.Y);
            _scroll.UpdateLayout();
            _suppressScrollEvents = false;
        }
        UpdateVisiblePages();
        RestartSettle();
    }

    private void UpdateVisiblePages()
    {
        if (Document == null) return;
        var vp = new Rect(_scroll.HorizontalOffset, _scroll.VerticalOffset, _scroll.ViewportWidth, _scroll.ViewportHeight);
        var buffer = new Rect(vp.X, vp.Y - vp.Height, vp.Width, vp.Height * 3);

        var wanted = new HashSet<int>();
        for (int i = 0; i < _pageRects.Length; i++)
            if (!_pageRects[i].IsEmpty && _pageRects[i].IntersectsWith(buffer)) wanted.Add(i);

        foreach (var idx in _active.Keys.Where(k => !wanted.Contains(k)).ToList())
        {
            var pv = _active[idx];
            pv.Release();
            pv.Visibility = Visibility.Collapsed;
            _pool.Push(pv);
            _active.Remove(idx);
        }
        var paper = PaperBrush;
        foreach (var idx in wanted)
        {
            if (!_active.TryGetValue(idx, out var pv))
            {
                pv = _pool.Count > 0 ? _pool.Pop() : CreatePageView();
                pv.Visibility = Visibility.Visible;
                _active[idx] = pv;
            }
            var r = _pageRects[idx];
            bool isNew = pv.PageIndex != idx;
            bool resized = Math.Abs(pv.Width - r.Width) > 0.01 || Math.Abs(pv.Height - r.Height) > 0.01;
            pv.Assign(idx, Document.GetTransform(idx, Rotation), paper);
            Canvas.SetLeft(pv, r.X);
            Canvas.SetTop(pv, r.Y);
            pv.Arrange(r.Width, r.Height);
            if (isNew || resized)
            {
                PositionDetail(pv);
                DrawHighlights(pv);
                PageViewUpdated?.Invoke(this, pv);
            }
        }
        UpdateCurrentPage(vp);
        RequestRenders(final: false);
    }

    private PageView CreatePageView()
    {
        var pv = new PageView();
        _surface.Children.Add(pv);
        return pv;
    }

    private void UpdateCurrentPage(Rect vp)
    {
        if (Layout == PageLayoutMode.SinglePage || PageCount == 0) return;
        // the page covering the line at 35% of the viewport height is "current"
        double probe = vp.Y + vp.Height * 0.35;
        int best = CurrentPage; double bestDist = double.MaxValue;
        foreach (var (idx, _) in _active)
        {
            var r = _pageRects[idx];
            double d = probe < r.Top ? r.Top - probe : probe > r.Bottom ? probe - r.Bottom : 0;
            if (d < bestDist || (d == bestDist && idx < best)) { bestDist = d; best = idx; }
        }
        if (best != CurrentPage) { CurrentPage = best; CurrentPageChanged?.Invoke(this, EventArgs.Empty); }
    }

    // =================================================================== rendering

    private void RestartSettle() { _settleTimer.Stop(); _settleTimer.Start(); }

    private void RequestRenders(bool final)
    {
        if (Document == null) return;
        var doc = Document;
        double dpi = DpiScale;
        var vp = new Rect(_scroll.HorizontalOffset, _scroll.VerticalOffset, _scroll.ViewportWidth, _scroll.ViewportHeight);
        double centerY = vp.Y + vp.Height / 2;
        RenderService.Instance.Prune();

        foreach (var pv in _active.Values.OrderBy(p => Math.Abs(_pageRects[p.PageIndex].Y + _pageRects[p.PageIndex].Height / 2 - centerY)))
        {
            int idx = pv.PageIndex;
            var r = _pageRects[idx];
            bool visible = r.IntersectsWith(vp);
            int fullW = Math.Max(1, (int)Math.Round(r.Width * dpi));
            int fullH = Math.Max(1, (int)Math.Round(r.Height * dpi));

            // ---- base bitmap (whole page), capped in total pixels
            double cap = Math.Min(1, Math.Sqrt(MaxBasePixels / ((double)fullW * fullH)));
            int baseW = Math.Max(1, (int)(fullW * cap)), baseH = Math.Max(1, (int)(fullH * cap));
            bool needBase = pv.BasePixelWidth == 0 || (final && !pv.BaseIsFinal) ||
                            Math.Abs(pv.BasePixelWidth - baseW) > Math.Max(2, baseW * 0.02);
            // while zooming (not final) only render pages that have nothing yet; settle re-renders crisply
            if (needBase && (final || pv.BasePixelWidth == 0))
            {
                int gen = ++pv.BaseGeneration;
                var mode = ReadingMode; var rot = Rotation;
                RenderService.Instance.Enqueue(new RenderRequest
                {
                    Document = doc, PageIndex = idx, FullWidth = baseW, FullHeight = baseH, Rotation = rot, Mode = mode, DpiScale = dpi * cap,
                    Priority = visible ? 0 : 10,
                    IsWanted = () => pv.PageIndex == idx && pv.BaseGeneration == gen && Document == doc,
                    Completed = bmp =>
                    {
                        pv.BaseImage.Source = bmp;
                        pv.BasePixelWidth = baseW; pv.BasePixelHeight = baseH;
                        pv.BaseIsFinal = true;
                    },
                });
            }

            // ---- detail tile when the base bitmap had to be capped
            if (cap < 0.999 && visible && final)
            {
                var inter = Rect.Intersect(r, new Rect(vp.X - 64, vp.Y - 64, vp.Width + 128, vp.Height + 128));
                if (inter.IsEmpty) continue;
                var clip = new Int32Rect((int)((inter.X - r.X) * dpi), (int)((inter.Y - r.Y) * dpi),
                                         (int)Math.Ceiling(inter.Width * dpi), (int)Math.Ceiling(inter.Height * dpi));
                clip.Width = Math.Min(clip.Width, fullW - clip.X); clip.Height = Math.Min(clip.Height, fullH - clip.Y);
                if (clip.Width <= 0 || clip.Height <= 0) continue;
                int gen = ++pv.DetailGeneration;
                var mode = ReadingMode; var rot = Rotation;
                RenderService.Instance.Enqueue(new RenderRequest
                {
                    Document = doc, PageIndex = idx, FullWidth = fullW, FullHeight = fullH,
                    ClipX = clip.X, ClipY = clip.Y, ClipWidth = clip.Width, ClipHeight = clip.Height,
                    Rotation = rot, Mode = mode, DpiScale = dpi, Priority = 1,
                    IsWanted = () => pv.PageIndex == idx && pv.DetailGeneration == gen && Document == doc,
                    Completed = bmp =>
                    {
                        pv.DetailImage.Source = bmp;
                        pv.DetailRect = clip;
                        pv.DetailImage.Tag = fullW;
                        PositionDetail(pv);
                        pv.DetailImage.Visibility = Visibility.Visible;
                    },
                });
            }
            else if (cap >= 0.999 && pv.DetailImage.Source != null)
            {
                pv.DetailImage.Source = null;
                pv.DetailImage.Visibility = Visibility.Collapsed;
            }
        }
    }

    private static void PositionDetail(PageView pv)
    {
        if (pv.DetailImage.Source == null || pv.DetailImage.Tag is not int renderedFullW || renderedFullW == 0) return;
        double s = pv.Width / renderedFullW; // DIPs per rendered pixel (handles zoom changes before re-render)
        Canvas.SetLeft(pv.DetailImage, pv.DetailRect.X * s);
        Canvas.SetTop(pv.DetailImage, pv.DetailRect.Y * s);
        pv.DetailImage.Width = pv.DetailRect.Width * s;
        pv.DetailImage.Height = pv.DetailRect.Height * s;
    }

    // =================================================================== navigation

    public void GoToPage(int index, double fractionY = 0)
    {
        if (Document == null || PageCount == 0) return;
        index = Math.Clamp(index, 0, PageCount - 1);
        if (Layout == PageLayoutMode.SinglePage)
        {
            if (index != CurrentPage)
            {
                CurrentPage = index;
                Relayout();
                CurrentPageChanged?.Invoke(this, EventArgs.Empty);
            }
            _scroll.ScrollToVerticalOffset(fractionY <= 0 ? 0 : _pageRects[index].Y + fractionY * _pageRects[index].Height - 40);
            return;
        }
        var r = _pageRects[index];
        _scroll.ScrollToVerticalOffset(fractionY <= 0 ? r.Y - Gap / 2 : r.Y + fractionY * r.Height - _scroll.ViewportHeight / 3);
        if (r.Width > _scroll.ViewportWidth || Layout == PageLayoutMode.TwoPageSpread)
            _scroll.ScrollToHorizontalOffset(Math.Max(0, r.X - PageMargin));
        if (CurrentPage != index) { CurrentPage = index; CurrentPageChanged?.Invoke(this, EventArgs.Empty); }
    }

    /// <summary>Scrolls so that the given fraction of a page is exactly at the top of the viewport.</summary>
    public void RestorePosition(int page, double fractionY)
    {
        if (Document == null || PageCount == 0) return;
        page = Math.Clamp(page, 0, PageCount - 1);
        if (Layout == PageLayoutMode.SinglePage && page != CurrentPage) { CurrentPage = page; Relayout(); }
        var r = _pageRects[page];
        if (r.IsEmpty) return;
        _scroll.UpdateLayout();
        _scroll.ScrollToVerticalOffset(r.Y + fractionY * r.Height);
    }

    public void NextPage() => GoToPage(CurrentPage + (Layout == PageLayoutMode.TwoPageSpread && CurrentPage > 0 ? 2 : 1));
    public void PreviousPage() => GoToPage(CurrentPage - (Layout == PageLayoutMode.TwoPageSpread && CurrentPage > 1 ? 2 : 1));

    /// <summary>Scrolls so that a page-space rectangle is visible (used by search).</summary>
    public void ScrollIntoView(int page, RectD pageRect)
    {
        if (Document == null) return;
        if (Layout == PageLayoutMode.SinglePage && page != CurrentPage) GoToPage(page);
        var r = _pageRects[page];
        var d = Document.GetTransform(page, Rotation).ToDevice(pageRect);
        var target = new Rect(r.X + d.X * r.Width, r.Y + d.Y * r.Height, d.Width * r.Width, d.Height * r.Height);
        var vp = new Rect(_scroll.HorizontalOffset, _scroll.VerticalOffset, _scroll.ViewportWidth, _scroll.ViewportHeight);
        if (!vp.Contains(target))
        {
            if (target.Top < vp.Top + 40 || target.Bottom > vp.Bottom - 40)
                _scroll.ScrollToVerticalOffset(target.Top - vp.Height / 3);
            if (target.Left < vp.Left || target.Right > vp.Right)
                _scroll.ScrollToHorizontalOffset(target.Left - vp.Width / 3);
        }
    }

    /// <summary>Vertical position as a zoom-independent fraction (for "remember last position").</summary>
    public double ScrollFraction
    {
        get => _scroll.ExtentHeight <= 0 ? 0 : _scroll.VerticalOffset / _scroll.ExtentHeight;
        set { _scroll.UpdateLayout(); _scroll.ScrollToVerticalOffset(value * _scroll.ExtentHeight); }
    }

    /// <summary>Position inside the current page (0..1) - more robust than ScrollFraction across layouts.</summary>
    public double CurrentPageOffsetFraction
    {
        get
        {
            if (Document == null || _pageRects.Length == 0 || _pageRects[CurrentPage].IsEmpty) return 0;
            var r = _pageRects[CurrentPage];
            return Math.Clamp((_scroll.VerticalOffset - r.Y) / r.Height, 0, 1);
        }
    }

    // =================================================================== zoom / layout / modes

    public void SetZoom(double zoom, Point? viewportAnchor = null)
    {
        if (Document == null) { Zoom = Math.Clamp(zoom, MinZoom, MaxZoom); return; }
        zoom = Math.Clamp(zoom, MinZoom, MaxZoom);
        ZoomMode = ZoomMode.Custom;
        ApplyZoom(zoom, viewportAnchor);
    }

    private void ApplyZoom(double zoom, Point? viewportAnchor)
    {
        var anchorVp = viewportAnchor ?? new Point(_scroll.ViewportWidth / 2, _scroll.ViewportHeight / 3);
        var anchor = DocumentPointAt(anchorVp);
        Zoom = zoom;
        Relayout(anchorVp, anchor);
        ZoomChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Which page (and where in it, as fractions) lies under a viewport point.</summary>
    private (int Page, double FX, double FY)? DocumentPointAt(Point viewport)
    {
        if (Document == null || _pageRects.Length == 0) return null;
        var p = new Point(viewport.X + _scroll.HorizontalOffset, viewport.Y + _scroll.VerticalOffset);
        int best = -1; double bestD = double.MaxValue;
        for (int i = 0; i < _pageRects.Length; i++)
        {
            var r = _pageRects[i];
            if (r.IsEmpty) continue;
            double dy = p.Y < r.Top ? r.Top - p.Y : p.Y > r.Bottom ? p.Y - r.Bottom : 0;
            double dx = p.X < r.Left ? r.Left - p.X : p.X > r.Right ? p.X - r.Right : 0;
            if (dy + dx < bestD) { bestD = dy + dx; best = i; }
        }
        if (best < 0) return null;
        var br = _pageRects[best];
        return (best, (p.X - br.X) / br.Width, (p.Y - br.Y) / br.Height);
    }

    public void ZoomIn() => SetZoom(ZoomSteps.FirstOrDefault(z => z > Zoom + 0.001, MaxZoom));
    public void ZoomOut() => SetZoom(ZoomSteps.LastOrDefault(z => z < Zoom - 0.001, MinZoom));

    public void SetZoomMode(ZoomMode mode)
    {
        ZoomMode = mode;
        ApplyZoomMode();
    }

    private bool _inZoomMode;
    private void ApplyZoomMode()
    {
        if (_inZoomMode) return;
        _inZoomMode = true;
        try { ApplyZoomModeCore(); } finally { _inZoomMode = false; }
    }

    private void ApplyZoomModeCore()
    {
        if (Document == null || ZoomMode == ZoomMode.Custom || ActualWidth <= 0) { Relayout(); return; }
        double vw = (_scroll.ViewportWidth > 0 ? _scroll.ViewportWidth : ActualWidth) - 2 * PageMargin - 4;
        double vh = (_scroll.ViewportHeight > 0 ? _scroll.ViewportHeight : ActualHeight) - 2 * PageMargin;
        var (pw, ph) = Document.GetPageSize(CurrentPage, Rotation);
        double widthPt = pw;
        if (Layout == PageLayoutMode.TwoPageSpread) widthPt = pw * 2 + Gap / PointsToDip;
        double fitW = vw / (widthPt * PointsToDip);
        double fitP = Math.Min(fitW, vh / (ph * PointsToDip));
        double z = Math.Clamp(ZoomMode == ZoomMode.FitWidth ? fitW : fitP, MinZoom, MaxZoom);
        var mode = ZoomMode;
        ApplyZoom(z, null);
        ZoomMode = mode;
        if (mode == ZoomMode.FitPage && Layout != PageLayoutMode.SinglePage) GoToPage(CurrentPage);
        ZoomChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetLayout(PageLayoutMode layout)
    {
        if (Layout == layout) return;
        int page = CurrentPage;
        Layout = layout;
        foreach (var pv in _active.Values) { pv.Release(); pv.Visibility = Visibility.Collapsed; _pool.Push(pv); }
        _active.Clear();
        if (ZoomMode != ZoomMode.Custom) ApplyZoomMode(); else Relayout();
        GoToPage(page);
    }

    public void SetBookRightToLeft(bool rtl)
    {
        if (BookRightToLeft == rtl) return;
        BookRightToLeft = rtl;
        if (Layout == PageLayoutMode.TwoPageSpread) { int page = CurrentPage; Relayout(); GoToPage(page); }
    }

    public void SetReadingMode(ReadingMode mode)
    {
        if (ReadingMode == mode) return;
        ReadingMode = mode;
        var paper = PaperBrush;
        foreach (var pv in _active.Values) { pv.SetPaper(paper); pv.BaseGeneration++; pv.BaseIsFinal = false; pv.DetailGeneration++; }
        RequestRenders(final: true);
    }

    public void RotateView(int delta = 1)
    {
        int page = CurrentPage;
        Rotation = ((Rotation + delta) % 4 + 4) % 4;
        foreach (var pv in _active.Values) { pv.Release(); pv.Visibility = Visibility.Collapsed; _pool.Push(pv); }
        _active.Clear();
        if (ZoomMode != ZoomMode.Custom) ApplyZoomMode(); else Relayout();
        GoToPage(page);
    }

    // =================================================================== input

    private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_suppressScrollEvents) return;
        if (e.ViewportWidthChange != 0 && ZoomMode != ZoomMode.Custom) { ApplyZoomMode(); return; }
        UpdateVisiblePages();
        RestartSettle();
    }

    private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            e.Handled = true;
            double factor = e.Delta > 0 ? 1.12 : 1 / 1.12;
            SetZoom(Math.Round(Zoom * factor, 3), e.GetPosition(_scroll));
            return;
        }
        if (Layout != PageLayoutMode.SinglePage || (_scroll.VerticalOffset > 0.5 && e.Delta > 0) || (_scroll.VerticalOffset < _scroll.ScrollableHeight - 1 && e.Delta < 0))
        {
            // smooth, proportional wheel scrolling (works for notched wheels and precision touchpads)
            e.Handled = true;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) SmoothScrollBy(-e.Delta * 0.9, horizontal: true);
            else SmoothScrollBy(-e.Delta * 0.9, horizontal: false);
            return;
        }
        if (Layout == PageLayoutMode.SinglePage)
        {
            bool atBottom = _scroll.VerticalOffset >= _scroll.ScrollableHeight - 1;
            bool atTop = _scroll.VerticalOffset <= 0.5;
            if (e.Delta < 0 && atBottom && CurrentPage < PageCount - 1) { e.Handled = true; GoToPage(CurrentPage + 1); }
            else if (e.Delta > 0 && atTop && CurrentPage > 0)
            {
                e.Handled = true; GoToPage(CurrentPage - 1);
                _scroll.ScrollToBottom();
            }
        }
    }

    // ---- smooth scrolling: ease the offset towards a target on every rendered frame
    private double _targetY = double.NaN, _targetX = double.NaN;
    private bool _animating;

    public void SmoothScrollBy(double delta, bool horizontal)
    {
        if (horizontal)
        {
            double from = double.IsNaN(_targetX) ? _scroll.HorizontalOffset : _targetX;
            _targetX = Math.Clamp(from + delta, 0, _scroll.ScrollableWidth);
        }
        else
        {
            double from = double.IsNaN(_targetY) ? _scroll.VerticalOffset : _targetY;
            _targetY = Math.Clamp(from + delta, 0, _scroll.ScrollableHeight);
        }
        if (!_animating) { _animating = true; CompositionTarget.Rendering += OnRenderingFrame; }
    }

    private void OnRenderingFrame(object? sender, EventArgs e)
    {
        bool done = true;
        if (!double.IsNaN(_targetY))
        {
            double cur = _scroll.VerticalOffset, d = _targetY - cur;
            if (Math.Abs(d) < 0.6) { _scroll.ScrollToVerticalOffset(_targetY); _targetY = double.NaN; }
            else { _scroll.ScrollToVerticalOffset(cur + d * 0.28); done = false; }
        }
        if (!double.IsNaN(_targetX))
        {
            double cur = _scroll.HorizontalOffset, d = _targetX - cur;
            if (Math.Abs(d) < 0.6) { _scroll.ScrollToHorizontalOffset(_targetX); _targetX = double.NaN; }
            else { _scroll.ScrollToHorizontalOffset(cur + d * 0.28); done = false; }
        }
        if (done) { _animating = false; CompositionTarget.Rendering -= OnRenderingFrame; }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        switch (e.Key)
        {
            case Key.PageDown when Layout == PageLayoutMode.SinglePage || ctrl: NextPage(); e.Handled = true; break;
            case Key.PageUp when Layout == PageLayoutMode.SinglePage || ctrl: PreviousPage(); e.Handled = true; break;
            case Key.Home when ctrl || Layout == PageLayoutMode.SinglePage: GoToPage(0); e.Handled = true; break;
            case Key.End when ctrl || Layout == PageLayoutMode.SinglePage: GoToPage(PageCount - 1); e.Handled = true; break;
            case Key.Right when _scroll.ScrollableWidth <= 0: NextPage(); e.Handled = true; break;
            case Key.Left when _scroll.ScrollableWidth <= 0: PreviousPage(); e.Handled = true; break;
            case Key.OemPlus or Key.Add when ctrl: ZoomIn(); e.Handled = true; break;
            case Key.OemMinus or Key.Subtract when ctrl: ZoomOut(); e.Handled = true; break;
            case Key.D0 or Key.NumPad0 when ctrl: SetZoomMode(ZoomMode.FitWidth); e.Handled = true; break;
            case Key.C when ctrl && HasSelection: CopySelection(); e.Handled = true; break;
            case Key.A when ctrl: SelectAllOnPage(CurrentPage); e.Handled = true; break;
            case Key.Escape when HasSelection: ClearSelection(); break;
        }
    }

    // ---- two-finger pinch zoom
    private readonly Dictionary<int, Point> _touches = new();
    private double _pinchStartDistance, _pinchStartZoom;

    private void OnTouchDown(object? sender, TouchEventArgs e)
    {
        _touches[e.TouchDevice.Id] = e.GetTouchPoint(this).Position;
        if (_touches.Count == 2)
        {
            var p = _touches.Values.ToArray();
            _pinchStartDistance = (p[0] - p[1]).Length;
            _pinchStartZoom = Zoom;
            e.Handled = true;
        }
    }

    private void OnTouchMove(object? sender, TouchEventArgs e)
    {
        if (!_touches.ContainsKey(e.TouchDevice.Id)) return;
        _touches[e.TouchDevice.Id] = e.GetTouchPoint(this).Position;
        if (_touches.Count != 2 || _pinchStartDistance < 10) return;
        var p = _touches.Values.ToArray();
        double d = (p[0] - p[1]).Length;
        var center = new Point((p[0].X + p[1].X) / 2, (p[0].Y + p[1].Y) / 2);
        double z = Math.Clamp(_pinchStartZoom * d / _pinchStartDistance, MinZoom, MaxZoom);
        if (Math.Abs(z - Zoom) > 0.01) SetZoom(z, TranslatePoint(center, _scroll));
        e.Handled = true;
    }

    private void OnTouchUp(object? sender, TouchEventArgs e)
    {
        _touches.Remove(e.TouchDevice.Id);
        if (_touches.Count < 2) _pinchStartDistance = 0;
    }

    // ---- text selection & panning

    private PageView? _pressPage;
    private Point _pressPoint;
    private Point _panStart;
    private Point _panOffset;
    private bool _panning, _selecting;
    private IViewerInputHandler? _capturedHandler;

    public int SelectionPage { get; private set; } = -1;
    public int SelectionStart { get; private set; } = -1;
    public int SelectionEnd { get; private set; } = -1;
    public bool HasSelection => SelectionPage >= 0 && SelectionStart >= 0 && SelectionEnd >= 0;

    private PageView? PageAt(Point surfacePoint, out Point local)
    {
        foreach (var pv in _active.Values)
        {
            var r = new Rect(Canvas.GetLeft(pv), Canvas.GetTop(pv), pv.Width, pv.Height);
            if (r.Contains(surfacePoint)) { local = new Point(surfacePoint.X - r.X, surfacePoint.Y - r.Y); return pv; }
        }
        local = default;
        return null;
    }

    [System.Diagnostics.Conditional("DEBUG")]
    private static void Trace(string s) => Log.Info("[viewer] " + s);

    private void OnSurfaceMouseDown(object sender, MouseButtonEventArgs e)
    {
        _scroll.Focus();
        var sp = e.GetPosition(_surface);
        var pv = PageAt(sp, out var local);
        Trace($"down sp={sp} page={pv?.PageIndex} local={local} clicks={e.ClickCount} handler={InputHandler != null}");
        if (pv != null && InputHandler != null && InputHandler.OnMouseDown(pv, local, e))
        {
            _capturedHandler = InputHandler; _pressPage = pv;
            _surface.CaptureMouse(); e.Handled = true; return;
        }
        if (pv != null && Document != null)
        {
            var text = Document.GetText(pv.PageIndex);
            var (x, y) = pv.ToPage(local);
            bool over = text.IsOverText(x, y);
            Trace($"page pt=({x:0.0},{y:0.0}) overText={over}");
            if (over || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            {
                int pos = text.HitTest(x, y);
                Trace($"hit pos={pos}");
                if (pos >= 0)
                {
                    if (e.ClickCount == 2) { SelectWord(pv.PageIndex, pos); e.Handled = true; return; }
                    if (e.ClickCount == 3) { SelectLine(pv.PageIndex, pos); e.Handled = true; return; }
                    if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) && SelectionPage == pv.PageIndex) SelectionEnd = pos;
                    else { SelectionPage = pv.PageIndex; SelectionStart = SelectionEnd = pos; }
                    _selecting = true; _pressPage = pv; _pressPoint = local;
                    _surface.CaptureMouse();
                    RefreshSelection();
                    e.Handled = true;
                    return;
                }
            }
        }
        // empty area: grab-to-pan
        ClearSelection();
        _panning = true;
        _panStart = e.GetPosition(this);
        _panOffset = new Point(_scroll.HorizontalOffset, _scroll.VerticalOffset);
        _surface.CaptureMouse();
        _surface.Cursor = Cursors.SizeAll;
        e.Handled = true;
    }

    private void OnSurfaceMouseMove(object sender, MouseEventArgs e)
    {
        var sp = e.GetPosition(_surface);
        if (_capturedHandler != null && _pressPage != null)
        {
            var origin = new Point(Canvas.GetLeft(_pressPage), Canvas.GetTop(_pressPage));
            _capturedHandler.OnMouseMove(_pressPage, new Point(sp.X - origin.X, sp.Y - origin.Y), e);
            return;
        }
        if (_panning)
        {
            var p = e.GetPosition(this);
            _scroll.ScrollToHorizontalOffset(_panOffset.X - (p.X - _panStart.X));
            _scroll.ScrollToVerticalOffset(_panOffset.Y - (p.Y - _panStart.Y));
            return;
        }
        if (_selecting && _pressPage != null && Document != null)
        {
            var origin = new Point(Canvas.GetLeft(_pressPage), Canvas.GetTop(_pressPage));
            var local = new Point(sp.X - origin.X, sp.Y - origin.Y);
            var (x, y) = _pressPage.ToPage(local);
            int pos = Document.GetText(_pressPage.PageIndex).HitTest(x, y, 40);
            if (pos >= 0 && pos != SelectionEnd) { SelectionEnd = pos; RefreshSelection(); }
            AutoScroll(e.GetPosition(_scroll));
            return;
        }
        // hover cursor
        var pv = PageAt(sp, out var l);
        if (pv != null && InputHandler != null) { _surface.Cursor = InputHandler.Cursor; return; }
        if (pv != null && Document != null)
        {
            var (x, y) = pv.ToPage(l);
            _surface.Cursor = Document.GetText(pv.PageIndex).IsOverText(x, y) ? Cursors.IBeam : Cursors.Arrow;
        }
        else _surface.Cursor = Cursors.Arrow;
    }

    private void AutoScroll(Point p)
    {
        if (p.Y < 20) _scroll.ScrollToVerticalOffset(_scroll.VerticalOffset - 20);
        else if (p.Y > _scroll.ViewportHeight - 20) _scroll.ScrollToVerticalOffset(_scroll.VerticalOffset + 20);
    }

    private void OnSurfaceMouseUp(object sender, MouseButtonEventArgs e)
    {
        Trace($"up selecting={_selecting} panning={_panning} sel={SelectionStart}-{SelectionEnd}");
        if (_capturedHandler != null && _pressPage != null)
        {
            var sp = e.GetPosition(_surface);
            var origin = new Point(Canvas.GetLeft(_pressPage), Canvas.GetTop(_pressPage));
            _capturedHandler.OnMouseUp(_pressPage, new Point(sp.X - origin.X, sp.Y - origin.Y), e);
            _capturedHandler = null;
        }
        if (_selecting && _pressPage != null && Document != null)
        {   // take the release point too (fast drags may not deliver intermediate moves)
            var sp = e.GetPosition(_surface);
            var origin = new Point(Canvas.GetLeft(_pressPage), Canvas.GetTop(_pressPage));
            var (x, y) = _pressPage.ToPage(new Point(sp.X - origin.X, sp.Y - origin.Y));
            int pos = Document.GetText(_pressPage.PageIndex).HitTest(x, y, 40);
            if (pos >= 0 && pos != SelectionEnd) { SelectionEnd = pos; RefreshSelection(); }
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
        _panning = _selecting = false;
        _pressPage = null;
        _surface.ReleaseMouseCapture();
        _surface.Cursor = Cursors.Arrow;
    }

    private void OnSurfaceRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        var pv = PageAt(e.GetPosition(_surface), out var local);
        if (pv != null) { PageContextMenu?.Invoke(this, (pv, local)); e.Handled = true; }
    }

    // ---- selection helpers

    private void SelectWord(int page, int pos)
    {
        var t = Document!.GetText(page).LogicalText;
        int a = pos, b = pos;
        while (a > 0 && !char.IsWhiteSpace(t[a - 1])) a--;
        while (b < t.Length - 1 && !char.IsWhiteSpace(t[b + 1])) b++;
        SelectionPage = page; SelectionStart = a; SelectionEnd = b;
        RefreshSelection(); SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SelectLine(int page, int pos)
    {
        var t = Document!.GetText(page).LogicalText;
        int a = pos, b = pos;
        while (a > 0 && t[a - 1] != '\n') a--;
        while (b < t.Length - 1 && t[b + 1] != '\n') b++;
        SelectionPage = page; SelectionStart = a; SelectionEnd = b;
        RefreshSelection(); SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SelectAllOnPage(int page)
    {
        if (Document == null) return;
        var t = Document.GetText(page);
        if (t.LogicalLength == 0) return;
        SelectionPage = page; SelectionStart = 0; SelectionEnd = t.LogicalLength - 1;
        RefreshSelection(); SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ClearSelection()
    {
        bool had = HasSelection;
        SelectionPage = SelectionStart = SelectionEnd = -1;
        if (had) { RefreshSelection(); SelectionChanged?.Invoke(this, EventArgs.Empty); }
    }

    public string GetSelectedText() =>
        HasSelection && Document != null ? Document.GetText(SelectionPage).GetText(SelectionStart, SelectionEnd) : "";

    /// <summary>Page-space rectangles of the current selection (used to create highlight annotations).</summary>
    public List<RectD> GetSelectionRects() =>
        HasSelection && Document != null ? Document.GetText(SelectionPage).GetRects(SelectionStart, SelectionEnd) : new();

    public void CopySelection()
    {
        var text = GetSelectedText();
        if (text.Length == 0) return;
        try { Clipboard.SetText(text); } catch (Exception ex) { Log.Error("Clipboard", ex); }
    }

    // =================================================================== highlights (selection + search)

    public IReadOnlyList<TextMatch>? SearchMatches { get; private set; }
    public TextMatch? CurrentMatch { get; private set; }

    public void SetSearchMatches(IReadOnlyList<TextMatch>? matches, TextMatch? current)
    {
        SearchMatches = matches; CurrentMatch = current;
        foreach (var pv in _active.Values) DrawHighlights(pv);
    }

    private void RefreshSelection() { foreach (var pv in _active.Values) DrawHighlights(pv); }

    private static readonly Brush SearchBrush = Freeze(new SolidColorBrush(Color.FromArgb(110, 255, 214, 0)));
    private static readonly Brush CurrentBrush = Freeze(new SolidColorBrush(Color.FromArgb(150, 255, 120, 0)));
    private static readonly Brush SelectionBrush = Freeze(new SolidColorBrush(Color.FromArgb(90, 0, 120, 215)));
    private static Brush Freeze(Brush b) { b.Freeze(); return b; }

    private void DrawHighlights(PageView pv)
    {
        pv.HighlightLayer.Children.Clear();
        if (SearchMatches != null)
            foreach (var m in SearchMatches)
            {
                if (m.PageIndex != pv.PageIndex) continue;
                var brush = ReferenceEquals(m, CurrentMatch) ? CurrentBrush : SearchBrush;
                foreach (var r in m.Rects) AddRect(pv, pv.ToView(r), brush);
            }
        if (HasSelection && SelectionPage == pv.PageIndex && Document != null)
            foreach (var r in Document.GetText(pv.PageIndex).GetRects(SelectionStart, SelectionEnd))
                AddRect(pv, pv.ToView(r), SelectionBrush);
    }

    private static void AddRect(PageView pv, Rect r, Brush brush)
    {
        var rect = new Rectangle { Width = Math.Max(1, r.Width), Height = Math.Max(1, r.Height), Fill = brush, RadiusX = 1.5, RadiusY = 1.5 };
        Canvas.SetLeft(rect, r.X); Canvas.SetTop(rect, r.Y);
        pv.HighlightLayer.Children.Add(rect);
    }

    /// <summary>Converts a point in this control to (page, page-space point), if over a page.</summary>
    public (PageView Page, Point Local)? HitPage(Point viewerPoint)
    {
        var sp = TranslatePoint(viewerPoint, _surface);
        var pv = PageAt(sp, out var local);
        return pv == null ? null : (pv, local);
    }
}
