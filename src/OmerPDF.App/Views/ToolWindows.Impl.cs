using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using OmerPDF.App.Services;
using OmerPDF.Editing;
using OmerPDF.Rendering;

namespace OmerPDF.App.Views;

public static partial class ToolWindows
{
    static partial void ShowImpl(ToolKind kind, DocumentView? context, ref bool handled)
    {
        handled = true;
        ToolWindow w = kind switch
        {
            ToolKind.Merge => new MergeTool(context),
            ToolKind.Split => new SplitTool(context),
            ToolKind.ImagesToPdf => new ImagesTool(),
            ToolKind.PdfToImages => new ExportImagesTool(context),
            ToolKind.Compress => new CompressTool(context),
            ToolKind.Organize => new OrganizeTool(context),
            ToolKind.Security => new SecurityTool(context),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
        w.ShowDialog();
    }
}

/// <summary>A PDF loaded for a tool: bytes + password (+ the open tab, if it came from one).</summary>
public sealed class SourcePdf
{
    public required string Path { get; init; }
    public required byte[] Bytes { get; init; }
    public string? Password { get; init; }
    public int PageCount { get; init; }
    public DocumentView? View { get; init; }
    public string Name => System.IO.Path.GetFileName(Path);

    /// <summary>Loads a file, asking for the password if it is protected. Returns null if cancelled/failed.</summary>
    public static SourcePdf? Load(string path, Window owner)
    {
        try
        {
            var bytes = File.ReadAllBytes(path);
            string? pwd = null; bool wrong = false;
            while (true)
            {
                try
                {
                    using var d = PdfDocument.Open(bytes, path, pwd);
                    return new SourcePdf { Path = path, Bytes = bytes, Password = pwd, PageCount = d.PageCount };
                }
                catch (PdfPasswordException)
                {
                    pwd = PasswordDialog.Ask(owner, System.IO.Path.GetFileName(path), wrong);
                    if (pwd == null) return null;
                    wrong = true;
                }
            }
        }
        catch (Exception ex) { Dialogs.Error(owner, Loc.T("Dlg_OpenFailed", System.IO.Path.GetFileName(path), Loc.Error(ex))); return null; }
    }

