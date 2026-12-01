namespace OmerPDF.Core;

public enum AppLanguage { English, Arabic }
public enum AppTheme { Dark, Light }
public enum ReadingMode { Normal, SmartDark, Sepia }
public enum PageLayoutMode { Continuous, SinglePage, TwoPageSpread }
public enum ZoomMode { Custom, FitWidth, FitPage }

/// <summary>User preferences persisted to settings.json.</summary>
public sealed class AppSettings
{
    public AppLanguage Language { get; set; } = AppLanguage.Arabic;
    public AppTheme Theme { get; set; } = AppTheme.Dark;
    public ReadingMode DefaultReadingMode { get; set; } = ReadingMode.Normal;
    public ZoomMode DefaultZoomMode { get; set; } = ZoomMode.FitWidth;
    public double DefaultZoom { get; set; } = 1.0;
    public PageLayoutMode DefaultLayout { get; set; } = PageLayoutMode.Continuous;
    public bool RememberLastPosition { get; set; } = true;
    public bool SidebarOpen { get; set; } = true;
    public double SidebarWidth { get; set; } = 220;
    public double WindowWidth { get; set; } = 1280;
    public double WindowHeight { get; set; } = 820;
    public bool WindowMaximized { get; set; }

    private static AppSettings? _current;
    public static AppSettings Current => _current ??= JsonStore.Load<AppSettings>(AppPaths.SettingsFile);
    public void Save() => JsonStore.Save(AppPaths.SettingsFile, this);
}
