using System.Runtime.InteropServices;
using OmerPDF.Rendering.Native;

namespace OmerPDF.Rendering;

/// <summary>
/// A PDF document opened with PDFium. The file is read fully into unmanaged memory so the file on disk
/// is never locked (lets the app save over the original) and Unicode/Arabic paths always work.
/// All members are thread-safe (they take <see cref="PdfiumLibrary.Sync"/>).
/// </summary>
public sealed class PdfDocument : IDisposable
{
    private IntPtr _doc;
    private IntPtr _buffer;
    private readonly (float W, float H)[] _sizes;
    private readonly LinkedList<(int Index, IntPtr Page)> _pageCache = new();
    private readonly Dictionary<int, PdfTextPage> _textCache = new();
    private readonly Dictionary<int, List<RectD>> _imageCache = new();
    private const int PageCacheSize = 16;

    public string FilePath { get; }
    public int PageCount { get; }
    public bool IsEncrypted { get; }
    public string? Password { get; }
    public long FileSize { get; }

    private PdfDocument(string path, IntPtr doc, IntPtr buffer, long size, string? password)
    {
        FilePath = path; _doc = doc; _buffer = buffer; FileSize = size; Password = password;
        PageCount = Pdfium.FPDF_GetPageCount(doc);
        _sizes = new (float, float)[PageCount];
        for (int i = 0; i < PageCount; i++)
        {
            Pdfium.FPDF_GetPageSizeByIndexF(doc, i, out var s);
            _sizes[i] = (s.Width <= 0 ? 612 : s.Width, s.Height <= 0 ? 792 : s.Height);
        }
        IsEncrypted = Pdfium.FPDF_GetSecurityHandlerRevision(doc) != -1;
    }

    /// <summary>Opens a PDF. Throws <see cref="PdfPasswordException"/> when a password is needed or wrong.</summary>
    public static PdfDocument Open(string path, string? password = null)
    {
        PdfiumLibrary.EnsureInitialized();
        if (!File.Exists(path)) throw new PdfLoadException(PdfError.FileNotFound, Path.GetFileName(path));
        var bytes = File.ReadAllBytes(path);
        return Open(bytes, path, password);
    }

    public static PdfDocument Open(byte[] bytes, string path, string? password = null)
    {
        PdfiumLibrary.EnsureInitialized();
        var buffer = Marshal.AllocHGlobal(bytes.Length);
        Marshal.Copy(bytes, 0, buffer, bytes.Length);
        lock (PdfiumLibrary.Sync)
        {
            var doc = Pdfium.FPDF_LoadMemDocument64(buffer, (nuint)bytes.Length, password);
            if (doc == IntPtr.Zero)
            {
                var err = Pdfium.FPDF_GetLastError();
                Marshal.FreeHGlobal(buffer);
                if (err == Pdfium.FPDF_ERR_PASSWORD) throw new PdfPasswordException(!string.IsNullOrEmpty(password));
                throw new PdfLoadException(err switch
                {
                    Pdfium.FPDF_ERR_FILE => PdfError.FileNotFound,
                    Pdfium.FPDF_ERR_FORMAT => PdfError.InvalidFormat,
                    Pdfium.FPDF_ERR_SECURITY => PdfError.UnsupportedSecurity,
                    _ => PdfError.Unknown,
                }, err);
            }
            return new PdfDocument(path, doc, buffer, bytes.Length, password);
        }
    }

    /// <summary>Page size in points as displayed (PDF /Rotate already applied).</summary>
    public (double Width, double Height) GetPageSize(int index) => _sizes[index];

    public (double Width, double Height) GetPageSize(int index, int viewRotation)
    {
        var (w, h) = _sizes[index];
        return viewRotation % 2 == 1 ? (h, w) : (w, h);
    }

    /// <summary>The page's own /Rotate value in degrees (0, 90, 180, 270), clockwise.</summary>
    public int GetPageRotation(int index)
    {
        ThrowIfDisposed();
        lock (PdfiumLibrary.Sync) return Pdfium.FPDFPage_GetRotation(GetPage(index)) * 90;
    }

    // ------------------------------------------------------------------ pages

    private IntPtr GetPage(int index)
    {
        // caller holds the lock
        for (var n = _pageCache.First; n != null; n = n.Next)
            if (n.Value.Index == index)
            {
                _pageCache.Remove(n); _pageCache.AddFirst(n); return n.Value.Page;
            }
        var page = Pdfium.FPDF_LoadPage(_doc, index);
        if (page == IntPtr.Zero) throw new PdfLoadException(PdfError.PageLoadFailed, index + 1);
        _pageCache.AddFirst((index, page));
        while (_pageCache.Count > PageCacheSize)
        {
            Pdfium.FPDF_ClosePage(_pageCache.Last!.Value.Page);
            _pageCache.RemoveLast();
        }
        return page;
    }

