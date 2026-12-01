using System.IO;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using PdfSharp.Pdf.Security;
using SharpDoc = PdfSharp.Pdf.PdfDocument;

namespace OmerPDF.Editing;

/// <summary>A page in a re-ordered document: which source page, and how much to rotate it (degrees, multiple of 90).</summary>
public readonly record struct PageSpec(int Source, int RotateDelta = 0);

/// <summary>One input of a merge: the PDF bytes, its password and the 0-based pages to take (null = all).</summary>
public sealed record MergeInput(byte[] Bytes, string? Password, IReadOnlyList<int>? Pages, string Name = "");

public sealed class PdfEditException : Exception, IPdfError
{
    public PdfEditException(PdfError code, params object[] args) : base($"{code} {string.Join(", ", args)}") { Code = code; Args = args; }
    public PdfEditException(PdfError code, Exception inner, params object[] args) : base($"{code}: {inner.Message}", inner) { Code = code; Args = args; }
    public PdfError Code { get; }
    public object[] Args { get; }
}

/// <summary>
/// PDF manipulation engine built on PDFsharp 6 (MIT). Everything works on byte arrays so the UI can keep
/// an in-memory working copy, support undo, and only touch the disk when the user saves.
/// </summary>
public static class PdfEditor
{
    // ---------------------------------------------------------------- open / save

    public static SharpDoc Open(byte[] bytes, string? password, PdfDocumentOpenMode mode)
    {
        try
        {
            var ms = new MemoryStream(bytes, writable: false);
            return string.IsNullOrEmpty(password)
                ? PdfReader.Open(ms, mode)
                : PdfReader.Open(ms, password, mode);
        }
        catch (Exception ex)
        {
            throw new PdfEditException(PdfError.OpenFailed, ex);
        }
    }

    /// <summary>Serialises a document. If the source was password protected, the same password is kept.</summary>
    public static byte[] ToBytes(SharpDoc doc, string? keepPassword)
    {
        if (!string.IsNullOrEmpty(keepPassword))
        {
            doc.SecuritySettings.UserPassword = keepPassword;
            doc.SecuritySettings.OwnerPassword = keepPassword;
            doc.SecurityHandler.SetEncryptionToV5();
        }
        doc.Options.CompressContentStreams = true;
        doc.Options.NoCompression = false;
        using var ms = new MemoryStream();
        doc.Save(ms, false);
        return ms.ToArray();
    }

    public static int GetPageCount(byte[] bytes, string? password)
    {
        using var d = Open(bytes, password, PdfDocumentOpenMode.Import);
        return d.PageCount;
    }

    // ---------------------------------------------------------------- page operations

    /// <summary>
    /// Rebuilds the page list in place: any order, repeats (duplicates), omissions (deletes) and rotations.
    /// Document-level data (bookmarks, metadata, forms) is preserved because the original document object is kept.
    /// </summary>
    public static byte[] ApplyPageOrder(byte[] bytes, string? password, IReadOnlyList<PageSpec> specs)
    {
        if (specs.Count == 0) throw new PdfEditException(PdfError.KeepOnePage);
        using var doc = Open(bytes, password, PdfDocumentOpenMode.Modify);
        var original = Enumerable.Range(0, doc.PageCount).Select(i => doc.Pages[i]).ToList();
        foreach (var s in specs)
            if (s.Source < 0 || s.Source >= original.Count) throw new PdfEditException(PdfError.PageNotFound, s.Source + 1);

        // 1. the page object that will occupy each output slot (extra occurrences = imported copies appended at the end)
        var desired = new List<PdfPage>(specs.Count);
        var used = new HashSet<int>();
        foreach (var s in specs)
        {
            if (used.Add(s.Source)) { desired.Add(original[s.Source]); continue; }
            using var import = Open(bytes, password, PdfDocumentOpenMode.Import);
            desired.Add(doc.Pages.Add(import.Pages[s.Source]));
        }
        // 2. remove pages that are not wanted any more
        var keep = new HashSet<PdfPage>(desired, ReferenceEqualityComparer.Instance);
        foreach (var p in original.Where(p => !keep.Contains(p))) doc.Pages.Remove(p);
        // 3. move every page into its slot
        for (int i = 0; i < desired.Count; i++)
        {
            int current = IndexOf(doc, desired[i]);
            if (current != i) doc.Pages.MovePage(current, i);
        }
        for (int i = 0; i < specs.Count; i++)
        {
            if (specs[i].RotateDelta % 360 == 0) continue;
            var p = doc.Pages[i];
            p.Rotate = ((p.Rotate + specs[i].RotateDelta) % 360 + 360) % 360;
        }
        return ToBytes(doc, password);
    }

