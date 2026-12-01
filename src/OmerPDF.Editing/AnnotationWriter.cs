using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Text.Json;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;
using SharpDoc = PdfSharp.Pdf.PdfDocument;

namespace OmerPDF.Editing;

/// <summary>
/// Writes Omer PDF annotations into a PDF so they appear in every viewer (Chrome, Edge, Adobe, phones):
/// highlights, underline/strikeout, ink, shapes, text boxes and signatures are drawn into the page content
/// (wrapped in q/Q so the original graphics state is untouched); sticky notes become standard /Text
/// annotations (the familiar note icon that opens a popup). Coordinates are PDF user space, exactly as stored.
/// Latin text is real, searchable text (Helvetica); text containing other scripts (Arabic) is rendered by
/// Windows with proper shaping and embedded as a high-resolution transparent image.
/// </summary>
public static class AnnotationWriter
{
    private static Encoding? _winAnsi;
    private static Encoding WinAnsi
    {
        get
        {
            if (_winAnsi != null) return _winAnsi;
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return _winAnsi = Encoding.GetEncoding(1252);
        }
    }
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>Key in the document catalog holding the editable annotation data (JSON stream).</summary>
    internal const string DataKey = "/OmerPDF.Annotations";
    private const string PreKey = "/OmerPDF.Pre", PostKey = "/OmerPDF.Post", IdKey = "/OmerPDF.Id";

    private static readonly JsonSerializerOptions Json = new() { IncludeFields = false };

    /// <summary>
    /// Embeds the annotations into the PDF so every viewer shows them. With <paramref name="keepEditable"/> the
    /// annotation data is also stored inside the file and everything Omer PDF added is marked, so
    /// <see cref="TryExtract"/> can later remove the drawing again and return the editable annotations.
    /// </summary>
    public static byte[] Apply(byte[] bytes, string? password, IReadOnlyCollection<Annotation> annotations, bool keepEditable = true)
    {
        if (annotations.Count == 0) return bytes;
        using var doc = PdfEditor.Open(bytes, password, PdfDocumentOpenMode.Modify);
        foreach (var group in annotations.GroupBy(a => a.Page))
        {
            if (group.Key < 0 || group.Key >= doc.PageCount) continue;
            WritePage(doc, doc.Pages[group.Key], group.ToList());
        }
        if (keepEditable)
        {
            var data = new PdfDictionary(doc);
            data.Elements["/Type"] = new PdfName("/OmerPDFData");
            data.Elements["/Version"] = new PdfInteger(1);
            data.Elements["/Filter"] = new PdfName("/FlateDecode");
            data.CreateStream(Zlib(JsonSerializer.SerializeToUtf8Bytes(annotations.ToList(), Json)));
            doc.Internals.AddObject(data);
            doc.Internals.Catalog.Elements[DataKey] = data.Reference;
        }
        return PdfEditor.ToBytes(doc, password);
    }

    /// <summary>
    /// If the PDF was saved by Omer PDF with editable annotations, removes everything Omer PDF drew (content
    /// streams, note annotations, resources, data) and returns the clean PDF plus the annotations; otherwise null.
    /// </summary>
    public static (byte[] Clean, List<Annotation> Annotations)? TryExtract(byte[] bytes, string? password)
    {
        if (bytes.AsSpan().IndexOf(Encoding.ASCII.GetBytes("OmerPDF.Annotations")) < 0) return null; // fast path
        using var doc = PdfEditor.Open(bytes, password, PdfDocumentOpenMode.Modify);
        var catalog = doc.Internals.Catalog;
        if (catalog.Elements[DataKey] is not PdfReference dataRef || dataRef.Value is not PdfDictionary data || data.Stream == null) return null;
        List<Annotation>? list;
        try
        {
            var raw = data.Stream.UnfilteredValue;
            list = JsonSerializer.Deserialize<List<Annotation>>(raw, Json);
        }
        catch (Exception ex) { Log.Error("Annotation data unreadable", ex); return null; }
        if (list == null) return null;

        foreach (var page in doc.Pages)
        {
            var remove = new HashSet<PdfObjectID>();
            foreach (var key in new[] { PreKey, PostKey })
                if (page.Elements[key] is PdfReference r) { remove.Add(r.ObjectID); page.Elements.Remove(key); }
            if (remove.Count > 0 && page.Elements["/Contents"] is PdfArray contents)
                for (int i = contents.Elements.Count - 1; i >= 0; i--)
                    if (contents.Elements[i] is PdfReference cr && remove.Contains(cr.ObjectID)) contents.Elements.RemoveAt(i);
            if (page.Elements.GetArray("/Annots") is { } annots)
                for (int i = annots.Elements.Count - 1; i >= 0; i--)
                {
                    var a = annots.Elements[i] is PdfReference ar ? ar.Value as PdfDictionary : annots.Elements[i] as PdfDictionary;
                    if (a != null && a.Elements.ContainsKey(IdKey)) annots.Elements.RemoveAt(i);
                }
            var res = page.Elements.GetDictionary("/Resources");
            if (res != null)
                foreach (var sub in new[] { "/ExtGState", "/Font", "/XObject" })
                    if (res.Elements.GetDictionary(sub) is { } d)
                        foreach (var name in d.Elements.Keys.Where(k => k.StartsWith("/Omer", StringComparison.Ordinal)).ToList())
                            d.Elements.Remove(name);
        }
        catalog.Elements.Remove(DataKey);
        return (PdfEditor.ToBytes(doc, password), list);
    }

