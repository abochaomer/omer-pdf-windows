using System.Globalization;
using System.Text;

namespace OmerPDF.Rendering;

/// <summary>One character as reported by PDFium (code point + loose box in page space).</summary>
public readonly record struct PdfChar(uint CodePoint, RectD Box, bool Generated, double OriginX = 0, double OriginY = 0, double FontSize = 0)
{
    public bool IsLineBreak => CodePoint is '\r' or '\n';
    public bool HasBox => !Box.IsEmpty;
}

/// <summary>A match produced by <see cref="PdfTextPage.Find"/>: the PDFium char indices it covers.</summary>
public sealed record TextMatch(int PageIndex, int[] CharIndices, List<RectD> Rects);

/// <summary>
/// Text layer of one page. Besides the raw characters it builds a "logical" string per line:
/// Arabic presentation forms are normalised (NFKC) and lines whose RTL text is stored in visual order
/// (common in PDFs produced by older tools) are re-ordered into logical order, so copy and search work
/// for both Arabic and English.
/// </summary>
public sealed class PdfTextPage
{
    public int PageIndex { get; }
    public IReadOnlyList<PdfChar> Chars { get; }

    /// <summary>Logical text of the whole page (lines separated by '\n').</summary>
    public string LogicalText { get; }
    /// <summary>For every char of <see cref="LogicalText"/>, the PDFium char index it came from (-1 for line breaks).</summary>
    private readonly int[] _logicalMap;

    public PdfTextPage(int pageIndex, List<PdfChar> chars)
    {
        PageIndex = pageIndex;
        Chars = chars;
        var sb = new StringBuilder(chars.Count + 16);
        var map = new List<int>(chars.Count + 16);
        int lineNo = 0;
        foreach (var line in SplitLines(chars))
        {
            if (sb.Length > 0) { sb.Append('\n'); map.Add(-1); }
            foreach (var idx in ToLogicalOrder(line, chars))
            {
                var s = idx == SyntheticSpace ? " " : Normalize(chars[idx].CodePoint);
                foreach (var ch in s) { sb.Append(ch); map.Add(idx); }
            }
            lineNo++;
        }
        LogicalText = sb.ToString();
        _logicalMap = map.ToArray();
    }

    // ----------------------------------------------------------------- building

    private static IEnumerable<List<int>> SplitLines(List<PdfChar> chars)
    {
        var current = new List<int>();
        for (int i = 0; i < chars.Count; i++)
        {
            if (chars[i].IsLineBreak)
            {
                if (current.Count > 0) { yield return current; current = new List<int>(); }
                continue;
            }
            current.Add(i);
        }
        if (current.Count > 0) yield return current;
    }

    internal static bool IsArabic(uint cp) =>
        cp is >= 0x0600 and <= 0x06FF or >= 0x0750 and <= 0x077F or >= 0xFB50 and <= 0xFDFF or >= 0xFE70 and <= 0xFEFF;

    private static bool IsLtrStrong(uint cp) => cp < 0x0590 && (char.IsLetterOrDigit((char)cp));
    private static bool IsDigit(uint cp) => cp is >= '0' and <= '9' or >= 0x0660 and <= 0x0669 or >= 0x06F0 and <= 0x06F9;

    /// <summary>
    /// Produces logical (reading) order for one PDFium line. Lines with Arabic are re-ordered by glyph
    /// geometry (right-to-left, top-to-bottom) because producers such as Chrome/Skia emit RTL glyph runs in
    /// arbitrary order. Embedded LTR runs (Latin words, numbers) are put back into left-to-right order.
    /// Lines without Arabic keep PDFium's order, which is already correct for LTR text.
    /// </summary>
    /// <summary>Marker in the logical map for a space inferred from glyph spacing (no PDF char behind it).</summary>
    private const int SyntheticSpace = -2;

