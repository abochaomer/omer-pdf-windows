using System.Text.Json.Serialization;

namespace OmerPDF.Core;

public enum AnnotationKind { Highlight, Underline, Strikeout, Note, Ink, Text, Rectangle, Ellipse, Arrow, Line, Image }

/// <summary>
/// An annotation created in Omer PDF. All geometry is in PDF page space (points, origin bottom-left,
/// the same user space PDFium reports), so it is independent of zoom and view rotation and maps 1:1
/// onto the PDF when saving.
/// </summary>
public sealed class Annotation
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public AnnotationKind Kind { get; set; }
    public int Page { get; set; }
    /// <summary>ARGB colour.</summary>
    public uint Color { get; set; } = 0xFFFFD400;
    /// <summary>Stroke width in points (ink, shapes, underline).</summary>
    public double Thickness { get; set; } = 2;

    /// <summary>Text-markup rectangles (highlight / underline / strikeout).</summary>
    public List<RectD> Rects { get; set; } = new();
    /// <summary>Freehand strokes.</summary>
    public List<List<PointD>> Strokes { get; set; } = new();
    /// <summary>Bounds for shapes, text boxes, images and note icons. For Line/Arrow: X,Y = start, Right,Bottom = end.</summary>
    public RectD Bounds { get; set; }
    /// <summary>Start/end points for line and arrow (page space).</summary>
    public PointD Start { get; set; }
    public PointD End { get; set; }

    /// <summary>
    /// Orientation (0/90/180/270, clockwise) the page was displayed with when the annotation was created.
    /// Text, images and markup are written so they look upright in that orientation - exactly as the user saw them -
    /// and they turn together with the page if the page is rotated later, like real page content.
    /// </summary>
    public int Rotate { get; set; }

    public string Text { get; set; } = "";
    public double FontSize { get; set; } = 14;
    public string FontFamily { get; set; } = "Arial";
    /// <summary>PNG bytes for signatures / stamps.</summary>
    public byte[]? ImagePng { get; set; }
    public DateTime Created { get; set; } = DateTime.Now;

    [JsonIgnore] public bool IsTextMarkup => Kind is AnnotationKind.Highlight or AnnotationKind.Underline or AnnotationKind.Strikeout;

    public Annotation Clone()
    {
        var c = (Annotation)MemberwiseClone();
        c.Rects = new List<RectD>(Rects);
        c.Strokes = Strokes.Select(s => new List<PointD>(s)).ToList();
        return c;
    }

    /// <summary>Bounding box of the whole annotation in page space.</summary>
    public RectD GetExtent()
    {
        switch (Kind)
        {
            case AnnotationKind.Highlight or AnnotationKind.Underline or AnnotationKind.Strikeout:
                return Rects.Aggregate(default(RectD), (a, r) => a.Union(r));
            case AnnotationKind.Ink:
                var pts = Strokes.SelectMany(s => s).ToList();
                if (pts.Count == 0) return default;
                return RectD.FromLTRB(pts.Min(p => p.X), pts.Max(p => p.Y), pts.Max(p => p.X), pts.Min(p => p.Y)).Inflate(Thickness / 2);
            case AnnotationKind.Line or AnnotationKind.Arrow:
                return RectD.FromLTRB(Start.X, Start.Y, End.X, End.Y).Inflate(Thickness * 3);
            default:
                return Bounds;
        }
    }

    /// <summary>Moves the annotation by (dx, dy) in page space.</summary>
    public void Offset(double dx, double dy)
    {
        Rects = Rects.Select(r => r with { X = r.X + dx, Y = r.Y + dy }).ToList();
        Strokes = Strokes.Select(s => s.Select(p => new PointD(p.X + dx, p.Y + dy)).ToList()).ToList();
        Bounds = Bounds with { X = Bounds.X + dx, Y = Bounds.Y + dy };
        Start = new PointD(Start.X + dx, Start.Y + dy);
        End = new PointD(End.X + dx, End.Y + dy);
    }
}

/// <summary>A saved signature or stamp (stored as PNG in %APPDATA%\OmerPDF\signatures).</summary>
public sealed class SavedSignature
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string FileName { get; set; } = "";
    public DateTime Created { get; set; } = DateTime.Now;
    public string FullPath => Path.Combine(AppPaths.SignatureImages, FileName);
}

public sealed class SignatureLibrary
{
    public List<SavedSignature> Items { get; set; } = new();
    private static SignatureLibrary? _current;
    public static SignatureLibrary Current => _current ??= JsonStore.Load<SignatureLibrary>(AppPaths.SignaturesFile);
    public void Save() => JsonStore.Save(AppPaths.SignaturesFile, this);

    public SavedSignature Add(byte[] png)
    {
        var s = new SavedSignature { FileName = $"sig-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}.png" };
        File.WriteAllBytes(s.FullPath, png);
        Items.Insert(0, s);
        Save();
        return s;
    }

    public void Remove(SavedSignature s)
    {
        Items.Remove(s);
        try { File.Delete(s.FullPath); } catch { }
        Save();
    }
}