    private static string F(double v) => Math.Round(v, 3).ToString("0.###", Inv);

    private sealed class ResourceNames
    {
        public string? HighlightGs;
        public int ImageCounter;
    }

    private static void WritePage(SharpDoc doc, PdfPage page, List<Annotation> list)
    {
        var res = new ResourceNames();
        var sb = new StringBuilder();
        var resources = page.Resources;

        foreach (var a in list.OrderBy(a => a.Kind == AnnotationKind.Highlight ? 0 : 1)) // highlights first (under ink)
        {
            var (r, g, b) = Rgb(a.Color);
            switch (a.Kind)
            {
                case AnnotationKind.Highlight:
                    res.HighlightGs ??= AddHighlightGs(doc, resources);
                    sb.Append($"q /{res.HighlightGs} gs {F(r)} {F(g)} {F(b)} rg\n");
                    foreach (var rc in a.Rects) sb.Append($"{F(rc.X)} {F(rc.Y)} {F(rc.Width)} {F(rc.Height)} re f\n");
                    sb.Append("Q\n");
                    break;

                case AnnotationKind.Underline or AnnotationKind.Strikeout:
                    sb.Append($"q {F(r)} {F(g)} {F(b)} RG 0 J\n");
                    foreach (var rc in a.Rects)
                    {
                        // measured in the reading direction of the text (rotation-aware)
                        var fr = AnnotationFrame.From(rc, a.Rotate);
                        double w = Math.Max(0.6, fr.Height * 0.07);
                        double y = a.Kind == AnnotationKind.Underline ? fr.Height * 0.12 : fr.Height * 0.45;
                        var p1 = fr.At(0, y); var p2 = fr.At(fr.Width, y);
                        sb.Append($"{F(w)} w {F(p1.X)} {F(p1.Y)} m {F(p2.X)} {F(p2.Y)} l S\n");
                    }
                    sb.Append("Q\n");
                    break;

                case AnnotationKind.Ink:
                    sb.Append($"q {F(r)} {F(g)} {F(b)} RG {F(a.Thickness)} w 1 J 1 j\n");
                    foreach (var stroke in a.Strokes.Where(s => s.Count > 0))
                    {
                        sb.Append($"{F(stroke[0].X)} {F(stroke[0].Y)} m\n");
                        if (stroke.Count == 1) sb.Append($"{F(stroke[0].X + 0.01)} {F(stroke[0].Y)} l\n");
                        for (int i = 1; i < stroke.Count; i++) sb.Append($"{F(stroke[i].X)} {F(stroke[i].Y)} l\n");
                        sb.Append("S\n");
                    }
                    sb.Append("Q\n");
                    break;

                case AnnotationKind.Rectangle:
                    sb.Append($"q {F(r)} {F(g)} {F(b)} RG {F(a.Thickness)} w 0 j\n{F(a.Bounds.X)} {F(a.Bounds.Y)} {F(a.Bounds.Width)} {F(a.Bounds.Height)} re S\nQ\n");
                    break;

                case AnnotationKind.Ellipse:
                    sb.Append($"q {F(r)} {F(g)} {F(b)} RG {F(a.Thickness)} w\n");
                    AppendEllipse(sb, a.Bounds);
                    sb.Append("S\nQ\n");
                    break;

                case AnnotationKind.Line or AnnotationKind.Arrow:
                    AppendLine(sb, a, r, g, b);
                    break;

                case AnnotationKind.Text:
                    AppendText(doc, resources, res, sb, a);
                    break;

                case AnnotationKind.Image when a.ImagePng != null:
                {
                    var name = AddImage(doc, resources, a.ImagePng, res);
                    var fr = AnnotationFrame.From(a.Bounds, a.Rotate);
                    // unit image square -> visual rectangle, upright in the orientation the user saw
                    sb.Append($"q {Matrix(fr, fr.Width, fr.Height)} cm /{name} Do Q\n");
                    break;
                }

                case AnnotationKind.Note:
                    AddNoteAnnotation(doc, page, a, r, g, b);
                    break;
            }
        }

        if (sb.Length == 0) return;
        // Isolate the original content: q <original> Q <ours>. Both streams are marked so they can be removed later.
        var pre = page.Contents.PrependContent();
        pre.CreateStream(Encoding.ASCII.GetBytes("q\n"));
        var ops = Encoding.ASCII.GetBytes("Q\n").Concat(WinAnsi.GetBytes(sb.ToString())).ToArray();
        var post = page.Contents.AppendContent();
        post.CreateStream(ops);
        page.Elements[PreKey] = pre.Reference;
        page.Elements[PostKey] = post.Reference;
    }