    /// <summary>
    /// Renders a page (or a clipped part of it) into a BGRA32 buffer.
    /// fullWidth/fullHeight is the size of the whole page in pixels; the clip selects the part to produce.
    /// </summary>
    public byte[] Render(int index, int fullWidth, int fullHeight, int rotation,
                         int clipX, int clipY, int clipWidth, int clipHeight, bool printing = false)
    {
        ThrowIfDisposed();
        var buffer = new byte[clipWidth * clipHeight * 4];
        var handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        try
        {
            lock (PdfiumLibrary.Sync)
            {
                var page = GetPage(index);
                var bmp = Pdfium.FPDFBitmap_CreateEx(clipWidth, clipHeight, Pdfium.FPDFBitmap_BGRA, handle.AddrOfPinnedObject(), clipWidth * 4);
                try
                {
                    Pdfium.FPDFBitmap_FillRect(bmp, 0, 0, clipWidth, clipHeight, 0xFFFFFFFF);
                    int flags = Pdfium.FPDF_ANNOT | (printing ? Pdfium.FPDF_PRINTING : 0);
                    Pdfium.FPDF_RenderPageBitmap(bmp, page, -clipX, -clipY, fullWidth, fullHeight, rotation & 3, flags);
                }
                finally { Pdfium.FPDFBitmap_Destroy(bmp); }
            }
        }
        finally { handle.Free(); }
        return buffer;
    }

    public byte[] Render(int index, int width, int height, int rotation = 0, bool printing = false) =>
        Render(index, width, height, rotation, 0, 0, width, height, printing);

    /// <summary>Mapping between page space and normalised device space for the given view rotation (0..3).</summary>
    public PageTransform GetTransform(int index, int rotation)
    {
        ThrowIfDisposed();
        const int S = 1_000_000;
        var (w, h) = GetPageSize(index, rotation);
        int sx = S, sy = (int)Math.Round(S * h / w);
        lock (PdfiumLibrary.Sync)
        {
            var page = GetPage(index);
            Pdfium.FPDF_PageToDevice(page, 0, 0, sx, sy, rotation & 3, 0, 0, out var x0, out var y0);
            Pdfium.FPDF_PageToDevice(page, 0, 0, sx, sy, rotation & 3, 1000, 0, out var x1, out var y1);
            Pdfium.FPDF_PageToDevice(page, 0, 0, sx, sy, rotation & 3, 0, 1000, out var x2, out var y2);
            double e = (double)x0 / sx, f = (double)y0 / sy;
            double a = ((double)x1 / sx - e) / 1000, b = ((double)y1 / sy - f) / 1000;
            double c = ((double)x2 / sx - e) / 1000, d = ((double)y2 / sy - f) / 1000;
            return new PageTransform(a, b, c, d, e, f);
        }
    }

    // ------------------------------------------------------------------ text

    /// <summary>Extracted text of a page (characters + boxes). Cached.</summary>
    public PdfTextPage GetText(int index)
    {
        ThrowIfDisposed();
        lock (PdfiumLibrary.Sync)
        {
            if (_textCache.TryGetValue(index, out var cached)) return cached;
            var page = GetPage(index);
            var tp = Pdfium.FPDFText_LoadPage(page);
            var chars = new List<PdfChar>();
            if (tp != IntPtr.Zero)
            {
                try
                {
                    int n = Pdfium.FPDFText_CountChars(tp);
                    chars.Capacity = n;
                    for (int i = 0; i < n; i++)
                    {
                        uint cp = Pdfium.FPDFText_GetUnicode(tp, i);
                        RectD box = default;
                        if (Pdfium.FPDFText_GetLooseCharBox(tp, i, out var r) != 0)
                            box = RectD.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
                        bool generated = Pdfium.FPDFText_IsGenerated(tp, i) == 1;
                        double ox = box.X, oy = box.Bottom;
                        if (Pdfium.FPDFText_GetCharOrigin(tp, i, out var cx, out var cy) != 0) { ox = cx; oy = cy; }
                        chars.Add(new PdfChar(cp, box, generated, ox, oy, Pdfium.FPDFText_GetFontSize(tp, i)));
                    }
                }
                finally { Pdfium.FPDFText_ClosePage(tp); }
            }
            var result = new PdfTextPage(index, chars);
            if (_textCache.Count > 64) _textCache.Clear();
            _textCache[index] = result;
            return result;
        }
    }

    /// <summary>Bounding boxes (page space) of image objects on the page; used to protect photos in Smart Dark mode.</summary>
    public List<RectD> GetImageRects(int index)
    {
        ThrowIfDisposed();
        lock (PdfiumLibrary.Sync)
        {
            if (_imageCache.TryGetValue(index, out var cached)) return cached;
            var page = GetPage(index);
            var list = new List<RectD>();
            int n = Pdfium.FPDFPage_CountObjects(page);
            for (int i = 0; i < n; i++)
                CollectImages(Pdfium.FPDFPage_GetObject(page, i), list, null, 0);
            if (_imageCache.Count > 64) _imageCache.Clear();
            _imageCache[index] = list;
            return list;
        }
    }

