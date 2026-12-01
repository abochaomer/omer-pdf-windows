using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using OmerPDF.App.Controls;
using OmerPDF.App.Services;
using OmerPDF.App.ViewModels;
using OmerPDF.Core;
using OmerPDF.Rendering;

namespace OmerPDF.App.Views;

/// <summary>
/// The reader for one document tab: toolbar, sidebar (page thumbnails, bookmarks, annotations),
/// the virtualised viewer, search, full screen and status bar. Annotation tools live in
/// DocumentView.Annotations.cs and printing in PrintService.
/// </summary>
public partial class DocumentView : UserControl, IDisposable
{
    public DocumentTabViewModel Tab { get; }
    public DocumentSession Session => Tab.Session;
    private readonly ObservableCollection<ThumbItem> _thumbs = new();
    private readonly RecentFileEntry _recent;
    private bool _syncingThumbs;

    public DocumentView(DocumentTabViewModel tab)
    {
        Tab = tab;
        InitializeComponent();
        ThumbList.ItemsSource = _thumbs;
        ThumbList.PreviewMouseRightButtonUp += (_, e) =>
        {
            if ((e.OriginalSource as FrameworkElement)?.DataContext is ThumbItem t && !ThumbList.SelectedItems.Contains(t))
                ThumbList.SelectedItem = t;
            var menu = BuildThumbMenu();
            menu.PlacementTarget = ThumbList;
            menu.IsOpen = true;
            e.Handled = true;
        };

        var settings = AppSettings.Current;
        SidebarToggle.IsChecked = settings.SidebarOpen;
        SidebarColumn.Width = new GridLength(settings.SidebarOpen ? settings.SidebarWidth : 0);
        SidebarSplitter.Visibility = settings.SidebarOpen ? Visibility.Visible : Visibility.Collapsed;

        Viewer.CurrentPageChanged += (_, _) => OnPageChanged();
        Viewer.ZoomChanged += (_, _) => UpdateZoomUi();
        Viewer.PageContextMenu += (_, a) => ShowPageContextMenu(a.Page, a.Local);
        Viewer.SelectionChanged += (_, _) => UpdateStatus();

        Session.DocumentReplaced += (_, _) => OnDocumentReplaced();
        Session.Changed += (_, _) => { UpdateStatus(); UpdateUndoUi(); };
        Session.AnnotationsChanged += (_, _) => { UpdateUndoUi(); OnAnnotationsChanged(); };
        Session.BookmarksChanged += (_, _) => { UpdateUndoUi(); RefreshBookmarks(); };

        // restore last position
        _recent = RecentFiles.Current.Touch(Session.FilePath);
        _recent.PageCount = Session.Pdf.PageCount;
        RecentFiles.Current.Save();
        Viewer.SetReadingMode(settings.DefaultReadingMode);
        Viewer.SetLayout(settings.DefaultLayout);

        Loaded += OnFirstLoaded;
        PreviewKeyDown += OnPreviewKeyDown;
        Loc.LanguageChanged += OnLanguageChanged;
        InitAnnotations();
        UpdateModeIcon();
    }

    private bool _loadedOnce;
    private void OnFirstLoaded(object sender, RoutedEventArgs e)
    {
        if (_loadedOnce) return;
        _loadedOnce = true;
        var settings = AppSettings.Current;
        int page = 0; double frac = 0;
        if (settings.RememberLastPosition && _recent.PageCount == Session.Pdf.PageCount)
        {
            page = Math.Clamp(_recent.LastPage, 0, Session.Pdf.PageCount - 1);
            frac = _recent.ScrollFraction;
        }
        Viewer.SetDocument(Session.Pdf);
        if (settings.RememberLastPosition && _recent.LastOpened != default && _recent.Zoom > 0 && _recent.ZoomMode == ZoomMode.Custom)
            Viewer.SetZoom(_recent.Zoom);
        else Viewer.SetZoomMode(settings.RememberLastPosition && _recent.ZoomMode != ZoomMode.Custom ? _recent.ZoomMode : settings.DefaultZoomMode);
        Dispatcher.BeginInvoke(() => { if (page > 0 || frac > 0) Viewer.RestorePosition(page, frac); OnPageChanged(); }, DispatcherPriority.Loaded);
        BuildThumbnails();
        LoadOutline();
        RefreshBookmarks();
        DetectBookDirection();
        UpdateStatus();
        UpdateUndoUi();
        UpdateZoomUi();
        SaveThumbnailForRecent();
        if (Session.RestoredAnnotations) MainWindow.Instance?.ShowToast(Loc.T("Status_Restored"));
        Viewer.Focus();
    }

    private void OnLanguageChanged(object? s, EventArgs e)
    {
        UpdateStatus();
        UpdateZoomUi();
        OnPageChanged();
        foreach (var t in _thumbs) t.RefreshLabel();
        OnAnnotationsChanged();
    }

    // ================================================================ document replaced (page edits / undo / save)

    private void OnDocumentReplaced()
    {
        int page = Math.Min(Viewer.CurrentPage, Session.Pdf.PageCount - 1);
        double frac = Viewer.CurrentPageOffsetFraction;
        var zoomMode = Viewer.ZoomMode; var zoom = Viewer.Zoom;
        Viewer.SetDocument(Session.Pdf);
        if (zoomMode == ZoomMode.Custom) Viewer.SetZoom(zoom); else Viewer.SetZoomMode(zoomMode);
        Viewer.RestorePosition(page, frac);
        BuildThumbnails();
        LoadOutline();
        RedrawAnnotations();
        if (SearchBar.Visibility == Visibility.Visible) StartSearch();
        UpdateStatus();
    }

    // ================================================================ page navigation / status

