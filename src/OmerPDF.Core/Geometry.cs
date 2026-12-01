namespace OmerPDF.Core;

/// <summary>Axis-aligned rectangle (double precision). Used both for page space (points) and device space.</summary>
public readonly record struct RectD(double X, double Y, double Width, double Height)
{
    public double Left => X;
    public double Top => Y;
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public bool IsEmpty => Width <= 0 || Height <= 0;
    public bool Contains(double x, double y) => x >= X && x <= Right && y >= Y && y <= Bottom;

    public static RectD FromLTRB(double l, double t, double r, double b) =>
        new(Math.Min(l, r), Math.Min(t, b), Math.Abs(r - l), Math.Abs(b - t));

    public RectD Union(RectD o) => IsEmpty ? o : o.IsEmpty ? this :
        FromLTRB(Math.Min(Left, o.Left), Math.Min(Top, o.Top), Math.Max(Right, o.Right), Math.Max(Bottom, o.Bottom));

    public bool IntersectsWith(RectD o) => !(o.Left > Right || o.Right < Left || o.Top > Bottom || o.Bottom < Top);
    public RectD Inflate(double d) => new(X - d, Y - d, Width + 2 * d, Height + 2 * d);
}

/// <summary>A point in page space (points) or device space.</summary>
public readonly record struct PointD(double X, double Y);