    /// <summary>The document currently open in a tab, including its unsaved annotations.</summary>
    public static SourcePdf FromView(DocumentView v) => new()
    {
        Path = v.Session.FilePath, Bytes = v.Session.BuildOutput(), Password = v.Session.Password,
        PageCount = v.Session.Pdf.PageCount, View = v,
    };
}

/// <summary>Shared layout and helpers for the toolkit windows (source picker, progress, result actions).</summary>
public abstract class ToolWindow : ThemedDialog
{
    protected readonly StackPanel Form = new() { Width = 560 };
    protected readonly TextBlock Status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0) };
    protected readonly ProgressBar Progress = new() { Height = 4, Maximum = 1, Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed, BorderThickness = new Thickness(0) };
    protected readonly StackPanel ResultActions = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
    protected Button RunButton = null!;
    private string? _resultFile, _resultFolder;

    protected ToolWindow(string titleKey, string runKey)
    {
        DialogTitle = Loc.T(titleKey);
        Progress.SetResourceReference(ForegroundProperty, "AccentBrush");
        Progress.SetResourceReference(BackgroundProperty, "Surface2Bg");
        var root = new StackPanel();
        root.Children.Add(Form);
        root.Children.Add(Progress);
        root.Children.Add(Status);
        root.Children.Add(ResultActions);
        Body = root;
        RunButton = AddButton(runKey, true, async () => await RunGuarded(), isDefault: false);
        AddButton("Dlg_Close", false, () => DialogResult = false, isCancel: true);
    }

    protected abstract Task RunAsync();

    private async Task RunGuarded()
    {
        RunButton.IsEnabled = false;
        ResultActions.Children.Clear();
        Status.Text = Loc.T("TK_Working");
        Status.SetResourceReference(TextBlock.ForegroundProperty, "TextDimBrush");
        Progress.Value = 0; Progress.Visibility = Visibility.Visible;
        Mouse.OverrideCursor = Cursors.AppStarting;
        try { await RunAsync(); }
        catch (Exception ex)
        {
            Log.Error(GetType().Name, ex);
            Status.Text = Loc.Error(ex);
            Status.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
        }
        finally
        {
            Mouse.OverrideCursor = null;
            Progress.Visibility = Visibility.Collapsed;
            RunButton.IsEnabled = true;
        }
    }

    protected IProgress<double> ProgressReporter => new Progress<double>(v => Progress.Value = v);

    protected void ShowSuccess(string message, string? file, string? folder)
    {
        Status.Text = message;
        Status.SetResourceReference(TextBlock.ForegroundProperty, "SuccessBrush");
        _resultFile = file; _resultFolder = folder ?? (file != null ? System.IO.Path.GetDirectoryName(file) : null);
        ResultActions.Children.Clear();
        if (_resultFile != null && _resultFile.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
            ResultActions.Children.Add(SmallButton("TK_OpenResult", () => { MainWindow.Instance?.OpenFile(_resultFile!); DialogResult = true; }));
        if (_resultFolder != null)
            ResultActions.Children.Add(SmallButton("TK_ShowFolder", () =>
                Process.Start("explorer.exe", _resultFile != null ? $"/select,\"{_resultFile}\"" : $"\"{_resultFolder}\"")));
    }

    protected Button SmallButton(string key, Action click)
    {
        var b = new Button { Content = Loc.T(key), Margin = new Thickness(0, 0, 8, 0) };
        b.SetResourceReference(StyleProperty, "Btn.Secondary");
        b.Click += (_, _) => click();
        return b;
    }

    protected static TextBlock Label(string key, double top = 12) =>
        new() { Text = Loc.T(key), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, top, 0, 6) };

    protected static TextBlock Hint(string text)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 2, 0, 4) };
        t.SetResourceReference(StyleProperty, "Text.Dim");
        return t;
    }

    protected static WrapPanel Segmented<T>(IEnumerable<(string Key, T Value)> options, T current, Action<T> onChange)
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

    protected string? AskSavePath(string suggestedName, string? folder = null)
    {
        var dlg = new SaveFileDialog { Filter = Loc.T("Dlg_PdfFilter"), FileName = suggestedName };
        if (folder != null && Directory.Exists(folder)) dlg.InitialDirectory = folder;
        return dlg.ShowDialog(this) == true ? dlg.FileName : null;
    }

    protected static string? PickFolder(Window owner, string? initial)
    {
        var dlg = new OpenFolderDialog { InitialDirectory = initial ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) };
        return dlg.ShowDialog(owner) == true ? dlg.FolderName : null;
    }

    /// <summary>"Source PDF" row: uses the current tab by default, with a Browse button.</summary>
    protected FrameworkElement SourcePicker(Func<SourcePdf?> get, Action<SourcePdf> set)
    {
        var panel = new StackPanel();
        panel.Children.Add(Label("TK_SourceFile", 0));
        var row = new DockPanel();
        var name = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        void Refresh()
        {
            var s = get();
            name.Text = s == null ? "—" : $"{s.Name}   ({Loc.T("TK_PageCount", s.PageCount)})";
        }
        var browse = new Button { Content = Loc.T("TK_Browse"), Margin = new Thickness(8, 0, 0, 0) };
        browse.SetResourceReference(StyleProperty, "Btn.Secondary");
        browse.Click += (_, _) =>
        {
            var dlg = new OpenFileDialog { Filter = Loc.T("Dlg_PdfFilter") };
            if (dlg.ShowDialog(this) != true) return;
            var s = SourcePdf.Load(dlg.FileName, this);
            if (s != null) { set(s); Refresh(); }
        };
        DockPanel.SetDock(browse, Dock.Right);
        row.Children.Add(browse);
        row.Children.Add(name);
        panel.Children.Add(row);
        Refresh();
        return panel;
    }

    protected bool RequireSource(SourcePdf? s)
    {
        if (s != null) return true;
        Status.Text = Loc.T("TK_NeedFiles", 1);
        Status.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
        return false;
    }

    protected static string FormatSize(long b) => DocumentView.FormatSize(b);
}