    private static int IndexOf(SharpDoc doc, PdfPage page)
    {
        for (int i = 0; i < doc.PageCount; i++) if (ReferenceEquals(doc.Pages[i], page)) return i;
        throw new PdfEditException(PdfError.Internal);
    }

    public static byte[] RotatePages(byte[] bytes, string? password, IEnumerable<int> pages, int degrees)
    {
        int n = GetPageCount(bytes, password);
        var set = pages.ToHashSet();
        return ApplyPageOrder(bytes, password, Enumerable.Range(0, n).Select(i => new PageSpec(i, set.Contains(i) ? degrees : 0)).ToList());
    }

    public static byte[] DeletePages(byte[] bytes, string? password, IEnumerable<int> pages)
    {
        int n = GetPageCount(bytes, password);
        var set = pages.ToHashSet();
        return ApplyPageOrder(bytes, password, Enumerable.Range(0, n).Where(i => !set.Contains(i)).Select(i => new PageSpec(i)).ToList());
    }

    public static byte[] DuplicatePages(byte[] bytes, string? password, IEnumerable<int> pages)
    {
        int n = GetPageCount(bytes, password);
        var set = pages.ToHashSet();
        var specs = new List<PageSpec>();
        for (int i = 0; i < n; i++) { specs.Add(new PageSpec(i)); if (set.Contains(i)) specs.Add(new PageSpec(i)); }
        return ApplyPageOrder(bytes, password, specs);
    }

    public static byte[] MovePage(byte[] bytes, string? password, int from, int to)
    {
        int n = GetPageCount(bytes, password);
        var order = Enumerable.Range(0, n).ToList();
        order.RemoveAt(from);
        order.Insert(Math.Clamp(to, 0, order.Count), from);
        return ApplyPageOrder(bytes, password, order.Select(i => new PageSpec(i)).ToList());
    }

    /// <summary>New, unencrypted PDF containing only the given pages (in that order).</summary>
    public static byte[] ExtractPages(byte[] bytes, string? password, IReadOnlyList<int> pages) =>
        Merge(new[] { new MergeInput(bytes, password, pages) });

    // ---------------------------------------------------------------- merge / split

    public static byte[] Merge(IEnumerable<MergeInput> inputs, IProgress<double>? progress = null)
    {
        var list = inputs.ToList();
        using var output = new SharpDoc();
        output.Info.Creator = "Omer PDF";
        int done = 0;
        foreach (var input in list)
        {
            var import = Open(input.Bytes, input.Password, PdfDocumentOpenMode.Import);
            try
            {
                var pages = input.Pages ?? Enumerable.Range(0, import.PageCount).ToList();
                var seen = new HashSet<int>();
                foreach (var p in pages)
                {
                    if (p < 0 || p >= import.PageCount) throw new PdfEditException(PdfError.PageNotFound, p + 1, input.Name);
                    if (!seen.Add(p))
                    {   // the same page twice from one file needs a fresh import instance
                        using var again = Open(input.Bytes, input.Password, PdfDocumentOpenMode.Import);
                        output.AddPage(again.Pages[p]);
                    }
                    else output.AddPage(import.Pages[p]);
                }
            }
            finally { import.Dispose(); }
            progress?.Report(++done / (double)list.Count);
        }
        if (output.PageCount == 0) throw new PdfEditException(PdfError.NothingToMerge);
        return ToBytes(output, null);
    }