    /// <summary>Walks page objects (recursing into form XObjects, which Chrome/Skia uses for every image).</summary>
    private static void CollectImages(IntPtr obj, List<RectD> list, Pdfium.FS_MATRIX? parent, int depth)
    {
        if (obj == IntPtr.Zero || depth > 8) return;
        int type = Pdfium.FPDFPageObj_GetType(obj);
        if (type == Pdfium.FPDF_PAGEOBJ_IMAGE)
        {
            if (Pdfium.FPDFPageObj_GetBounds(obj, out var l, out var b, out var r, out var t) == 0) return;
            RectD rect;
            if (parent is { } m)
            {   // child bounds are in form space: map the corners through the accumulated form matrix
                var pts = new[] { (l, b), (r, b), (l, t), (r, t) }
                    .Select(p => (X: m.A * p.Item1 + m.C * p.Item2 + m.E, Y: m.B * p.Item1 + m.D * p.Item2 + m.F)).ToArray();
                rect = RectD.FromLTRB(pts.Min(p => p.X), pts.Max(p => p.Y), pts.Max(p => p.X), pts.Min(p => p.Y));
            }
            else rect = RectD.FromLTRB(l, t, r, b);
            if (rect.Width > 8 && rect.Height > 8) list.Add(rect);
        }
        else if (type == Pdfium.FPDF_PAGEOBJ_FORM)
        {
            Pdfium.FPDFPageObj_GetMatrix(obj, out var fm);
            var acc = parent is { } p0 ? Multiply(fm, p0) : fm;
            int count = Pdfium.FPDFFormObj_CountObjects(obj);
            for (int i = 0; i < count; i++)
                CollectImages(Pdfium.FPDFFormObj_GetObject(obj, (uint)i), list, acc, depth + 1);
        }
    }

    // child matrix then parent matrix (row-vector convention used by PDF)
    private static Pdfium.FS_MATRIX Multiply(Pdfium.FS_MATRIX a, Pdfium.FS_MATRIX b) => new()
    {
        A = a.A * b.A + a.B * b.C, B = a.A * b.B + a.B * b.D,
        C = a.C * b.A + a.D * b.C, D = a.C * b.B + a.D * b.D,
        E = a.E * b.A + a.F * b.C + b.E, F = a.E * b.B + a.F * b.D + b.F,
    };

    // ------------------------------------------------------------------ outline

    public List<OutlineItem> GetOutline()
    {
        ThrowIfDisposed();
        var root = new List<OutlineItem>();
        lock (PdfiumLibrary.Sync)
        {
            var seen = new HashSet<IntPtr>();
            ReadChildren(IntPtr.Zero, root, seen, 0);
        }
        return root;
    }

    private void ReadChildren(IntPtr parent, List<OutlineItem> target, HashSet<IntPtr> seen, int depth)
    {
        if (depth > 16) return;
        var bm = Pdfium.FPDFBookmark_GetFirstChild(_doc, parent);
        int guard = 0;
        while (bm != IntPtr.Zero && seen.Add(bm) && guard++ < 5000)
        {
            var current = bm;
            var title = Utf16.Read((buf, len) => Pdfium.FPDFBookmark_GetTitle(current, buf, len));
            var dest = Pdfium.FPDFBookmark_GetDest(_doc, bm);
            if (dest == IntPtr.Zero)
            {
                var action = Pdfium.FPDFBookmark_GetAction(bm);
                if (action != IntPtr.Zero) dest = Pdfium.FPDFAction_GetDest(_doc, action);
            }
            int pageIndex = dest == IntPtr.Zero ? -1 : Pdfium.FPDFDest_GetDestPageIndex(_doc, dest);
            var item = new OutlineItem { Title = title.Trim(), PageIndex = pageIndex };
            target.Add(item);
            ReadChildren(bm, item.Children, seen, depth + 1);
            bm = Pdfium.FPDFBookmark_GetNextSibling(_doc, bm);
        }
    }

    // ------------------------------------------------------------------ lifetime

    private void ThrowIfDisposed() { if (_doc == IntPtr.Zero) throw new ObjectDisposedException(nameof(PdfDocument)); }
    public bool IsDisposed => _doc == IntPtr.Zero;

    public void Dispose()
    {
        lock (PdfiumLibrary.Sync)
        {
            if (_doc == IntPtr.Zero) return;
            foreach (var (_, page) in _pageCache) Pdfium.FPDF_ClosePage(page);
            _pageCache.Clear();
            _textCache.Clear();
            Pdfium.FPDF_CloseDocument(_doc);
            _doc = IntPtr.Zero;
            Marshal.FreeHGlobal(_buffer);
            _buffer = IntPtr.Zero;
        }
    }
}
