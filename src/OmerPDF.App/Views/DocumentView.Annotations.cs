using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using OmerPDF.App.Controls;
using OmerPDF.App.Services;
using OmerPDF.Rendering;

namespace OmerPDF.App.Views;

public enum AnnotTool { None, Select, Highlight, Underline, Strikeout, Note, Pen, Eraser, Text, Rectangle, Ellipse, Arrow, Line, Signature }

/// <summary>
/// Annotation tools: text markup, sticky notes, freehand pen + eraser, text boxes, shapes and signatures/stamps.
/// Annotations are kept in page space by <see cref="DocumentSession"/> (with undo/redo) and drawn as WPF
/// visuals on each page's annotation layer; on Save they are embedded into the PDF by AnnotationWriter.
/// </summary>
public partial class DocumentView : IViewerInputHandler
{
    private AnnotTool _tool = AnnotTool.None;
    private uint _color = 0xFFFFD400;
    private double _thickness = 2;
    private double _fontSize = 14;
    private string _fontFamily = "Arial";
    private ComboBox _fontBox = null!;
    private static readonly string[] Fonts = { "Arial", "Segoe UI", "Tahoma", "Traditional Arabic", "Times New Roman", "Courier New", "Calibri", "Sakkal Majalla" };
    private Annotation? _selected;
    private readonly Dictionary<AnnotTool, ToggleButton> _toolButtons = new();
    private TextBlock _hint = null!;
    private Slider _thicknessSlider = null!;
    private TextBlock _thicknessLabel = null!;
    private Button _deleteBtn = null!;
    private byte[]? _pendingSignature;

    private static readonly uint[] MarkupColors = { 0xFFFFD400, 0xFF7CFC00, 0xFF00D1FF, 0xFFFF6FB5, 0xFFFF8C1A };
    private static readonly uint[] InkColors = { 0xFF111111, 0xFF0050C8, 0xFFD0021B, 0xFF0B8A3E, 0xFF7A2BD0, 0xFFFFD400 };

    // ============================================================ toolbar

