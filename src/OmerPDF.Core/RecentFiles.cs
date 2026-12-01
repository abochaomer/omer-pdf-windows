namespace OmerPDF.Core;

/// <summary>One entry in the recent-files list, including the last reading position.</summary>
public sealed class RecentFileEntry
{
    public string Path { get; set; } = "";
    public DateTime LastOpened { get; set; }
    public int PageCount { get; set; }
    public int LastPage { get; set; }
    /// <summary>Vertical scroll position as a fraction of the document height (0..1), zoom-independent.</summary>
    public double ScrollFraction { get; set; }
    public double Zoom { get; set; } = 1;
    public ZoomMode ZoomMode { get; set; } = ZoomMode.FitWidth;
    public bool Pinned { get; set; }
    public string? ThumbnailPath { get; set; }

    public string FileName => System.IO.Path.GetFileName(Path);
    public double Progress => PageCount <= 1 ? 0 : Math.Clamp((double)LastPage / (PageCount - 1), 0, 1);
}

/// <summary>Recent / pinned files with last-read positions (recent.json).</summary>
public sealed class RecentFiles
{
    public List<RecentFileEntry> Items { get; set; } = new();

    private static RecentFiles? _current;
    public static RecentFiles Current => _current ??= JsonStore.Load<RecentFiles>(AppPaths.RecentFile);

    public RecentFileEntry? Find(string path) =>
        Items.FirstOrDefault(i => string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase));

    public RecentFileEntry Touch(string path)
    {
        var e = Find(path);
        if (e == null) { e = new RecentFileEntry { Path = path }; Items.Insert(0, e); }
        e.LastOpened = DateTime.Now;
        // keep at most 40 non-pinned entries
        var extra = Items.Where(i => !i.Pinned).OrderByDescending(i => i.LastOpened).Skip(40).ToList();
        foreach (var x in extra) Items.Remove(x);
        return e;
    }

    public void Remove(string path) { var e = Find(path); if (e != null) Items.Remove(e); }

    public void ClearUnpinned() => Items.RemoveAll(i => !i.Pinned);

    public IEnumerable<RecentFileEntry> Ordered() =>
        Items.OrderByDescending(i => i.Pinned).ThenByDescending(i => i.LastOpened);

    public void Save() => JsonStore.Save(AppPaths.RecentFile, this);
}