    /// <summary>"a b c d e f" for a cm/Tm operator mapping unit (or form) space onto a visual frame.</summary>
    private static string Matrix(AnnotationFrame fr, double sx, double sy) =>
        $"{F(fr.Right.X * sx)} {F(fr.Right.Y * sx)} {F(fr.Up.X * sy)} {F(fr.Up.Y * sy)} {F(fr.BottomLeft.X)} {F(fr.BottomLeft.Y)}";

    private static (double R, double G, double B) Rgb(uint argb) =>
        (((argb >> 16) & 0xFF) / 255.0, ((argb >> 8) & 0xFF) / 255.0, (argb & 0xFF) / 255.0);

    // ------------------------------------------------------------------ resources

    private static PdfDictionary GetOrCreateSubDict(SharpDoc doc, PdfDictionary resources, string key)
    {
        var d = resources.Elements.GetDictionary(key);
        if (d == null) { d = new PdfDictionary(doc); resources.Elements[key] = d; }
        return d;
    }

    private static string UniqueName(PdfDictionary dict, string prefix)
    {
        for (int i = 0; ; i++) { var n = prefix + i; if (!dict.Elements.ContainsKey("/" + n)) return n; }
    }

    private static string AddHighlightGs(SharpDoc doc, PdfDictionary resources)
    {
        var gsDict = GetOrCreateSubDict(doc, resources, "/ExtGState");
        var name = UniqueName(gsDict, "OmerHL");
        var gs = new PdfDictionary(doc);
        gs.Elements["/Type"] = new PdfName("/ExtGState");
        gs.Elements["/ca"] = new PdfReal(0.4);
        gs.Elements["/CA"] = new PdfReal(0.4);
        gs.Elements["/BM"] = new PdfName("/Multiply");
        doc.Internals.AddObject(gs);
        gsDict.Elements["/" + name] = gs.Reference;
        return name;
    }

    /// <summary>Embeds a PNG as an RGB image XObject with a soft mask (alpha), both Flate-compressed.</summary>
    private static string AddImage(SharpDoc doc, PdfDictionary resources, byte[] png, ResourceNames res)
    {
        var decoder = BitmapDecoder.Create(new MemoryStream(png), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        var src = new FormatConvertedBitmap(decoder.Frames[0], PixelFormats.Bgra32, null, 0);
        int w = src.PixelWidth, h = src.PixelHeight;
        var px = new byte[w * h * 4];
        src.CopyPixels(px, w * 4, 0);
        var rgb = new byte[w * h * 3];
        var alpha = new byte[w * h];
        bool hasAlpha = false;
        for (int i = 0, j = 0; i < w * h; i++, j += 4)
        {
            rgb[i * 3] = px[j + 2]; rgb[i * 3 + 1] = px[j + 1]; rgb[i * 3 + 2] = px[j];
            alpha[i] = px[j + 3];
            if (px[j + 3] != 255) hasAlpha = true;
        }
        var img = NewImage(doc, w, h, "/DeviceRGB", Zlib(rgb));
        if (hasAlpha)
        {
            var mask = NewImage(doc, w, h, "/DeviceGray", Zlib(alpha));
            doc.Internals.AddObject(mask);
            img.Elements["/SMask"] = mask.Reference;
        }
        doc.Internals.AddObject(img);
        var xobjects = GetOrCreateSubDict(doc, resources, "/XObject");
        var name = UniqueName(xobjects, "OmerImg" + res.ImageCounter++ + "_");
        xobjects.Elements["/" + name] = img.Reference;
        return name;
    }

    private static PdfDictionary NewImage(SharpDoc doc, int w, int h, string colorSpace, byte[] data)
    {
        var d = new PdfDictionary(doc);
        d.Elements["/Type"] = new PdfName("/XObject");
        d.Elements["/Subtype"] = new PdfName("/Image");
        d.Elements["/Width"] = new PdfInteger(w);
        d.Elements["/Height"] = new PdfInteger(h);
        d.Elements["/ColorSpace"] = new PdfName(colorSpace);
        d.Elements["/BitsPerComponent"] = new PdfInteger(8);
        d.Elements["/Filter"] = new PdfName("/FlateDecode");
        d.CreateStream(data);
        return d;
    }

    internal static byte[] Zlib(byte[] data)
    {
        using var ms = new MemoryStream();
        using (var z = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true)) z.Write(data);
        return ms.ToArray();
    }

