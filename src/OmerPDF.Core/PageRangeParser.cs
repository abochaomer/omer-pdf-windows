namespace OmerPDF.Core;

/// <summary>Parses page range expressions such as "1-5, 8, 10-12" (1-based) into 0-based page indices.</summary>
public static class PageRangeParser
{
    /// <summary>Returns ranges as lists of 0-based indices. Throws FormatException on invalid input.</summary>
    public static List<List<int>> ParseGroups(string text, int pageCount)
    {
        var groups = new List<List<int>>();
        foreach (var raw in text.Split(new[] { ',', '،', ';' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var part = raw.Trim();
            if (part.Length == 0) continue;
            var dash = part.IndexOfAny(new[] { '-', '–' });
            int from, to;
            if (dash < 0) { from = to = ParseNumber(part, pageCount); }
            else
            {
                var a = part[..dash].Trim(); var b = part[(dash + 1)..].Trim();
                from = a.Length == 0 ? 1 : ParseNumber(a, pageCount);
                to = b.Length == 0 ? pageCount : ParseNumber(b, pageCount);
            }
            if (from < 1 || to < 1 || from > pageCount || to > pageCount)
                throw new FormatException($"Page out of range: {part}");
            var list = new List<int>();
            if (from <= to) for (int i = from; i <= to; i++) list.Add(i - 1);
            else for (int i = from; i >= to; i--) list.Add(i - 1);
            groups.Add(list);
        }
        if (groups.Count == 0) throw new FormatException("Empty range");
        return groups;
    }

    public static List<int> Parse(string text, int pageCount) => ParseGroups(text, pageCount).SelectMany(g => g).ToList();

    private static int ParseNumber(string s, int pageCount)
    {
        // accept Arabic-Indic digits too
        var normalized = new string(s.Select(c => c is >= '٠' and <= '٩' ? (char)('0' + (c - '٠')) :
                                                   c is >= '۰' and <= '۹' ? (char)('0' + (c - '۰')) : c).ToArray());
        if (normalized.Equals("end", StringComparison.OrdinalIgnoreCase)) return pageCount;
        if (!int.TryParse(normalized, out var n)) throw new FormatException($"Invalid page number: {s}");
        return n;
    }
}
