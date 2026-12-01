using System.Runtime.InteropServices;

namespace OmerPDF.Rendering.Native;

/// <summary>
/// Direct P/Invoke bindings to the native PDFium library (pdfium.dll x64).
/// Only the functions Omer PDF actually needs are declared. PDFium is NOT thread-safe:
/// every call must be made while holding <see cref="PdfiumLibrary.Sync"/>.
/// </summary>
internal static class Pdfium
{
    private const string Dll = "pdfium";

    public const int FPDF_ANNOT = 0x01;
    public const int FPDF_LCD_TEXT = 0x02;
    public const int FPDF_NO_CATCH = 0x100;
    public const int FPDF_PRINTING = 0x800;

    public const int FPDF_ERR_SUCCESS = 0, FPDF_ERR_UNKNOWN = 1, FPDF_ERR_FILE = 2, FPDF_ERR_FORMAT = 3,
                     FPDF_ERR_PASSWORD = 4, FPDF_ERR_SECURITY = 5, FPDF_ERR_PAGE = 6;

    public const int FPDFBitmap_BGRA = 4;
    public const int FPDF_PAGEOBJ_IMAGE = 3;
    public const int FPDF_PAGEOBJ_FORM = 5;

    [StructLayout(LayoutKind.Sequential)]
    public struct FS_SIZEF { public float Width; public float Height; }

    [StructLayout(LayoutKind.Sequential)]
    public struct FS_RECTF { public float Left; public float Top; public float Right; public float Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    public struct FPDF_LIBRARY_CONFIG
    {
        public int Version;
        public IntPtr UserFontPaths;
        public IntPtr Isolate;
        public uint V8EmbedderSlot;
        public IntPtr Platform;
        public int RendererType;
    }

    [DllImport(Dll)] public static extern void FPDF_InitLibraryWithConfig(ref FPDF_LIBRARY_CONFIG config);
    [DllImport(Dll)] public static extern void FPDF_DestroyLibrary();
    [DllImport(Dll)] public static extern uint FPDF_GetLastError();

    [DllImport(Dll, CharSet = CharSet.Ansi)]
    public static extern IntPtr FPDF_LoadMemDocument64(IntPtr data, nuint size, [MarshalAs(UnmanagedType.LPUTF8Str)] string? password);
    [DllImport(Dll)] public static extern void FPDF_CloseDocument(IntPtr doc);
    [DllImport(Dll)] public static extern int FPDF_GetPageCount(IntPtr doc);
    [DllImport(Dll)] public static extern int FPDF_GetPageSizeByIndexF(IntPtr doc, int index, out FS_SIZEF size);
    [DllImport(Dll)] public static extern int FPDF_GetSecurityHandlerRevision(IntPtr doc);

    [DllImport(Dll)] public static extern IntPtr FPDF_LoadPage(IntPtr doc, int index);
    [DllImport(Dll)] public static extern void FPDF_ClosePage(IntPtr page);
    [DllImport(Dll)] public static extern int FPDFPage_GetRotation(IntPtr page);

    [DllImport(Dll)] public static extern int FPDF_PageToDevice(IntPtr page, int startX, int startY, int sizeX, int sizeY, int rotate,
                                                                double pageX, double pageY, out int deviceX, out int deviceY);
    [DllImport(Dll)] public static extern int FPDF_DeviceToPage(IntPtr page, int startX, int startY, int sizeX, int sizeY, int rotate,
                                                                int deviceX, int deviceY, out double pageX, out double pageY);

    [DllImport(Dll)] public static extern IntPtr FPDFBitmap_CreateEx(int width, int height, int format, IntPtr firstScan, int stride);
    [DllImport(Dll)] public static extern int FPDFBitmap_FillRect(IntPtr bitmap, int left, int top, int width, int height, uint color);
    [DllImport(Dll)] public static extern void FPDFBitmap_Destroy(IntPtr bitmap);
    [DllImport(Dll)] public static extern void FPDF_RenderPageBitmap(IntPtr bitmap, IntPtr page, int startX, int startY, int sizeX, int sizeY, int rotate, int flags);

    // Text
    [DllImport(Dll)] public static extern IntPtr FPDFText_LoadPage(IntPtr page);
    [DllImport(Dll)] public static extern void FPDFText_ClosePage(IntPtr textPage);
    [DllImport(Dll)] public static extern int FPDFText_CountChars(IntPtr textPage);
    [DllImport(Dll)] public static extern uint FPDFText_GetUnicode(IntPtr textPage, int index);
    [DllImport(Dll)] public static extern int FPDFText_GetLooseCharBox(IntPtr textPage, int index, out FS_RECTF rect);
    [DllImport(Dll)] public static extern int FPDFText_GetCharBox(IntPtr textPage, int index, out double left, out double right, out double bottom, out double top);
    [DllImport(Dll)] public static extern int FPDFText_GetCharOrigin(IntPtr textPage, int index, out double x, out double y);
    [DllImport(Dll)] public static extern double FPDFText_GetFontSize(IntPtr textPage, int index);
    [DllImport(Dll)] public static extern int FPDFText_IsGenerated(IntPtr textPage, int index);

    // Page objects (used to find embedded images for Smart Dark mode)
    [DllImport(Dll)] public static extern int FPDFPage_CountObjects(IntPtr page);
    [DllImport(Dll)] public static extern IntPtr FPDFPage_GetObject(IntPtr page, int index);
    [DllImport(Dll)] public static extern int FPDFPageObj_GetType(IntPtr obj);
    [StructLayout(LayoutKind.Sequential)]
    public struct FS_MATRIX { public float A, B, C, D, E, F; }
    [DllImport(Dll)] public static extern int FPDFFormObj_CountObjects(IntPtr formObj);
    [DllImport(Dll)] public static extern IntPtr FPDFFormObj_GetObject(IntPtr formObj, uint index);
    [DllImport(Dll)] public static extern int FPDFPageObj_GetMatrix(IntPtr obj, out FS_MATRIX matrix);
    [DllImport(Dll)] public static extern int FPDFPageObj_GetBounds(IntPtr obj, out float left, out float bottom, out float right, out float top);

    // Bookmarks / outline
    [DllImport(Dll)] public static extern IntPtr FPDFBookmark_GetFirstChild(IntPtr doc, IntPtr bookmark);
    [DllImport(Dll)] public static extern IntPtr FPDFBookmark_GetNextSibling(IntPtr doc, IntPtr bookmark);
    [DllImport(Dll)] public static extern uint FPDFBookmark_GetTitle(IntPtr bookmark, IntPtr buffer, uint bufLen);
    [DllImport(Dll)] public static extern IntPtr FPDFBookmark_GetDest(IntPtr doc, IntPtr bookmark);
    [DllImport(Dll)] public static extern IntPtr FPDFBookmark_GetAction(IntPtr bookmark);
    [DllImport(Dll)] public static extern IntPtr FPDFAction_GetDest(IntPtr doc, IntPtr action);
    [DllImport(Dll)] public static extern int FPDFDest_GetDestPageIndex(IntPtr doc, IntPtr dest);
}