    // ------------------------------------------------------------------ drawing helpers

    private static void AppendEllipse(StringBuilder sb, RectD b)
    {
        const double k = 0.5522847498;
        double cx = b.X + b.Width / 2, cy = b.Y + b.Height / 2, rx = b.Width / 2, ry = b.Height / 2;
        sb.Append($"{F(cx + rx)} {F(cy)} m\n");
        sb.Append($"{F(cx + rx)} {F(cy + ry * k)} {F(cx + rx * k)} {F(cy + ry)} {F(cx)} {F(cy + ry)} c\n");
        sb.Append($"{F(cx - rx * k)} {F(cy + ry)} {F(cx - rx)} {F(cy + ry * k)} {F(cx - rx)} {F(cy)} c\n");
        sb.Append($"{F(cx - rx)} {F(cy - ry * k)} {F(cx - rx * k)} {F(cy - ry)} {F(cx)} {F(cy - ry)} c\n");
        sb.Append($"{F(cx + rx * k)} {F(cy - ry)} {F(cx + rx)} {F(cy - ry * k)} {F(cx + rx)} {F(cy)} c\n");
    }

    private static void AppendLine(StringBuilder sb, Annotation a, double r, double g, double b)
    {
        double dx = a.End.X - a.Start.X, dy = a.End.Y - a.Start.Y, len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 0.01) return;
        double ux = dx / len, uy = dy / len;
        double head = Math.Max(7, a.Thickness * 4);
        double ex = a.End.X, ey = a.End.Y;
        if (a.Kind == AnnotationKind.Arrow) { ex -= ux * head * 0.8; ey -= uy * head * 0.8; }
        sb.Append($"q {F(r)} {F(g)} {F(b)} RG {F(r)} {F(g)} {F(b)} rg {F(a.Thickness)} w 1 J\n");
        sb.Append($"{F(a.Start.X)} {F(a.Start.Y)} m {F(ex)} {F(ey)} l S\n");
        if (a.Kind == AnnotationKind.Arrow)
        {
            double bx = a.End.X - ux * head, by = a.End.Y - uy * head, nx = -uy * head * 0.5, ny = ux * head * 0.5;
            sb.Append($"{F(a.End.X)} {F(a.End.Y)} m {F(bx + nx)} {F(by + ny)} l {F(bx - nx)} {F(by - ny)} l h f\n");
        }
        sb.Append("Q\n");
    }

    private static void AppendText(SharpDoc doc, PdfDictionary resources, ResourceNames res, StringBuilder sb, Annotation a)
    {
        if (string.IsNullOrWhiteSpace(a.Text)) return;
        var fr = AnnotationFrame.From(a.Bounds, a.Rotate);
        string name;
        if (TextImage.ContainsRtl(a.Text))
        {
            // Arabic (and other RTL scripts): Windows shapes the text, embedded as a transparent high-res image
            var png = TextImage.Render(a.Text, a.FontFamily, a.FontSize, fr.Width, fr.Height, a.Color, scale: 4);
            name = AddImage(doc, resources, png, res);
            sb.Append($"q {Matrix(fr, fr.Width, fr.Height)} cm /{name} Do Q\n");
            return;
        }
        // Latin and other scripts: real, searchable text in the chosen font (TrueType subset embedded)
        var form = new XForm(doc, XUnit.FromPoint(fr.Width), XUnit.FromPoint(fr.Height));
        using (var gfx = XGraphics.FromForm(form))
        {
            var font = new XFont(a.FontFamily, a.FontSize, XFontStyleEx.Regular, new XPdfFontOptions(PdfFontEncoding.Unicode));
            var brush = new XSolidBrush(XColor.FromArgb(255, (byte)(a.Color >> 16), (byte)(a.Color >> 8), (byte)a.Color));
            double lh = a.FontSize * 1.2;
            var lines = Wrap(gfx, font, a.Text, fr.Width - 4);
            for (int i = 0; i < lines.Count; i++)
                gfx.DrawString(lines[i], font, brush, new XPoint(2, 2 + i * lh), XStringFormats.TopLeft);
        }
        var formObject = FormObject(form);
        if (formObject.Reference == null) doc.Internals.AddObject(formObject);
        var xobjects = GetOrCreateSubDict(doc, resources, "/XObject");
        name = UniqueName(xobjects, "OmerTxt" + res.ImageCounter++ + "_");
        xobjects.Elements["/" + name] = formObject.Reference;
        sb.Append($"q {Matrix(fr, 1, 1)} cm /{name} Do Q\n");
    }

    /// <summary>The PDF form XObject behind an XForm (the property is not public in PDFsharp 6.2).</summary>
    private static PdfDictionary FormObject(XForm form)
    {
        var prop = typeof(XForm).GetProperty("PdfForm", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
                   ?? throw new PdfEditException(PdfError.Internal, "XForm.PdfForm");
        return (PdfDictionary)prop.GetValue(form)!;
    }

    /// <summary>Greedy word wrap with the real font metrics; explicit line breaks are kept.</summary>
    private static List<string> Wrap(XGraphics gfx, XFont font, string text, double width)
    {
        var result = new List<string>();
        double max = Math.Max(10, width);
        foreach (var para in text.Replace("\r", "").Split('\n'))
        {
            var line = "";
            foreach (var w in para.Split(' '))
            {
                var candidate = line.Length == 0 ? w : line + " " + w;
                if (line.Length == 0 || gfx.MeasureString(candidate, font).Width <= max) line = candidate;
                else { result.Add(line); line = w; }
            }
            result.Add(line);
        }
        return result;
    }


    private static void AddNoteAnnotation(SharpDoc doc, PdfPage page, Annotation a, double r, double g, double b)
    {
        var annot = new PdfDictionary(doc);
        annot.Elements["/Type"] = new PdfName("/Annot");
        annot.Elements["/Subtype"] = new PdfName("/Text");
        var x = a.Bounds.X; var y = a.Bounds.Y;
        annot.Elements["/Rect"] = new PdfArray(doc, new PdfReal(x), new PdfReal(y), new PdfReal(x + 20), new PdfReal(y + 20));
        annot.Elements["/Contents"] = new PdfString(a.Text ?? "", PdfStringEncoding.Unicode);
        annot.Elements["/T"] = new PdfString("Omer PDF");
        annot.Elements["/Name"] = new PdfName("/Comment");
        annot.Elements["/C"] = new PdfArray(doc, new PdfReal(r), new PdfReal(g), new PdfReal(b));
        annot.Elements["/F"] = new PdfInteger(4 | 16); // print + no-rotate: icon stays upright on rotated pages
        annot.Elements[IdKey] = new PdfString(a.Id.ToString());
        annot.Elements["/Open"] = new PdfBoolean(false);
        annot.Elements["/M"] = new PdfString($"D:{a.Created:yyyyMMddHHmmss}");
        annot.Elements["/P"] = page.Reference;
        doc.Internals.AddObject(annot);
        var annots = page.Elements.GetArray("/Annots");
        if (annots == null) { annots = new PdfArray(doc); page.Elements["/Annots"] = annots; }
        annots.Elements.Add(annot.Reference!);
    }
}

