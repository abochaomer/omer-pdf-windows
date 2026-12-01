namespace OmerPDF.Core;

/// <summary>Minimal file logger (one file per day under %APPDATA%\OmerPDF\logs).</summary>
public static class Log
{
    private static readonly object Gate = new();

    public static void Info(string message) => Write("INFO", message);
    public static void Error(string message, Exception? ex = null) => Write("ERROR", ex == null ? message : $"{message}: {ex}");

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                var line = $"{DateTime.Now:HH:mm:ss.fff} [{level}] {message}{Environment.NewLine}";
                File.AppendAllText(Path.Combine(AppPaths.Logs, $"{DateTime.Now:yyyy-MM-dd}.log"), line);
#if DEBUG
                try { File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "omerpdf-debug.log"), line); } catch { }
#endif
            }
        }
        catch { /* logging must never crash the app */ }
    }
}
