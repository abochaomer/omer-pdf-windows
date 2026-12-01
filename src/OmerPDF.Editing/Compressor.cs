using System.IO;
using System.IO.Compression;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;

namespace OmerPDF.Editing;

public enum PdfCompressionLevel { Low, Medium, High }

public sealed record CompressResult(byte[] Bytes, long OriginalSize, long NewSize, int ImagesRecompressed, int StreamsCompressed);

/// <summary>
/// Reduces PDF size offline by (1) downsampling and re-encoding embedded photos as JPEG and
/// (2) Flate-compressing streams that were stored uncompressed. Images with transparency masks,
/// 1-bit images, indexed/CMYK colour spaces and anything we cannot decode safely are left untouched,
/// so the output always renders the same as the input. If the result is not smaller, the original is kept.
/// </summary>
public static class Compressor
{
    public static CompressResult Compress(byte[] bytes, string? password, PdfCompressionLevel level, IProgress<double>? progress = null)
    {
        var (maxDim, quality) = level switch
        {
            PdfCompressionLevel.Low => (3000, 85),
            PdfCompressionLevel.Medium => (1800, 72),
            _ => (1150, 55),
        };
        using var doc = PdfEditor.Open(bytes, password, PdfDocumentOpenMode.Modify);
        var all = doc.Internals.GetAllObjects();

        // images used as soft masks must stay lossless
        var smaskRefs = new HashSet<PdfObjectID>();
        foreach (var o in all)
            if (o is PdfDictionary d && d.Elements["/SMask"] is PdfReference sr) smaskRefs.Add(sr.ObjectID);

        int images = 0, streams = 0, i = 0;
        foreach (var obj in all)
        {
            progress?.Report(++i / (double)all.Length);
            if (obj is not PdfDictionary dict || dict.Stream == null) continue;
            var subtype = dict.Elements.GetName("/Subtype");
            if (subtype == "/Image")
            {
                if (dict.Reference != null && smaskRefs.Contains(dict.Reference.ObjectID)) continue;
                try { if (RecompressImage(dict, maxDim, quality)) images++; }
                catch (Exception ex) { Log.Info($"Compress: skipped image {dict.Reference?.ObjectID}: {ex.Message}"); }
            }
            else if (!dict.Elements.ContainsKey("/Filter") && dict.Stream.Value.Length > 512)
            {
                // uncompressed content / font / metadata stream -> Flate
                var raw = dict.Stream.Value;
                var z = AnnotationWriter.Zlib(raw);
                if (z.Length < raw.Length * 0.9)
                {
                    dict.Stream.Value = z;
                    dict.Elements["/Filter"] = new PdfName("/FlateDecode");
                    dict.Elements.Remove("/DecodeParms");
                    streams++;
                }
            }
        }
        var output = PdfEditor.ToBytes(doc, password);
        if (output.Length >= bytes.Length) output = bytes;
        return new CompressResult(output, bytes.Length, output.Length, images, streams);
    }

    private static int Components(PdfDictionary dict)
    {
        var cs = dict.Elements["/ColorSpace"];
        if (cs is PdfReference r) cs = r.Value;
        if (cs is PdfName n) return n.Value switch { "/DeviceRGB" => 3, "/DeviceGray" => 1, "/CalRGB" => 3, "/CalGray" => 1, _ => 0 };
        if (cs is PdfArray arr && arr.Elements.Count >= 2 && arr.Elements[0] is PdfName first && first.Value == "/ICCBased")
        {
            var icc = arr.Elements[1] is PdfReference ir ? ir.Value as PdfDictionary : arr.Elements[1] as PdfDictionary;
            int ncomp = icc?.Elements.GetInteger("/N") ?? 0;
            return ncomp is 1 or 3 ? ncomp : 0;
        }
        return 0; // Indexed, CMYK, DeviceN, Lab... -> leave alone
    }