/// <summary>Renders text (any script, with proper Arabic shaping and bidi) to a transparent PNG using WPF.</summary>
public static class TextImage
{
    public static bool ContainsRtl(string s) => s.Any(c => c is >= '֐' and <= 'ࣿ' or >= 'יִ' and <= '﻿');

    public static byte[] Render(string text, string fontFamily, double fontSizePt, double widthPt, double heightPt, uint argb, double scale)
    {
        int w = Math.Max(1, (int)Math.Ceiling(widthPt * scale)), h = Math.Max(1, (int)Math.Ceiling(heightPt * scale));
        var color = Color.FromArgb(255, (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
        bool rtl = ContainsRtl(text);
        var ft = new FormattedText(text, rtl ? new CultureInfo("ar-SA") : CultureInfo.InvariantCulture,
            rtl ? System.Windows.FlowDirection.RightToLeft : System.Windows.FlowDirection.LeftToRight,
            new Typeface(fontFamily), fontSizePt * scale, new SolidColorBrush(color), 1)
        {
            MaxTextWidth = Math.Max(1, w - 4 * scale),
            TextAlignment = TextAlignment.Left, // "Left" is the start edge: right side for RTL
        };
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
            dc.DrawText(ft, new Point(2 * scale, 2 * scale)); // for RTL text WPF still measures from the left edge of MaxTextWidth
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }
}