    private void OnPageChanged()
    {
        int n = Session.Pdf.PageCount;
        if (!PageBox.IsKeyboardFocused) PageBox.Text = (Viewer.CurrentPage + 1).ToString();
        PageCountText.Text = Loc.T("Tb_Of", n);
        PageCountText.FlowDirection = Loc.FlowDirection;
        FsPageText.Text = $"{Viewer.CurrentPage + 1} / {n}";
        UpdateStatus();
        if (!_syncingThumbs && Viewer.CurrentPage < _thumbs.Count)
        {
            _syncingThumbs = true;
            if (ThumbList.SelectedItems.Count <= 1) ThumbList.SelectedIndex = Viewer.CurrentPage;
            ThumbList.ScrollIntoView(_thumbs[Viewer.CurrentPage]);
            _syncingThumbs = false;
        }
    }

    private void UpdateStatus()
    {
        var pdf = Session.Pdf;
        var parts = new List<string> { Loc.T("Status_Pages", pdf.PageCount), FormatSize(Session.FileSize) };
        var (w, h) = pdf.GetPageSize(Viewer.CurrentPage);
        parts.Add($"{w * 25.4 / 72:0} × {h * 25.4 / 72:0} mm");
        if (pdf.IsEncrypted) parts.Add(Loc.T("Status_Encrypted"));
        if (Session.IsModified) parts.Add(Loc.T("Status_Modified"));
        StatusLeft.Children.Clear();
        for (int i = 0; i < parts.Count; i++)
        {
            var t = new TextBlock { Text = (i > 0 ? "•   " : "") + parts[i], FontSize = 11.5, Margin = new Thickness(0, 0, 12, 0) };
            t.SetResourceReference(TextBlock.ForegroundProperty, "TextDimBrush");
            StatusLeft.Children.Add(t);
        }
        StatusRight.Text = Session.FilePath;
    }

    public static string FormatSize(long bytes) =>
        bytes >= 1024 * 1024 ? $"{bytes / 1024.0 / 1024.0:0.0} MB" : $"{Math.Max(1, bytes / 1024)} KB";

    private void UpdateZoomUi()
    {
        ZoomBtn.Content = $"{Viewer.Zoom * 100:0}%";
        FitWidthBtn.IsChecked = Viewer.ZoomMode == ZoomMode.FitWidth;
        FitPageBtn.IsChecked = Viewer.ZoomMode == ZoomMode.FitPage;
        foreach (var t in _thumbs) { }
    }

    private void UpdateUndoUi()
    {
        UndoBtn.IsEnabled = Session.CanUndo;
        RedoBtn.IsEnabled = Session.CanRedo;
        Tab.RaiseTitle();
    }

    private void PrevPage_Click(object sender, RoutedEventArgs e) => Viewer.PreviousPage();
    private void NextPage_Click(object sender, RoutedEventArgs e) => Viewer.NextPage();
    private void PageBox_GotFocus(object sender, KeyboardFocusChangedEventArgs e) => PageBox.SelectAll();