// ============================================================================ Merge

/// <summary>Merge PDFs: drag & drop files, reorder rows, optional page range per file.</summary>
public sealed class MergeTool : ToolWindow
{
    private sealed class Row
    {
        public required SourcePdf Source;
        public TextBox Range = new() { Width = 150 };
    }

    private readonly ObservableCollection<Row> _rows = new();
    private readonly StackPanel _list = new();

    public MergeTool(DocumentView? context) : base("Tool_Merge", "TK_Merge")
    {
        AllowDrop = true;
        Drop += (_, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] f) AddFiles(f); };
        Form.Children.Add(Hint(Loc.T("TK_DropFiles")));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 8) };
        buttons.Children.Add(SmallButton("TK_AddFiles", () =>
        {
            var dlg = new OpenFileDialog { Filter = Loc.T("Dlg_PdfFilter"), Multiselect = true };
            if (dlg.ShowDialog(this) == true) AddFiles(dlg.FileNames);
        }));
        buttons.Children.Add(SmallButton("TK_Clear", () => { _rows.Clear(); Rebuild(); }));
        Form.Children.Add(buttons);
        Form.Children.Add(new ScrollViewer { Content = _list, MaxHeight = 330, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        if (context != null) _rows.Add(new Row { Source = SourcePdf.FromView(context) });
        Rebuild();
    }

    private void AddFiles(IEnumerable<string> files)
    {
        foreach (var f in files.Where(f => f.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)))
        {
            var s = SourcePdf.Load(f, this);
            if (s != null) _rows.Add(new Row { Source = s });
        }
        Rebuild();
    }

    private void Rebuild()
    {
        _list.Children.Clear();
        for (int i = 0; i < _rows.Count; i++)
        {
            var row = _rows[i];
            int index = i;
            var border = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(8), Margin = new Thickness(0, 0, 0, 6), BorderThickness = new Thickness(1) };
            border.SetResourceReference(Border.BackgroundProperty, "Surface2Bg");
            border.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
            var dock = new DockPanel();
            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            Button Icon(string glyph, string tip, Action a, bool enabled = true)
            {
                var b = new Button { Content = glyph, IsEnabled = enabled };
                b.SetResourceReference(StyleProperty, "Btn.Icon");
                b.ToolTip = Loc.T(tip);
                b.Click += (_, _) => { a(); Rebuild(); };
                return b;
            }
            actions.Children.Add(Icon("", "TK_MoveUp", () => _rows.Move(index, index - 1), index > 0));
            actions.Children.Add(Icon("", "TK_MoveDown", () => _rows.Move(index, index + 1), index < _rows.Count - 1));
            actions.Children.Add(Icon("", "TK_Remove", () => _rows.RemoveAt(index)));
            DockPanel.SetDock(actions, Dock.Right);
            dock.Children.Add(actions);
            // the range box lives on between rebuilds (it keeps what the user typed): detach it from the old row first
            if (row.Range.Parent is Panel oldParent) oldParent.Children.Remove(row.Range);
            row.Range.Margin = new Thickness(8, 0, 4, 0);
            row.Range.ToolTip = Loc.T("TK_PagesHint");
            var rangeLabel = new TextBlock { Text = Loc.T("TK_Pages") + ":", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
            var rangePanel = new StackPanel { Orientation = Orientation.Horizontal };
            rangePanel.Children.Add(rangeLabel);
            rangePanel.Children.Add(row.Range);
            DockPanel.SetDock(rangePanel, Dock.Right);
            dock.Children.Add(rangePanel);
            var title = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            title.Children.Add(new TextBlock { Text = $"{i + 1}. {row.Source.Name}", FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            var sub = new TextBlock { Text = Loc.T("TK_PageCount", row.Source.PageCount), FontSize = 11.5 };
            sub.SetResourceReference(StyleProperty, "Text.Dim");
            title.Children.Add(sub);
            dock.Children.Add(title);
            border.Child = dock;
            // drag rows to reorder
            border.MouseMove += (_, e) => { if (e.LeftButton == MouseButtonState.Pressed && !(e.OriginalSource is TextBox)) DragDrop.DoDragDrop(border, new DataObject("OmerMergeRow", index), DragDropEffects.Move); };
            border.AllowDrop = true;
            border.Drop += (_, e) =>
            {
                if (e.Data.GetData("OmerMergeRow") is int from && from != index) { _rows.Move(from, index); Rebuild(); e.Handled = true; }
            };
            _list.Children.Add(border);
        }
        if (_rows.Count == 0) _list.Children.Add(Hint("—"));
    }

    protected override async Task RunAsync()
    {
        if (_rows.Count < 2) { Status.Text = Loc.T("TK_NeedFiles", 2); Status.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush"); return; }
        var inputs = _rows.Select(r => new MergeInput(r.Source.Bytes, r.Source.Password,
            string.IsNullOrWhiteSpace(r.Range.Text) ? null : PageRangeParser.Parse(r.Range.Text, r.Source.PageCount), r.Source.Name)).ToList();
        var path = AskSavePath(System.IO.Path.GetFileNameWithoutExtension(_rows[0].Source.Name) + "-merged.pdf", System.IO.Path.GetDirectoryName(_rows[0].Source.Path));
        if (path == null) { Status.Text = ""; return; }
        var progress = ProgressReporter;
        var bytes = await Task.Run(() => PdfEditor.Merge(inputs, progress));
        await File.WriteAllBytesAsync(path, bytes);
        ShowSuccess(Loc.T("TK_Done", path), path, null);
    }
}

// ============================================================================ Split

public sealed class SplitTool : ToolWindow
{
    private enum Mode { Ranges, EveryN, Extract, EachPage }
    private SourcePdf? _source;
    private Mode _mode = Mode.Ranges;
    private readonly TextBox _ranges = new() { Text = "1-3, 4-6" };
    private readonly TextBox _n = new() { Text = "5", Width = 80, HorizontalAlignment = HorizontalAlignment.Left };

    public SplitTool(DocumentView? context) : base("Tool_Split", "TK_Split")
    {
        if (context != null) _source = SourcePdf.FromView(context);
        Form.Children.Add(SourcePicker(() => _source, s => _source = s));
        Form.Children.Add(Label("TK_Format"));
        Form.Children.Add(Segmented(new[] { ("TK_SplitByRanges", Mode.Ranges), ("TK_SplitEvery", Mode.EveryN), ("TK_SplitExtract", Mode.Extract), ("TK_SplitEachPage", Mode.EachPage) },
            _mode, m => { _mode = m; UpdateInputs(); }));
        Form.Children.Add(Label("TK_Ranges"));
        Form.Children.Add(_ranges);
        Form.Children.Add(Hint(Loc.T("TK_PagesHint")));
        Form.Children.Add(_n);
        UpdateInputs();
    }

    private void UpdateInputs()
    {
        _ranges.Visibility = _mode is Mode.Ranges or Mode.Extract ? Visibility.Visible : Visibility.Collapsed;
        _n.Visibility = _mode == Mode.EveryN ? Visibility.Visible : Visibility.Collapsed;
    }

    protected override async Task RunAsync()
    {
        if (!RequireSource(_source)) return;
        var src = _source!;
        List<List<int>> groups = _mode switch
        {
            Mode.Ranges => PageRangeParser.ParseGroups(_ranges.Text, src.PageCount),
            Mode.Extract => new() { PageRangeParser.Parse(_ranges.Text, src.PageCount) },
            Mode.EveryN => PdfEditor.EveryNPages(src.PageCount, int.TryParse(_n.Text, out var n) ? n : throw new FormatException(_n.Text)),
            _ => Enumerable.Range(0, src.PageCount).Select(i => new List<int> { i }).ToList(),
        };
        var baseName = System.IO.Path.GetFileNameWithoutExtension(src.Name);
        if (groups.Count == 1)
        {
            var path = AskSavePath($"{baseName}-extract.pdf", System.IO.Path.GetDirectoryName(src.Path));
            if (path == null) { Status.Text = ""; return; }
            var bytes = await Task.Run(() => PdfEditor.ExtractPages(src.Bytes, src.Password, groups[0]));
            await File.WriteAllBytesAsync(path, bytes);
            ShowSuccess(Loc.T("TK_Done", path), path, null);
            return;
        }
        var folder = PickFolder(this, System.IO.Path.GetDirectoryName(src.Path));
        if (folder == null) { Status.Text = ""; return; }
        var progress = ProgressReporter;
        var files = await Task.Run(() =>
        {
            var list = new List<string>();
            for (int i = 0; i < groups.Count; i++)
            {
                var g = groups[i];
                var name = g.Count == 1 ? $"{baseName}-p{g[0] + 1}.pdf" : $"{baseName}-p{g[0] + 1}-{g[^1] + 1}.pdf";
                var path = System.IO.Path.Combine(folder, name);
                File.WriteAllBytes(path, PdfEditor.ExtractPages(src.Bytes, src.Password, g));
                list.Add(path);
                progress.Report((i + 1) / (double)groups.Count);
            }
            return list;
        });
        ShowSuccess(Loc.T("TK_DoneMany", files.Count, folder), null, folder);
    }
}

// ============================================================================ Images to PDF

public sealed class ImagesTool : ToolWindow
{
    private readonly ObservableCollection<string> _images = new();
    private readonly ListBox _list = new() { Height = 220 };
    private PdfEditor.ImagePageSize _size = PdfEditor.ImagePageSize.A4;
    private PdfEditor.ImageOrientation _orientation = PdfEditor.ImageOrientation.Auto;
    private double _margin = 18;

    public ImagesTool() : base("Tool_ImagesToPdf", "TK_Convert")
    {
        AllowDrop = true;
        Drop += (_, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] f) Add(f); };
        Form.Children.Add(Hint(Loc.T("TK_DropFiles")));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 8) };
        buttons.Children.Add(SmallButton("TK_AddImages", () =>
        {
            var dlg = new OpenFileDialog { Filter = Loc.T("Dlg_ImageFilter"), Multiselect = true };
            if (dlg.ShowDialog(this) == true) Add(dlg.FileNames);
        }));
        buttons.Children.Add(SmallButton("TK_MoveUp", () => Move(-1)));
        buttons.Children.Add(SmallButton("TK_MoveDown", () => Move(1)));
        buttons.Children.Add(SmallButton("TK_Remove", () => { if (_list.SelectedItem is string s) _images.Remove(s); }));
        Form.Children.Add(buttons);
        _list.ItemsSource = _images;
        _list.ItemTemplate = BuildTemplate();
        Form.Children.Add(_list);
        Form.Children.Add(Label("TK_PageSize"));
        Form.Children.Add(Segmented(new[] { ("TK_A4", PdfEditor.ImagePageSize.A4), ("TK_Letter", PdfEditor.ImagePageSize.Letter), ("TK_FitImage", PdfEditor.ImagePageSize.FitToImage) }, _size, v => _size = v));
        Form.Children.Add(Label("TK_Orientation"));
        Form.Children.Add(Segmented(new[] { ("TK_Auto", PdfEditor.ImageOrientation.Auto), ("TK_Portrait", PdfEditor.ImageOrientation.Portrait), ("TK_Landscape", PdfEditor.ImageOrientation.Landscape) }, _orientation, v => _orientation = v));
        Form.Children.Add(Label("TK_Margin"));
        Form.Children.Add(Segmented(new[] { ("TK_MarginNone", 0.0), ("TK_MarginSmall", 18.0), ("TK_MarginLarge", 42.0) }, _margin, v => _margin = v));
    }

    private static DataTemplate BuildTemplate()
    {
        var f = new FrameworkElementFactory(typeof(DockPanel));
        var img = new FrameworkElementFactory(typeof(Image));
        img.SetValue(Image.WidthProperty, 48.0); img.SetValue(Image.HeightProperty, 36.0);
        img.SetValue(Image.MarginProperty, new Thickness(0, 0, 10, 0));
        img.SetBinding(Image.SourceProperty, new System.Windows.Data.Binding { Converter = new ThumbConverter() });
        img.SetValue(DockPanel.DockProperty, Dock.Left);
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding { Converter = new NameConverter() });
        text.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
        f.AppendChild(img); f.AppendChild(text);
        return new DataTemplate { VisualTree = f };
    }

    private sealed class NameConverter : System.Windows.Data.IValueConverter
    {
        public object Convert(object v, Type t, object p, System.Globalization.CultureInfo c) => System.IO.Path.GetFileName(v as string ?? "");
        public object ConvertBack(object v, Type t, object p, System.Globalization.CultureInfo c) => throw new NotSupportedException();
    }

    private sealed class ThumbConverter : System.Windows.Data.IValueConverter
    {
        public object? Convert(object v, Type t, object p, System.Globalization.CultureInfo c)
        {
            try
            {
                var b = new BitmapImage();
                b.BeginInit(); b.UriSource = new Uri((string)v); b.DecodePixelWidth = 96; b.CacheOption = BitmapCacheOption.OnLoad; b.EndInit(); b.Freeze();
                return b;
            }
            catch { return null; }
        }
        public object ConvertBack(object v, Type t, object p, System.Globalization.CultureInfo c) => throw new NotSupportedException();
    }

    private void Add(IEnumerable<string> files)
    {
        var ok = new[] { ".jpg", ".jpeg", ".png", ".webp", ".bmp", ".tif", ".tiff", ".gif" };
        foreach (var f in files.Where(f => ok.Contains(System.IO.Path.GetExtension(f).ToLowerInvariant()))) _images.Add(f);
    }

    private void Move(int d)
    {
        int i = _list.SelectedIndex;
        if (i < 0 || i + d < 0 || i + d >= _images.Count) return;
        _images.Move(i, i + d);
        _list.SelectedIndex = i + d;
    }

    protected override async Task RunAsync()
    {
        if (_images.Count == 0) { Status.Text = Loc.T("TK_NeedFiles", 1); Status.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush"); return; }
        var path = AskSavePath(System.IO.Path.GetFileNameWithoutExtension(_images[0]) + ".pdf", System.IO.Path.GetDirectoryName(_images[0]));
        if (path == null) { Status.Text = ""; return; }
        var images = _images.ToList(); var size = _size; var margin = _margin; var orient = _orientation;
        var progress = ProgressReporter;
        // WPF imaging needs an STA thread
        var bytes = await RunSta(() => PdfEditor.ImagesToPdf(images, size, margin, orient, progress));
        await File.WriteAllBytesAsync(path, bytes);
        ShowSuccess(Loc.T("TK_Done", path), path, null);
    }

    internal static Task<T> RunSta<T>(Func<T> f)
    {
        var tcs = new TaskCompletionSource<T>();
        var th = new Thread(() => { try { tcs.SetResult(f()); } catch (Exception ex) { tcs.SetException(ex); } });
        th.SetApartmentState(ApartmentState.STA);
        th.IsBackground = true;
        th.Start();
        return tcs.Task;
    }
}

