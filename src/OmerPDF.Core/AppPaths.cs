namespace OmerPDF.Core;

/// <summary>
/// Central place for all per-user storage locations.
/// Installed: %APPDATA%\OmerPDF. Portable (a file named "portable.txt" next to OmerPDF.exe): a "Data" folder next
/// to the exe, so the whole app and its settings travel together on a USB stick. If that folder can't be
/// written (read-only media) it falls back to %APPDATA%.
/// </summary>
public static class AppPaths
{
    public static bool IsPortable { get; } = File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.txt"));

    public static string Root { get; } = ResolveRoot();

    public static string SettingsFile => Path.Combine(Root, "settings.json");
    public static string RecentFile => Path.Combine(Root, "recent.json");
    public static string SignaturesFile => Path.Combine(Root, "signatures.json");
    public static string BookmarksFile => Path.Combine(Root, "bookmarks.json");
    public static string Thumbnails => Ensure(Path.Combine(Root, "thumbs"));
    public static string SignatureImages => Ensure(Path.Combine(Root, "signatures"));
    public static string Logs => Ensure(Path.Combine(Root, "logs"));

    private static string ResolveRoot()
    {
        if (IsPortable)
        {
            try
            {
                var dir = Ensure(Path.Combine(AppContext.BaseDirectory, "Data"));
                var probe = Path.Combine(dir, ".write-test");
                File.WriteAllText(probe, "");
                File.Delete(probe);
                return dir;
            }
            catch (Exception) { /* read-only location: use the user profile instead */ }
        }
        return Ensure(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OmerPDF"));
    }

    private static string Ensure(string dir) { Directory.CreateDirectory(dir); return dir; }
}
