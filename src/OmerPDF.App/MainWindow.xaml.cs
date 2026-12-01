using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using OmerPDF.App.Services;
using OmerPDF.App.ViewModels;
using OmerPDF.App.Views;
using OmerPDF.Core;
using OmerPDF.Rendering;

namespace OmerPDF.App;

/// <summary>
/// Main window: custom title bar with browser-style tabs. Each tab keeps its own live view (hidden when not
/// selected) so switching tabs is instant and keeps scroll position, zoom and selection.
/// </summary>
public partial class MainWindow : Window
{
    public static MainWindow? Instance { get; private set; }
    public ObservableCollection<TabViewModel> Tabs { get; } = new();
    private readonly Dictionary<TabViewModel, FrameworkElement> _views = new();
    private TabViewModel? _selected;
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(2.2) };

    public MainWindow()
    {
        Instance = this;
        InitializeComponent();
        FlowDirection = Loc.FlowDirection;
        TabStrip.ItemsSource = Tabs;
        var s = AppSettings.Current;
        Width = s.WindowWidth; Height = s.WindowHeight;
        if (s.WindowMaximized) WindowState = WindowState.Maximized;
        StateChanged += (_, _) => UpdateMaximizeState();
        Loaded += (_, _) => UpdateMaximizeState();
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); Toast.Visibility = Visibility.Collapsed; };
        ThemeManager.ThemeChanged += (_, _) => ThemeButton.Content = ThemeManager.Theme == AppTheme.Dark ? "" : "";
        ThemeButton.Content = ThemeManager.Theme == AppTheme.Dark ? "" : "";

        Drop += OnDrop;
#if DEBUG
        PreviewMouseDown += (_, e) => Log.Info($"[window] down src={e.OriginalSource?.GetType().Name} captured={Mouse.Captured?.GetType().Name} pos={e.GetPosition(this)}");