// ============================================================================ PDF to images

public sealed class ExportImagesTool : ToolWindow
{
    private SourcePdf? _source;
    private readonly TextBox _pages = new();
    private bool _png = true;
    private int _dpi = 150;
    private readonly Slider _quality = new() { Minimum = 40, Maximum = 100, Value = 88, Width = 220, HorizontalAlignment = HorizontalAlignment.Left };

    public ExportImagesTool(DocumentView? context) : base("Tool_PdfToImages", "TK_Export")
    {
        if (context != null) _source = SourcePdf.FromView(context);
        Form.Children.Add(SourcePicker(() => _source, s => _source = s));
        Form.Children.Add(Label("TK_Pages"));
        Form.Children.Add(_pages);
        Form.Children.Add(Hint(Loc.T("TK_PagesHint")));
        Form.Children.Add(Label("TK_Format"));
        Form.Children.Add(Segmented(new[] { ("PNG", true), ("JPG", false) }.Select(x => (x.Item1, x.Item2)), true, v => _png = v));
        Form.Children.Add(Label("TK_Dpi"));
        Form.Children.Add(Segmented(new[] { ("72", 72), ("150", 150), ("300", 300), ("600", 600) }, 150, v => _dpi = v));
        Form.Children.Add(Label("TK_Quality"));
        Form.Children.Add(_quality);
    }

