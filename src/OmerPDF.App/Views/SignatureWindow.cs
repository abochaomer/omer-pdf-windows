using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using OmerPDF.App.Services;

namespace OmerPDF.App.Views;

/// <summary>
/// Signature & stamp manager: draw a signature (mouse, pen or touch) or import a transparent PNG,
/// save it to the local library (%APPDATA%\OmerPDF\signatures) and pick one with a single click.
/// </summary>
public sealed class SignatureWindow : ThemedDialog
{
    private readonly InkCanvas _ink = new() { Height = 170, Background = Brushes.White };
    private readonly WrapPanel _library = new();
    private byte[]? _result;
    private Color _inkColor = Color.FromRgb(16, 40, 140);

    private SignatureWindow()
    {
        DialogTitle = Loc.T("Sig_Title");
        _ink.DefaultDrawingAttributes = new DrawingAttributes { Color = _inkColor, Width = 3.2, Height = 3.2, FitToCurve = true, IgnorePressure = false };
        _ink.EditingMode = InkCanvasEditingMode.Ink;
        _ink.FlowDirection = FlowDirection.LeftToRight;

        var root = new StackPanel { Width = 560 };
        var drawTitle = new TextBlock { Text = Loc.T("Sig_Draw"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) };
        root.Children.Add(drawTitle);
        var pad = new Grid();
        pad.Children.Add(new Border { CornerRadius = new CornerRadius(8), ClipToBounds = true, Child = _ink, BorderThickness = new Thickness(1), BorderBrush = Brushes.Gray });
        var hint = new TextBlock { Text = Loc.T("Sig_Hint"), Foreground = Brushes.Gray, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 10), IsHitTestVisible = false };
        var line = new Border { Height = 1, Background = Brushes.LightGray, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(30, 0, 30, 34), IsHitTestVisible = false };
        pad.Children.Add(line);
        pad.Children.Add(hint);
        root.Children.Add(pad);

        var tools = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        var colors = new StackPanel { Orientation = Orientation.Horizontal };
        colors.Children.Add(new TextBlock { Text = Loc.T("Sig_Ink") + ":", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        foreach (var c in new[] { Color.FromRgb(16, 40, 140), Color.FromRgb(17, 17, 17), Color.FromRgb(200, 20, 30) })
        {
            var b = new Button { Width = 26, Height = 26, Padding = new Thickness(0), Content = new System.Windows.Shapes.Ellipse { Width = 16, Height = 16, Fill = new SolidColorBrush(c) } };
            b.Click += (_, _) =>
            {
                _inkColor = c;
                _ink.DefaultDrawingAttributes.Color = c;
                foreach (var s in _ink.Strokes) s.DrawingAttributes.Color = c;
            };
            colors.Children.Add(b);
        }
        DockPanel.SetDock(colors, Dock.Left);
        tools.Children.Add(colors);
        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        right.Children.Add(MakeButton("Sig_Clear", "Btn.Secondary", () => _ink.Strokes.Clear()));
        right.Children.Add(MakeButton("Sig_Import", "Btn.Secondary", Import));
        right.Children.Add(MakeButton("Sig_Save", "Btn.Primary", SaveDrawn));
        tools.Children.Add(right);
        root.Children.Add(tools);

        root.Children.Add(new TextBlock { Text = Loc.T("Sig_Saved"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 18, 0, 6) });
        root.Children.Add(new ScrollViewer { Content = _library, MaxHeight = 260, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Body = root;
        AddButton("Dlg_Cancel", false, () => DialogResult = false, isCancel: true);
        RefreshLibrary();
    }

    private Button MakeButton(string key, string style, Action onClick)
    {
        var b = new Button { Content = Loc.T(key), Margin = new Thickness(6, 0, 0, 0) };
        b.SetResourceReference(StyleProperty, style);
        b.Click += (_, _) => onClick();
        return b;
    }

    /// <summary>Shows the manager; returns the PNG of the chosen signature or null.</summary>
    public static byte[]? Pick(Window? owner)
    {
        var w = new SignatureWindow();
        if (owner != null && owner.IsLoaded) w.Owner = owner;
        return w.ShowDialog() == true ? w._result : null;
    }

    private void RefreshLibrary()
    {
        _library.Children.Clear();
        var items = SignatureLibrary.Current.Items.Where(i => File.Exists(i.FullPath)).ToList();
        if (items.Count == 0)
        {
            var t = new TextBlock { Text = Loc.T("Sig_Empty"), Margin = new Thickness(0, 4, 0, 4) };
            t.SetResourceReference(StyleProperty, "Text.Dim");
            _library.Children.Add(t);
            return;
        }
        foreach (var item in items)
        {
            var bytes = File.ReadAllBytes(item.FullPath);
            var img = new Image { Source = DocumentView.DecodePng(bytes), Height = 70, MaxWidth = 220, Stretch = Stretch.Uniform };
            var card = new Button { Padding = new Thickness(8), Margin = new Thickness(0, 0, 8, 8), Background = Brushes.White, Content = img, Width = 240, Height = 90 };
            card.Click += (_, _) => { _result = bytes; DialogResult = true; };
            var del = new Button { Content = "", Width = 26, Height = 26, Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 4, 12, 0) };
            del.SetResourceReference(StyleProperty, "Btn.Icon");
            del.SetResourceReference(ToolTipProperty, "Sig_Delete");
            del.Foreground = Brushes.DimGray;
            del.Click += (_, e) => { SignatureLibrary.Current.Remove(item); RefreshLibrary(); e.Handled = true; };
            var g = new Grid(); g.Children.Add(card); g.Children.Add(del);
            _library.Children.Add(g);
        }
    }

    private void SaveDrawn()
    {
        if (_ink.Strokes.Count == 0) return;
        var png = RenderStrokes(_ink.Strokes);
        SignatureLibrary.Current.Add(png);
        _ink.Strokes.Clear();
        RefreshLibrary();
    }

    private void Import()
    {
        var dlg = new OpenFileDialog { Filter = Loc.T("Dlg_ImageFilter") };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            // normalise any image to PNG (keeps transparency)
            var decoder = BitmapDecoder.Create(new Uri(dlg.FileName), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(decoder.Frames[0]));
            using var ms = new MemoryStream();
            enc.Save(ms);
            SignatureLibrary.Current.Add(ms.ToArray());
            RefreshLibrary();
        }
        catch (Exception ex) { Dialogs.Error(this, Loc.Error(ex)); }
    }

    /// <summary>Renders ink strokes, cropped to their bounds, to a transparent PNG at 4x resolution.</summary>
    private static byte[] RenderStrokes(StrokeCollection strokes)
    {
        var bounds = strokes.GetBounds();
        bounds.Inflate(6, 6);
        const double scale = 4;
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(scale, scale));
            dc.PushTransform(new TranslateTransform(-bounds.X, -bounds.Y));
            strokes.Draw(dc);
        }
        var rtb = new RenderTargetBitmap((int)Math.Ceiling(bounds.Width * scale), (int)Math.Ceiling(bounds.Height * scale), 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }
}