    /// <summary>Splits into several documents, one per group of 0-based page indices.</summary>
    public static List<byte[]> Split(byte[] bytes, string? password, IEnumerable<IReadOnlyList<int>> groups) =>
        groups.Select(g => ExtractPages(bytes, password, g)).ToList();

    public static List<List<int>> EveryNPages(int pageCount, int n)
    {
        if (n < 1) throw new PdfEditException(PdfError.InvalidSplitSize);
        var res = new List<List<int>>();
        for (int i = 0; i < pageCount; i += n) res.Add(Enumerable.Range(i, Math.Min(n, pageCount - i)).ToList());
        return res;
    }

    // ---------------------------------------------------------------- security

    public static byte[] Encrypt(byte[] bytes, string? currentPassword, string newPassword)
    {
        if (string.IsNullOrEmpty(newPassword)) throw new PdfEditException(PdfError.EmptyPassword);
        using var doc = Open(bytes, currentPassword, PdfDocumentOpenMode.Modify);
        doc.SecuritySettings.UserPassword = newPassword;
        doc.SecuritySettings.OwnerPassword = newPassword;
        doc.SecurityHandler.SetEncryptionToV5(); // AES-256
        using var ms = new MemoryStream();
        doc.Save(ms, false);
        return ms.ToArray();
    }

    public static byte[] Decrypt(byte[] bytes, string password)
    {
        using var doc = Open(bytes, password, PdfDocumentOpenMode.Modify);
        doc.SecurityHandler.SetEncryptionToNoneAndResetPasswords();
        using var ms = new MemoryStream();
        doc.Save(ms, false);
        return ms.ToArray();
    }

    // ---------------------------------------------------------------- images to PDF

    public enum ImagePageSize { A4, Letter, FitToImage }
    public enum ImageOrientation { Auto, Portrait, Landscape }

    public static byte[] ImagesToPdf(IEnumerable<string> imagePaths, ImagePageSize size, double marginPt, ImageOrientation orientation,
                                     IProgress<double>? progress = null)
    {
        var paths = imagePaths.ToList();
        using var doc = new SharpDoc();
        doc.Info.Creator = "Omer PDF";
        int i = 0;
        foreach (var path in paths)
        {
            var (stream, pxW, pxH, dpiX, dpiY) = ImageLoader.LoadForPdf(path);
            using (stream)
            using (var img = XImage.FromStream(stream))
            {
                double imgW = pxW * 72.0 / dpiX, imgH = pxH * 72.0 / dpiY; // natural size in points
                var page = doc.AddPage();
                double pw, ph;
                if (size == ImagePageSize.FitToImage) { pw = imgW + 2 * marginPt; ph = imgH + 2 * marginPt; }
                else
                {
                    (pw, ph) = size == ImagePageSize.A4 ? (595.28, 841.89) : (612.0, 792.0);
                    bool landscape = orientation == ImageOrientation.Landscape || (orientation == ImageOrientation.Auto && pxW > pxH);
                    if (landscape) (pw, ph) = (ph, pw);
                }
                page.Width = XUnit.FromPoint(pw);
                page.Height = XUnit.FromPoint(ph);
                using var gfx = XGraphics.FromPdfPage(page);
                double aw = pw - 2 * marginPt, ah = ph - 2 * marginPt;
                double scale = Math.Min(aw / imgW, ah / imgH);
                if (size != ImagePageSize.FitToImage && scale > 1 && imgW < aw * 0.5 && imgH < ah * 0.5) scale = Math.Min(scale, 2); // don't blow tiny images up absurdly
                double w = imgW * scale, h = imgH * scale;
                gfx.DrawImage(img, marginPt + (aw - w) / 2, marginPt + (ah - h) / 2, w, h);
            }
            progress?.Report(++i / (double)paths.Count);
        }
        if (doc.PageCount == 0) throw new PdfEditException(PdfError.NoImages);
        return ToBytes(doc, null);
    }
}