    protected override async Task RunAsync()
    {
        if (!RequireSource(_source)) return;
        var src = _source!;
        var pages = string.IsNullOrWhiteSpace(_pages.Text) ? Enumerable.Range(0, src.PageCount).ToList() : PageRangeParser.Parse(_pages.Text, src.PageCount);
        var folder = PickFolder(this, System.IO.Path.GetDirectoryName(src.Path));
        if (folder == null) { Status.Text = ""; return; }
        bool png = _png; int dpi = _dpi; int quality = (int)_quality.Value;
        var baseName = System.IO.Path.GetFileNameWithoutExtension(src.Name);
        var progress = ProgressReporter;
        int count = await ImagesTool.RunSta(() =>
        {
            using var doc = PdfDocument.Open(src.Bytes, src.Path, src.Password);
            int done = 0;
            foreach (var p in pages)
            {
                var (w, h) = doc.GetPageSize(p);
                int pw = Math.Max(1, (int)(w / 72 * dpi)), ph = Math.Max(1, (int)(h / 72 * dpi));
                var buf = doc.Render(p, pw, ph, 0, printing: true);
                var bmp = BitmapSource.Create(pw, ph, dpi, dpi, PixelFormats.Bgra32, null, buf, pw * 4);
                BitmapEncoder enc = png ? new PngBitmapEncoder() : new JpegBitmapEncoder { QualityLevel = quality };
                enc.Frames.Add(BitmapFrame.Create(png ? bmp : new FormatConvertedBitmap(bmp, PixelFormats.Bgr24, null, 0)));
                using (var fs = File.Create(System.IO.Path.Combine(folder, $"{baseName}-p{p + 1}.{(png ? "png" : "jpg")}"))) enc.Save(fs);
                progress.Report(++done / (double)pages.Count);
            }
            return done;
        });
        ShowSuccess(Loc.T("TK_DoneMany", count, folder), null, folder);
    }
}