    private static bool RecompressImage(PdfDictionary dict, int maxDim, int quality)
    {
        if (dict.Elements.GetBoolean("/ImageMask")) return false;
        if (dict.Elements.ContainsKey("/Mask")) return false; // colour-key masking does not survive JPEG
        int bpc = dict.Elements.GetInteger("/BitsPerComponent");
        int w = dict.Elements.GetInteger("/Width"), h = dict.Elements.GetInteger("/Height");
        if (w * h < 64 * 64) return false;
        int comps = Components(dict);
        if (comps == 0) return false;

        var filter = dict.Elements["/Filter"];
        string? single = filter is PdfName fn ? fn.Value : filter is PdfArray fa && fa.Elements.Count == 1 && fa.Elements[0] is PdfName f0 ? f0.Value : null;
        var original = dict.Stream!.Value;
        BitmapSource? bmp = null;

        if (single == "/DCTDecode")
        {
            var dec = new JpegBitmapDecoder(new MemoryStream(original), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            bmp = dec.Frames[0];
            if (bmp.Format == PixelFormats.Cmyk32) return false;
            // JPEG already: only worth re-encoding when we also downsample or the file is large per pixel
            if (Math.Max(w, h) <= maxDim && original.Length < w * h * 0.35) return false;
        }
        else if (single == "/FlateDecode" && bpc == 8)
        {
            byte[] raw;
            try { raw = Inflate(original); } catch { return false; }
            var parms = dict.Elements["/DecodeParms"];
            if (parms is PdfReference pr) parms = pr.Value;
            int predictor = parms is PdfDictionary pd ? pd.Elements.GetInteger("/Predictor") : 1;
            if (predictor >= 10) raw = UndoPngPredictor(raw, w, h, comps);
            else if (predictor > 1) return false;
            if (raw.Length < w * h * comps) return false;
            var fmt = comps == 3 ? PixelFormats.Rgb24 : PixelFormats.Gray8;
            bmp = BitmapSource.Create(w, h, 96, 96, fmt, null, raw, w * comps);
        }
        else if (filter == null && bpc == 8 && original.Length >= w * h * comps)
        {
            var fmt = comps == 3 ? PixelFormats.Rgb24 : PixelFormats.Gray8;
            bmp = BitmapSource.Create(w, h, 96, 96, fmt, null, original, w * comps);
        }
        if (bmp == null) return false;

        double scale = Math.Min(1.0, (double)maxDim / Math.Max(w, h));
        BitmapSource target = scale < 0.999 ? new TransformedBitmap(bmp, new ScaleTransform(scale, scale)) : bmp;
        if (comps == 1 && target.Format != PixelFormats.Gray8) target = new FormatConvertedBitmap(target, PixelFormats.Gray8, null, 0);
        if (comps == 3 && target.Format != PixelFormats.Rgb24 && target.Format != PixelFormats.Bgr24 && target.Format != PixelFormats.Bgr32)
            target = new FormatConvertedBitmap(target, PixelFormats.Bgr24, null, 0);

        var enc = new JpegBitmapEncoder { QualityLevel = quality };
        enc.Frames.Add(BitmapFrame.Create(target));
        using var ms = new MemoryStream();
        enc.Save(ms);
        var jpeg = ms.ToArray();
        if (jpeg.Length >= original.Length * 0.9) return false;

        dict.Stream.Value = jpeg;
        dict.Elements["/Filter"] = new PdfName("/DCTDecode");
        dict.Elements.Remove("/DecodeParms");
        dict.Elements["/Width"] = new PdfInteger(target.PixelWidth);
        dict.Elements["/Height"] = new PdfInteger(target.PixelHeight);
        dict.Elements["/BitsPerComponent"] = new PdfInteger(8);
        dict.Elements.Remove("/Decode");
        return true;
    }

    private static byte[] Inflate(byte[] data)
    {
        using var input = new ZLibStream(new MemoryStream(data), System.IO.Compression.CompressionMode.Decompress);
        using var ms = new MemoryStream();
        input.CopyTo(ms);
        return ms.ToArray();
    }

    /// <summary>Reverses PNG row predictors (PDF /Predictor 10-15).</summary>
    private static byte[] UndoPngPredictor(byte[] data, int w, int h, int bpp)
    {
        int stride = w * bpp;
        var output = new byte[stride * h];
        var prev = new byte[stride];
        int src = 0;
        for (int row = 0; row < h && src < data.Length; row++)
        {
            int type = data[src++];
            var cur = new byte[stride];
            Array.Copy(data, src, cur, 0, Math.Min(stride, data.Length - src));
            src += stride;
            for (int x = 0; x < stride; x++)
            {
                int a = x >= bpp ? cur[x - bpp] : 0, b = prev[x], c = x >= bpp ? prev[x - bpp] : 0;
                cur[x] = type switch
                {
                    1 => (byte)(cur[x] + a),
                    2 => (byte)(cur[x] + b),
                    3 => (byte)(cur[x] + ((a + b) >> 1)),
                    4 => (byte)(cur[x] + Paeth(a, b, c)),
                    _ => cur[x],
                };
            }
            Array.Copy(cur, 0, output, row * stride, stride);
            prev = cur;
        }
        return output;
    }

    private static int Paeth(int a, int b, int c)
    {
        int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }
}