    private static List<int> ToLogicalOrder(List<int> line, List<PdfChar> chars)
    {
        int arabicCount = line.Count(i => IsArabic(chars[i].CodePoint));
        if (arabicCount == 0) return line;

        // Work only with real glyphs; spaces are re-derived from the gaps between glyphs.
        var glyphs = line.Where(i => chars[i].HasBox && !char.IsWhiteSpace((char)Math.Min(chars[i].CodePoint, 0xFFFF))).ToList();
        if (glyphs.Count == 0) return line;

        // Rows by baseline (char origin y); tall letters (alef, lam) share the baseline with the rest.
        var rows = new List<List<int>>();
        foreach (var idx in glyphs.OrderByDescending(i => chars[i].OriginY))
        {
            var row = rows.LastOrDefault();
            if (row != null && Math.Abs(chars[row[0]].OriginY - chars[idx].OriginY) <= chars[row[0]].Box.Height * 0.4) { row.Add(idx); continue; }
            rows.Add(new List<int> { idx });
        }
        // PDF y grows upwards: highest baseline first == top row first.

        var visual = new List<int>(line.Count + 8);
        foreach (var row in rows)
        {
            var ordered = row.OrderByDescending(i => chars[i].Box.X + chars[i].Box.Width / 2).ThenBy(i => i).ToList();
            // word gap: a space is ~0.25em; gaps after non-joining letters (ا ر د و) are well under 0.15em
            double em = ordered.Select(i => chars[i].FontSize).Where(f => f > 0).DefaultIfEmpty(ordered.Average(i => chars[i].Box.Height) / 1.2).Average();
            for (int k = 0; k < ordered.Count; k++)
            {
                if (k > 0)
                {
                    var right = chars[ordered[k - 1]].Box; var left = chars[ordered[k]].Box;
                    if (right.Left - left.Right > em * 0.17) visual.Add(SyntheticSpace);
                }
                visual.Add(ordered[k]);
            }
            if (row != rows[^1]) visual.Add(SyntheticSpace);
        }

        // Restore left-to-right order inside LTR runs (Latin words, numbers).
        var result = new List<int>(visual.Count);
        int j = 0;
        bool IsLtr(int k) => k < visual.Count && visual[k] >= 0 && (IsLtrStrong(chars[visual[k]].CodePoint) || IsDigit(chars[visual[k]].CodePoint));
        bool IsJoiner(int k) => k < visual.Count && (visual[k] == SyntheticSpace ||
            chars[visual[k]].CodePoint is '.' or ',' or ':' or '/' or '-' or '@' or '_');
        while (j < visual.Count)
        {
            if (!IsLtr(j)) { result.Add(visual[j]); j++; continue; }
            int start = j;
            while (j < visual.Count)
            {
                if (IsLtr(j)) { j++; continue; }
                if (IsJoiner(j) && IsLtr(j + 1)) { j++; continue; }
                break;
            }
            for (int k = j - 1; k >= start; k--) result.Add(visual[k]);
        }
        return result;
    }

    private static string Normalize(uint cp)
    {
        if (cp == 0 || cp == 0xFFFE || cp == 0xFFFF) return "";
        if (cp == 0xA0) return " ";
        string s;
        try { s = char.ConvertFromUtf32((int)cp); } catch { return ""; }
        // NFKC turns Arabic presentation forms (U+FB50..U+FEFF) and ligatures into base letters.
        if (cp >= 0xFB00) s = s.Normalize(NormalizationForm.FormKC);
        return s;
    }

    // ----------------------------------------------------------------- hit-testing & selection
    // Selection works in *logical* positions (indices into LogicalText) so Arabic selections are contiguous
    // in reading order regardless of how the producer ordered the glyphs.

    private int[]? _logicalOfChar;
    private int[] LogicalOfChar
    {
        get
        {
            if (_logicalOfChar != null) return _logicalOfChar;
            var arr = Enumerable.Repeat(-1, Chars.Count).ToArray();
            for (int k = 0; k < _logicalMap.Length; k++) if (_logicalMap[k] >= 0 && arr[_logicalMap[k]] < 0) arr[_logicalMap[k]] = k;
            return _logicalOfChar = arr;
        }
    }

    /// <summary>PDFium char index at (or nearest to) a page-space point, or -1.</summary>
    public int HitTestChar(double x, double y, double tolerance = 12)
    {
        int best = -1; double bestDist = double.MaxValue;
        for (int i = 0; i < Chars.Count; i++)
        {
            var c = Chars[i];
            if (!c.HasBox || c.IsLineBreak) continue;
            var b = c.Box;
            if (b.Contains(x, y)) return i;
            double dx = x < b.Left ? b.Left - x : x > b.Right ? x - b.Right : 0;
            double dy = y < b.Top ? b.Top - y : y > b.Bottom ? y - b.Bottom : 0;
            double d = dx + dy * 3; // prefer the same line
            if (d < bestDist) { bestDist = d; best = i; }
        }
        return bestDist <= tolerance * 3 ? best : -1;
    }

    /// <summary>Logical position (index into <see cref="LogicalText"/>) under a page-space point, or -1.</summary>
    public int HitTest(double x, double y, double tolerance = 12)
    {
        int ci = HitTestChar(x, y, tolerance);
        return ci < 0 ? -1 : LogicalOfChar[ci];
    }

