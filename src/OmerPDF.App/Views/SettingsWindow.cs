using System.Windows;
using System.Windows.Controls;
using OmerPDF.App.Services;
using OmerPDF.Core;

namespace OmerPDF.App.Views;

/// <summary>Settings: language, theme, reading defaults, remember position, recent files, default PDF viewer.</summary>
public sealed class SettingsWindow : ThemedDialog
{
    private readonly AppSettings _s = AppSettings.Current;

    public SettingsWindow()
    {
        DialogTitle = Loc.T("Set_Title");
        Build();
        Loc.LanguageChanged += Rebuild;
        Closed += (_, _) => Loc.LanguageChanged -= Rebuild;
        AddButton("Dlg_Close", true, () => DialogResult = true, isDefault: true);
    }

    private void Rebuild(object? s, EventArgs e) { DialogTitle = Loc.T("Set_Title"); FlowDirection = Loc.FlowDirection; Build(); }

    private void Build()
    {
        var root = new StackPanel { Width = 520 };
        root.Children.Add(Header("Set_General"));
        root.Children.Add(Row("Set_Language", Segmented(new[] { ("Lang_Arabic", AppLanguage.Arabic), ("Lang_English", AppLanguage.English) }, _s.Language,
            v => { _s.Language = v; _s.Save(); Loc.Apply(v); })));
        root.Children.Add(Row("Set_Theme", Segmented(new[] { ("Theme_Dark", AppTheme.Dark), ("Theme_Light", AppTheme.Light) }, _s.Theme,
            v => { _s.Theme = v; _s.Save(); ThemeManager.Apply(v); })));

        root.Children.Add(Header("Set_Reading"));
        root.Children.Add(Row("Set_DefaultMode", Segmented(new[] { ("Mode_Normal", ReadingMode.Normal), ("Mode_Dark", ReadingMode.SmartDark), ("Mode_Sepia", ReadingMode.Sepia) },
            _s.DefaultReadingMode, v => { _s.DefaultReadingMode = v; _s.Save(); })));
        root.Children.Add(Row("Set_DefaultZoom", Segmented(new[] { ("Zoom_FitWidth", ZoomMode.FitWidth), ("Zoom_FitPage", ZoomMode.FitPage), ("Zoom_100", ZoomMode.Custom) },
            _s.DefaultZoomMode, v => { _s.DefaultZoomMode = v; _s.DefaultZoom = 1; _s.Save(); })));
        root.Children.Add(Row("Set_DefaultLayout", Segmented(new[] { ("Layout_Continuous", PageLayoutMode.Continuous), ("Layout_Single", PageLayoutMode.SinglePage), ("Layout_Spread", PageLayoutMode.TwoPageSpread) },
            _s.DefaultLayout, v => { _s.DefaultLayout = v; _s.Save(); })));
        var remember = new CheckBox { Content = Loc.T("Set_Remember"), IsChecked = _s.RememberLastPosition, Margin = new Thickness(0, 10, 0, 4) };
        remember.Click += (_, _) => { _s.RememberLastPosition = remember.IsChecked == true; _s.Save(); };
        root.Children.Add(remember);
        var clear = Btn("Set_ClearRecent", "");
        clear.Click += (_, _) =>
        {
            RecentFiles.Current.ClearUnpinned(); RecentFiles.Current.Save();
            MainWindow.Instance?.ShowToast(Loc.T("Set_ClearedRecent"));
        };
        root.Children.Add(clear);

        root.Children.Add(Header("Set_System"));
        var def = Btn("Set_DefaultViewer", "");
        def.Click += (_, _) =>
        {
            try { FileAssociation.RegisterAndOpenDefaults(); Dialogs.Info(this, Loc.T("Set_DefaultViewer"), Loc.T("Set_DefaultViewerDone")); }
            catch (Exception ex) { Log.Error("File association", ex); Dialogs.Error(this, Loc.Error(ex)); }
        };
        if (AppPaths.IsPortable)
        {
            // a portable copy leaves no trace in Windows: no file association, data stays next to the exe
            def.Visibility = Visibility.Collapsed;
            var note = new TextBlock { Text = Loc.T("Set_PortableNote", AppPaths.Root), TextWrapping = TextWrapping.Wrap };
            note.SetResourceReference(StyleProperty, "Text.Dim");
            root.Children.Add(note);
        }
        root.Children.Add(def);

        root.Children.Add(Header("Set_About"));
        var ver = typeof(SettingsWindow).Assembly.GetName().Version;
        var about = new TextBlock { Text = $"Omer PDF — {Loc.T("Set_Version", $"{ver?.Major}.{ver?.Minor}.{ver?.Build}")}{(AppPaths.IsPortable ? " — " + Loc.T("Set_Portable") : "")}\nPDFium (BSD) • PDFsharp 6.2.4 (MIT) • .NET 8 WPF" };
        about.SetResourceReference(StyleProperty, "Text.Dim");
        root.Children.Add(about);
        Body = root;
    }

    private static TextBlock Header(string key)
    {
        var t = new TextBlock { Text = Loc.T(key), FontWeight = FontWeights.SemiBold, FontSize = 14, Margin = new Thickness(0, 16, 0, 6) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        return t;
    }

    private static FrameworkElement Row(string labelKey, FrameworkElement control)
    {
        var p = new StackPanel { Margin = new Thickness(0, 4, 0, 6) };
        p.Children.Add(new TextBlock { Text = Loc.T(labelKey), Margin = new Thickness(0, 0, 0, 6) });
        p.Children.Add(control);
        return p;
    }

    private static Button Btn(string key, string icon)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        var ic = new TextBlock { Text = icon, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        ic.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        sp.Children.Add(ic);
        sp.Children.Add(new TextBlock { Text = Loc.T(key) });
        var b = new Button { Content = sp, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0) };
        b.SetResourceReference(StyleProperty, "Btn.Secondary");
        return b;
    }

    private static WrapPanel Segmented<T>(IEnumerable<(string Key, T Value)> options, T current, Action<T> onChange)
    {
        var panel = new WrapPanel();
        var group = Guid.NewGuid().ToString();
        foreach (var (key, value) in options)
        {
            var rb = new RadioButton { Content = Loc.T(key), GroupName = group, IsChecked = EqualityComparer<T>.Default.Equals(value, current), Margin = new Thickness(0, 0, 6, 4) };
            rb.SetResourceReference(StyleProperty, "Seg");
            var v = value;
            rb.Checked += (_, _) => onChange(v);
            panel.Children.Add(rb);
        }
        return panel;
    }
}
