using System.Windows;
using OmerPDF.Core;

namespace OmerPDF.App.Services;

/// <summary>
/// Runtime language switching. All UI text lives in Strings/Strings.{en,ar}.xaml and is consumed with
/// {DynamicResource Key}; swapping the dictionary updates every open window instantly, and the root
/// FlowDirection flips the whole UI to right-to-left for Arabic (the PDF canvas opts out).
/// </summary>
public static class Loc
{
    private static ResourceDictionary? _current;
    public static AppLanguage Language { get; private set; }
    public static FlowDirection FlowDirection => Language == AppLanguage.Arabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
    public static event EventHandler? LanguageChanged;

    public static void Apply(AppLanguage language)
    {
        var dict = new ResourceDictionary
        {
            Source = new Uri($"pack://application:,,,/OmerPDF;component/Strings/Strings.{(language == AppLanguage.Arabic ? "ar" : "en")}.xaml")
        };
        var merged = Application.Current.Resources.MergedDictionaries;
        if (_current != null) merged.Remove(_current);
        merged.Add(dict);
        _current = dict;
        Language = language;
        foreach (Window w in Application.Current.Windows) w.FlowDirection = FlowDirection;
        LanguageChanged?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Looks up a localised string from code.</summary>
    public static string T(string key) => Application.Current.TryFindResource(key) as string ?? key;
    public static string T(string key, params object[] args) => string.Format(T(key), args);

    /// <summary>
    /// Localised, user-friendly text for any exception: engine error codes map to Err_* strings, file system
    /// problems to access/IO messages; anything unexpected gets a generic message (details go to the log).
    /// </summary>
    public static string Error(Exception ex)
    {
        var e = ex is AggregateException { InnerException: { } inner } ? inner : ex;
        if (e.InnerException is IPdfError && e is not IPdfError) e = e.InnerException;
        return e switch
        {
            UserMessageException u => u.Message,
            IPdfError pe => pe.Args.Length > 0 ? T("Err_" + pe.Code, pe.Args) : T("Err_" + pe.Code),
            OmerPDF.Rendering.PdfPasswordException => T("Pwd_Wrong"),
            FormatException f => T("TK_InvalidRange", f.Message),
            UnauthorizedAccessException => T("Err_Access"),
            System.IO.FileNotFoundException or System.IO.DirectoryNotFoundException => T("Err_FileNotFound"),
            System.IO.IOException io when io.HResult is unchecked((int)0x80070020) or unchecked((int)0x80070021) => T("Err_Access"),
            System.IO.IOException => T("Err_Io"),
            _ => T("Err_Unknown"),
        };
    }

    /// <summary>Formats a number in the UI language (keeps Western digits - they are standard in Saudi apps).</summary>
    public static string N(int n) => n.ToString();
}

/// <summary>An exception whose message is already localised and meant for the user.</summary>
public sealed class UserMessageException : Exception
{
    public UserMessageException(string localisedMessage) : base(localisedMessage) { }
}

/// <summary>Swaps the colour dictionaries (Themes/Dark.xaml, Themes/Light.xaml) at runtime.</summary>
public static class ThemeManager
{
    private static ResourceDictionary? _current;
    public static AppTheme Theme { get; private set; }
    public static event EventHandler? ThemeChanged;

    public static void Apply(AppTheme theme)
    {
        var dict = new ResourceDictionary
        {
            Source = new Uri($"pack://application:,,,/OmerPDF;component/Themes/{theme}.xaml")
        };
        var merged = Application.Current.Resources.MergedDictionaries;
        if (_current != null) merged.Remove(_current);
        merged.Insert(0, dict);
        _current = dict;
        Theme = theme;
        ThemeChanged?.Invoke(null, EventArgs.Empty);
    }
}