// ============================================================================ Compress

public sealed class CompressTool : ToolWindow
{
    private SourcePdf? _source;
    private PdfCompressionLevel _level = PdfCompressionLevel.Medium;

    public CompressTool(DocumentView? context) : base("Tool_Compress", "TK_Compress")
    {
        if (context != null) _source = SourcePdf.FromView(context);
        Form.Children.Add(SourcePicker(() => _source, s => _source = s));
        Form.Children.Add(Label("TK_Level"));
        Form.Children.Add(Segmented(new[] { ("TK_Low", PdfCompressionLevel.Low), ("TK_Medium", PdfCompressionLevel.Medium), ("TK_High", PdfCompressionLevel.High) }, _level, v => _level = v));
    }

    protected override async Task RunAsync()
    {
        if (!RequireSource(_source)) return;
        var src = _source!; var level = _level;
        var progress = ProgressReporter;
        var result = await ImagesTool.RunSta(() => Compressor.Compress(src.Bytes, src.Password, level, progress));
        long pct = result.OriginalSize == 0 ? 0 : 100 - result.NewSize * 100 / result.OriginalSize;
        var sizeText = pct > 0 ? Loc.T("TK_SizeResult", FormatSize(result.OriginalSize), FormatSize(result.NewSize), pct)
                               : Loc.T("TK_SizeNoGain", FormatSize(result.OriginalSize), FormatSize(result.NewSize));
        var path = AskSavePath(System.IO.Path.GetFileNameWithoutExtension(src.Name) + "-compressed.pdf", System.IO.Path.GetDirectoryName(src.Path));
        if (path == null) { Status.Text = sizeText; return; }
        await File.WriteAllBytesAsync(path, result.Bytes);
        ShowSuccess(sizeText + "\n" + Loc.T("TK_Done", path), path, null);
    }
}

