using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OmerPDF.Rendering;

namespace OmerPDF.App.Controls;

/// <summary>
/// Visual for one page inside the viewer: a base bitmap (whole page, possibly capped resolution),
/// an optional high-resolution "detail" tile for the visible part when zoomed in a lot, and overlay
/// layers (search hits, selection, annotations). Page views are pooled and recycled while scrolling.
/// </summary>
public sealed class PageView : Canvas
{
    public int PageIndex { get; private set; } = -1;
    public PageTransform Transform { get; private set; }

    internal readonly Image BaseImage = new() { Stretch = Stretch.Fill, IsHitTestVisible = false };
    internal readonly Image DetailImage = new() { Stretch = Stretch.Fill, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    /// <summary>Search hits and text selection.</summary>
    public readonly Canvas HighlightLayer = new() { IsHitTestVisible = false };
    /// <summary>Annotation visuals (owned by the annotation layer of the document tab).</summary>
    public readonly Canvas AnnotationLayer = new() { ClipToBounds = true };
    private readonly Border _shadow = new() { IsHitTestVisible = false };

    // render bookkeeping
    internal int BaseGeneration;
    internal int DetailGeneration;
    internal int BasePixelWidth, BasePixelHeight;
    internal Int32Rect DetailRect;     // in full-page device pixels
    internal bool BaseIsFinal;

    public PageView()
    {
        ClipToBounds = false;
        _shadow.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 10, ShadowDepth = 1, Opacity = 0.35 };
        Children.Add(_shadow);
        Children.Add(BaseImage);
        Children.Add(DetailImage);
        Children.Add(HighlightLayer);
        Children.Add(AnnotationLayer);
        RenderOptions.SetBitmapScalingMode(BaseImage, BitmapScalingMode.HighQuality);
        RenderOptions.SetBitmapScalingMode(DetailImage, BitmapScalingMode.NearestNeighbor);
        SnapsToDevicePixels = true;
    }

    internal void Assign(int pageIndex, PageTransform transform, Brush paper)
    {
        if (PageIndex != pageIndex)
        {
            BaseImage.Source = null;
            DetailImage.Source = null;
            DetailImage.Visibility = Visibility.Collapsed;
            BasePixelWidth = BasePixelHeight = 0;
            BaseIsFinal = false;
            HighlightLayer.Children.Clear();
            AnnotationLayer.Children.Clear();
        }
        PageIndex = pageIndex;
        Transform = transform;
        _shadow.Background = paper;
    }

    internal void Release()
    {
        PageIndex = -1;
        BaseImage.Source = null;
        DetailImage.Source = null;
        HighlightLayer.Children.Clear();
        AnnotationLayer.Children.Clear();
        BaseGeneration++; DetailGeneration++;
    }

    internal void Arrange(double width, double height)
    {
        Width = width; Height = height;
        foreach (FrameworkElement e in new FrameworkElement[] { _shadow, BaseImage, HighlightLayer, AnnotationLayer })
        { e.Width = width; e.Height = height; }
    }

    internal void SetPaper(Brush paper) => _shadow.Background = paper;

    /// <summary>Page space (points) → local DIPs of this view.</summary>
    public Point ToView(double x, double y)
    {
        var (u, v) = Transform.ToDevice(x, y);
        return new Point(u * Width, v * Height);
    }

    public Rect ToView(RectD pageRect)
    {
        var d = Transform.ToDevice(pageRect);
        return new Rect(d.X * Width, d.Y * Height, d.Width * Width, d.Height * Height);
    }

    /// <summary>Local DIPs → page space (points).</summary>
    public (double X, double Y) ToPage(Point p) => Transform.ToPage(p.X / Width, p.Y / Height);

    /// <summary>Number of DIPs per PDF point at the current zoom (for stroke widths, fonts).</summary>
    public double DipsPerPoint
    {
        get
        {
            var a = ToView(0, 0); var b = ToView(100, 0);
            return (b - a).Length / 100;
        }
    }
}
