using System.Diagnostics;
using System.IO;
using System.Text;
using OmerPDF.Editing;
using PdfDoc = OmerPDF.Rendering.PdfDocument;

namespace OmerPDF.Harness;

/// <summary>Tests for the editing engine: page operations, merge/split, images, compression, security, annotations.</summary>
internal static partial class Program
{
    static partial void RunExtraImpl(string cmd, string data, string outDir, ref bool handled)
    {
        if (cmd == "edit") { handled = true; EditTests(data, outDir); }
        if (cmd == "review") { handled = true; ReviewTests(data, outDir); }
        if (cmd == "all") { handled = true; Phase1(data, outDir); EditTests(data, outDir); ReviewTests(data, outDir); }
    }

    private static string PageText(byte[] pdf, int page, string? pwd = null)
    {
        using var d = PdfDoc.Open(pdf, "mem.pdf", pwd);
        return d.GetText(page).GetAllText();
    }

    private static int Pages(byte[] pdf, string? pwd = null)
    {
        using var d = PdfDoc.Open(pdf, "mem.pdf", pwd);
        return d.PageCount;
    }

    private static void EditTests(string data, string outDir)
    {
        Line("=== EDITING ENGINE ===");
        var en = File.ReadAllBytes(Path.Combine(data, "english.pdf"));
        var ar = File.ReadAllBytes(Path.Combine(data, "arabic.pdf"));
        var lg = File.ReadAllBytes(Path.Combine(data, "long.pdf"));
        var sw = Stopwatch.StartNew();

        // --- page ops on the long document
        var t0 = PageText(lg, 0); var t1 = PageText(lg, 1); var t2 = PageText(lg, 2);
        var reordered = PdfEditor.ApplyPageOrder(lg, null, new[] { new PageSpec(2), new PageSpec(0), new PageSpec(1, 90) });
        Check(Pages(reordered) == 3, $"reorder+subset -> {Pages(reordered)} pages ({sw.ElapsedMilliseconds} ms)");
        Check(PageText(reordered, 0) == t2 && PageText(reordered, 1) == t0, "reordered page contents are correct");
        using (var d = PdfDoc.Open(reordered, "r.pdf")) { var (w, h) = d.GetPageSize(2); Check(w > h, $"rotated page is landscape ({w:0}x{h:0})"); }

        var deleted = PdfEditor.DeletePages(lg, null, new[] { 0 });
        Check(Pages(deleted) == 199 && PageText(deleted, 0) == t1, "delete page 1 -> 199 pages, new first page = old page 2");
        var dup = PdfEditor.DuplicatePages(en, null, new[] { 0 });
        Check(Pages(dup) == 3 && PageText(dup, 0) == PageText(dup, 1), "duplicate page -> identical copy inserted");
        var moved = PdfEditor.MovePage(en, null, 1, 0);
        Check(PageText(moved, 0) == PageText(en, 1), "move page 2 to front");
        using (var d = PdfDoc.Open(deleted, "d.pdf")) Check(d.GetOutline().Count > 0, "bookmarks preserved after in-place page edit");

        // --- merge
        sw.Restart();
        var merged = PdfEditor.Merge(new[] { new MergeInput(en, null, null, "en"), new MergeInput(ar, null, new[] { 1, 0 }, "ar") });
        File.WriteAllBytes(Path.Combine(outDir, "merged.pdf"), merged);
        Check(Pages(merged) == 4, $"merge english(2) + arabic pages 2,1 -> {Pages(merged)} pages ({sw.ElapsedMilliseconds} ms)");
        Check(PageText(merged, 3) == PageText(ar, 0), "merge page order respected");

        // --- split
        var groups = PageRangeParser.ParseGroups("1-5, 8, 10-12", 200);
        var parts = PdfEditor.Split(lg, null, groups);
        Check(parts.Count == 3 && Pages(parts[0]) == 5 && Pages(parts[1]) == 1 && Pages(parts[2]) == 3, "split '1-5, 8, 10-12' -> 5/1/3 pages");
        var everyN = PdfEditor.EveryNPages(200, 30);
        Check(everyN.Count == 7 && everyN[^1].Count == 20, "split every 30 pages -> 7 parts, last has 20");
        try { PageRangeParser.Parse("1-500", 200); Fail("invalid range accepted"); } catch (FormatException) { Ok("invalid range rejected"); }

        // --- images to PDF
        var imgs = new[] { "photo1.jpg", "stripes.png", "circles.png" }.Select(f => Path.Combine(data, "src", f)).ToList();
        var webp = Path.Combine(outDir, "test.webp");
        sw.Restart();
        var fromImages = PdfEditor.ImagesToPdf(imgs, PdfEditor.ImagePageSize.A4, 18, PdfEditor.ImageOrientation.Auto);
        File.WriteAllBytes(Path.Combine(outDir, "images.pdf"), fromImages);
        Check(Pages(fromImages) == 3, $"3 images -> 3-page A4 PDF ({fromImages.Length / 1024} KB, {sw.ElapsedMilliseconds} ms)");
        using (var d = PdfDoc.Open(fromImages, "i.pdf"))
        {
            var (w, h) = d.GetPageSize(0); Check(w > h, "landscape photo got a landscape page");
            RenderToPng(d, 0, 0.6, ReadingMode.Normal, Path.Combine(outDir, "images-p1.png"));
            RenderToPng(d, 1, 0.6, ReadingMode.Normal, Path.Combine(outDir, "images-p2.png"));
        }
        var fit = PdfEditor.ImagesToPdf(imgs.Take(1), PdfEditor.ImagePageSize.FitToImage, 0, PdfEditor.ImageOrientation.Auto);
        using (var d = PdfDoc.Open(fit, "f.pdf")) { var (w, h) = d.GetPageSize(0); Check(Math.Abs(w - 675) < 2 && Math.Abs(h - 420) < 2, $"fit-to-image page = {w:0}x{h:0} pt (900x560 px @96dpi)"); }

        // --- compression
        var bigImgs = PdfEditor.ImagesToPdf(Enumerable.Repeat(Path.Combine(data, "src", "stripes.png"), 3), PdfEditor.ImagePageSize.A4, 0, PdfEditor.ImageOrientation.Auto);
        foreach (var lvl in new[] { PdfCompressionLevel.Low, PdfCompressionLevel.Medium, PdfCompressionLevel.High })
        {
            var c = Compressor.Compress(bigImgs, null, lvl);
            Line($"  compress {lvl}: {c.OriginalSize / 1024} KB -> {c.NewSize / 1024} KB, {c.ImagesRecompressed} images, {c.StreamsCompressed} streams");
            Check(Pages(c.Bytes) == 3, $"compressed ({lvl}) PDF still opens with 3 pages");
        }
        var photoPdf = PdfEditor.ImagesToPdf(new[] { Path.Combine(data, "src", "bigphoto.jpg"), Path.Combine(data, "src", "bigphoto.png") },
                                             PdfEditor.ImagePageSize.A4, 0, PdfEditor.ImageOrientation.Auto);
        File.WriteAllBytes(Path.Combine(outDir, "photos.pdf"), photoPdf);
        foreach (var lvl in new[] { PdfCompressionLevel.Low, PdfCompressionLevel.Medium, PdfCompressionLevel.High })
        {
            sw.Restart();
            var c = Compressor.Compress(photoPdf, null, lvl);
            long pct = 100 - c.NewSize * 100 / c.OriginalSize;
            Line($"  compress photos.pdf {lvl}: {c.OriginalSize / 1024} KB -> {c.NewSize / 1024} KB (-{pct}%), {c.ImagesRecompressed} images, {sw.ElapsedMilliseconds} ms");
            Check(c.NewSize < c.OriginalSize * 0.8 && Pages(c.Bytes) == 2, $"photo PDF compressed ({lvl}) and still valid");
            File.WriteAllBytes(Path.Combine(outDir, $"photos-{lvl}.pdf"), c.Bytes);
            if (lvl == PdfCompressionLevel.High) using (var d = PdfDoc.Open(c.Bytes, "p.pdf")) { RenderToPng(d, 0, 0.5, ReadingMode.Normal, Path.Combine(outDir, "photos-high-p1.png")); RenderToPng(d, 1, 0.5, ReadingMode.Normal, Path.Combine(outDir, "photos-high-p2.png")); }
        }
        var cl = Compressor.Compress(lg, null, PdfCompressionLevel.High);
        Line($"  compress long.pdf High: {cl.OriginalSize / 1024} KB -> {cl.NewSize / 1024} KB ({cl.ImagesRecompressed} images)");
        Check(Pages(cl.Bytes) == 200 && PageText(cl.Bytes, 184).Contains("ZEBRA037"), "compressed long.pdf intact (200 pages, text kept)");
        File.WriteAllBytes(Path.Combine(outDir, "long-compressed.pdf"), cl.Bytes);
        using (var d = PdfDoc.Open(cl.Bytes, "c.pdf")) RenderToPng(d, 9, 0.8, ReadingMode.Normal, Path.Combine(outDir, "compressed-p10.png"));

        // --- security
        var enc = PdfEditor.Encrypt(en, null, "omer123");
        File.WriteAllBytes(Path.Combine(outDir, "protected.pdf"), enc);
        try { using var _ = PdfDoc.Open(enc, "e.pdf"); Fail("encrypted PDF opened without password"); }
        catch (PdfPasswordException ex) { Check(!ex.WrongPassword, "encrypted PDF asks for a password"); }
        try { using var _ = PdfDoc.Open(enc, "e.pdf", "wrong"); Fail("wrong password accepted"); }
        catch (PdfPasswordException ex) { Check(ex.WrongPassword, "wrong password rejected"); }
        Check(PageText(enc, 0, "omer123") == PageText(en, 0), "correct password opens it (AES-256), text intact");
        var dec = PdfEditor.Decrypt(enc, "omer123");
        try { using var d = PdfDoc.Open(dec, "x.pdf"); Check(!d.IsEncrypted && d.PageCount == 2, "password removed: opens freely"); }
        catch (Exception ex) { Fail("decrypted PDF failed: " + ex.Message); }
        // editing an encrypted document keeps its password
        var encEdited = PdfEditor.RotatePages(enc, "omer123", new[] { 0 }, 90);
        try { using var _ = PdfDoc.Open(encEdited, "e.pdf"); Fail("edited encrypted doc lost its password"); }
        catch (PdfPasswordException) { Ok("editing a protected PDF keeps the password"); }

        // --- annotations
        var annots = new List<Annotation>();
        using (var d = PdfDoc.Open(en, "en.pdf"))
        {
            var t = d.GetText(0);
            int a = t.LogicalText.IndexOf("small English PDF", StringComparison.Ordinal);
            annots.Add(new Annotation { Kind = AnnotationKind.Highlight, Page = 0, Color = 0xFFFFD400, Rects = t.GetRects(a, a + 16) });
            int b = t.LogicalText.IndexOf("Invoice #1001", StringComparison.Ordinal);
            annots.Add(new Annotation { Kind = AnnotationKind.Underline, Page = 0, Color = 0xFF0078D4, Rects = t.GetRects(b, b + 12) });
            var (pw, ph) = d.GetPageSize(0);
            annots.Add(new Annotation { Kind = AnnotationKind.Rectangle, Page = 0, Color = 0xFFE81123, Thickness = 2, Bounds = new RectD(60, ph - 330, 200, 60) });
            annots.Add(new Annotation { Kind = AnnotationKind.Ellipse, Page = 0, Color = 0xFF10893E, Thickness = 3, Bounds = new RectD(300, ph - 330, 120, 60) });
            annots.Add(new Annotation { Kind = AnnotationKind.Arrow, Page = 0, Color = 0xFF000000, Thickness = 2, Start = new PointD(440, ph - 280), End = new PointD(520, ph - 230) });
            annots.Add(new Annotation { Kind = AnnotationKind.Ink, Page = 0, Color = 0xFF6B2FBA, Thickness = 2.5,
                Strokes = new() { Enumerable.Range(0, 60).Select(i => new PointD(70 + i * 4, 120 + 15 * Math.Sin(i / 5.0))).ToList() } });
            annots.Add(new Annotation { Kind = AnnotationKind.Text, Page = 0, Color = 0xFF003399, FontSize = 14, FontFamily = "Arial",
                Bounds = new RectD(60, 170, 260, 40), Text = "Approved by Omer - (test) 100%" });
            annots.Add(new Annotation { Kind = AnnotationKind.Text, Page = 0, Color = 0xFFB00020, FontSize = 16, FontFamily = "Arial",
                Bounds = new RectD(320, 170, 230, 44), Text = "تمت الموافقة - عمر عثمان" });
            annots.Add(new Annotation { Kind = AnnotationKind.Image, Page = 0, Bounds = new RectD(380, 60, 180, 65),
                ImagePng = File.ReadAllBytes(Path.Combine(data, "src", "signature.png")) });
            annots.Add(new Annotation { Kind = AnnotationKind.Note, Page = 1, Color = 0xFFFFC107, Bounds = new RectD(500, 700, 20, 20), Text = "ملاحظة: راجع هذه الصفحة" });
        }
        sw.Restart();
        var annotated = AnnotationWriter.Apply(en, null, annots);
        File.WriteAllBytes(Path.Combine(outDir, "annotated.pdf"), annotated);
        Check(Pages(annotated) == 2, $"annotations saved into a valid PDF ({sw.ElapsedMilliseconds} ms)");
        Check(PageText(annotated, 0).Contains("Approved by Omer"), "Latin text box is real, searchable text");
        using (var d = PdfDoc.Open(annotated, "a.pdf"))
        {
            RenderToPng(d, 0, 1.3, ReadingMode.Normal, Path.Combine(outDir, "annotated-p1.png"));
            RenderToPng(d, 1, 1.0, ReadingMode.Normal, Path.Combine(outDir, "annotated-p2.png"));
        }
        // annotating a rotated page and a protected doc
        var rotated = PdfEditor.RotatePages(en, null, new[] { 0 }, 90);
        var annRot = AnnotationWriter.Apply(rotated, null, annots.Where(x => x.Page == 0).ToList());
        using (var d = PdfDoc.Open(annRot, "ar.pdf")) RenderToPng(d, 0, 0.9, ReadingMode.Normal, Path.Combine(outDir, "annotated-rotated.png"));
        var annEnc = AnnotationWriter.Apply(enc, "omer123", annots.Take(2).ToList());
        Check(PageText(annEnc, 0, "omer123").Length > 0, "annotations saved into a password-protected PDF (password kept)");
        Line($"  total edit tests time {sw.ElapsedMilliseconds} ms");
    }
}