    /// <summary>True when a page-space point is directly over a character (used for the I-beam cursor).</summary>
    public bool IsOverText(double x, double y)
    {
        // generous horizontally so the gaps between words (which have no glyph box) still count as text
        foreach (var c in Chars)
        {
            if (!c.HasBox) continue;
            var b = c.Box;
            double padX = Math.Max(3, b.Height * 0.45);
            if (x >= b.Left - padX && x <= b.Right + padX && y >= b.Top - 1 && y <= b.Bottom + 1) return true;
        }
        return false;
    }

    private IEnumerable<int> CharsInLogicalRange(int from, int to)
    {
        if (from > to) (from, to) = (to, from);
        from = Math.Max(0, from); to = Math.Min(_logicalMap.Length - 1, to);
        for (int k = from; k <= to; k++) if (_logicalMap[k] >= 0) yield return _logicalMap[k];
    }

    /// <summary>Line-merged highlight rectangles (page space) for the logical range [from, to].</summary>
    public List<RectD> GetRects(int from, int to) => MergeRects(CharsInLogicalRange(from, to).Distinct());

    public List<RectD> MergeRects(IEnumerable<int> indices)
    {
        // merge per visual row (chars whose vertical centres are close)
        var rows = new List<RectD>();
        foreach (var i in indices.Where(i => i >= 0 && i < Chars.Count && Chars[i].HasBox && !Chars[i].IsLineBreak)
                                 .OrderBy(i => Chars[i].Box.Top))
        {
            var b = Chars[i].Box;
            int found = -1;
            for (int r = 0; r < rows.Count; r++)
            {
                var row = rows[r];
                double cy = b.Y + b.Height / 2, ry = row.Y + row.Height / 2;
                if (Math.Abs(cy - ry) < Math.Max(b.Height, row.Height) * 0.5) { found = r; break; }
            }
            if (found >= 0) rows[found] = rows[found].Union(b); else rows.Add(b);
        }
        return rows;
    }

    /// <summary>Logical (reading-order) text of the logical range [from, to].</summary>
    public string GetText(int from, int to)
    {
        if (from > to) (from, to) = (to, from);
        from = Math.Max(0, from); to = Math.Min(LogicalText.Length - 1, to);
        if (to < from) return "";
        return LogicalText.Substring(from, to - from + 1).Trim();
    }

    public int LogicalLength => LogicalText.Length;

    public string GetAllText() => LogicalText;

    // ----------------------------------------------------------------- search

    private string? _foldedCase, _foldedNoCase;
    private int[]? _foldMap;

    private static bool IsIgnorable(char c) => c is >= 'ً' and <= 'ٟ' or 'ٰ' or 'ـ'; // tashkeel, tatweel

    private static string FoldQuery(string q, bool matchCase)
    {
        var sb = new StringBuilder();
        foreach (var ch in q.Normalize(NormalizationForm.FormKC))
        {
            if (IsIgnorable(ch)) continue;
            sb.Append(matchCase ? ch : char.ToLowerInvariant(ch));
        }
        return sb.ToString();
    }

    private (string Text, int[] Map) Folded(bool matchCase)
    {
        if (_foldMap == null)
        {
            var a = new StringBuilder(); var b = new StringBuilder(); var map = new List<int>();
            for (int k = 0; k < LogicalText.Length; k++)
            {
                var ch = LogicalText[k];
                if (IsIgnorable(ch)) continue;
                a.Append(ch); b.Append(char.ToLowerInvariant(ch)); map.Add(_logicalMap[k]);
            }
            _foldedCase = a.ToString(); _foldedNoCase = b.ToString(); _foldMap = map.ToArray();
        }
        return (matchCase ? _foldedCase! : _foldedNoCase!, _foldMap);
    }

    public List<TextMatch> Find(string query, bool matchCase)
    {
        var results = new List<TextMatch>();
        var q = FoldQuery(query, matchCase);
        if (q.Length == 0) return results;
        var (text, map) = Folded(matchCase);
        int pos = 0;
        while ((pos = text.IndexOf(q, pos, StringComparison.Ordinal)) >= 0)
        {
            var idx = new HashSet<int>();
            for (int k = pos; k < pos + q.Length; k++) if (map[k] >= 0) idx.Add(map[k]);
            var arr = idx.OrderBy(i => i).ToArray();
            results.Add(new TextMatch(PageIndex, arr, MergeRects(arr)));
            pos += Math.Max(1, q.Length);
        }
        return results;
    }
}
