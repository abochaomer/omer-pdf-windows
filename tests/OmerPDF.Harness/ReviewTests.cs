using System.IO;
using System.Text.RegularExpressions;
using OmerPDF.App.Services;
using OmerPDF.Editing;
using PdfDoc = OmerPDF.Rendering.PdfDocument;

namespace OmerPDF.Harness;

/// <summary>Tests for the review round: rotated pages, editable annotations, clean-state undo, bookmarks, errors.</summary>
internal static partial class Program
{
    private const double Scale = 1.0;

    /// <summary>Bounding box (in pixels) of everything that differs between two renders of the same page.</summary>
    private static (int X0, int Y0, int X1, int Y1)? DiffBox(byte[] a, byte[] b, int w, int h)
    {
        int x0 = w, y0 = h, x1 = -1, y1 = -1;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * 4;
                if (Math.Abs(a[i] - b[i]) + Math.Abs(a[i + 1] - b[i + 1]) + Math.Abs(a[i + 2] - b[i + 2]) < 60) continue;
                if (x < x0) x0 = x; if (y < y0) y0 = y; if (x > x1) x1 = x; if (y > y1) y1 = y;
            }
        return x1 < 0 ? null : (x0, y0, x1, y1);
    }

    private static (byte[] Px, int W, int H) RenderPage(byte[] pdf, int page = 0, string? pwd = null)
    {
        using var d = PdfDoc.Open(pdf, "mem.pdf", pwd);
        var (pw, ph) = d.GetPageSize(page);
        int w = (int)(pw * Scale), h = (int)(ph * Scale);
        return (d.Render(page, w, h), w, h);
    }

    private static void ReviewTests(string data, string outDir)
    {
        var en = File.ReadAllBytes(Path.Combine(data, "english.pdf"));
        var ar = File.ReadAllBytes(Path.Combine(data, "arabic.pdf"));
        var sig = File.ReadAllBytes(Path.Combine(data, "src", "signature.png"));
        Line("== review: rotated pages ==");
        foreach (int rot in new[] { 90, 180, 270 })
        {
            var page = PdfEditor.RotatePages(en, null, new[] { 0 }, rot);
            var basePx = RenderPage(page);
            Check(rot == 180 ? basePx.W < basePx.H : basePx.W > basePx.H, $"{rot}°: page displays {(rot == 180 ? "portrait" : "landscape")} ({basePx.W}x{basePx.H})");
            bool sideways = rot % 180 != 0;
            // boxes are stored in unrotated page space; on a sideways page a box that is wide on screen is tall here
            RectD Box(double x, double y, double screenW, double screenH) => sideways ? new RectD(x, y, screenH, screenW) : new RectD(x, y, screenW, screenH);
            var text = new Annotation { Kind = AnnotationKind.Text, Page = 0, Rotate = rot, Color = 0xFF003399, FontSize = 16, FontFamily = "Arial",
                Bounds = Box(150, 150, 260, 30), Text = $"Rotated {rot} English" };
            var arText = new Annotation { Kind = AnnotationKind.Text, Page = 0, Rotate = rot, Color = 0xFFB00020, FontSize = 18, FontFamily = "Arial",
                Bounds = Box(300, 420, 220, 34), Text = "نص عربي مدوّر" };
            var signature = new Annotation { Kind = AnnotationKind.Image, Page = 0, Rotate = rot, Bounds = Box(380, 250, 180, 65), ImagePng = sig };
            foreach (var (a, name) in new[] { (text, "English text"), (arText, "Arabic text"), (signature, "signature") })
            {
                var one = AnnotationWriter.Apply(page, null, new[] { a }, keepEditable: false);
                var px = RenderPage(one);
                var box = DiffBox(basePx.Px, px.Px, px.W, px.H);
                if (box is not { } bb) { Fail($"{rot}°: {name} not visible"); continue; }
                int bw = bb.X1 - bb.X0 + 1, bh = bb.Y1 - bb.Y0 + 1;
                Check(bw > bh * 1.5, $"{rot}°: {name} reads horizontally on screen ({bw}x{bh} px)");
            }
            var all = AnnotationWriter.Apply(page, null, new[] { text, arText, signature }, keepEditable: true);
            File.WriteAllBytes(Path.Combine(outDir, $"rotated-{rot}.pdf"), all);
            using (var d = PdfDoc.Open(all, "r.pdf")) RenderToPng(d, 0, 1.0, ReadingMode.Normal, Path.Combine(outDir, $"rotated-{rot}.png"));
            Check(PageText(all, 0).Contains($"Rotated {rot} English"), $"{rot}°: English text is real, searchable text");
        }

        Line("== review: editable annotations after save ==");
        var annots = new List<Annotation>
        {
            new() { Kind = AnnotationKind.Rectangle, Page = 0, Color = 0xFFE81123, Thickness = 2, Bounds = new RectD(60, 400, 200, 60) },
            new() { Kind = AnnotationKind.Text, Page = 0, Color = 0xFF003399, FontSize = 14, FontFamily = "Times New Roman", Bounds = new RectD(60, 170, 260, 40), Text = "Editable later" },
            new() { Kind = AnnotationKind.Image, Page = 0, Bounds = new RectD(380, 60, 180, 65), ImagePng = sig },
            new() { Kind = AnnotationKind.Note, Page = 1, Color = 0xFFFFC107, Bounds = new RectD(500, 700, 20, 20), Text = "ملاحظة" },
            new() { Kind = AnnotationKind.Line, Page = 1, Color = 0xFF000000, Thickness = 2, Start = new PointD(100, 100), End = new PointD(300, 200) },
        };
        var saved = AnnotationWriter.Apply(en, null, annots, keepEditable: true);
        var ex1 = AnnotationWriter.TryExtract(saved, null);
        Check(ex1 != null && ex1.Value.Annotations.Count == annots.Count, $"saved file gives back {ex1?.Annotations.Count ?? 0}/{annots.Count} editable annotations");
        if (ex1 is { } r1)
        {
            Check(PageText(r1.Clean, 0) == PageText(en, 0) && Pages(r1.Clean) == 2, "lifting them out restores the original page content");
            Check(r1.Annotations[1].FontFamily == "Times New Roman" && r1.Annotations[1].Text == "Editable later", "font and text survive the round trip");
            var resaved = AnnotationWriter.Apply(r1.Clean, null, r1.Annotations, keepEditable: true);
            var ex2 = AnnotationWriter.TryExtract(resaved, null);
            var re2 = ex2 is { } r2 ? AnnotationWriter.Apply(r2.Clean, null, r2.Annotations, keepEditable: true) : resaved;
            Check(Math.Abs(re2.Length - saved.Length) < saved.Length * 0.02, $"re-saving does not stack copies ({saved.Length / 1024} KB -> {re2.Length / 1024} KB)");
        }
        Check(AnnotationWriter.TryExtract(AnnotationWriter.Apply(en, null, annots, keepEditable: false), null) == null, "flattened export (print/share) carries no editable data");
        Check(AnnotationWriter.TryExtract(en, null) == null, "plain PDFs are left alone");
        var enc = PdfEditor.Encrypt(en, null, "omer123");
        var savedEnc = AnnotationWriter.Apply(enc, "omer123", annots, keepEditable: true);
        Check(AnnotationWriter.TryExtract(savedEnc, "omer123")?.Annotations.Count == annots.Count, "editable annotations work in a password-protected PDF");

        Line("== review: modified flag, undo, bookmarks (DocumentSession) ==");
        File.Delete(Path.Combine(outDir, "bookmarks-test.json")); // fresh store every run
        var store = UserBookmarkStore.Load(Path.Combine(outDir, "bookmarks-test.json"));
        var path = Path.Combine(outDir, "session-test.pdf");
        File.WriteAllBytes(path, saved);
        using (var s = DocumentSession.Open(path, null, store))
        {
            Check(s.RestoredAnnotations && s.Annotations.Count == annots.Count && !s.IsModified, "reopened file: annotations editable, not modified");
            var moved = s.Annotations[0].Clone(); moved.Bounds = new RectD(80, 420, 200, 60);
            s.UpdateAnnotation(moved);
            Check(s.IsModified, "moving an annotation marks the file modified");
            s.Undo();
            Check(!s.IsModified, "undo back to the opened state clears the modified flag");
            s.Redo();
            Check(s.IsModified, "redo marks it modified again");
            s.Undo();
            s.RotatePages(new[] { 0 }, 90);
            Check(s.IsModified && s.Pdf.GetPageRotation(0) == 90, "rotating a page marks it modified");
            s.Undo();
            Check(!s.IsModified, "undo of the rotation clears the flag");
            var bm = s.AddBookmark("الفصل الأول", 1);
            Check(!s.IsModified && s.Bookmarks.Count == 1, "bookmarks don't touch the PDF (file stays unmodified)");
            s.RenameBookmark(bm.Id, "Chapter 1");
            Check(s.Bookmarks[0].Name == "Chapter 1", "bookmark renamed");
            s.Undo();
            Check(s.Bookmarks[0].Name == "الفصل الأول", "bookmark rename is undoable");
            s.AddBookmark("Start", 0);
            Check(s.Bookmarks[0].Page == 0 && s.Bookmarks.Count == 2, "bookmarks kept in page order");
            s.RemoveBookmark(bm.Id);
            Check(s.Bookmarks.Count == 1, "bookmark deleted");
            // deleting page 1 moves the bookmark/annotations on page 2 up
            s.AddBookmark("Second page", 1);
            s.DeletePages(new[] { 0 });
            Check(s.Bookmarks.Any(b => b.Name == "Second page" && b.Page == 0) && s.Bookmarks.All(b => b.Name != "Start"), "page delete remaps bookmarks");
            Check(s.Annotations.All(a => a.Page == 0) && s.Annotations.Count == 2, "page delete remaps annotations (page 1's removed)");
            var copy = Path.Combine(outDir, "session-saved.pdf");
            s.Save(copy);
            Check(!s.IsModified, "save clears the modified flag");
        }
        store.Save();
        var store2 = UserBookmarkStore.Load(Path.Combine(outDir, "bookmarks-test.json"));
        var reloaded = store2.Get(Path.Combine(outDir, "SESSION-SAVED.pdf"));
        Check(reloaded.Count == 1 && reloaded[0].Name == "Second page", "bookmarks.json persists bookmarks per file (case-insensitive path)");
        using (var s2 = DocumentSession.Open(Path.Combine(outDir, "session-saved.pdf"), null, store2))
            Check(s2.Pdf.PageCount == 1 && s2.Annotations.Count == 2 && s2.Bookmarks.Count == 1, "saved file reopens with its annotations and bookmarks");

        Line("== review: localized errors ==");
        try { using var _ = PdfDoc.Open(System.Text.Encoding.ASCII.GetBytes("this is not a pdf at all"), "bad.pdf"); Fail("garbage opened"); }
        catch (Exception e) when (e is IPdfError pe) { Check(pe.Code == PdfError.InvalidFormat, $"garbage file -> error code {pe.Code}"); }
        try { PdfEditor.DeletePages(en, null, new[] { 0, 1 }); Fail("deleted every page"); }
        catch (Exception e) when (e is IPdfError pe) { Check(pe.Code == PdfError.KeepOnePage, $"deleting every page -> error code {pe.Code}"); }
        var root = FindRoot();
        foreach (var lang in new[] { "en", "ar" })
        {
            var xaml = File.ReadAllText(Path.Combine(root, "src", "OmerPDF.App", "Strings", $"Strings.{lang}.xaml"));
            var keys = Regex.Matches(xaml, "x:Key=\"([^\"]+)\"").Select(m => m.Groups[1].Value).ToHashSet();
            var missing = Enum.GetNames<PdfError>().Where(n => !keys.Contains("Err_" + n)).ToList();
            Check(missing.Count == 0, $"Strings.{lang}.xaml has a message for every error code{(missing.Count > 0 ? ": missing " + string.Join(",", missing) : "")}");
        }
    }

    private static string FindRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "OmerPDF.sln"))) dir = Path.GetDirectoryName(dir);
        return dir ?? Directory.GetCurrentDirectory();
    }
}