    private void InitAnnotations()
    {
        var bar = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        void ToolButton(AnnotTool tool, string icon, string tipKey)
        {
            var b = new ToggleButton { Content = icon };
            b.SetResourceReference(StyleProperty, "Toggle.Icon");
            b.SetResourceReference(ToolTipProperty, tipKey);
            b.Click += (_, _) => SetTool(b.IsChecked == true ? tool : AnnotTool.None);
            if (tool == AnnotTool.Arrow) RtlMirror.SetIsEnabled(b, true);
            _toolButtons[tool] = b;
            bar.Children.Add(b);
        }
        Border Sep() { var s = new Border { Width = 1, Height = 20, Margin = new Thickness(6, 0, 6, 0) }; s.SetResourceReference(Border.BackgroundProperty, "BorderBrush"); return s; }

        ToolButton(AnnotTool.Select, "", "Ann_Select");
        bar.Children.Add(Sep());
        ToolButton(AnnotTool.Highlight, "", "Ann_Highlight");
        ToolButton(AnnotTool.Underline, "", "Ann_Underline");
        ToolButton(AnnotTool.Strikeout, "", "Ann_Strike");
        ToolButton(AnnotTool.Note, "", "Ann_Note");
        bar.Children.Add(Sep());
        ToolButton(AnnotTool.Pen, "", "Ann_Pen");
        ToolButton(AnnotTool.Eraser, "", "Ann_Eraser");
        ToolButton(AnnotTool.Text, "", "Ann_Text");
        bar.Children.Add(Sep());
        ToolButton(AnnotTool.Rectangle, "", "Ann_Rect");
        ToolButton(AnnotTool.Ellipse, "", "Ann_Ellipse");
        ToolButton(AnnotTool.Arrow, "", "Ann_Arrow");
        ToolButton(AnnotTool.Line, "", "Ann_Line");
        bar.Children.Add(Sep());
        ToolButton(AnnotTool.Signature, "", "Ann_Signature");
        _toolButtons[AnnotTool.Signature].Content = new TextBlock { Text = "✍", FontFamily = new FontFamily("Segoe UI Symbol"), FontSize = 16 };
        bar.Children.Add(Sep());

        // colours
        foreach (var c in InkColors.Concat(MarkupColors.Skip(1)))
        {
            var sw = new Button { Width = 22, Height = 22, Margin = new Thickness(2, 0, 2, 0), Padding = new Thickness(0), Tag = c };
            sw.Content = new Ellipse { Width = 16, Height = 16, Fill = new SolidColorBrush(ToColor(c)), Stroke = Brushes.Gray, StrokeThickness = 0.5 };
            sw.SetResourceReference(ToolTipProperty, "Ann_Color");
            sw.Click += (_, _) => { _color = (uint)sw.Tag; ApplyStyleToSelection(); };
            bar.Children.Add(sw);
        }
        bar.Children.Add(Sep());
        _thicknessLabel = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0), FontSize = 12 };
        _thicknessLabel.SetResourceReference(TextBlock.TextProperty, "Ann_Thickness");
        _thicknessSlider = new Slider { Width = 90, Minimum = 0.5, Maximum = 12, Value = 2, VerticalAlignment = VerticalAlignment.Center };
        _thicknessSlider.ValueChanged += (_, e) =>
        {
            if (_tool == AnnotTool.Text || _selected?.Kind == AnnotationKind.Text) _fontSize = Math.Round(e.NewValue * 2.5 + 6);
            else _thickness = Math.Round(e.NewValue, 1);
            ApplyStyleToSelection();
        };
        bar.Children.Add(_thicknessLabel);
        bar.Children.Add(_thicknessSlider);
        // font picker (text boxes): only fonts installed on this PC are listed; each is shown in its own face
        var fontLabel = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 4, 0), FontSize = 12 };
        fontLabel.SetResourceReference(TextBlock.TextProperty, "Ann_Font");
        _fontBox = new ComboBox { Width = 150, VerticalAlignment = VerticalAlignment.Center };
        var installed = System.Windows.Media.Fonts.SystemFontFamilies.Select(f => f.Source).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var f in Fonts.Where(installed.Contains))
            _fontBox.Items.Add(new ComboBoxItem { Content = f, FontFamily = new FontFamily(f), Tag = f });
        _fontBox.SelectedIndex = 0;
        _fontBox.SelectionChanged += (_, _) =>
        {
            if (_fontBox.SelectedItem is ComboBoxItem { Tag: string f }) { _fontFamily = f; ApplyStyleToSelection(); }
        };
        bar.Children.Add(fontLabel);
        bar.Children.Add(_fontBox);
        _deleteBtn = new Button { Content = "", IsEnabled = false };
        _deleteBtn.SetResourceReference(StyleProperty, "Btn.Icon");
        _deleteBtn.SetResourceReference(ToolTipProperty, "Ann_Delete");
        _deleteBtn.Click += (_, _) => DeleteSelectedAnnotation();
        bar.Children.Add(Sep());
        bar.Children.Add(_deleteBtn);
        _hint = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), FontSize = 12 };
        _hint.SetResourceReference(TextBlock.ForegroundProperty, "TextDimBrush");
        bar.Children.Add(_hint);
        AnnotationBar.Child = bar;

        Viewer.PageViewUpdated += (_, pv) => DrawAnnotations(pv);
        Viewer.SelectionChanged += OnViewerSelectionChanged;
    }

    private void AnnotateToggle_Click(object sender, RoutedEventArgs e)
    {
        bool on = AnnotateToggle.IsChecked == true;
        AnnotationBar.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        SetTool(on ? AnnotTool.Highlight : AnnotTool.None);
    }

    private void SetTool(AnnotTool tool)
    {
        CommitPendingEdits();
        _tool = tool;
        foreach (var (t, b) in _toolButtons) b.IsChecked = t == tool;
        if (tool != AnnotTool.None && AnnotationBar.Visibility != Visibility.Visible) { AnnotationBar.Visibility = Visibility.Visible; AnnotateToggle.IsChecked = true; }
        // markup tools use normal text selection; everything else takes over the mouse
        Viewer.InputHandler = tool is AnnotTool.None or AnnotTool.Highlight or AnnotTool.Underline or AnnotTool.Strikeout ? null : this;
        if (tool is AnnotTool.Highlight or AnnotTool.Underline or AnnotTool.Strikeout)
        {
            if (!MarkupColors.Contains(_color) && tool == AnnotTool.Highlight) _color = MarkupColors[0];
            if (tool != AnnotTool.Highlight && MarkupColors.Contains(_color) && _color == MarkupColors[0]) _color = 0xFFD0021B;
            if (Viewer.HasSelection) OnViewerSelectionChanged(this, EventArgs.Empty);
        }
        else if (tool is AnnotTool.Pen or AnnotTool.Rectangle or AnnotTool.Ellipse or AnnotTool.Arrow or AnnotTool.Line or AnnotTool.Text)
        {
            if (_color == MarkupColors[0]) _color = tool == AnnotTool.Text ? 0xFF0050C8 : 0xFFD0021B;
        }
        if (tool != AnnotTool.Select) SelectAnnotation(null);
        _thicknessLabel.SetResourceReference(TextBlock.TextProperty, tool == AnnotTool.Text ? "Ann_FontSize" : "Ann_Thickness");
        _hint.SetResourceReference(TextBlock.TextProperty, tool switch
        {
            AnnotTool.Highlight or AnnotTool.Underline or AnnotTool.Strikeout => "Ann_Hint_Highlight",
            AnnotTool.Note => "Ann_Hint_Note",
            AnnotTool.Pen => "Ann_Hint_Pen",
            AnnotTool.Eraser => "Ann_Hint_Eraser",
            AnnotTool.Text => "Ann_Hint_Text",
            AnnotTool.Rectangle or AnnotTool.Ellipse or AnnotTool.Arrow or AnnotTool.Line => "Ann_Hint_Shape",
            AnnotTool.Select => "Ann_Hint_Select",
            AnnotTool.Signature => "Ann_Hint_Sign",
            _ => "Status_Ready",
        });
        if (tool == AnnotTool.Signature)
        {
            var png = SignatureWindow.Pick(Window.GetWindow(this));
            if (png == null) { SetTool(AnnotTool.None); return; }
            _pendingSignature = png;
        }
    }

    Cursor IViewerInputHandler.Cursor => _tool switch
    {
        AnnotTool.Select => Cursors.Arrow,
        AnnotTool.Eraser => Cursors.Hand,
        AnnotTool.Text => Cursors.IBeam,
        _ => Cursors.Cross,
    };

    // ============================================================ text markup from selection

    private void OnViewerSelectionChanged(object? sender, EventArgs e)
    {
        if (!Viewer.HasSelection) return;
        if (_tool is not (AnnotTool.Highlight or AnnotTool.Underline or AnnotTool.Strikeout)) return;
        if (Mouse.LeftButton == MouseButtonState.Pressed) return; // wait for the drag to finish
        CreateMarkupFromSelection(_tool switch { AnnotTool.Underline => AnnotationKind.Underline, AnnotTool.Strikeout => AnnotationKind.Strikeout, _ => AnnotationKind.Highlight });
    }

    private void CreateMarkupFromSelection(AnnotationKind kind)
    {
        var rects = Viewer.GetSelectionRects();
        if (rects.Count == 0) return;
        uint color = kind == AnnotationKind.Highlight ? (MarkupColors.Contains(_color) || InkColors.Contains(_color) ? _color : MarkupColors[0]) : _color;
        if (kind == AnnotationKind.Highlight && InkColors.Take(5).Contains(color)) color = MarkupColors[0];
        Session.AddAnnotation(new Annotation
        {
            Kind = kind, Page = Viewer.SelectionPage, Color = color, Rects = rects,
            Text = Viewer.GetSelectedText(),
            Rotate = Session.Pdf.GetPageRotation(Viewer.SelectionPage), // text runs along the page's own orientation
        });
        Viewer.ClearSelection();
    }

    private void AddAnnotationContextItems(ContextMenu m, PageView page, Point local, bool hasSelection)
    {
        void Add(string key, string icon, bool enabled, Action a)
        {
            var it = new MenuItem { Header = Loc.T(key), IsEnabled = enabled, Icon = new TextBlock { Text = icon, FontFamily = (FontFamily)FindResource("IconFont") } };
            it.Click += (_, _) => a();
            m.Items.Add(it);
        }
        m.Items.Add(new Separator());
        Add("Ctx_Highlight", "", hasSelection, () => CreateMarkupFromSelection(AnnotationKind.Highlight));
        Add("Ctx_Underline", "", hasSelection, () => CreateMarkupFromSelection(AnnotationKind.Underline));
        Add("Ctx_Strike", "", hasSelection, () => CreateMarkupFromSelection(AnnotationKind.Strikeout));
        Add("Ctx_AddNote", "", true, () => CreateNote(page, local));
        var hit = HitAnnotation(page, local);
        if (hit != null) Add("Ann_Delete", "", true, () => Session.RemoveAnnotation(hit));
    }

    // ============================================================ mouse handling (IViewerInputHandler)

    private PageView? _dragPage;
    private Point _dragStart;
    private Annotation? _draft;
    private Shape? _preview;
    private bool _moving, _resizing;
    private RectD _origBounds;
    private PointD _origStart, _origEnd;
    private Annotation? _moveOriginal;

    /// <summary>Clockwise rotation the page is displayed with right now (its /Rotate plus the view rotation).</summary>
    private int DisplayRotation(int page) => AnnotationFrame.Normalize(Session.Pdf.GetPageRotation(page) + Viewer.Rotation * 90);

    /// <summary>Converts a rectangle in view (DIP) space of a page into page space.</summary>
    private static RectD ViewToPage(PageView page, Rect r)
    {
        var (x1, y1) = page.ToPage(new Point(r.Left, r.Top));
        var (x2, y2) = page.ToPage(new Point(r.Right, r.Bottom));
        return RectD.FromLTRB(x1, y1, x2, y2);
    }

    private int _dragEndpoint; // 1 = line start, 2 = line end

    public bool OnMouseDown(PageView page, Point local, MouseButtonEventArgs e)
    {
        CommitPendingEdits();
        _dragPage = page; _dragStart = local;
        var (px, py) = page.ToPage(local);
        switch (_tool)
        {
            case AnnotTool.Select:
            {
                // endpoint handles of a selected line / arrow
                if (_selected is { Kind: AnnotationKind.Line or AnnotationKind.Arrow } ln && ln.Page == page.PageIndex)
                {
                    if ((page.ToView(ln.Start.X, ln.Start.Y) - local).Length < 10) { StartMove(ln, resize: false); _dragEndpoint = 1; return true; }
                    if ((page.ToView(ln.End.X, ln.End.Y) - local).Length < 10) { StartMove(ln, resize: false); _dragEndpoint = 2; return true; }
                }
                // resize handle of the current selection?
                if (_selected != null && _selected.Page == page.PageIndex && IsOnResizeHandle(page, _selected, local))
                {
                    StartMove(_selected, resize: true);
                    return true;
                }
                var hit = HitAnnotation(page, local);
                SelectAnnotation(hit);
                if (hit == null) return false; // let the viewer select text / pan
                if (e.ClickCount == 2 && hit.Kind is AnnotationKind.Text or AnnotationKind.Note) { OpenEditor(page, hit); return true; }
                StartMove(hit, resize: false);
                return true;
            }
            case AnnotTool.Pen:
                _draft = new Annotation { Kind = AnnotationKind.Ink, Page = page.PageIndex, Color = _color, Thickness = _thickness, Rotate = DisplayRotation(page.PageIndex), Strokes = new() { new() { new PointD(px, py) } } };
                _preview = new Polyline { Stroke = new SolidColorBrush(ToColor(_color)), StrokeThickness = _thickness * page.DipsPerPoint, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, IsHitTestVisible = false };
                ((Polyline)_preview).Points.Add(local);
                page.AnnotationLayer.Children.Add(_preview);
                return true;
            case AnnotTool.Rectangle or AnnotTool.Ellipse or AnnotTool.Arrow or AnnotTool.Line:
                _draft = new Annotation
                {
                    Kind = _tool switch { AnnotTool.Rectangle => AnnotationKind.Rectangle, AnnotTool.Ellipse => AnnotationKind.Ellipse, AnnotTool.Arrow => AnnotationKind.Arrow, _ => AnnotationKind.Line },
                    Page = page.PageIndex, Color = _color, Thickness = _thickness, Start = new PointD(px, py), End = new PointD(px, py), Rotate = DisplayRotation(page.PageIndex),
                };
                return true;
            case AnnotTool.Eraser:
                var victim = HitAnnotation(page, local);
                if (victim != null) Session.RemoveAnnotation(victim);
                return true;
            case AnnotTool.Note:
                CreateNote(page, local);
                return true;
            case AnnotTool.Text:
            {
                // default box ~220pt wide, kept fully inside the page so right-aligned (Arabic) text is visible
                double dpp = page.DipsPerPoint;
                double wDip = Math.Min(220 * dpp, page.Width - 8), hDip = _fontSize * 2.4 * dpp;
                double left = Math.Clamp(local.X, 4, Math.Max(4, page.Width - wDip - 4));
                double top = Math.Clamp(local.Y, 4, Math.Max(4, page.Height - hDip - 4));
                var a = new Annotation { Kind = AnnotationKind.Text, Page = page.PageIndex, Color = _color, FontSize = _fontSize, FontFamily = _fontFamily,
                                         Bounds = ViewToPage(page, new Rect(left, top, wDip, hDip)), Rotate = DisplayRotation(page.PageIndex) };
                Session.AddAnnotation(a);
                OpenEditor(page, a);
                return true;
            }
            case AnnotTool.Signature when _pendingSignature != null:
            {
                var img = DecodePng(_pendingSignature);
                double wDip = 160 * page.DipsPerPoint, hDip = img == null ? 60 * page.DipsPerPoint : wDip * img.PixelHeight / Math.Max(1, img.PixelWidth);
                var a = new Annotation { Kind = AnnotationKind.Image, Page = page.PageIndex, ImagePng = _pendingSignature, Rotate = DisplayRotation(page.PageIndex),
                                         Bounds = ViewToPage(page, new Rect(local.X - wDip / 2, local.Y - hDip / 2, wDip, hDip)) };
                Session.AddAnnotation(a);
                SetTool(AnnotTool.Select);
                SelectAnnotation(Session.Annotations.Last());
                return true;
            }
        }
        return false;
    }

    public void OnMouseMove(PageView page, Point local, MouseEventArgs e)
    {
        if (_dragPage == null) return;
        var (px, py) = page.ToPage(local);
        if (_moving && _selected != null)
        {
            var (sx, sy) = page.ToPage(_dragStart);
            double dx = px - sx, dy = py - sy;
            if (_dragEndpoint != 0)
            {
                if (_dragEndpoint == 1) _selected.Start = new PointD(px, py); else _selected.End = new PointD(px, py);
            }
            else if (_resizing)
            {
                // the handle is the bottom-right corner on screen; work in view space so rotation does not matter
                var v = page.ToView(_origBounds);
                double w = Math.Max(12, local.X - v.Left), h = Math.Max(12, local.Y - v.Top);
                if (_selected.Kind == AnnotationKind.Image && v.Width > 0) h = w * v.Height / v.Width; // keep signature aspect ratio
                _selected.Bounds = ViewToPage(page, new Rect(v.Left, v.Top, w, h));
            }
            else
            {
                var orig = _moveOriginal!;
                var moved = orig.Clone();
                moved.Id = _selected.Id;
                moved.Offset(dx, dy);
                CopyGeometry(moved, _selected);
            }
            DrawAnnotations(page);
            return;
        }
        if (_draft == null) return;
        if (_draft.Kind == AnnotationKind.Ink && _preview is Polyline pl)
        {
            var last = pl.Points[^1];
            if ((last - local).Length < 1.5) return;
            pl.Points.Add(local);
            _draft.Strokes[0].Add(new PointD(px, py));
            return;
        }
        _draft.End = new PointD(px, py);
        _draft.Bounds = RectD.FromLTRB(_draft.Start.X, _draft.Start.Y, px, py);
        if (_preview != null) page.AnnotationLayer.Children.Remove(_preview);
        _preview = BuildShape(page, _draft);
        if (_preview != null) { _preview.IsHitTestVisible = false; page.AnnotationLayer.Children.Add(_preview); }
    }

    public void OnMouseUp(PageView page, Point local, MouseButtonEventArgs e)
    {
        if (_moving && _selected != null)
        {
            _moving = _resizing = false;
            _dragEndpoint = 0;
            Session.UpdateAnnotation(_selected, checkpoint: false);
            _dragPage = null;
            return;
        }
        if (_draft != null)
        {
            if (_preview != null) page.AnnotationLayer.Children.Remove(_preview);
            var d = _draft;
            _draft = null; _preview = null;
            bool big = d.Kind == AnnotationKind.Ink ? d.Strokes[0].Count > 1 : (page.ToView(d.Start.X, d.Start.Y) - local).Length > 4;
            if (big) Session.AddAnnotation(d);
        }
        _dragPage = null;
    }

    private void StartMove(Annotation a, bool resize)
    {
        Session.Checkpoint();
        _moving = true; _resizing = resize;
        _origBounds = a.Bounds; _origStart = a.Start; _origEnd = a.End;
        _moveOriginal = a.Clone();
    }

    private static void CopyGeometry(Annotation from, Annotation to)
    {
        to.Rects = from.Rects; to.Strokes = from.Strokes; to.Bounds = from.Bounds; to.Start = from.Start; to.End = from.End;
    }

    // ============================================================ hit testing & selection

    private Annotation? HitAnnotation(PageView page, Point local)
    {
        var (px, py) = page.ToPage(local);
        double tol = 6 / Math.Max(0.1, page.DipsPerPoint);
        for (int i = Session.Annotations.Count - 1; i >= 0; i--)
        {
            var a = Session.Annotations[i];
            if (a.Page != page.PageIndex) continue;
            switch (a.Kind)
            {
                case AnnotationKind.Ink:
                    foreach (var s in a.Strokes)
                        for (int k = 0; k < s.Count; k++)
                        {
                            var p0 = s[k]; var p1 = k + 1 < s.Count ? s[k + 1] : p0;
                            if (DistToSegment(px, py, p0, p1) <= tol + a.Thickness / 2) return a;
                        }
                    break;
                case AnnotationKind.Line or AnnotationKind.Arrow:
                    if (DistToSegment(px, py, a.Start, a.End) <= tol + a.Thickness) return a;
                    break;
                case AnnotationKind.Rectangle or AnnotationKind.Ellipse:
                    var b = a.Bounds;
                    bool inside = b.Inflate(tol).Contains(px, py), deep = b.Inflate(-tol - a.Thickness).Contains(px, py);
                    if (inside && !deep) return a;
                    break;
                case AnnotationKind.Note:
                    if (new RectD(a.Bounds.X, a.Bounds.Y, 20, 20).Inflate(tol).Contains(px, py)) return a;
                    break;
                default:
                    if (a.GetExtent().Inflate(tol / 2).Contains(px, py)) return a;
                    break;
            }
        }
        return null;
    }

    private static double DistToSegment(double x, double y, PointD a, PointD b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y, len2 = dx * dx + dy * dy;
        double t = len2 < 1e-9 ? 0 : Math.Clamp(((x - a.X) * dx + (y - a.Y) * dy) / len2, 0, 1);
        double cx = a.X + t * dx - x, cy = a.Y + t * dy - y;
        return Math.Sqrt(cx * cx + cy * cy);
    }

    private bool IsOnResizeHandle(PageView page, Annotation a, Point local)
    {
        if (a.Kind is not (AnnotationKind.Rectangle or AnnotationKind.Ellipse or AnnotationKind.Text or AnnotationKind.Image)) return false;
        var r = page.ToView(a.Bounds);
        return (new Point(r.Right, r.Bottom) - local).Length < 12;
    }

    private void SelectAnnotation(Annotation? a)
    {
        _selected = a;
        _deleteBtn.IsEnabled = a != null;
        if (a != null)
        {
            _color = a.Color;
            if (a.Kind == AnnotationKind.Text)
            {
                _thicknessSlider.Value = Math.Clamp((a.FontSize - 6) / 2.5, 0.5, 12);
                foreach (ComboBoxItem it in _fontBox.Items) if ((string)it.Tag == a.FontFamily) { _fontBox.SelectedItem = it; break; }
            }
            else if (!a.IsTextMarkup && a.Kind != AnnotationKind.Image) _thicknessSlider.Value = Math.Clamp(a.Thickness, 0.5, 12);
        }
        RedrawAnnotations();
    }

    private void ApplyStyleToSelection()
    {
        if (_selected == null) return;
        var a = _selected.Clone();
        if (a.Kind != AnnotationKind.Image) a.Color = _color;
        if (a.Kind == AnnotationKind.Text) { a.FontSize = _fontSize; a.FontFamily = _fontFamily; }
        else if (a.Kind is AnnotationKind.Ink or AnnotationKind.Rectangle or AnnotationKind.Ellipse or AnnotationKind.Arrow or AnnotationKind.Line) a.Thickness = _thickness;
        if (a.Color == _selected.Color && a.FontSize == _selected.FontSize && a.Thickness == _selected.Thickness && a.FontFamily == _selected.FontFamily) return;
        Session.UpdateAnnotation(a);
        _selected = Session.Annotations.FirstOrDefault(x => x.Id == a.Id);
        RedrawAnnotations();
    }

    private void DeleteSelectedAnnotation()
    {
        if (_selected == null) return;
        Session.RemoveAnnotation(_selected);
        SelectAnnotation(null);
    }

    private bool HandleAnnotationKey(KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBox) return false;
        if (e.Key == Key.Delete && _selected != null) { DeleteSelectedAnnotation(); return true; }
        if (e.Key == Key.Escape && (_selected != null || _tool != AnnotTool.None))
        {
            if (_selected != null) SelectAnnotation(null); else SetTool(AnnotTool.None);
            return true;
        }
        return false;
    }

    // ============================================================ notes & text editing

    private void CreateNote(PageView page, Point local)
    {
        var (px, py) = page.ToPage(local);
        var a = new Annotation { Kind = AnnotationKind.Note, Page = page.PageIndex, Color = 0xFFFFC107, Bounds = new RectD(px - 10, py - 10, 20, 20), Rotate = DisplayRotation(page.PageIndex) };
        Session.AddAnnotation(a);
        OpenEditor(page, Session.Annotations.Last());
    }

    private TextBox? _editor;
    private Annotation? _editing;
    private PageView? _editorPage;

    private void OpenEditor(PageView page, Annotation a)
    {
        CommitPendingEdits();
        _editing = a; _editorPage = page;
        double dpp = page.DipsPerPoint;
        var tb = new TextBox
        {
            Text = a.Text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily(a.Kind == AnnotationKind.Text ? a.FontFamily : "Segoe UI"),
            FontSize = a.Kind == AnnotationKind.Text ? Math.Max(6, a.FontSize * dpp) : 13,
            Foreground = a.Kind == AnnotationKind.Text ? new SolidColorBrush(ToColor(a.Color)) : Brushes.Black,
            Background = a.Kind == AnnotationKind.Text ? new SolidColorBrush(Color.FromArgb(40, 0, 120, 215)) : new SolidColorBrush(Color.FromRgb(255, 248, 196)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0, 120, 215)), BorderThickness = new Thickness(1), Padding = new Thickness(2),
            CaretBrush = Brushes.Black, VerticalContentAlignment = VerticalAlignment.Top,
        };
        tb.Tag = Loc.T(a.Kind == AnnotationKind.Note ? "Ann_NotePlaceholder" : "Ann_TextPlaceholder");
        tb.FlowDirection = Editing.TextImage.ContainsRtl(a.Text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        tb.TextChanged += (_, _) =>
        {
            var rtl = Editing.TextImage.ContainsRtl(tb.Text);
            tb.FlowDirection = rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        };
        if (a.Kind == AnnotationKind.Text)
        {
            var r = page.ToView(a.Bounds);
            int rel = RelativeRotation(page, a);
            double w = rel % 180 == 0 ? r.Width : r.Height, h = rel % 180 == 0 ? r.Height : r.Width;
            Canvas.SetLeft(tb, r.X + (r.Width - w) / 2); Canvas.SetTop(tb, r.Y + (r.Height - h) / 2);
            tb.Width = Math.Max(60, w); tb.MinHeight = h;
            TextBlock.SetLineHeight(tb, a.FontSize * dpp * 1.2); TextBlock.SetLineStackingStrategy(tb, LineStackingStrategy.BlockLineHeight);
            tb.RenderTransformOrigin = new Point(0.5, 0.5);
            tb.RenderTransform = new RotateTransform(rel);
        }
        else
        {
            var r = page.ToView(a.Bounds);
            Canvas.SetLeft(tb, Math.Min(r.Right + 4, page.Width - 230)); Canvas.SetTop(tb, r.Y);
            tb.Width = 220; tb.Height = 120;
        }
        tb.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { CommitPendingEdits(); e.Handled = true; Viewer.Focus(); } };
        tb.LostKeyboardFocus += (_, _) => Dispatcher.BeginInvoke(CommitPendingEdits);
        _editor = tb;
        page.AnnotationLayer.Children.Add(tb);
        Dispatcher.BeginInvoke(() => { tb.Focus(); tb.CaretIndex = tb.Text.Length; }, System.Windows.Threading.DispatcherPriority.Input);
    }

    /// <summary>Applies any open in-place editor to its annotation.</summary>
    private void CommitPendingEdits()
    {
        if (_editor == null || _editing == null) return;
        var tb = _editor; var a = _editing; var page = _editorPage;
        _editor = null; _editing = null; _editorPage = null;
        page?.AnnotationLayer.Children.Remove(tb);
        var text = tb.Text.TrimEnd();
        if (a.Kind == AnnotationKind.Text && text.Length == 0) { Session.RemoveAnnotation(a); return; }
        if (text != a.Text)
        {
            var c = a.Clone();
            c.Text = text;
            if (c.Kind == AnnotationKind.Text && page != null && tb.ActualHeight > 0)
            {   // grow the box (in its own visual orientation) to fit the typed text
                var fr = AnnotationFrame.From(c.Bounds, c.Rotate);
                double hPt = Math.Max(fr.Height, tb.ActualHeight / page.DipsPerPoint), wPt = Math.Max(fr.Width, tb.ActualWidth / page.DipsPerPoint);
                var top = fr.At(0, fr.Height);           // visual top-left stays fixed
                var p1 = new PointD(top.X, top.Y);
                var p2 = new PointD(top.X + fr.Right.X * wPt - fr.Up.X * hPt, top.Y + fr.Right.Y * wPt - fr.Up.Y * hPt);
                c.Bounds = RectD.FromLTRB(p1.X, p1.Y, p2.X, p2.Y);
            }
            Session.UpdateAnnotation(c);
        }
        else RedrawAnnotations();
    }

    // ============================================================ drawing

    private void OnAnnotationsChanged()
    {
        if (_selected != null) _selected = Session.Annotations.FirstOrDefault(a => a.Id == _selected.Id);
        _deleteBtn.IsEnabled = _selected != null;
        RedrawAnnotations();
        RefreshAnnotationList();
    }

    private void RedrawAnnotations()
    {
        foreach (var pv in Viewer.ActivePages) DrawAnnotations(pv);
    }

    private void DrawAnnotations(PageView pv)
    {
        var layer = pv.AnnotationLayer;
        // keep an open editor, rebuild everything else
        for (int i = layer.Children.Count - 1; i >= 0; i--) if (layer.Children[i] != _editor) layer.Children.RemoveAt(i);
        foreach (var a in Session.Annotations.Where(a => a.Page == pv.PageIndex))
        {
            if (a == _editing && a.Kind == AnnotationKind.Text) continue;
            foreach (var el in BuildVisuals(pv, a)) layer.Children.Insert(0, el);
        }
        if (_selected != null && _selected.Page == pv.PageIndex)
        {
            var r = pv.ToView(_selected.GetExtent()).Value(4);
            var sel = new Rectangle { Width = r.Width, Height = r.Height, Stroke = new SolidColorBrush(Color.FromRgb(0, 120, 215)), StrokeThickness = 1.2,
                                      StrokeDashArray = new DoubleCollection { 4, 3 }, IsHitTestVisible = false };
            Canvas.SetLeft(sel, r.X); Canvas.SetTop(sel, r.Y);
            layer.Children.Add(sel);
            if (_selected.Kind is AnnotationKind.Line or AnnotationKind.Arrow)
            {
                foreach (var p in new[] { _selected.Start, _selected.End })
                {
                    var c = pv.ToView(p.X, p.Y);
                    var h = new Ellipse { Width = 11, Height = 11, Fill = Brushes.White, Stroke = new SolidColorBrush(Color.FromRgb(0, 120, 215)), StrokeThickness = 2, IsHitTestVisible = false };
                    Canvas.SetLeft(h, c.X - 5.5); Canvas.SetTop(h, c.Y - 5.5);
                    layer.Children.Add(h);
                }
            }
            if (_selected.Kind is AnnotationKind.Rectangle or AnnotationKind.Ellipse or AnnotationKind.Text or AnnotationKind.Image)
            {
                var b = pv.ToView(_selected.Bounds);
                var handle = new Rectangle { Width = 10, Height = 10, Fill = Brushes.White, Stroke = new SolidColorBrush(Color.FromRgb(0, 120, 215)), StrokeThickness = 1.5, IsHitTestVisible = false };
                Canvas.SetLeft(handle, b.Right - 5); Canvas.SetTop(handle, b.Bottom - 5);
                layer.Children.Add(handle);
            }
        }
    }

    private IEnumerable<UIElement> BuildVisuals(PageView pv, Annotation a)
    {
        var color = ToColor(a.Color);
        double dpp = pv.DipsPerPoint;
        switch (a.Kind)
        {
            case AnnotationKind.Highlight:
                var fill = new SolidColorBrush(Color.FromArgb(100, color.R, color.G, color.B));
                foreach (var r in a.Rects) yield return Positioned(new Rectangle { Fill = fill, IsHitTestVisible = false }, pv.ToView(r));
                break;
            case AnnotationKind.Underline or AnnotationKind.Strikeout:
                foreach (var r in a.Rects)
                {
                    // same geometry as the PDF writer (rotation-aware), mapped to the screen
                    var fr = AnnotationFrame.From(r, a.Rotate);
                    double y = a.Kind == AnnotationKind.Underline ? fr.Height * 0.12 : fr.Height * 0.45;
                    var p1 = fr.At(0, y); var p2 = fr.At(fr.Width, y);
                    var s1 = pv.ToView(p1.X, p1.Y); var s2 = pv.ToView(p2.X, p2.Y);
                    yield return new Line { X1 = s1.X, Y1 = s1.Y, X2 = s2.X, Y2 = s2.Y, Stroke = new SolidColorBrush(color),
                                            StrokeThickness = Math.Max(1, fr.Height * 0.07 * dpp), IsHitTestVisible = false };
                }
                break;
            case AnnotationKind.Note:
            {
                var r = pv.ToView(new RectD(a.Bounds.X, a.Bounds.Y, 20, 20));
                var icon = new Border
                {
                    Width = 22, Height = 22, CornerRadius = new CornerRadius(4), Background = new SolidColorBrush(color),
                    BorderBrush = new SolidColorBrush(Color.FromRgb(120, 90, 0)), BorderThickness = new Thickness(1),
                    Child = new TextBlock { Text = "", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 12, Foreground = Brushes.Black, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                    ToolTip = string.IsNullOrWhiteSpace(a.Text) ? null : a.Text, Cursor = Cursors.Hand,
                };
                Canvas.SetLeft(icon, r.X); Canvas.SetTop(icon, r.Y);
                // collapsible: click the icon to open/close the note
                icon.MouseLeftButtonDown += (_, e) => { if (_tool is AnnotTool.None or AnnotTool.Select or AnnotTool.Highlight) { e.Handled = true; if (_editing == a) CommitPendingEdits(); else OpenEditor(pv, a); } };
                yield return icon;
                break;
            }
            case AnnotationKind.Text:
            {
                var tb = new TextBlock
                {
                    Text = a.Text, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily(a.FontFamily),
                    FontSize = Math.Max(4, a.FontSize * dpp), Foreground = new SolidColorBrush(color), IsHitTestVisible = false,
                    Padding = new Thickness(2 * dpp, 2 * dpp, 2 * dpp, 0),
                    LineHeight = Math.Max(4, a.FontSize * dpp * 1.2), LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                    FlowDirection = Editing.TextImage.ContainsRtl(a.Text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
                };
                yield return Oriented(tb, pv, a);
                break;
            }
            case AnnotationKind.Image when a.ImagePng != null:
            {
                var img = new Image { Source = DecodePng(a.ImagePng), Stretch = Stretch.Fill, IsHitTestVisible = false };
                yield return Oriented(img, pv, a);
                break;
            }
            default:
                var s = BuildShape(pv, a);
                if (s != null) { s.IsHitTestVisible = false; yield return s; }
                break;
        }
    }

    private Shape? BuildShape(PageView pv, Annotation a)
    {
        var brush = new SolidColorBrush(ToColor(a.Color));
        double w = Math.Max(0.8, a.Thickness * pv.DipsPerPoint);
        switch (a.Kind)
        {
            case AnnotationKind.Ink:
                var pl = new Polyline { Stroke = brush, StrokeThickness = w, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
                foreach (var s in a.Strokes) foreach (var p in s) pl.Points.Add(pv.ToView(p.X, p.Y));
                return pl;
            case AnnotationKind.Rectangle:
                return (Shape)Positioned(new Rectangle { Stroke = brush, StrokeThickness = w }, pv.ToView(a.Bounds));
            case AnnotationKind.Ellipse:
                return (Shape)Positioned(new Ellipse { Stroke = brush, StrokeThickness = w }, pv.ToView(a.Bounds));
            case AnnotationKind.Line or AnnotationKind.Arrow:
            {
                var s = pv.ToView(a.Start.X, a.Start.Y); var e = pv.ToView(a.End.X, a.End.Y);
                var geo = new StreamGeometry();
                using (var ctx = geo.Open())
                {
                    var d = e - s; double len = d.Length;
                    if (len < 0.1) { ctx.BeginFigure(s, false, false); ctx.LineTo(e, true, false); }
                    else
                    {
                        d /= len;
                        double head = Math.Max(7, a.Thickness * 4) * pv.DipsPerPoint;
                        var lineEnd = a.Kind == AnnotationKind.Arrow ? e - d * head * 0.8 : e;
                        ctx.BeginFigure(s, false, false); ctx.LineTo(lineEnd, true, false);
                        if (a.Kind == AnnotationKind.Arrow)
                        {
                            var n = new Vector(-d.Y, d.X) * head * 0.5;
                            var b = e - d * head;
                            ctx.BeginFigure(e, true, true); ctx.LineTo(b + n, true, false); ctx.LineTo(b - n, true, false);
                        }
                    }
                }
                return new System.Windows.Shapes.Path { Data = geo, Stroke = brush, Fill = brush, StrokeThickness = w, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
            }
        }
        return null;
    }

    /// <summary>How far (clockwise) the page is turned now compared with when the annotation was created.</summary>
    private int RelativeRotation(PageView pv, Annotation a) => AnnotationFrame.Normalize(DisplayRotation(pv.PageIndex) - a.Rotate);

    /// <summary>
    /// Places text/images in the annotation's own orientation: upright as created, turned with the page when the
    /// page or the view is rotated afterwards - exactly how the saved PDF looks.
    /// </summary>
    private FrameworkElement Oriented(FrameworkElement e, PageView pv, Annotation a)
    {
        var r = pv.ToView(a.Bounds);
        int rel = RelativeRotation(pv, a);
        double w = rel % 180 == 0 ? r.Width : r.Height, h = rel % 180 == 0 ? r.Height : r.Width;
        e.Width = Math.Max(1, w); e.Height = Math.Max(1, h);
        Canvas.SetLeft(e, r.X + (r.Width - w) / 2); Canvas.SetTop(e, r.Y + (r.Height - h) / 2);
        if (rel != 0) { e.RenderTransformOrigin = new Point(0.5, 0.5); e.RenderTransform = new RotateTransform(rel); }
        return e;
    }

    private static FrameworkElement Positioned(FrameworkElement e, Rect r)
    {
        e.Width = Math.Max(1, r.Width); e.Height = Math.Max(1, r.Height);
        Canvas.SetLeft(e, r.X); Canvas.SetTop(e, r.Y);
        return e;
    }

    private static Color ToColor(uint argb) => Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);

    private static readonly Dictionary<byte[], BitmapSource?> PngCache = new(ReferenceEqualityComparer.Instance);
    internal static BitmapSource? DecodePng(byte[] png)
    {
        if (PngCache.TryGetValue(png, out var b)) return b;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit(); bmp.StreamSource = new MemoryStream(png); bmp.CacheOption = BitmapCacheOption.OnLoad; bmp.EndInit(); bmp.Freeze();
            return PngCache[png] = bmp;
        }
        catch { return PngCache[png] = null; }
    }

    // ============================================================ annotations list (sidebar)

    private void RefreshAnnotationList()
    {
        AnnotList.Items.Clear();
        foreach (var a in Session.Annotations.OrderBy(a => a.Page))
        {
            var kindKey = a.Kind switch
            {
                AnnotationKind.Highlight => "Ann_Kind_Highlight", AnnotationKind.Underline => "Ann_Kind_Underline", AnnotationKind.Strikeout => "Ann_Kind_Strike",
                AnnotationKind.Note => "Ann_Kind_Note", AnnotationKind.Ink => "Ann_Kind_Ink", AnnotationKind.Text => "Ann_Kind_Text",
                AnnotationKind.Rectangle => "Ann_Kind_Rect", AnnotationKind.Ellipse => "Ann_Kind_Ellipse", AnnotationKind.Arrow => "Ann_Kind_Arrow",
                AnnotationKind.Line => "Ann_Kind_Line", _ => "Ann_Kind_Image",
            };
            var dot = new Ellipse { Width = 10, Height = 10, Fill = new SolidColorBrush(ToColor(a.Color)), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Top };
            dot.Margin = new Thickness(0, 4, 8, 0);
            var title = new TextBlock { Text = $"{Loc.T(kindKey)} • {Loc.T("Ann_Page", a.Page + 1)}", FontWeight = FontWeights.SemiBold, FontSize = 12 };
            var body = new TextBlock { Text = a.Text, TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 34, TextWrapping = TextWrapping.Wrap, FontSize = 11.5 };
            body.SetResourceReference(TextBlock.ForegroundProperty, "TextDimBrush");
            var stack = new StackPanel(); stack.Children.Add(title); if (!string.IsNullOrWhiteSpace(a.Text)) stack.Children.Add(body);
            var row = new DockPanel { Tag = a };
            DockPanel.SetDock(dot, Dock.Left);
            row.Children.Add(dot); row.Children.Add(stack);
            AnnotList.Items.Add(row);
        }
        SidebarTab_Checked(this, new RoutedEventArgs());
    }

    private void AnnotList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (AnnotList.SelectedItem is not FrameworkElement { Tag: Annotation a }) return;
        Viewer.ScrollIntoView(a.Page, a.GetExtent());
        if (_tool != AnnotTool.Select) SetTool(AnnotTool.Select);
        SelectAnnotation(Session.Annotations.FirstOrDefault(x => x.Id == a.Id));
    }
}

internal static class RectExtensions
{
    public static Rect Value(this Rect r, double inflate) => new(r.X - inflate, r.Y - inflate, r.Width + 2 * inflate, r.Height + 2 * inflate);
}
