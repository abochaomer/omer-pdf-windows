using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OmerPDF.Core;
using OmerPDF.Rendering;
using OmerPDF.App.Views;

namespace OmerPDF.App.Services;

public enum PrintOrientation { Auto, Portrait, Landscape }

/// <summary>What to print: 0-based pages in order (copies already repeated), orientation and scaling.</summary>
public sealed record PrintJob(IReadOnlyList<int> Pages, int Copies, PrintOrientation Orientation, bool ActualSize)
{
    public IEnumerable<int> Sequence() => Enumerable.Range(0, Copies).SelectMany(_ => Pages); // collated copies
}

/// <summary>
/// Printing with our own themed options dialog (printer, range, copies, orientation, fit/actual size), then sent
/// straight to the chosen queue. Pages (including unsaved annotations) are rendered by PDFium at 300 dpi.
/// Physical paper stays portrait; landscape sheets are produced by rotating the composition, which works on
/// every driver (some ignore the PageOrientation ticket).
/// </summary>
public static class PrintService
{
    public static void Print(Window? owner, DocumentSession session, int currentPage)
    {
        var options = PrintOptionsDialog.Ask(owner, session.Pdf.PageCount, currentPage);
        if (options == null) return;
        var (queue, job) = options.Value;

        PdfDocument? temp = null;
        try
        {
            Mouse.OverrideCursor = System.Windows.Input.Cursors.Wait;
            var pdf = session.Pdf;
            if (session.Annotations.Count > 0) { temp = PdfDocument.Open(session.BuildOutput(), session.FilePath, session.Password); pdf = temp; }
            var dlg = new PrintDialog { PrintQueue = queue };
            var ticket = queue.UserPrintTicket ?? queue.DefaultPrintTicket;
            ticket.PageOrientation = System.Printing.PageOrientation.Portrait;
            ticket.CopyCount = 1;
            dlg.PrintTicket = ticket;
            var paper = new Size(dlg.PrintableAreaWidth, dlg.PrintableAreaHeight);
            if (paper.Width > paper.Height) paper = new Size(paper.Height, paper.Width);
            var paginator = new PdfPaginator(pdf, job, paper);
            MainWindow.Instance?.ShowToast(Loc.T("Print_Printing", paginator.PageCount));
            dlg.PrintDocument(paginator, System.IO.Path.GetFileName(session.FilePath));
            MainWindow.Instance?.ShowToast(Loc.T("Print_Sent", paginator.PageCount));
        }
        catch (Exception ex)
        {
            Log.Error("Print", ex);
            Mouse.OverrideCursor = null;
            Dialogs.Error(owner, Loc.Error(ex));
        }
        finally
        {
            Mouse.OverrideCursor = null;
            temp?.Dispose();
        }
    }

    /// <summary>
    /// Self-test used during development (OmerPDF.exe --print-test file.pdf outDir [fit|actual|portrait|landscape]):
    /// runs the real paginator on A4 paper and saves every printed sheet as PNG, so printing can be verified
    /// without wasting paper.
    /// </summary>
    public static int RenderTest(string pdfPath, string outDir, string mode = "fit")
    {
        Directory.CreateDirectory(outDir);
        using var pdf = PdfDocument.Open(pdfPath);
        var job = new PrintJob(Enumerable.Range(0, pdf.PageCount).ToList(), 1,
            mode == "landscape" ? PrintOrientation.Landscape : mode == "portrait" ? PrintOrientation.Portrait : PrintOrientation.Auto,
            mode == "actual");
        var paginator = new PdfPaginator(pdf, job, new Size(8.27 * 96, 11.69 * 96));
        for (int i = 0; i < paginator.PageCount; i++)
        {
            var page = paginator.GetPage(i);
            var rtb = new RenderTargetBitmap((int)page.Size.Width, (int)page.Size.Height, 96, 96, PixelFormats.Pbgra32);
            var bg = new DrawingVisual();
            using (var dc = bg.RenderOpen()) dc.DrawRectangle(Brushes.White, new Pen(Brushes.Gray, 1), new Rect(page.Size));
            rtb.Render(bg);
            rtb.Render(page.Visual);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using var fs = File.Create(System.IO.Path.Combine(outDir, $"print-{mode}-p{i + 1}.png"));
            enc.Save(fs);
        }
        return paginator.PageCount;
    }

    private static class Mouse
    {
        public static System.Windows.Input.Cursor? OverrideCursor { set => System.Windows.Input.Mouse.OverrideCursor = value; }
    }

    private sealed class PdfPaginator : DocumentPaginator
    {
        private readonly PdfDocument _pdf;
        private readonly PrintJob _job;
        private readonly int[] _sequence;
        private Size _pageSize;

        public PdfPaginator(PdfDocument pdf, PrintJob job, Size portraitPaper)
        {
            _pdf = pdf; _job = job; _pageSize = portraitPaper;
            _sequence = job.Sequence().ToArray();
        }

        public override DocumentPage GetPage(int pageNumber)
        {
            int index = _sequence[pageNumber];
            var (pw, ph) = _pdf.GetPageSize(index);
            var paper = _pageSize;
            // the sheet is landscape when asked, or (auto) when the page itself is landscape
            bool rotate = _job.Orientation switch
            {
                PrintOrientation.Landscape => true,
                PrintOrientation.Portrait => false,
                _ => pw > ph,
            };
            double availW = rotate ? paper.Height : paper.Width, availH = rotate ? paper.Width : paper.Height;
            const double margin = 18; // 3/16" safety margin (DIPs)
            double natW = pw * 96 / 72, natH = ph * 96 / 72;
            double scale = _job.ActualSize ? 1 : Math.Min((availW - 2 * margin) / natW, (availH - 2 * margin) / natH);
            double w = natW * scale, h = natH * scale;

            int dpi = 300;
            int pxW = Math.Max(1, (int)(w / 96 * dpi)), pxH = Math.Max(1, (int)(h / 96 * dpi));
            byte[] buf;
            // landscape sheet: its top goes to the left edge of the paper (printer convention)
            if (rotate) { buf = _pdf.Render(index, pxH, pxW, 3, printing: true); (pxW, pxH) = (pxH, pxW); }
            else buf = _pdf.Render(index, pxW, pxH, 0, printing: true);
            var bmp = BitmapSource.Create(pxW, pxH, dpi, dpi, PixelFormats.Bgra32, null, buf, pxW * 4);
            bmp.Freeze();

            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                double dw = rotate ? h : w, dh = rotate ? w : h;
                dc.PushClip(new RectangleGeometry(new Rect(paper)));   // actual size larger than paper: crop, centered
                dc.DrawImage(bmp, new Rect((paper.Width - dw) / 2, (paper.Height - dh) / 2, dw, dh));
                dc.Pop();
            }
            return new DocumentPage(visual, paper, new Rect(paper), new Rect(paper));
        }

        public override bool IsPageCountValid => true;
        public override int PageCount => _sequence.Length;
        public override Size PageSize { get => _pageSize; set => _pageSize = value; }
        public override IDocumentPaginatorSource? Source => null;
    }
}