// ============================================================================ Security

public sealed class SecurityTool : ToolWindow
{
    private SourcePdf? _source;
    private bool _protect = true;
    private readonly PasswordBox _p1 = new(), _p2 = new(), _current = new();
    private readonly StackPanel _protectPanel = new(), _removePanel = new();

    public SecurityTool(DocumentView? context) : base("Tool_Security", "TK_Apply")
    {
        if (context != null) _source = SourcePdf.FromView(context);
        Form.Children.Add(SourcePicker(() => _source, s => { _source = s; if (s.Password != null) _current.Password = s.Password; }));
        Form.Children.Add(Label("TK_Format"));
        Form.Children.Add(Segmented(new[] { ("TK_Protect", true), ("TK_Unprotect", false) }, true, v => { _protect = v; Update(); }));
        _protectPanel.Children.Add(Label("TK_NewPassword")); _protectPanel.Children.Add(_p1);
        _protectPanel.Children.Add(Label("TK_ConfirmPassword")); _protectPanel.Children.Add(_p2);
        _removePanel.Children.Add(Label("TK_CurrentPassword")); _removePanel.Children.Add(_current);
        Form.Children.Add(_protectPanel);
        Form.Children.Add(_removePanel);
        if (_source?.Password != null) _current.Password = _source.Password;
        Update();
    }

