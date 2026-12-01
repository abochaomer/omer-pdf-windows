namespace OmerPDF.Core;

/// <summary>A bookmark the user added to a page (separate from the document's own outline).</summary>
public sealed class UserBookmark
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public int Page { get; set; }
    public DateTime Created { get; set; } = DateTime.Now;
    public UserBookmark Clone() => (UserBookmark)MemberwiseClone();
}

/// <summary>
/// User bookmarks for every file, persisted to %APPDATA%\OmerPDF\bookmarks.json (keyed by full path).
/// The store can also be created on another path (used by the test harness).
/// </summary>
public sealed class UserBookmarkStore
{
    public Dictionary<string, List<UserBookmark>> Files { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    private string _path = AppPaths.BookmarksFile;
    private static UserBookmarkStore? _current;
    public static UserBookmarkStore Current => _current ??= Load(AppPaths.BookmarksFile);

    public static UserBookmarkStore Load(string path)
    {
        var s = JsonStore.Load<UserBookmarkStore>(path);
        // JSON round trip loses the comparer: rebuild case-insensitive
        s.Files = new Dictionary<string, List<UserBookmark>>(s.Files, StringComparer.OrdinalIgnoreCase);
        s._path = path;
        return s;
    }

    private static string Key(string file) => Path.GetFullPath(file);

    public List<UserBookmark> Get(string file) =>
        Files.TryGetValue(Key(file), out var l) ? l.Select(b => b.Clone()).OrderBy(b => b.Page).ThenBy(b => b.Created).ToList() : new();

    public void Set(string file, IEnumerable<UserBookmark> bookmarks)
    {
        var list = bookmarks.Select(b => b.Clone()).ToList();
        if (list.Count == 0) Files.Remove(Key(file)); else Files[Key(file)] = list;
        Save();
    }

    public void Save() => JsonStore.Save(_path, this);
}