    private void PageBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        var text = new string(PageBox.Text.Select(c => c is >= '٠' and <= '٩' ? (char)('0' + c - '٠') : c).ToArray());
        if (int.TryParse(text, out var p)) Viewer.GoToPage(p - 1);
        PageBox.Text = (Viewer.CurrentPage + 1).ToString();
        Viewer.Focus();
        e.Handled = true;
    }

    // ================================================================ zoom / layout / modes

    private void ZoomIn_Click(object sender, RoutedEventArgs e) => Viewer.ZoomIn();
    private void ZoomOut_Click(object sender, RoutedEventArgs e) => Viewer.ZoomOut();
    private void FitWidth_Click(object sender, RoutedEventArgs e) { Viewer.SetZoomMode(ZoomMode.FitWidth); UpdateZoomUi(); }
    private void FitPage_Click(object sender, RoutedEventArgs e) { Viewer.SetZoomMode(ZoomMode.FitPage); UpdateZoomUi(); }

    private void ZoomMenu_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = ZoomBtn, Placement = PlacementMode.Bottom };
        foreach (var z in new[] { 0.25, 0.5, 0.75, 1, 1.25, 1.5, 2, 3, 4 })
        {
            var item = new MenuItem { Header = $"{z * 100:0}%", IsChecked = Math.Abs(Viewer.Zoom - z) < 0.005 && Viewer.ZoomMode == ZoomMode.Custom };
            item.Click += (_, _) => Viewer.SetZoom(z);
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var fw = new MenuItem { Header = Loc.T("Zoom_FitWidth"), IsChecked = Viewer.ZoomMode == ZoomMode.FitWidth };
        fw.Click += (_, _) => FitWidth_Click(sender, e);
        var fp = new MenuItem { Header = Loc.T("Zoom_FitPage"), IsChecked = Viewer.ZoomMode == ZoomMode.FitPage };
        fp.Click += (_, _) => FitPage_Click(sender, e);
        menu.Items.Add(fw); menu.Items.Add(fp);
        menu.IsOpen = true;
    }

    private void Layout_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = LayoutBtn, Placement = PlacementMode.Bottom };
        foreach (var (mode, key, icon) in new[] { (PageLayoutMode.Continuous, "Layout_Continuous", ""), (PageLayoutMode.SinglePage, "Layout_Single", ""), (PageLayoutMode.TwoPageSpread, "Layout_Spread", "") })
        {
            var item = new MenuItem { Header = Loc.T(key), IsChecked = Viewer.Layout == mode };
            var m = mode;
            item.Click += (_, _) => { Viewer.SetLayout(m); RedrawAnnotations(); };
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var rtl = new MenuItem { Header = Loc.T("Layout_BookRtl"), IsChecked = Viewer.BookRightToLeft };
        rtl.Click += (_, _) => { Viewer.SetBookRightToLeft(!Viewer.BookRightToLeft); if (Viewer.Layout != PageLayoutMode.TwoPageSpread) Viewer.SetLayout(PageLayoutMode.TwoPageSpread); RedrawAnnotations(); };
        menu.Items.Add(rtl);
        menu.IsOpen = true;
    }

    private void Mode_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = ModeBtn, Placement = PlacementMode.Bottom };
        foreach (var (mode, key) in new[] { (ReadingMode.Normal, "Mode_Normal"), (ReadingMode.SmartDark, "Mode_Dark"), (ReadingMode.Sepia, "Mode_Sepia") })
        {
            var item = new MenuItem { Header = Loc.T(key), IsChecked = Viewer.ReadingMode == mode };
            var m = mode;
            item.Click += (_, _) => { Viewer.SetReadingMode(m); UpdateModeIcon(); };
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void UpdateModeIcon() => ModeBtn.Content = Viewer.ReadingMode switch
    {
        ReadingMode.SmartDark => "",
        ReadingMode.Sepia => "",
        _ => "",
    };

    private void Rotate_Click(object sender, RoutedEventArgs e) { Viewer.RotateView(1); RedrawAnnotations(); }

    // ================================================================ sidebar

    private void SidebarToggle_Click(object sender, RoutedEventArgs e) => SetSidebar(SidebarToggle.IsChecked == true);

    private void SetSidebar(bool open)
    {
        var s = AppSettings.Current;
        if (!open && SidebarColumn.ActualWidth > 40) s.SidebarWidth = SidebarColumn.ActualWidth;
        SidebarColumn.Width = new GridLength(open ? Math.Max(160, s.SidebarWidth) : 0);
        SidebarSplitter.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        SidebarToggle.IsChecked = open;
        s.SidebarOpen = open;
        s.Save();
    }

    private void Splitter_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        AppSettings.Current.SidebarWidth = SidebarColumn.ActualWidth;
        AppSettings.Current.Save();
        foreach (var t in _thumbs) t.SetWidth(ThumbWidth);
    }

    private void SidebarTab_Checked(object sender, RoutedEventArgs e)
    {
        if (ThumbList == null) return;
        bool thumbs = TabThumbs.IsChecked == true, outline = TabOutline.IsChecked == true, annots = TabAnnots.IsChecked == true;
        ThumbList.Visibility = thumbs ? Visibility.Visible : Visibility.Collapsed;
        OutlinePanel.Visibility = outline ? Visibility.Visible : Visibility.Collapsed;
        OutlineTree.Visibility = OutlineTree.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        NoOutlineText.Visibility = OutlineTree.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        AnnotList.Visibility = annots && AnnotList.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        NoAnnotsText.Visibility = annots && AnnotList.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SidebarTitle.SetResourceReference(TextBlock.TextProperty, thumbs ? "Side_Thumbs" : outline ? "Side_Outline" : "Side_Annots");
    }

    // ---- thumbnails

    private double ThumbWidth => Math.Clamp((SidebarColumn.ActualWidth > 0 ? SidebarColumn.ActualWidth : AppSettings.Current.SidebarWidth) - 70, 80, 400);

    private void BuildThumbnails()
    {
        _thumbs.Clear();
        var pdf = Session.Pdf;
        for (int i = 0; i < pdf.PageCount; i++) _thumbs.Add(new ThumbItem(pdf, i, ThumbWidth, this));
        SidebarTab_Checked(this, new RoutedEventArgs());
    }

    private void ThumbList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingThumbs || ThumbList.SelectedItems.Count != 1) return;
        if (ThumbList.SelectedItem is ThumbItem t && t.Index != Viewer.CurrentPage)
        {
            _syncingThumbs = true;
            Viewer.GoToPage(t.Index);
            _syncingThumbs = false;
        }
    }

    private List<int> SelectedPages() =>
        ThumbList.SelectedItems.Cast<ThumbItem>().Select(t => t.Index).OrderBy(i => i).DefaultIfEmpty(Viewer.CurrentPage).Distinct().ToList();

    private void ThumbList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete) { DeleteSelectedPages(); e.Handled = true; }
    }

    private Point _thumbDragStart;
    private ThumbItem? _thumbDragItem;

    private void Thumb_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        _thumbDragStart = e.GetPosition(ThumbList);
        _thumbDragItem = (e.OriginalSource as FrameworkElement)?.DataContext as ThumbItem;
    }

    private void Thumb_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_thumbDragItem == null || e.LeftButton != MouseButtonState.Pressed) return;
        var p = e.GetPosition(ThumbList);
        if (Math.Abs(p.Y - _thumbDragStart.Y) < 12 && Math.Abs(p.X - _thumbDragStart.X) < 12) return;
        var item = _thumbDragItem;
        _thumbDragItem = null;
        DragDrop.DoDragDrop(ThumbList, new DataObject("OmerPdfPage", item.Index), DragDropEffects.Move);
    }

    private void Thumb_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent("OmerPdfPage") ? DragDropEffects.Move : DragDropEffects.None;
        // auto-scroll while dragging
        var sv = FindChild<ScrollViewer>(ThumbList);
        var p = e.GetPosition(ThumbList);
        if (sv != null) { if (p.Y < 30) sv.ScrollToVerticalOffset(sv.VerticalOffset - 12); else if (p.Y > ThumbList.ActualHeight - 30) sv.ScrollToVerticalOffset(sv.VerticalOffset + 12); }
        e.Handled = true;
    }

    private void Thumb_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData("OmerPdfPage") is not int from) return;
        var target = (e.OriginalSource as FrameworkElement)?.DataContext as ThumbItem;
        int to = target?.Index ?? _thumbs.Count - 1;
        if (target != null)
        {
            // drop on the lower half of a thumbnail = after it
            var container = ThumbList.ItemContainerGenerator.ContainerFromItem(target) as FrameworkElement;
            if (container != null && e.GetPosition(container).Y > container.ActualHeight / 2) to++;
            if (to > from) to--;
        }
        if (to == from) return;
        RunPageEdit(() => Session.MovePage(from, to));
        Viewer.GoToPage(to);
    }

    private void RunPageEdit(Action action)
    {
        try { Mouse.OverrideCursor = Cursors.Wait; action(); }
        catch (Exception ex) { Log.Error("Page edit", ex); Dialogs.Error(Window.GetWindow(this), Loc.Error(ex)); }
        finally { Mouse.OverrideCursor = null; }
    }

    public void RotateSelectedPages(int degrees) => RunPageEdit(() => Session.RotatePages(SelectedPages(), degrees));
    public void DeleteSelectedPages()
    {
        var pages = SelectedPages();
        if (pages.Count >= Session.Pdf.PageCount) return;
        RunPageEdit(() => Session.DeletePages(pages));
    }
    public void DuplicateSelectedPages() => RunPageEdit(() => Session.DuplicatePages(SelectedPages()));

    public void ExtractSelectedPages()
    {
        var pages = SelectedPages();
        var dlg = new SaveFileDialog { Filter = Loc.T("Dlg_PdfFilter"), FileName = Path.GetFileNameWithoutExtension(Session.FilePath) + $"-p{pages[0] + 1}.pdf" };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        RunPageEdit(() =>
        {
            var output = Editing.PdfEditor.ExtractPages(Session.BuildOutput(), Session.Password, pages);
            File.WriteAllBytes(dlg.FileName, output);
            MainWindow.Instance?.ShowToast(Loc.T("Status_Saved"));
        });
    }

    internal ContextMenu BuildThumbMenu()
    {
        var m = new ContextMenu();
        void Add(string key, string icon, Action a)
        {
            var it = new MenuItem { Header = Loc.T(key), Icon = new TextBlock { Text = icon, FontFamily = (FontFamily)FindResource("IconFont") } };
            it.Click += (_, _) => a();
            m.Items.Add(it);
        }
        Add("Thumb_RotateCW", "", () => RotateSelectedPages(90));
        Add("Thumb_RotateCCW", "", () => RotateSelectedPages(-90));
        Add("Thumb_Duplicate", "", DuplicateSelectedPages);
        Add("Thumb_Extract", "", ExtractSelectedPages);
        m.Items.Add(new Separator());
        Add("Thumb_Delete", "", DeleteSelectedPages);
        return m;
    }

    private static T? FindChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var c = VisualTreeHelper.GetChild(parent, i);
            if (c is T t) return t;
            var r = FindChild<T>(c);
            if (r != null) return r;
        }
        return null;
    }

    // ---- outline

    private void LoadOutline()
    {
        try { OutlineTree.ItemsSource = Session.Pdf.GetOutline(); }
        catch (Exception ex) { Log.Error("Outline", ex); OutlineTree.ItemsSource = null; }
        SidebarTab_Checked(this, new RoutedEventArgs());
    }

    private void OutlineTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is OutlineItem item && item.PageIndex >= 0) Viewer.GoToPage(item.PageIndex);
    }

    // ================================================================ context menu on page

    private void ShowPageContextMenu(PageView page, Point local)
    {
        var m = new ContextMenu();
        bool sel = Viewer.HasSelection;
        void Add(string key, string icon, bool enabled, Action a, string? gesture = null)
        {
            var it = new MenuItem { Header = Loc.T(key), IsEnabled = enabled, InputGestureText = gesture ?? "",
                                    Icon = new TextBlock { Text = icon, FontFamily = (FontFamily)FindResource("IconFont") } };
            it.Click += (_, _) => a();
            m.Items.Add(it);
        }
        Add("Ctx_Copy", "", sel, CopySelection, "Ctrl+C");
        Add("Ctx_SearchWeb", "", sel, () =>
        {
            var q = Uri.EscapeDataString(Viewer.GetSelectedText().Replace('\n', ' '));
            Process.Start(new ProcessStartInfo($"https://www.google.com/search?q={q}") { UseShellExecute = true });
        });
        AddAnnotationContextItems(m, page, local, sel);
        m.Items.Add(new Separator());
        Add("Ctx_SelectAll", "", true, () => Viewer.SelectAllOnPage(page.PageIndex), "Ctrl+A");
        m.IsOpen = true;
    }

    private void CopySelection()
    {
        Viewer.CopySelection();
        MainWindow.Instance?.ShowToast(Loc.T("Status_Copied"));
    }

    // ================================================================ search

    private CancellationTokenSource? _searchCts;
    private readonly List<TextMatch> _matches = new();
    private int _matchIndex = -1;
    private readonly DispatcherTimer _searchDebounce = new() { Interval = TimeSpan.FromMilliseconds(220) };

    private void SearchToggle_Click(object sender, RoutedEventArgs e) => ShowSearch(SearchToggle.IsChecked == true);

    public void ShowSearch(bool show)
    {
        SearchBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        SearchToggle.IsChecked = show;
        if (show)
        {
            if (Viewer.HasSelection && Viewer.GetSelectedText() is { Length: > 0 and < 80 } s && !s.Contains('\n')) SearchBox.Text = s;
            Dispatcher.BeginInvoke(() => { SearchBox.Focus(); SearchBox.SelectAll(); }, DispatcherPriority.Input);
        }
        else
        {
            _searchCts?.Cancel();
            Viewer.SetSearchMatches(null, null);
            Viewer.Focus();
        }
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _searchDebounce.Stop();
        _searchDebounce.Tick -= DebounceTick;
        _searchDebounce.Tick += DebounceTick;
        _searchDebounce.Start();
    }

    private void DebounceTick(object? s, EventArgs e) { _searchDebounce.Stop(); StartSearch(); }

    private void MatchCase_Click(object sender, RoutedEventArgs e) => StartSearch();

    /// <summary>Searches all pages in the background, starting at the current page; results stream in.</summary>
    private async void StartSearch()
    {
        _searchCts?.Cancel();
        var cts = _searchCts = new CancellationTokenSource();
        _matches.Clear(); _matchIndex = -1;
        var query = SearchBox.Text;
        bool matchCase = MatchCaseToggle.IsChecked == true;
        Viewer.SetSearchMatches(null, null);
        if (query.Trim().Length == 0) { SearchCount.Text = ""; return; }
        SearchCount.Text = Loc.T("Search_Searching");
        var pdf = Session.Pdf;
        int start = Viewer.CurrentPage, n = pdf.PageCount;
        bool jumped = false;
        try
        {
            for (int chunk = 0; chunk < n; chunk += 8)
            {
                var found = await Task.Run(() =>
                {
                    var list = new List<TextMatch>();
                    for (int k = chunk; k < Math.Min(n, chunk + 8); k++)
                    {
                        cts.Token.ThrowIfCancellationRequested();
                        list.AddRange(pdf.GetText(k).Find(query, matchCase));
                    }
                    return list;
                }, cts.Token);
                if (cts.IsCancellationRequested || pdf.IsDisposed) return;
                _matches.AddRange(found);
                _matches.Sort((a, b) => a.PageIndex != b.PageIndex ? a.PageIndex.CompareTo(b.PageIndex) : a.CharIndices[0].CompareTo(b.CharIndices[0]));
                if (!jumped && _matches.Count > 0)
                {
                    // first hit at/after the current page
                    var firstAfter = _matches.FindIndex(m => m.PageIndex >= start);
                    if (firstAfter >= 0 || chunk + 8 >= n) { _matchIndex = Math.Max(0, firstAfter); jumped = true; ShowMatch(); }
                }
                else if (_matchIndex >= 0) _matchIndex = _matches.IndexOf(Viewer.CurrentMatch!);
                Viewer.SetSearchMatches(_matches, _matchIndex >= 0 ? _matches[_matchIndex] : null);
                UpdateSearchCount(done: chunk + 8 >= n);
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
    }

    private void UpdateSearchCount(bool done)
    {
        if (_matches.Count == 0) { SearchCount.Text = done ? Loc.T("Search_NoResults") : Loc.T("Search_Searching"); return; }
        SearchCount.Text = Loc.T("Search_Count", _matchIndex + 1, _matches.Count);
    }

    private void ShowMatch()
    {
        if (_matchIndex < 0 || _matchIndex >= _matches.Count) return;
        var m = _matches[_matchIndex];
        Viewer.SetSearchMatches(_matches, m);
        if (m.Rects.Count > 0) Viewer.ScrollIntoView(m.PageIndex, m.Rects[0]);
        UpdateSearchCount(true);
    }

    private void SearchNext_Click(object sender, RoutedEventArgs e) => StepMatch(1);
    private void SearchPrev_Click(object sender, RoutedEventArgs e) => StepMatch(-1);
    private void StepMatch(int d)
    {
        if (_matches.Count == 0) return;
        _matchIndex = (_matchIndex + d + _matches.Count) % _matches.Count;
        ShowMatch();
    }

    private void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { StepMatch(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1); e.Handled = true; }
        else if (e.Key == Key.Escape) { ShowSearch(false); e.Handled = true; }
    }

    private void SearchClose_Click(object sender, RoutedEventArgs e) => ShowSearch(false);

    // ================================================================ keyboard

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control), shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        if (ctrl && e.Key == Key.F) { ShowSearch(true); e.Handled = true; }
        else if (ctrl && e.Key == Key.B && !(Keyboard.FocusedElement is TextBox)) { AddBookmark(); e.Handled = true; }
        else if (e.Key == Key.F3) { StepMatch(shift ? -1 : 1); e.Handled = true; }
        else if (ctrl && e.Key == Key.S) { if (shift) SaveAs(); else Save(); e.Handled = true; }
        else if (ctrl && e.Key == Key.P) { Print_Click(this, new RoutedEventArgs()); e.Handled = true; }
        else if (ctrl && e.Key == Key.Z && !(Keyboard.FocusedElement is TextBox)) { Undo_Click(this, new RoutedEventArgs()); e.Handled = true; }
        else if (ctrl && e.Key == Key.Y && !(Keyboard.FocusedElement is TextBox)) { Redo_Click(this, new RoutedEventArgs()); e.Handled = true; }
        else if (e.Key == Key.F11) { FullScreen_Click(this, new RoutedEventArgs()); e.Handled = true; }
        else if (e.Key == Key.Escape && MainWindow.Instance?.IsFullScreen == true) { SetFullScreen(false); e.Handled = true; }
        else if (ctrl && e.Key == Key.R) { Rotate_Click(this, new RoutedEventArgs()); e.Handled = true; }
        else if (HandleAnnotationKey(e)) e.Handled = true;
    }

    // ================================================================ file commands

    private void Open_Click(object sender, RoutedEventArgs e) => MainWindow.Instance?.OpenFileDialog();
    private void Save_Click(object sender, RoutedEventArgs e) => Save();
    private void SaveAs_Click(object sender, RoutedEventArgs e) => SaveAs();
    private void Undo_Click(object sender, RoutedEventArgs e) { if (Session.CanUndo) { CommitPendingEdits(); Session.Undo(); } }
    private void Redo_Click(object sender, RoutedEventArgs e) { if (Session.CanRedo) Session.Redo(); }
    private void Print_Click(object sender, RoutedEventArgs e) => PrintService.Print(Window.GetWindow(this), Session, Viewer.CurrentPage);

    public bool Save()
    {
        CommitPendingEdits();
        try
        {
            Mouse.OverrideCursor = Cursors.Wait;
            Session.Save();
            SaveReadingPosition();
            MainWindow.Instance?.ShowToast(Loc.T("Status_Saved"));
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Save", ex);
            Mouse.OverrideCursor = null;
            Dialogs.Error(Window.GetWindow(this), Loc.T("Dlg_SaveFailed", Loc.Error(ex)));
            return false;
        }
        finally { Mouse.OverrideCursor = null; }
    }

    public bool SaveAs()
    {
        CommitPendingEdits();
        var dlg = new SaveFileDialog { Filter = Loc.T("Dlg_PdfFilter"), FileName = Path.GetFileName(Session.FilePath), InitialDirectory = Path.GetDirectoryName(Session.FilePath) };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return false;
        try
        {
            Mouse.OverrideCursor = Cursors.Wait;
            Session.Save(dlg.FileName);
            RecentFiles.Current.Touch(dlg.FileName);
            SaveReadingPosition();
            MainWindow.Instance?.ShowToast(Loc.T("Status_Saved"));
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Save as", ex);
            Mouse.OverrideCursor = null;
            Dialogs.Error(Window.GetWindow(this), Loc.T("Dlg_SaveFailed", Loc.Error(ex)));
            return false;
        }
        finally { Mouse.OverrideCursor = null; }
    }

    /// <summary>Asks to save unsaved changes. Returns false if the user cancelled closing.</summary>
    public bool ConfirmClose()
    {
        CommitPendingEdits();
        if (!Session.IsModified) { SaveReadingPosition(); return true; }
        MainWindow.Instance?.Select(Tab);
        switch (Dialogs.AskSave(Window.GetWindow(this), Path.GetFileName(Session.FilePath)))
        {
            case DialogChoice.Yes: return Save();
            case DialogChoice.No: SaveReadingPosition(); return true;
            default: return false;
        }
    }

    public void SaveReadingPosition()
    {
        var e = RecentFiles.Current.Touch(Session.FilePath);
        e.LastPage = Viewer.CurrentPage;
        e.PageCount = Session.Pdf.PageCount;
        e.ScrollFraction = Viewer.CurrentPageOffsetFraction;
        e.Zoom = Viewer.Zoom;
        e.ZoomMode = Viewer.ZoomMode;
        RecentFiles.Current.Save();
    }

    /// <summary>Renders page 1 to a small PNG for the Home tab (once per file version).</summary>
    private void SaveThumbnailForRecent()
    {
        var pdf = Session.Pdf;
        var path = Session.FilePath;
        Task.Run(() =>
        {
            try
            {
                var (w, h) = pdf.GetPageSize(0);
                int tw = 300, th = (int)(300 * h / w);
                var buf = pdf.Render(0, tw, th);
                var bmp = BitmapSource.Create(tw, th, 96, 96, PixelFormats.Bgra32, null, buf, tw * 4);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(bmp));
                var file = Path.Combine(AppPaths.Thumbnails, $"{(uint)path.ToLowerInvariant().GetHashCode():X8}.png");
                using (var fs = File.Create(file)) enc.Save(fs);
                Dispatcher.BeginInvoke(() => { var e = RecentFiles.Current.Touch(path); e.ThumbnailPath = file; RecentFiles.Current.Save(); });
            }
            catch (Exception ex) { Log.Error("Thumbnail", ex); }
        });
    }

    // ================================================================ full screen / more

    private void FullScreen_Click(object sender, RoutedEventArgs e) => SetFullScreen(MainWindow.Instance?.IsFullScreen != true);

    private readonly DispatcherTimer _fsHideTimer = new() { Interval = TimeSpan.FromSeconds(2.2) };
    private bool _fsSidebarWasOpen;

    private void SetFullScreen(bool on)
    {
        var mw = MainWindow.Instance;
        if (mw == null) return;
        mw.SetFullScreen(on);
        Toolbar.Visibility = StatusBar.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        if (on) { _fsSidebarWasOpen = SidebarToggle.IsChecked == true; SidebarColumn.Width = new GridLength(0); SidebarSplitter.Visibility = Visibility.Collapsed; AnnotationBar.Visibility = Visibility.Collapsed; }
        else { if (_fsSidebarWasOpen) SetSidebar(true); if (AnnotateToggle.IsChecked == true) AnnotationBar.Visibility = Visibility.Visible; }
        FsControls.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        Viewer.SetZoomMode(on ? ZoomMode.FitPage : Viewer.ZoomMode == ZoomMode.FitPage ? ZoomMode.FitWidth : Viewer.ZoomMode);
        _fsHideTimer.Tick -= FsHide; _fsHideTimer.Tick += FsHide;
        ViewerArea.MouseMove -= FsMouseMove;
        if (on) { ViewerArea.MouseMove += FsMouseMove; _fsHideTimer.Start(); }
        else { _fsHideTimer.Stop(); ViewerArea.Cursor = null; }
        Viewer.Focus();
    }

    private void FsHide(object? s, EventArgs e) { _fsHideTimer.Stop(); FsControls.Visibility = Visibility.Collapsed; ViewerArea.Cursor = Cursors.None; }
    private void FsMouseMove(object s, MouseEventArgs e)
    {
        FsControls.Visibility = Visibility.Visible; ViewerArea.Cursor = null;
        _fsHideTimer.Stop(); _fsHideTimer.Start();
    }

    private void More_Click(object sender, RoutedEventArgs e)
    {
        var m = new ContextMenu { PlacementTarget = (UIElement)sender, Placement = PlacementMode.Bottom };
        void Add(string key, string icon, Action a)
        {
            var it = new MenuItem { Header = Loc.T(key), Icon = new TextBlock { Text = icon, FontFamily = (FontFamily)FindResource("IconFont") } };
            it.Click += (_, _) => a();
            m.Items.Add(it);
        }
        Add("Tb_Properties", "", ShowInfo);
        Add("Home_ShowInFolder", "", () => Process.Start("explorer.exe", $"/select,\"{Session.FilePath}\""));
        m.Items.Add(new Separator());
        Add("Tool_Organize", "", () => ToolWindows.Show(ToolKind.Organize, this));
        Add("Tool_Split", "", () => ToolWindows.Show(ToolKind.Split, this));
        Add("Tool_Merge", "", () => ToolWindows.Show(ToolKind.Merge, this));
        Add("Tool_Compress", "", () => ToolWindows.Show(ToolKind.Compress, this));
        Add("Tool_PdfToImages", "", () => ToolWindows.Show(ToolKind.PdfToImages, this));
        Add("Tool_Security", "", () => ToolWindows.Show(ToolKind.Security, this));
        m.IsOpen = true;
    }

    // ================================================================ tools menu

    private void Tools_Click(object sender, RoutedEventArgs e)
    {
        var m = new ContextMenu { PlacementTarget = ToolsBtn, Placement = PlacementMode.Bottom };
        foreach (var (kind, key, icon) in new[]
        {
            (ToolKind.Organize, "Tool_Organize", "\uF0E2"), (ToolKind.Merge, "Tool_Merge", "\uE8F1"), (ToolKind.Split, "Tool_Split", "\uE8C6"),
            (ToolKind.Compress, "Tool_Compress", "\uE73F"), (ToolKind.PdfToImages, "Tool_PdfToImages", "\uE91B"),
            (ToolKind.ImagesToPdf, "Tool_ImagesToPdf", "\uEB9F"), (ToolKind.Security, "Tool_Security", "\uE72E"),
        })
        {
            var k = kind;
            var it = new MenuItem { Header = Loc.T(key), Icon = new TextBlock { Text = icon, FontFamily = (FontFamily)FindResource("IconFont") } };
            it.Click += (_, _) => { CommitPendingEdits(); ToolWindows.Show(k, k == ToolKind.ImagesToPdf ? null : this); };
            m.Items.Add(it);
        }
        m.IsOpen = true;
    }

    // ================================================================ user bookmarks

    private void RefreshBookmarks()
    {
        BookmarkList.Items.Clear();
        foreach (var b in Session.Bookmarks)
        {
            var page = new TextBlock { Text = (b.Page + 1).ToString(), FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
            page.SetResourceReference(StyleProperty, "Text.Dim");
            var icon = new TextBlock { Text = "\uE8A4", FontSize = 12, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            icon.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
            icon.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
            var row = new DockPanel { Tag = b };
            DockPanel.SetDock(icon, Dock.Left); DockPanel.SetDock(page, Dock.Right);
            row.Children.Add(icon); row.Children.Add(page);
            row.Children.Add(new TextBlock { Text = b.Name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
            BookmarkList.Items.Add(row);
        }
        NoBookmarksText.Visibility = Session.Bookmarks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        BookmarkList.Visibility = Session.Bookmarks.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void AddBookmark_Click(object sender, RoutedEventArgs e) => AddBookmark();

    /// <summary>Bookmarks the current page (Ctrl+B) and opens the sidebar on the bookmarks list.</summary>
    public void AddBookmark()
    {
        int page = Viewer.CurrentPage;
        var name = InputDialog.Ask(Window.GetWindow(this), Loc.T("Bm_Add"), Loc.T("Bm_NamePrompt"), Loc.T("Bm_Default", page + 1));
        if (name == null) return;
        Session.AddBookmark(name, page);
        if (SidebarToggle.IsChecked != true) SetSidebar(true);
        TabOutline.IsChecked = true;
        MainWindow.Instance?.ShowToast(Loc.T("Bm_Added"));
    }

    private UserBookmark? BookmarkFrom(object? source) => (source as DependencyObject) switch
    {
        null => null,
        var d => FindAncestorTag(d),
    };

    private static UserBookmark? FindAncestorTag(DependencyObject d)
    {
        for (var cur = d; cur != null; cur = VisualTreeHelper.GetParent(cur))
            if (cur is FrameworkElement { Tag: UserBookmark b }) return b;
        return null;
    }

    private void BookmarkList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (BookmarkList.SelectedItem is FrameworkElement { Tag: UserBookmark b }) Viewer.GoToPage(b.Page);
    }

    private void BookmarkList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (BookmarkFrom(e.OriginalSource) is { } b) RenameBookmark(b);
    }

    private void BookmarkList_KeyDown(object sender, KeyEventArgs e)
    {
        if (BookmarkList.SelectedItem is not FrameworkElement { Tag: UserBookmark b }) return;
        if (e.Key == Key.Delete) { Session.RemoveBookmark(b.Id); e.Handled = true; }
        else if (e.Key == Key.F2) { RenameBookmark(b); e.Handled = true; }
    }

    private void BookmarkList_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (BookmarkFrom(e.OriginalSource) is not { } b) return;
        var m = new ContextMenu { PlacementTarget = BookmarkList };
        var rename = new MenuItem { Header = Loc.T("Bm_Rename"), InputGestureText = "F2" };
        rename.Click += (_, _) => RenameBookmark(b);
        var delete = new MenuItem { Header = Loc.T("Bm_Delete"), InputGestureText = "Del" };
        delete.Click += (_, _) => Session.RemoveBookmark(b.Id);
        m.Items.Add(rename); m.Items.Add(delete);
        m.IsOpen = true;
        e.Handled = true;
    }

    private void RenameBookmark(UserBookmark b)
    {
        var name = InputDialog.Ask(Window.GetWindow(this), Loc.T("Bm_Rename"), Loc.T("Bm_NamePrompt"), b.Name);
        if (name != null) Session.RenameBookmark(b.Id, name);
    }

    // ================================================================ book direction

    /// <summary>
    /// Arabic books are bound on the right: in two-page spread the first page after the cover sits on the right.
    /// Decided from the text of the first pages (falls back to the UI language for scanned files).
    /// </summary>
    private void DetectBookDirection()
    {
        int arabic = 0, latin = 0;
        try
        {
            for (int i = 0; i < Math.Min(3, Session.Pdf.PageCount); i++)
                foreach (var ch in Session.Pdf.GetText(i).LogicalText)
                {
                    if (ch is >= '\u0600' and <= '\u06FF') arabic++;
                    else if (ch is >= 'A' and <= 'Z' or >= 'a' and <= 'z') latin++;
                }
        }
        catch (Exception ex) { Log.Error("Book direction", ex); }
        bool rtl = arabic + latin < 50 ? Loc.Language == AppLanguage.Arabic : arabic > latin;
        Viewer.SetBookRightToLeft(rtl);
    }

    private void ShowInfo()
    {
        var pdf = Session.Pdf;
        var (w, h) = pdf.GetPageSize(0);
        var text = $"{Loc.T("Info_File")}: {Session.FilePath}\n{Loc.T("Info_Size")}: {FormatSize(Session.FileSize)}\n" +
                   $"{Loc.T("Info_Pages")}: {pdf.PageCount}\n{Loc.T("Info_PageSize")}: {w * 25.4 / 72:0} × {h * 25.4 / 72:0} mm ({w:0} × {h:0} pt)\n" +
                   $"{Loc.T("Info_Encrypted")}: {Loc.T(pdf.IsEncrypted ? "Dlg_Yes" : "Dlg_No")}";
        Dialogs.Info(Window.GetWindow(this), Loc.T("Info_Title"), text);
    }

    /// <summary>Development self-check (--ui-snapshot): shows the review-round UI in one state.</summary>
    internal void UiTestState()
    {
        SetSidebar(true);
        TabOutline.IsChecked = true;
        Viewer.SetLayout(PageLayoutMode.TwoPageSpread);
        SetTool(AnnotTool.Text);
        RedrawAnnotations();
    }

    public void Dispose()
    {
        _searchCts?.Cancel();
        Loc.LanguageChanged -= OnLanguageChanged;
        Viewer.SetDocument(null);
        Session.Dispose();
    }
}

/// <summary>Sidebar thumbnail. The bitmap is rendered lazily the first time the item becomes visible.</summary>
public sealed class ThumbItem : INotifyPropertyChanged
{
    private readonly PdfDocument _pdf;
    private readonly DocumentView _owner;
    private BitmapSource? _image;
    private bool _requested;
    private static readonly LinkedList<ThumbItem> Cache = new();
    private const int MaxCached = 160;

    public ThumbItem(PdfDocument pdf, int index, double width, DocumentView owner)
    {
        _pdf = pdf; Index = index; _owner = owner;
        SetWidth(width);
    }

    public int Index { get; }
    public string Label => (Index + 1).ToString();
    public double DisplayWidth { get; private set; }
    public double DisplayHeight { get; private set; }
    public ContextMenu Menu => _owner.BuildThumbMenu();

    public void SetWidth(double width)
    {
        var (w, h) = _pdf.GetPageSize(Index);
        double scale = Math.Min(width / w, width * 1.5 / h);
        DisplayWidth = Math.Round(w * scale); DisplayHeight = Math.Round(h * scale);
        Changed(nameof(DisplayWidth)); Changed(nameof(DisplayHeight));
        if (_image != null && Math.Abs(_image.PixelWidth - DisplayWidth * 1.5) > 20) { _image = null; _requested = false; Changed(nameof(Image)); }
    }

    public void RefreshLabel() => Changed(nameof(Label));

    /// <summary>Bound by the item template, so it is only read for realised (visible) items.</summary>
    public BitmapSource? Image
    {
        get
        {
            if (_image == null && !_requested && !_pdf.IsDisposed)
            {
                _requested = true;
                double dpi = 1.5; // render a bit larger than shown so it stays crisp at 150% scaling
                int pw = Math.Max(1, (int)(DisplayWidth * dpi)), ph = Math.Max(1, (int)(DisplayHeight * dpi));
                RenderService.Instance.Enqueue(new RenderRequest
                {
                    Document = _pdf, PageIndex = Index, FullWidth = pw, FullHeight = ph, Priority = 20, DpiScale = dpi,
                    IsWanted = () => !_pdf.IsDisposed,
                    Completed = bmp =>
                    {
                        _image = bmp;
                        Cache.AddFirst(this);
                        while (Cache.Count > MaxCached) { var old = Cache.Last!.Value; Cache.RemoveLast(); old._image = null; old._requested = false; }
                        Changed(nameof(Image));
                    },
                });
            }
            return _image;
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}