    private void Update()
    {
        _protectPanel.Visibility = _protect ? Visibility.Visible : Visibility.Collapsed;
        _removePanel.Visibility = _protect ? Visibility.Collapsed : Visibility.Visible;
    }

    protected override async Task RunAsync()
    {
        if (!RequireSource(_source)) return;
        var src = _source!;
        byte[] bytes;
        string suffix;
        if (_protect)
        {
            if (_p1.Password.Length == 0) throw new UserMessageException(Loc.T("TK_PwdEmpty"));
            if (_p1.Password != _p2.Password) throw new UserMessageException(Loc.T("TK_PwdMismatch"));
            var pwd = _p1.Password;
            bytes = await Task.Run(() => PdfEditor.Encrypt(src.Bytes, src.Password, pwd));
            suffix = "-protected";
        }
        else
        {
            var pwd = _current.Password.Length > 0 ? _current.Password : src.Password;
            if (string.IsNullOrEmpty(pwd))
            {
                using var test = PdfDocument.Open(src.Bytes, src.Path);
                if (!test.IsEncrypted) throw new UserMessageException(Loc.T("TK_NotEncrypted"));
                throw new UserMessageException(Loc.T("TK_PwdEmpty"));
            }
            try { using var _ = PdfDocument.Open(src.Bytes, src.Path, pwd); }
            catch (PdfPasswordException) { throw new UserMessageException(Loc.T("Pwd_Wrong")); }
            bytes = await Task.Run(() => PdfEditor.Decrypt(src.Bytes, pwd!));
            suffix = "-unlocked";
        }
        var path = AskSavePath(System.IO.Path.GetFileNameWithoutExtension(src.Name) + suffix + ".pdf", System.IO.Path.GetDirectoryName(src.Path));
        if (path == null) { Status.Text = ""; return; }
        await File.WriteAllBytesAsync(path, bytes);
        ShowSuccess(Loc.T("TK_Done", path), path, null);
    }
}
