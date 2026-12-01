using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OmerPDF.Editing;

/// <summary>
/// Loads images through Windows Imaging Component (via WPF), so every format with a codec installed
/// works - JPG, PNG, BMP, TIFF, GIF and WebP (Windows ships the WebP codec). JPEGs are embedded as-is
/// (no quality loss); other formats are converted to PNG for PDFsharp.
/// </summary>
public static class ImageLoader
{
    public static (Stream Stream, int PixelWidth, int PixelHeight, double DpiX, double DpiY) LoadForPdf(string path)
    {
        var bytes = File.ReadAllBytes(path);
        BitmapFrame frame;
        try
        {
            var decoder = BitmapDecoder.Create(new MemoryStream(bytes), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            frame = decoder.Frames[0];
        }
        catch (Exception ex)
        {
            throw new PdfEditException(PdfError.ImageUnsupported, ex, Path.GetFileName(path));
        }
        double dpiX = frame.DpiX is > 1 and < 3000 ? frame.DpiX : 96, dpiY = frame.DpiY is > 1 and < 3000 ? frame.DpiY : 96;
        // treat "72 dpi" camera images as 96 so photos are not printed huge; Fit-to-image uses this too
        bool isJpeg = bytes.Length > 3 && bytes[0] == 0xFF && bytes[1] == 0xD8;
        if (isJpeg && frame.Format != PixelFormats.Cmyk32)
            return (new MemoryStream(bytes), frame.PixelWidth, frame.PixelHeight, dpiX, dpiY);

        BitmapSource src = frame;
        if (src.Format == PixelFormats.Cmyk32) src = new FormatConvertedBitmap(src, PixelFormats.Bgr24, null, 0);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(src));
        var ms = new MemoryStream();
        enc.Save(ms);
        ms.Position = 0;
        return (ms, frame.PixelWidth, frame.PixelHeight, dpiX, dpiY);
    }
}
