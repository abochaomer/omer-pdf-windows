using System.Windows;
using System.Windows.Threading;
using OmerPDF.App.Services;
using OmerPDF.Core;

namespace OmerPDF.App;

public partial class App : Application
{
    private SingleInstance? _single;

    protected override void OnStartup(StartupEventArgs e)
    {
        if (e.Args.Length is 3 or 4 && e.Args[0] == "--print-test")
        {
            Rendering.PdfiumLibrary.EnsureInitialized();
            int n = PrintService.RenderTest(e.Args[1], e.Args[2], e.Args.Length == 4 ? e.Args[3] : "fit");
            Log.Info($"print-test: {n} pages rendered to {e.Args[2]}");
            Shutdown(0);
            return;
        }
        bool uiSnapshot = e.Args.Length >= 3 && e.Args[0] == "--ui-snapshot";
        // Single instance: forward files to the running window and quit.
        _single = new SingleInstance();
        var files = e.Args.Where(a => !a.StartsWith("--")).Select(a => System.IO.Path.GetFullPath(a)).ToArray();
        if (!_single.IsFirstInstance && !e.Args.Contains("--new-instance") && !uiSnapshot)
        {
            if (SingleInstance.SendToFirstInstance(files)) { Shutdown(); return; }
        }

        DispatcherUnhandledException += OnUnhandled;
        AppDomain.CurrentDomain.UnhandledException += (_, a) => Log.Error("Unhandled (domain)", a.ExceptionObject as Exception);
        base.OnStartup(e);

        // Remove the design-time dictionaries and apply the user's theme + language.
        var merged = Resources.MergedDictionaries;
        merged.RemoveAt(merged.Count - 1); // Strings.en.xaml
        merged.RemoveAt(0);                // Dark.xaml
        var settings = AppSettings.Current;
        ThemeManager.Apply(settings.Theme);
        Loc.Apply(settings.Language);
        Rendering.PdfiumLibrary.EnsureInitialized();

        var window = new MainWindow();
        MainWindow = window;
        if (uiSnapshot)
        {
            window.WindowState = WindowState.Normal; window.Width = 1440; window.Height = 900;
            window.Show();
            _ = UiSnapshot.RunAsync(window, e.Args[1], e.Args.Skip(2).Select(System.IO.Path.GetFullPath).ToArray());
            return;
        }
        window.Show();
        foreach (var f in files) window.OpenFile(f);

        _single.FilesReceived += received => Dispatcher.BeginInvoke(() =>
        {
            window.BringToFront();
            foreach (var f in received.Where(f => !f.StartsWith("--"))) window.OpenFile(f);
        });
        _single.StartListening();
        Log.Info("Started " + string.Join(" ", e.Args));
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Unhandled UI exception", e.Exception);
        e.Handled = true;
        try { Views.Dialogs.Error(MainWindow, Loc.Error(e.Exception)); }
        catch { MessageBox.Show(Loc.Error(e.Exception), "Omer PDF", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _single?.Dispose();
        base.OnExit(e);
    }
}
