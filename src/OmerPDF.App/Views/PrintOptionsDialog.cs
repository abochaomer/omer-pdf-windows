using System.Printing;
using System.Windows;
using System.Windows.Controls;
using OmerPDF.App.Services;
using OmerPDF.Core;

namespace OmerPDF.App.Views;

/// <summary>Themed print options: printer, page range (all / current / custom like "1-5, 8"), copies,
/// orientation (auto / portrait / landscape) and fit to page vs actual size.</summary>
public sealed class PrintOptionsDialog : ThemedDialog
{
    private readonly int _pageCount, _current;
    private readonly ComboBox _printer = new() { MinWidth = 260 };
    private readonly RadioButton _all = new(), _cur = new(), _custom = new();
    private readonly TextBox _range = new() { Width = 150, Margin = new Thickness(8, 0, 0, 0) };
    private readonly TextBox _copies = new() { Width = 60, Text = "1", HorizontalAlignment = HorizontalAlignment.Left };
    private readonly ComboBox _orient = new() { MinWidth = 160, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly RadioButton _fit = new(), _actual = new();
    private readonly TextBlock _summary = new() { Margin = new Thickness(0, 12, 0, 0) };
    private readonly Button _go;
    private PrintQueue[] _queues = Array.Empty<PrintQueue>();
    private (PrintQueue, PrintJob)? _result;

    private PrintOptionsDialog(int pageCount, int current)
    {
        _pageCount = pageCount; _current = current;
        DialogTitle = Loc.T("Print_Title");
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        int row = 0;
        void Row(string key, UIElement control)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new TextBlock { Text = Loc.T(key), Margin = new Thickness(0, 9, 18, 0), VerticalAlignment = VerticalAlignment.Top };
            Grid.SetRow(label, row); grid.Children.Add(label);
            if (control is FrameworkElement fe) fe.Margin = new Thickness(0, 4, 0, 4);
            Grid.SetRow(control, row); Grid.SetColumn(control, 1); grid.Children.Add(control);
            row++;
        }

        LoadPrinters();
        Row("Print_Printer", _printer);

        _all.Content = Loc.T("Print_All"); _cur.Content = Loc.T("Print_Current", current + 1); _custom.Content = Loc.T("Print_Custom");
        _all.GroupName = _cur.GroupName = _custom.GroupName = "range";
        _all.IsChecked = true;
        var customRow = new StackPanel { Orientation = Orientation.Horizontal };
        customRow.Children.Add(_custom); customRow.Children.Add(_range);
        _range.ToolTip = "1-5, 8";
        _range.GotKeyboardFocus += (_, _) => _custom.IsChecked = true;
        var range = new StackPanel();
        foreach (var r in new UIElement[] { _all, _cur, customRow }) { if (r is FrameworkElement f) f.Margin = new Thickness(0, 3, 0, 3); range.Children.Add(r); }
        Row("Print_Range", range);
        Row("Print_Copies", _copies);

        foreach (var k in new[] { "Print_Auto", "Print_Portrait", "Print_Landscape" }) _orient.Items.Add(new ComboBoxItem { Content = Loc.T(k) });
        _orient.SelectedIndex = 0;
        Row("Print_Orientation", _orient);

        _fit.Content = Loc.T("Print_Fit"); _actual.Content = Loc.T("Print_Actual");
        _fit.GroupName = _actual.GroupName = "scale"; _fit.IsChecked = true;
        var scale = new StackPanel { Orientation = Orientation.Horizontal };
        _actual.Margin = new Thickness(16, 0, 0, 0);
        scale.Children.Add(_fit); scale.Children.Add(_actual);
        Row("Print_Scale", scale);

        var body = new StackPanel { MinWidth = 420 };
        body.Children.Add(grid);
        _summary.SetResourceReference(StyleProperty, "Text.Dim");
        body.Children.Add(_summary);
        Body = body;

        _go = AddButton("Print_Go", true, Accept, isDefault: true);
        AddButton("Dlg_Cancel", false, () => DialogResult = false, isCancel: true);

        foreach (var rb in new[] { _all, _cur, _custom }) rb.Checked += (_, _) => Validate();
        _range.TextChanged += (_, _) => Validate();
        _copies.TextChanged += (_, _) => Validate();
        Validate();
    }

    private void LoadPrinters()
    {
        try
        {
            var server = new LocalPrintServer();
            _queues = server.GetPrintQueues(new[] { EnumeratedPrintQueueTypes.Local, EnumeratedPrintQueueTypes.Connections }).ToArray();
            string? def = null;
            try { def = LocalPrintServer.GetDefaultPrintQueue()?.FullName; } catch { /* no default printer */ }
            foreach (var q in _queues) _printer.Items.Add(new ComboBoxItem { Content = q.FullName });
            int idx = Array.FindIndex(_queues, q => q.FullName == def);
            _printer.SelectedIndex = _queues.Length == 0 ? -1 : Math.Max(0, idx);
        }
        catch (Exception ex) { Log.Error("Enumerate printers", ex); }
    }

    /// <summary>Pages to print (0-based) or null with an error message.</summary>
    private (List<int>? Pages, string? Error) ReadPages()
    {
        if (_cur.IsChecked == true) return (new List<int> { _current }, null);
        if (_custom.IsChecked == true)
        {
            try { return (PageRangeParser.Parse(_range.Text, _pageCount), null); }
            catch (FormatException) { return (null, Loc.T("TK_InvalidRange", _range.Text)); }
        }
        return (Enumerable.Range(0, _pageCount).ToList(), null);
    }

    private int ReadCopies()
    {
        var t = new string(_copies.Text.Trim().Select(c => c is >= '٠' and <= '٩' ? (char)('0' + (c - '٠')) : c).ToArray());
        return int.TryParse(t, out var n) && n is >= 1 and <= 99 ? n : 0;
    }

    private void Validate()
    {
        var (pages, error) = ReadPages();
        int copies = ReadCopies();
        if (_queues.Length == 0) error = Loc.T("Print_NoPrinter");
        else if (copies == 0) error ??= Loc.T("Print_BadCopies");
        _summary.Text = error ?? Loc.T("Print_Ready", pages!.Count * copies);
        _summary.SetResourceReference(TextBlock.ForegroundProperty, error == null ? "TextDimBrush" : "DangerBrush");
        if (_go != null) _go.IsEnabled = error == null;
    }

    private void Accept()
    {
        var (pages, error) = ReadPages();
        int copies = ReadCopies();
        if (error != null || pages == null || copies == 0 || _printer.SelectedIndex < 0) return;
        var orient = (PrintOrientation)Math.Max(0, _orient.SelectedIndex);
        _result = (_queues[_printer.SelectedIndex], new PrintJob(pages, copies, orient, _actual.IsChecked == true));
        DialogResult = true;
    }

    /// <summary>Development self-check (--ui-snapshot): the dialog without showing it modally.</summary>
    internal static PrintOptionsDialog CreateForTest(int pageCount, int currentPage) => new(pageCount, currentPage);

    public static (PrintQueue Queue, PrintJob Job)? Ask(Window? owner, int pageCount, int currentPage)
    {
        var d = new PrintOptionsDialog(pageCount, currentPage);
        if (owner != null && owner.IsLoaded) d.Owner = owner;
        return d.ShowDialog() == true ? d._result : null;
    }
}
