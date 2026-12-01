using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OmerPDF.App.Controls;
using OmerPDF.App.Services;
using OmerPDF.Editing;
using OmerPDF.Rendering;

namespace OmerPDF.App.Views;

/// <summary>
/// Organize Pages: a visual grid of every page. Drag to reorder, select (Ctrl/Shift click) and rotate
/// 90° CW/CCW, duplicate or delete, then save. Opened from a tab, "Apply" changes the open document
/// (undoable); "Save as…" writes a new file.
/// </summary>
public sealed class OrganizeTool : ToolWindow
{
    private sealed class Tile : INotifyPropertyChanged
    {
        public int Source { get; init; }
        public int Rotation { get; set; }
        public BitmapSource? Image { get; set; }
        public string Label => (Source + 1).ToString();
        public double Angle => Rotation;
        public event PropertyChangedEventHandler? PropertyChanged;
        public void Changed() { PropertyChanged?.Invoke(this, new(nameof(Angle))); PropertyChanged?.Invoke(this, new(nameof(Image))); }
    }

    private SourcePdf? _source;
    private PdfDocument? _doc;
    private readonly ObservableCollection<Tile> _tiles = new();
    private readonly ListBox _grid = new() { Height = 430, SelectionMode = SelectionMode.Extended, AllowDrop = true };
    private readonly TextBlock _count = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };

    public OrganizeTool(DocumentView? context) : base("Tool_Organize", context != null ? "TK_Apply" : "TK_SaveAs")
    {
        Form.Width = 760;
        if (context != null) _source = SourcePdf.FromView(context);
        Form.Children.Add(SourcePicker(() => _source, s => { _source = s; Load(); }));
        Form.Children.Add(Hint(Loc.T("TK_Organize_Hint")));
        var bar = new WrapPanel { Margin = new Thickness(0, 6, 0, 6) };
        bar.Children.Add(SmallButton("Thumb_RotateCCW", () => Rotate(-90)));
        bar.Children.Add(SmallButton("Thumb_RotateCW", () => Rotate(90)));
        bar.Children.Add(SmallButton("Thumb_Duplicate", Duplicate));
        bar.Children.Add(SmallButton("Thumb_Delete", Delete));
        bar.Children.Add(SmallButton("TK_SelectAll", () => _grid.SelectAll()));
        bar.Children.Add(_count);
        Form.Children.Add(bar);

        _grid.ItemsSource = _tiles;
        _grid.FlowDirection = FlowDirection.LeftToRight;
        _grid.ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(WrapPanel)));
        _grid.ItemTemplate = (DataTemplate)System.Windows.Markup.XamlReader.Parse(@"
<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>
  <StackPanel Width='118' Margin='4'>
    <Border Width='110' Height='140' Background='White' BorderBrush='#808080' BorderThickness='1'>
      <Image Source='{Binding Image}' Stretch='Uniform' RenderTransformOrigin='0.5,0.5'>
        <Image.RenderTransform><RotateTransform Angle='{Binding Angle}'/></Image.RenderTransform>
      </Image>
    </Border>
    <TextBlock Text='{Binding Label}' HorizontalAlignment='Center' Margin='0,4,0,0'/>
  </StackPanel>
</DataTemplate>");
        ScrollViewer.SetHorizontalScrollBarVisibility(_grid, ScrollBarVisibility.Disabled);
        _grid.SelectionChanged += (_, _) => _count.Text = Loc.T("TK_Selected", _grid.SelectedItems.Count);
        _grid.KeyDown += (_, e) => { if (e.Key == Key.Delete) Delete(); };
        Point start = default; Tile? dragTile = null;
        _grid.PreviewMouseLeftButtonDown += (_, e) => { start = e.GetPosition(_grid); dragTile = (e.OriginalSource as FrameworkElement)?.DataContext as Tile; };
        _grid.PreviewMouseMove += (_, e) =>
        {
            if (dragTile == null || e.LeftButton != MouseButtonState.Pressed) return;
            if ((e.GetPosition(_grid) - start).Length < 10) return;
            var t = dragTile; dragTile = null;
            DragDrop.DoDragDrop(_grid, new DataObject("OmerTile", t), DragDropEffects.Move);
        };
        _grid.Drop += (_, e) =>
        {
            if (e.Data.GetData("OmerTile") is not Tile t) return;
            var target = (e.OriginalSource as FrameworkElement)?.DataContext as Tile;
            int from = _tiles.IndexOf(t), to = target == null ? _tiles.Count - 1 : _tiles.IndexOf(target);
            if (from >= 0 && to >= 0 && from != to) _tiles.Move(from, to);
        };
        Form.Children.Add(_grid);
        Closed += (_, _) => _doc?.Dispose();
        Load();
    }

    private void Load()
    {
        _doc?.Dispose(); _doc = null;
        _tiles.Clear();
        if (_source == null) return;
        _doc = PdfDocument.Open(_source.Bytes, _source.Path, _source.Password);
        var doc = _doc;
        for (int i = 0; i < doc.PageCount; i++)
        {
            var tile = new Tile { Source = i };
            _tiles.Add(tile);
            var (w, h) = doc.GetPageSize(i);
            double s = Math.Min(160 / w, 200 / h);
            int pw = Math.Max(1, (int)(w * s)), ph = Math.Max(1, (int)(h * s));
            RenderService.Instance.Enqueue(new RenderRequest
            {
                Document = doc, PageIndex = i, FullWidth = pw, FullHeight = ph, Priority = 30 + i,
                IsWanted = () => !doc.IsDisposed && IsVisible,
                Completed = bmp => { tile.Image = bmp; tile.Changed(); },
            });
        }
        _count.Text = Loc.T("TK_PageCount", _tiles.Count);
    }

    private IEnumerable<Tile> Selected() => _grid.SelectedItems.Cast<Tile>().ToList();

    private void Rotate(int deg)
    {
        foreach (var t in Selected()) { t.Rotation = ((t.Rotation + deg) % 360 + 360) % 360; t.Changed(); }
    }

    private void Duplicate()
    {
        foreach (var t in Selected().OrderByDescending(t => _tiles.IndexOf(t)))
        {
            var copy = new Tile { Source = t.Source, Rotation = t.Rotation, Image = t.Image };
            _tiles.Insert(_tiles.IndexOf(t) + 1, copy);
        }
    }

    private void Delete()
    {
        var sel = Selected().ToList();
        if (sel.Count >= _tiles.Count) return; // a PDF needs at least one page
        foreach (var t in sel) _tiles.Remove(t);
    }

    protected override async Task RunAsync()
    {
        if (!RequireSource(_source)) return;
        var specs = _tiles.Select(t => new PageSpec(t.Source, t.Rotation)).ToList();
        if (_source!.View != null)
        {
            // apply to the open document (undoable with Ctrl+Z)
            _source.View.Session.ApplyPageOrder(specs);
            DialogResult = true;
            return;
        }
        var src = _source;
        var path = AskSavePath(Path.GetFileNameWithoutExtension(src.Name) + "-organized.pdf", Path.GetDirectoryName(src.Path));
        if (path == null) { Status.Text = ""; return; }
        var bytes = await Task.Run(() => PdfEditor.ApplyPageOrder(src.Bytes, src.Password, specs));
        await File.WriteAllBytesAsync(path, bytes);
        ShowSuccess(Loc.T("TK_Done", path), path, null);
    }
}
