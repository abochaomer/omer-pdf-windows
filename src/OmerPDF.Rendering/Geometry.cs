namespace OmerPDF.Rendering;

/// <summary>
/// Affine mapping between PDF page space (points, origin bottom-left, as PDFium reports it) and
/// normalised device space (0..1 across the displayed page, origin top-left) for a given view rotation.
/// Multiply normalised coordinates by the on-screen page size to get pixels/DIPs.
/// </summary>
public readonly struct PageTransform
{
    // u = A*x + C*y + E ; v = B*x + D*y + F
    public readonly double A, B, C, D, E, F;
    public PageTransform(double a, double b, double c, double d, double e, double f) { A = a; B = b; C = c; D = d; E = e; F = f; }

    public (double U, double V) ToDevice(double x, double y) => (A * x + C * y + E, B * x + D * y + F);

    public (double X, double Y) ToPage(double u, double v)
    {
        double det = A * D - B * C;
        double du = u - E, dv = v - F;
        return ((D * du - C * dv) / det, (A * dv - B * du) / det);
    }

    /// <summary>Converts a page-space rectangle into a normalised device-space rectangle.</summary>
    public RectD ToDevice(RectD pageRect)
    {
        var (u1, v1) = ToDevice(pageRect.Left, pageRect.Top);
        var (u2, v2) = ToDevice(pageRect.Right, pageRect.Bottom);
        return RectD.FromLTRB(u1, v1, u2, v2);
    }
}
