using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OmerPDF.App.Services;
using OmerPDF.Core;

namespace OmerPDF.App.Views;

/// <summary>Start page: quick PDF tools, drop zone, recent and pinned files with thumbnails and reading progress.</summary>
public partial class HomeView : UserControl
{
    public HomeView()
    {
        InitializeComponent();
        BuildTools();
        Drop += (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
                foreach (var f in files.Where(f => f.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))) MainWindow.Instance?.OpenFile(f);
            DropZone.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
            e.Handled = true;
        };
        DragEnter += (_, _) => DropZone.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
        DragLeave += (_, _) => DropZone.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        Loc.LanguageChanged += (_, _) => Refresh();
        Loaded += (_, _) => Refresh();
    }

    private void BuildTools()
    {
        var tools = new (ToolKind Kind, string Icon, string Title, string Desc)[]
        {
            (ToolKind.Merge, "", "Tool_Merge", "Tool_Merge_Desc"),
            (ToolKind.Split, "", "Tool_Split", "Tool_Split_Desc"),
            (ToolKind.ImagesToPdf, "", "Tool_ImagesToPdf", "Tool_ImagesToPdf_Desc"),
            (ToolKind.Compress, "", "Tool_Compress", "Tool_Compress_Desc"),
            (ToolKind.Organize, "", "Tool_Organize", "Tool_Organize_Desc"),
            (ToolKind.PdfToImages, "", "Tool_PdfToImages", "Tool_PdfToImages_Desc"),
            (ToolKind.Security, "", "Tool_Security", "Tool_Security_Desc"),
        };
        foreach (var t in tools)
        {
            var icon = new TextBlock { Text = t.Icon, FontSize = 22, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
            icon.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
            icon.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
            var title = new TextBlock { FontWeight = FontWeights.SemiBold, FontSize = 14 };
            title.SetResourceReference(TextBlock.TextProperty, t.Title);
            var desc = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) };
            desc.SetResourceReference(TextBlock.TextProperty, t.Desc);
            desc.SetResourceReference(StyleProperty, "Text.Dim");
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(title); text.Children.Add(desc);
            var row = new DockPanel();
            DockPanel.SetDock(icon, Dock.Left);
            row.Children.Add(icon); row.Children.Add(text);
            var btn = new Button { Content = row, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(16, 14, 16, 14), Margin = new Thickness(0, 0, 10, 10), BorderThickness = new Thickness(1) };
            btn.SetResourceReference(BackgroundProperty, "SurfaceBg");
            btn.SetResourceReference(BorderBrushProperty, "BorderBrush");
            var kind = t.Kind;
            btn.Click += (_, _) => ToolWindows.Show(kind, null);
            ToolsGrid.Children.Add(btn);
        }
    }

    private void Open_Click(object sender, RoutedEventArgs e) => MainWindow.Instance?.OpenFileDialog();

    private void Filter_Changed(object sender, TextChangedEventArgs e) => Refresh();

    /// <summary>Rebuilds the recent/pinned list (called when the Home tab is shown).</summary>
    public void Refresh()
    {
        RecentList.Items.Clear();
        var filter = FilterBox.Text.Trim();
        var items = RecentFiles.Current.Ordered()
            .Where(i => filter.Length == 0 || i.FileName.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();
        EmptyText.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var entry in items) RecentList.Items.Add(BuildCard(entry));
    }

    private FrameworkElement BuildCard(RecentFileEntry entry)
    {
        bool exists = File.Exists(entry.Path);
        var thumbBorder = new Border { Width = 150, Height = 190, CornerRadius = new CornerRadius(6), ClipToBounds = true, Margin = new Thickness(0, 0, 0, 8) };
        thumbBorder.SetResourceReference(Border.BackgroundProperty, "Surface2Bg");
        if (entry.ThumbnailPath != null && File.Exists(entry.ThumbnailPath))
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit(); bmp.CacheOption = BitmapCacheOption.OnLoad; bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
                bmp.UriSource = new Uri(entry.ThumbnailPath); bmp.DecodePixelWidth = 300; bmp.EndInit(); bmp.Freeze();
                thumbBorder.Child = new Image { Source = bmp, Stretch = Stretch.UniformToFill, VerticalAlignment = VerticalAlignment.Top };
            }
            catch { }
        }
        if (thumbBorder.Child == null)
        {
            var ph = new TextBlock { Text = "", FontSize = 40, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            ph.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
            ph.SetResourceReference(TextBlock.ForegroundProperty, "TextDimBrush");
            thumbBorder.Child = ph;
        }

        var name = new TextBlock { Text = entry.FileName, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeights.SemiBold, Width = 150, ToolTip = entry.Path };
        var progress = new ProgressBar { Height = 3, Maximum = 1, Value = entry.Progress, Margin = new Thickness(0, 6, 0, 4), BorderThickness = new Thickness(0) };
        progress.SetResourceReference(ForegroundProperty, "AccentBrush");
        progress.SetResourceReference(BackgroundProperty, "Surface2Bg");
        var info = new TextBlock
        {
            Text = exists ? (entry.PageCount > 0 ? Loc.T("Home_LastRead", entry.LastPage + 1, entry.PageCount) : "") : Loc.T("Home_Missing"),
            FontSize = 11.5,
        };
        info.SetResourceReference(TextBlock.ForegroundProperty, exists ? "TextDimBrush" : "DangerBrush");

        var pin = new TextBlock { Text = "", FontSize = 13, Visibility = entry.Pinned ? Visibility.Visible : Visibility.Collapsed,
                                  HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 6, 6, 0) };
        pin.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        pin.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        var thumbGrid = new Grid();
        thumbGrid.Children.Add(thumbBorder);
        thumbGrid.Children.Add(pin);

        var stack = new StackPanel { Width = 150 };
        stack.Children.Add(thumbGrid);
        stack.Children.Add(name);
        stack.Children.Add(progress);
        stack.Children.Add(info);

        var card = new Button { Content = stack, Padding = new Thickness(10), Margin = new Thickness(0, 0, 12, 12), Opacity = exists ? 1 : 0.6 };
        card.SetResourceReference(BackgroundProperty, "SurfaceBg");
        card.Click += (_, _) => MainWindow.Instance?.OpenFile(entry.Path);

        var menu = new ContextMenu();
        var pinItem = new MenuItem { Header = Loc.T(entry.Pinned ? "Home_Unpin" : "Home_Pin") };
        pinItem.Click += (_, _) => { entry.Pinned = !entry.Pinned; RecentFiles.Current.Save(); Refresh(); };
        var folder = new MenuItem { Header = Loc.T("Home_ShowInFolder"), IsEnabled = exists };
        folder.Click += (_, _) => Process.Start("explorer.exe", $"/select,\"{entry.Path}\"");
        var remove = new MenuItem { Header = Loc.T("Home_Remove") };
        remove.Click += (_, _) => { RecentFiles.Current.Remove(entry.Path); RecentFiles.Current.Save(); Refresh(); };
        menu.Items.Add(pinItem); menu.Items.Add(folder); menu.Items.Add(new Separator()); menu.Items.Add(remove);
        card.ContextMenu = menu;
        return card;
    }
}
