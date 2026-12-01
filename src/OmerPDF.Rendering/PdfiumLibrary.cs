using System.Runtime.InteropServices;
using OmerPDF.Rendering.Native;

namespace OmerPDF.Rendering;

/// <summary>Process-wide PDFium initialisation and the single lock that serialises all PDFium calls.</summary>
public static class PdfiumLibrary
{
    /// <summary>PDFium is not thread-safe. Every native call goes through this lock.</summary>
    public static readonly object Sync = new();
    private static bool _initialized;

    public static void EnsureInitialized()
    {
        lock (Sync)
        {
            if (_initialized) return;
            var cfg = new Pdfium.FPDF_LIBRARY_CONFIG { Version = 2 };
            Pdfium.FPDF_InitLibraryWithConfig(ref cfg);
            _initialized = true;
        }
    }
}

/// <summary>Thrown when a document needs a (different) password.</summary>
public sealed class PdfPasswordException : Exception
{
    public PdfPasswordException(bool wrongPassword) : base(wrongPassword ? "Wrong password" : "Password required") { WrongPassword = wrongPassword; }
    public bool WrongPassword { get; }
}

public sealed class PdfLoadException : Exception, IPdfError
{
    public PdfLoadException(PdfError code, params object[] args) : base($"{code} {string.Join(", ", args)}") { Code = code; Args = args; }
    public PdfError Code { get; }
    public object[] Args { get; }
}

internal static class Utf16
{
    /// <summary>Reads a UTF-16LE string from a PDFium "get text into buffer" style API.</summary>
    public static string Read(Func<IntPtr, uint, uint> call)
    {
        uint len = call(IntPtr.Zero, 0);
        if (len <= 2) return "";
        var buf = Marshal.AllocHGlobal((int)len);
        try
        {
            call(buf, len);
            return Marshal.PtrToStringUni(buf, (int)(len / 2) - 1) ?? "";
        }
        finally { Marshal.FreeHGlobal(buf); }
    }
}
