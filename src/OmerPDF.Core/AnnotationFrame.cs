namespace OmerPDF.Core;

/// <summary>
/// Describes an axis-aligned page-space rectangle as the user sees it on a page displayed with a clockwise
/// rotation: where its visual bottom-left corner is, which page-space directions are visually "right" and "up",
/// and its visual width/height. Shared by the PDF writer (content matrices) and the on-screen layer so that
/// saved output matches what was drawn, for 0, 90, 180 and 270 degrees.
/// </summary>
public readonly record struct AnnotationFrame(PointD BottomLeft, PointD Right, PointD Up, double Width, double Height)
{
    public static int Normalize(int degrees) => ((degrees % 360) + 360) % 360 / 90 * 90;

    public static AnnotationFrame From(RectD r, int rotateClockwise)
    {
        double minX = r.X, minY = r.Y, maxX = r.Right, maxY = r.Bottom; // RectD: Y = smallest y in page space
        return Normalize(rotateClockwise) switch
        {
            90 => new(new PointD(maxX, minY), new PointD(0, 1), new PointD(-1, 0), r.Height, r.Width),
            180 => new(new PointD(maxX, maxY), new PointD(-1, 0), new PointD(0, -1), r.Width, r.Height),
            270 => new(new PointD(minX, maxY), new PointD(0, -1), new PointD(1, 0), r.Height, r.Width),
            _ => new(new PointD(minX, minY), new PointD(1, 0), new PointD(0, 1), r.Width, r.Height),
        };
    }

    /// <summary>Page-space point at visual offset (x to the right, y upwards) from the visual bottom-left corner.</summary>
    public PointD At(double x, double y) =>
        new(BottomLeft.X + Right.X * x + Up.X * y, BottomLeft.Y + Right.Y * x + Up.Y * y);
}
