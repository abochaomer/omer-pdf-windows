using OmerPDF.Core;

namespace OmerPDF.Rendering;

/// <summary>
/// Reading-mode post processing applied to rendered page pixels (BGRA32).
/// Smart Dark: maps white paper to charcoal and black text to soft off-white while keeping hue
/// (coloured text stays coloured); embedded photos are only dimmed, not inverted.
/// Sepia: warm paper tint for eye comfort.
/// </summary>
public static class ColorFilter
{
    private const int DarkBg = 30;     // charcoal (≈ #1E1E1E)
    private const int DarkFg = 222;    // soft off-white

    public static unsafe void Apply(byte[] bgra, int width, int height, ReadingMode mode, IReadOnlyList<RectD>? protectedRects = null)
    {
        if (mode == ReadingMode.Normal) return;
        fixed (byte* p0 = bgra)
        {
            if (mode == ReadingMode.SmartDark)
            {
                // Pre-compute a lookup table: luminance -> new luminance
                Span<int> lut = stackalloc int[256];
                for (int y = 0; y < 256; y++) lut[y] = DarkBg + (DarkFg - DarkBg) * (255 - y) / 255;

                bool[]? mask = null;
                if (protectedRects is { Count: > 0 }) mask = BuildRowMask(width, height, protectedRects, out _);
                for (int row = 0; row < height; row++)
                {
                    byte* p = p0 + (long)row * width * 4;
                    for (int x = 0; x < width; x++, p += 4)
                    {
                        int b = p[0], g = p[1], r = p[2];
                        if (mask != null && mask[(long)row * width + x])
                        {   // photos: dim slightly so they don't glare
                            p[0] = (byte)(b * 205 >> 8); p[1] = (byte)(g * 205 >> 8); p[2] = (byte)(r * 205 >> 8);
                            continue;
                        }
                        int lum = (r * 77 + g * 150 + b * 29) >> 8;
                        int nl = lut[lum];
                        // keep chroma (difference from grey) so coloured text keeps its hue, slightly reduced
                        int nr = nl + ((r - lum) * 3 >> 2), ng = nl + ((g - lum) * 3 >> 2), nb = nl + ((b - lum) * 3 >> 2);
                        p[0] = Clamp(nb); p[1] = Clamp(ng); p[2] = Clamp(nr);
                    }
                }
            }
            else if (mode == ReadingMode.Sepia)
            {
                bool[]? mask = null;
                if (protectedRects is { Count: > 0 }) mask = BuildRowMask(width, height, protectedRects, out _);
                long n = (long)width * height;
                byte* p = p0;
                for (long i = 0; i < n; i++, p += 4)
                {
                    int b = p[0], g = p[1], r = p[2];
                    if (mask != null && mask[i])
                    {   // photos: only a gentle warm tint
                        p[0] = (byte)(b * 225 >> 8); p[1] = (byte)(g * 245 >> 8);
                        continue;
                    }
                    // lerp each channel between a warm dark ink and warm paper
                    p[2] = (byte)(48 + r * (248 - 48) / 255);
                    p[1] = (byte)(36 + g * (238 - 36) / 255);
                    p[0] = (byte)(24 + b * (214 - 24) / 255);
                }
            }
        }
    }

    private static bool[] BuildRowMask(int width, int height, IReadOnlyList<RectD> rects, out int count)
    {
        var mask = new bool[(long)width * height];
        count = 0;
        foreach (var r in rects)
        {
            int x0 = Math.Max(0, (int)r.Left), x1 = Math.Min(width, (int)Math.Ceiling(r.Right));
            int y0 = Math.Max(0, (int)r.Top), y1 = Math.Min(height, (int)Math.Ceiling(r.Bottom));
            for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++) { mask[(long)y * width + x] = true; count++; }
        }
        return mask;
    }

    private static byte Clamp(int v) => (byte)(v < 0 ? 0 : v > 255 ? 255 : v);

    /// <summary>The page background colour (for placeholders) in the given mode, as 0xRRGGBB.</summary>
    public static uint PaperColor(ReadingMode mode) => mode switch
    {
        ReadingMode.SmartDark => 0x1E1E1E,
        ReadingMode.Sepia => 0xF8EED6,
        _ => 0xFFFFFF,
    };
}