#endif
        PreviewKeyDown += OnPreviewKeyDown;
        Closing += OnClosing;

        AddTab(new HomeTabViewModel());
    }

    // ================================================================ tabs

    private void AddTab(TabViewModel tab, int index = -1)
    {
        FrameworkElement view = tab switch
        {
            HomeTabViewModel => new HomeView(),
            DocumentTabViewModel d => new DocumentView(d),
            _ => throw new InvalidOperationException(),
        };
        view.Visibility = Visibility.Collapsed;
        _views[tab] = view;
        TabHost.Children.Add(view);
        if (index < 0 || index > Tabs.Count) Tabs.Add(tab); else Tabs.Insert(index, tab);
        Select(tab);
    }

    public void Select(TabViewModel tab)
    {
        if (_selected != null) { _selected.IsSelected = false; _views[_selected].Visibility = Visibility.Collapsed; }
        _selected = tab;
        tab.IsSelected = true;
        var view = _views[tab];
        view.Visibility = Visibility.Visible;
        if (view is HomeView hv) hv.Refresh();
        Title = tab.IsHome ? "Omer PDF" : $"{tab.Title} - Omer PDF";
        Dispatcher.BeginInvoke(() => view.Focus(), DispatcherPriority.Input);
        // bring the selected tab into view in the strip
        Dispatcher.BeginInvoke(() =>
        {
            if (TabStrip.ItemContainerGenerator.ContainerFromItem(tab) is FrameworkElement c) c.BringIntoView();
        }, DispatcherPriority.Loaded);
    }

    public DocumentView? ActiveDocument => _selected is DocumentTabViewModel d ? _views[d] as DocumentView : null;

    /// <summary>Closes a tab, asking to save unsaved changes. Returns false if the user cancelled.</summary>
    public bool CloseTab(TabViewModel tab)
    {
        if (tab is DocumentTabViewModel d && _views[d] is DocumentView dv && !dv.ConfirmClose()) return false;
        Log.Info($"CloseTab {tab.Title}");
        int idx = Tabs.IndexOf(tab);
        bool wasSelected = _selected == tab;
        if (wasSelected) { tab.IsSelected = false; _selected = null; }
        Tabs.Remove(tab);
        var view = _views[tab];
        TabHost.Children.Remove(view);
        _views.Remove(tab);
        if (view is DocumentView docView) docView.Dispose();
        if (Tabs.Count == 0) AddTab(new HomeTabViewModel());
        else if (wasSelected) Select(Tabs[Math.Clamp(idx - 1, 0, Tabs.Count - 1)]);
        return true;
    }

    private void NewTab_Click(object sender, RoutedEventArgs e) => ShowHome();

    public void ShowHome()
    {
        var home = Tabs.OfType<HomeTabViewModel>().FirstOrDefault();
        if (home != null) Select(home); else AddTab(new HomeTabViewModel());
    }

    private void CloseTab_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is TabViewModel t) CloseTab(t);
        e.Handled = true;
    }

    // drag-to-reorder + middle click close
    private Point _tabDragStart;
    private TabViewModel? _dragTab;

    private void Tab_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not TabViewModel t) return;
        Select(t);
        _dragTab = t;
        _tabDragStart = e.GetPosition(TabStrip);
        ((UIElement)sender).CaptureMouse();
    }

    private void Tab_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragTab == null || e.LeftButton != MouseButtonState.Pressed) return;
        var p = e.GetPosition(TabStrip);
        if (Math.Abs(p.X - _tabDragStart.X) < 8) return;
        // find the tab under the pointer and move the dragged tab there
        var hit = TabStrip.InputHitTest(new Point(p.X, 20)) as DependencyObject;
        while (hit != null && !(hit is FrameworkElement fe && fe.Tag is TabViewModel)) hit = System.Windows.Media.VisualTreeHelper.GetParent(hit);
        if (hit is FrameworkElement target && target.Tag is TabViewModel over && over != _dragTab)
        {
            int from = Tabs.IndexOf(_dragTab), to = Tabs.IndexOf(over);
            Tabs.Move(from, to);
            _tabDragStart = p;
        }
    }

    private void Tab_MouseUp(object sender, MouseButtonEventArgs e)
    {
        ((UIElement)sender).ReleaseMouseCapture();
        _dragTab = null;
        if (e.ChangedButton == MouseButton.Middle && (sender as FrameworkElement)?.Tag is TabViewModel t)
        {
            CloseTab(t);
            e.Handled = true;
        }
    }

    // ================================================================ opening files

    public void OpenFileDialog()
    {
        var dlg = new OpenFileDialog { Filter = Loc.T("Dlg_PdfFilter"), Multiselect = true };
        if (dlg.ShowDialog(this) == true) foreach (var f in dlg.FileNames) OpenFile(f);
    }

    /// <summary>Opens a PDF in a new tab (or focuses it if already open). Prompts for a password when needed.</summary>
    public void OpenFile(string path, string? knownPassword = null)
    {
        try
        {
            path = Path.GetFullPath(path);
            var existing = Tabs.OfType<DocumentTabViewModel>().FirstOrDefault(t => string.Equals(t.Session.FilePath, path, StringComparison.OrdinalIgnoreCase));
            if (existing != null) { Select(existing); return; }
            if (!File.Exists(path))
            {
                Dialogs.Error(this, Loc.T("Dlg_OpenFailed", Path.GetFileName(path), Loc.T("Home_Missing")));
                RecentFiles.Current.Remove(path); RecentFiles.Current.Save();
                return;
            }
            DocumentSession? session = null;
            string? password = knownPassword;
            bool wrong = false;
            while (session == null)
            {
                try { session = DocumentSession.Open(path, password); }
                catch (PdfPasswordException ex)
                {
                    wrong = ex.WrongPassword || wrong;
                    password = PasswordDialog.Ask(this, Path.GetFileName(path), wrong && password != null);
                    if (password == null) return; // cancelled
                    wrong = true;
                }
            }
            var tab = new DocumentTabViewModel(session);
            // replace an empty Home tab the user is looking at, like a browser
            int index = -1;
            if (_selected is HomeTabViewModel home && Tabs.Count == 1) { index = 0; }
            AddTab(tab, index < 0 ? -1 : Tabs.Count);
            if (index == 0) { var h = Tabs.OfType<HomeTabViewModel>().First(); Tabs.Remove(h); TabHost.Children.Remove(_views[h]); _views.Remove(h); }
        }
        catch (Exception ex)
        {
            Log.Error("Open " + path, ex);
            Dialogs.Error(this, Loc.T("Dlg_OpenFailed", Path.GetFileName(path), Loc.Error(ex)));
        }
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
            foreach (var f in files.Where(f => f.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))) OpenFile(f);
    }

    public void BringToFront()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true; Topmost = false;
        Focus();
    }

    // ================================================================ global keys

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        if (ctrl && e.Key == Key.O) { OpenFileDialog(); e.Handled = true; }
        else if (ctrl && e.Key == Key.T) { ShowHome(); e.Handled = true; }
        else if (ctrl && (e.Key == Key.W || e.Key == Key.F4) && _selected != null) { CloseTab(_selected); e.Handled = true; }
        else if (ctrl && e.Key == Key.Tab && Tabs.Count > 1)
        {
            int i = Tabs.IndexOf(_selected!);
            Select(Tabs[(i + (shift ? -1 : 1) + Tabs.Count) % Tabs.Count]);
            e.Handled = true;
        }
    }

    // ================================================================ title bar buttons

    private void Language_Click(object sender, RoutedEventArgs e)
    {
        var s = AppSettings.Current;
        s.Language = s.Language == AppLanguage.Arabic ? AppLanguage.English : AppLanguage.Arabic;
        s.Save();
        Loc.Apply(s.Language);
    }

    private void Theme_Click(object sender, RoutedEventArgs e)
    {
        var s = AppSettings.Current;
        s.Theme = s.Theme == AppTheme.Dark ? AppTheme.Light : AppTheme.Dark;
        s.Save();
        ThemeManager.Apply(s.Theme);
    }

    private void Settings_Click(object sender, RoutedEventArgs e) => new SettingsWindow { Owner = this }.ShowDialog();

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void UpdateMaximizeState()
    {
        // a maximised chrome-less window overhangs the screen by the resize border; compensate
        RootGrid.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
        MaxButton.Content = WindowState == WindowState.Maximized ? "" : "";
    }

    /// <summary>Full screen / presentation: hide the title bar and fill the monitor.</summary>
    private WindowState _beforeFullScreen;
    public bool IsFullScreen { get; private set; }
    public void SetFullScreen(bool on)
    {
        if (on == IsFullScreen) return;
        IsFullScreen = on;
        if (on)
        {
            _beforeFullScreen = WindowState;
            TitleBar.Visibility = Visibility.Collapsed;
            RootGrid.RowDefinitions[0].Height = new GridLength(0);
            WindowState = WindowState.Normal; // required for the switch to take the whole screen
            WindowState = WindowState.Maximized;
            RootGrid.Margin = new Thickness(0);
            Topmost = true;
        }
        else
        {
            Topmost = false;
            TitleBar.Visibility = Visibility.Visible;
            RootGrid.RowDefinitions[0].Height = new GridLength(40);
            WindowState = _beforeFullScreen;
            UpdateMaximizeState();
        }
    }

    public void ShowToast(string text)
    {
        ToastText.Text = text;
        Toast.Visibility = Visibility.Visible;
        _toastTimer.Stop(); _toastTimer.Start();
    }

    // ================================================================ closing

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        Log.Info("Window closing");
        foreach (var tab in Tabs.OfType<DocumentTabViewModel>().ToList())
        {
            Select(tab);
            if (_views[tab] is DocumentView dv && !dv.ConfirmClose()) { e.Cancel = true; return; }
        }
        foreach (var v in _views.Values.OfType<DocumentView>()) v.SaveReadingPosition();
        var s = AppSettings.Current;
        s.WindowMaximized = WindowState == WindowState.Maximized;
        if (WindowState == WindowState.Normal) { s.WindowWidth = Width; s.WindowHeight = Height; }
        s.Save();
        RecentFiles.Current.Save();
    }
}
