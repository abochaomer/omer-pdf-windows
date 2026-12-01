using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OmerPDF.Core;
using OmerPDF.Rendering;

namespace OmerPDF.Harness;

/// <summary>
/// Engine test harness. Runs real operations on real PDFs and writes results (PNG, TXT, PDF, report)
/// to an output folder so every claim can be verified. Usage: Harness &lt;command&gt; &lt;testdata&gt; &lt;out&gt;
/// </summary>
internal static partial class Program
{
    private static readonly StringBuilder Report = new();
    private static int _failures;

    [STAThread]
    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        var cmd = args.Length > 0 ? args[0] : "phase1";
        var data = args.Length > 1 ? args[1] : "testdata";
        var outDir = args.Length > 2 ? args[2] : "testout";
        Directory.CreateDirectory(outDir);
        try
        {
            switch (cmd)
            {
                case "phase1": Phase1(data, outDir); break;
                case "render":
                    // render <pdf> : renders every page of a file produced by the app (as Chrome's PDFium would)
                    outDir = "testout"; Directory.CreateDirectory(outDir);
                    using (var d = PdfDocument.Open(data))
                    {
                        Line($"{data}: {d.PageCount} pages, {new FileInfo(data).Length / 1024} KB");
                        for (int i = 0; i < d.PageCount; i++)
                            RenderToPng(d, i, 1.2, ReadingMode.Normal, Path.Combine(outDir, $"render-{Path.GetFileNameWithoutExtension(data)}-p{i + 1}.png"));
                        Ok("rendered");
                    }
                    break;
                default: RunExtra(cmd, data, outDir); break;
            }
        }
        catch (Exception ex) { Fail("UNHANDLED " + ex); }
        Line($"RESULT: {(_failures == 0 ? "ALL PASSED" : _failures + " FAILURE(S)")}");
        File.WriteAllText(Path.Combine(outDir, cmd + "-report.txt"), Report.ToString(), Encoding.UTF8);
        return _failures == 0 ? 0 : 1;
    }

    static partial void RunExtraImpl(string cmd, string data, string outDir, ref bool handled);
    private static void RunExtra(string cmd, string data, string outDir)
    {
        bool handled = false;
        RunExtraImpl(cmd, data, outDir, ref handled);
        if (!handled) Fail("Unknown command " + cmd);
    }

    internal static void Line(string s) { Console.WriteLine(s); Report.AppendLine(s); }
    internal static void Ok(string s) => Line("  [OK]   " + s);
    internal static void Fail(string s) { _failures++; Line("  [FAIL] " + s); }
    internal static void Check(bool cond, string s) { if (cond) Ok(s); else Fail(s); }

    internal static void SavePng(byte[] bgra, int w, int h, string path)
    {
        var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, bgra, w * 4);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    internal static void RenderToPng(PdfDocument doc, int page, double scale, ReadingMode mode, string path, int rotation = 0)
    {
        var (pw, ph) = doc.GetPageSize(page, rotation);
        int w = (int)(pw * scale), h = (int)(ph * scale);
        var buf = doc.Render(page, w, h, rotation);
        if (mode != ReadingMode.Normal)
        {
            var t = doc.GetTransform(page, rotation);
            var rects = doc.GetImageRects(page).Select(r => { var d = t.ToDevice(r); return new RectD(d.X * w, d.Y * h, d.Width * w, d.Height * h); }).ToList();
            ColorFilter.Apply(buf, w, h, mode, rects);
        }
        SavePng(buf, w, h, path);
    }

    private static void Phase1(string data, string outDir)
    {
        Line("=== PHASE 1: PDFium rendering engine ===");
        foreach (var name in new[] { "english.pdf", "arabic.pdf", "long.pdf" })
        {
            var path = Path.Combine(data, name);
            Line($"--- {name} ({new FileInfo(path).Length / 1024} KB)");
            var mem0 = Process.GetCurrentProcess().PrivateMemorySize64;
            var sw = Stopwatch.StartNew();
            using var doc = PdfDocument.Open(path);
            var openMs = sw.ElapsedMilliseconds;
            Check(doc.PageCount > 0, $"opened in {openMs} ms, {doc.PageCount} pages");
            Check(openMs < 1500, "open time under 1.5 s");

            sw.Restart();
            RenderToPng(doc, 0, 1.5, ReadingMode.Normal, Path.Combine(outDir, $"{name}-p1-normal.png"));
            var firstMs = sw.ElapsedMilliseconds;
            Check(firstMs < 1000, $"first page rendered at 150% in {firstMs} ms");
            RenderToPng(doc, 0, 1.5, ReadingMode.SmartDark, Path.Combine(outDir, $"{name}-p1-dark.png"));
            RenderToPng(doc, 0, 1.5, ReadingMode.Sepia, Path.Combine(outDir, $"{name}-p1-sepia.png"));
            RenderToPng(doc, 0, 1.0, ReadingMode.Normal, Path.Combine(outDir, $"{name}-p1-rot90.png"), 1);

            // clipped hi-res tile (used by the viewer at 400% zoom)
            var (pw, ph) = doc.GetPageSize(0);
            int fw = (int)(pw * 4 * 1.5), fh = (int)(ph * 4 * 1.5);
            sw.Restart();
            var tile = doc.Render(0, fw, fh, 0, fw / 4, fh / 6, 1400, 900);
            SavePng(tile, 1400, 900, Path.Combine(outDir, $"{name}-p1-tile400.png"));
            Check(sw.ElapsedMilliseconds < 1500, $"400% clipped tile rendered in {sw.ElapsedMilliseconds} ms");

            // render every page small (simulates fast scrolling through the whole document)
            sw.Restart();
            for (int i = 0; i < doc.PageCount; i++)
            {
                var (w, h) = doc.GetPageSize(i);
                doc.Render(i, (int)(w * 0.75), (int)(h * 0.75));
            }
            var all = sw.ElapsedMilliseconds;
            Check(true, $"rendered all {doc.PageCount} pages at 75% in {all} ms ({all / Math.Max(1, doc.PageCount)} ms/page)");

            var text = doc.GetText(0);
            File.WriteAllText(Path.Combine(outDir, $"{name}-p1.txt"), text.GetAllText(), Encoding.UTF8);
            Check(text.Chars.Count > 20, $"extracted {text.Chars.Count} chars from page 1");
            var outline = doc.GetOutline();
            Line($"  outline: {outline.Count} top-level items; first = '{outline.FirstOrDefault()?.Title}' -> page {outline.FirstOrDefault()?.PageIndex + 1}");
            Check(outline.Count > 0, "document outline (bookmarks) read");
            var imgs = doc.GetImageRects(0);
            Line($"  image objects on page 1: {imgs.Count}");
            GC.Collect();
            var mem1 = Process.GetCurrentProcess().PrivateMemorySize64;
            Line($"  private memory delta: {(mem1 - mem0) / 1024 / 1024} MB");
        }

        // Search checks
        using (var en = PdfDocument.Open(Path.Combine(data, "english.pdf")))
        {
            int n = 0, nCase = 0;
            for (int i = 0; i < en.PageCount; i++) { n += en.GetText(i).Find("invoice", false).Count; nCase += en.GetText(i).Find("invoice", true).Count; }
            Check(n >= 5, $"English search 'invoice' (ignore case) found {n}");
            Check(nCase < n && nCase >= 2, $"English search 'invoice' (match case) found {nCase}");
            var t = en.GetText(0);
            int a = t.LogicalText.IndexOf("small English", StringComparison.Ordinal);
            Check(a >= 0, "English logical text contains 'small English'");
        }
        using (var ar = PdfDocument.Open(Path.Combine(data, "arabic.pdf")))
        {
            var t = ar.GetText(0);
            foreach (var q in new[] { "عين العرب", "الرحمن الرحيم", "نوصي بزيادة", "GPS Tracking", "96%", "lazy dog" })
            {
                int c = 0;
                for (int i = 0; i < ar.PageCount; i++) c += ar.GetText(i).Find(q, false).Count;
                Check(c >= 1, $"Arabic doc search '{q}' -> {c} match(es)");
            }
            var all = string.Join("\n", Enumerable.Range(0, ar.PageCount).Select(i => ar.GetText(i).GetAllText()));
            Check(all.Contains("بسم الله الرحمن الرحيم"), "Arabic copy text is in logical order and readable");
            Check(all.Contains("تقرير التشغيل الشهري"), "Arabic heading copies correctly");
            Check(all.Contains("1,250 رحلة") || all.Contains("1,250"), "numbers inside Arabic keep LTR order");
            // logical-range selection: select the whole first line and copy it
            int lineEnd = t.LogicalText.IndexOf('\n');
            var sel = t.GetText(0, lineEnd - 1);
            Check(sel == "تقرير التشغيل الشهري", $"selection of first line copies '{sel}'");
            var rects = t.GetRects(0, lineEnd - 1);
            Check(rects.Count == 1, $"first-line selection yields {rects.Count} highlight rect(s)");
            var imgs = ar.GetImageRects(0);
            Check(imgs.Count >= 1 || ar.GetImageRects(1).Count >= 1, $"embedded photo detected inside form XObject (p1:{imgs.Count}, p2:{ar.GetImageRects(1).Count})");
        }
        using (var lg = PdfDocument.Open(Path.Combine(data, "long.pdf")))
        {
            var sw = Stopwatch.StartNew();
            int hits = 0; int page = -1;
            for (int i = 0; i < lg.PageCount; i++) { var m = lg.GetText(i).Find("ZEBRA037", true); if (m.Count > 0) { hits += m.Count; page = i; } }
            Check(hits == 1, $"long doc: 'ZEBRA037' found once on page {page + 1}, full-text scan {sw.ElapsedMilliseconds} ms");
            Check(lg.PageCount >= 100, $"long doc has {lg.PageCount} pages (>=100)");
        }
    }
}
