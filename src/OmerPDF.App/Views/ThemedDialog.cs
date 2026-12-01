using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shell;
using OmerPDF.App.Services;

namespace OmerPDF.App.Views;

/// <summary>
/// Base window for all dialogs: themed, borderless with a custom title row, follows the UI language
/// direction (RTL for Arabic) and the current theme, closes with Esc.
/// </summary>
public class ThemedDialog : Window
{
    private readonly ContentControl _body = new();
    protected readonly StackPanel Footer = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
    private readonly TextBlock _title = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };

    public ThemedDialog()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SizeToContent = SizeToContent.WidthAndHeight;
        UseLayoutRounding = true;
        FlowDirection = Loc.FlowDirection;
        SetResourceReference(BackgroundProperty, "SurfaceBg");
        SetResourceReference(ForegroundProperty, "TextBrush");
        SetResourceReference(FontFamilyProperty, "UiFont");
        FontSize = 13;
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 44, ResizeBorderThickness = new Thickness(0), GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0) });
        Owner = Application.Current.MainWindow is { IsLoaded: true } mw && mw != this ? mw : null;
        if (Owner == null) WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var close = new Button { Content = "", FontSize = 11, Width = 32, Height = 30 };
        close.SetResourceReference(StyleProperty, "Btn.Icon");
        close.Click += (_, _) => { DialogResult = false; };
        WindowChrome.SetIsHitTestVisibleInChrome(close, true);

        var header = new DockPanel { Height = 44, Margin = new Thickness(18, 0, 8, 0) };
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        header.Children.Add(_title);

        var content = new StackPanel { Margin = new Thickness(20, 4, 20, 18) };
        content.Children.Add(_body);
        content.Children.Add(Footer);

        var root = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        root.Children.Add(content);

        var border = new Border { BorderThickness = new Thickness(1), Child = root };
        border.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        base.Content = border;

        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { DialogResult = false; e.Handled = true; } };
    }

    public string DialogTitle { get => _title.Text; set { _title.Text = value; Title = value; } }
    public object Body { get => _body.Content; set => _body.Content = value; }

    protected Button AddButton(string textKey, bool primary, Action onClick, bool isDefault = false, bool isCancel = false)
    {
        var b = new Button { Content = Loc.T(textKey), MinWidth = 90, Margin = new Thickness(8, 0, 0, 0), IsDefault = isDefault, IsCancel = isCancel };
        b.SetResourceReference(StyleProperty, primary ? "Btn.Primary" : "Btn.Secondary");
        b.Click += (_, _) => onClick();
        Footer.Children.Add(b);
        return b;
    }
}

public enum DialogChoice { Yes, No, Cancel }

/// <summary>Themed replacements for MessageBox.</summary>
public static class Dialogs
{
    private sealed class MessageDialog : ThemedDialog
    {
        public DialogChoice Choice = DialogChoice.Cancel;
        public MessageDialog(string title, string message, string? yesKey, string? noKey, string? cancelKey, string icon)
        {
            DialogTitle = title;
            MaxWidth = 520;
            var row = new DockPanel();
            var ic = new TextBlock { Text = icon, FontSize = 26, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Top };
            ic.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
            ic.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
            DockPanel.SetDock(ic, Dock.Left);
            row.Children.Add(ic);
            row.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MinWidth = 280, MaxWidth = 420, LineHeight = 20 });
            Body = row;
            if (yesKey != null) AddButton(yesKey, true, () => { Choice = DialogChoice.Yes; DialogResult = true; }, isDefault: true);
            if (noKey != null) AddButton(noKey, false, () => { Choice = DialogChoice.No; DialogResult = true; });
            if (cancelKey != null) AddButton(cancelKey, false, () => { Choice = DialogChoice.Cancel; DialogResult = false; }, isCancel: true);
        }
    }

    public static void Error(Window? owner, string message)
    {
        var d = new MessageDialog(Loc.T("Dlg_Error"), message, "Dlg_OK", null, null, "");
        if (owner != null && owner.IsLoaded) d.Owner = owner;
        d.ShowDialog();
    }

    public static void Info(Window? owner, string title, string message)
    {
        var d = new MessageDialog(title, message, "Dlg_OK", null, null, "");
        if (owner != null && owner.IsLoaded) d.Owner = owner;
        d.ShowDialog();
    }

    /// <summary>Save / Don't save / Cancel.</summary>
    public static DialogChoice AskSave(Window? owner, string fileName)
    {
        var d = new MessageDialog(Loc.T("Dlg_UnsavedTitle"), Loc.T("Dlg_UnsavedMsg", fileName), "Dlg_Save", "Dlg_DontSave", "Dlg_Cancel", "");
        if (owner != null && owner.IsLoaded) d.Owner = owner;
        d.ShowDialog();
        return d.Choice;
    }

    public static bool Confirm(Window? owner, string title, string message)
    {
        var d = new MessageDialog(title, message, "Dlg_Yes", null, "Dlg_No", "");
        if (owner != null && owner.IsLoaded) d.Owner = owner;
        d.ShowDialog();
        return d.Choice == DialogChoice.Yes;
    }
}

/// <summary>Prompt for the password of a protected PDF.</summary>
public sealed class PasswordDialog : ThemedDialog
{
    private readonly PasswordBox _box = new() { Width = 340, Margin = new Thickness(0, 10, 0, 0) };
    private string? _result;

    private PasswordDialog(string fileName, bool wrong)
    {
        DialogTitle = Loc.T("Pwd_Title");
        var panel = new StackPanel();
        var row = new DockPanel();
        var lockIcon = new TextBlock { Text = "", FontSize = 26, Margin = new Thickness(0, 0, 14, 0) };
        lockIcon.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        lockIcon.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        DockPanel.SetDock(lockIcon, Dock.Left);
        row.Children.Add(lockIcon);
        row.Children.Add(new TextBlock { Text = Loc.T("Pwd_Prompt", fileName), TextWrapping = TextWrapping.Wrap, MaxWidth = 300 });
        panel.Children.Add(row);
        panel.Children.Add(_box);
        if (wrong)
        {
            var err = new TextBlock { Text = Loc.T("Pwd_Wrong"), Margin = new Thickness(0, 8, 0, 0) };
            err.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
            panel.Children.Add(err);
        }
        Body = panel;
        AddButton("Pwd_Open", true, () => { _result = _box.Password; DialogResult = true; }, isDefault: true);
        AddButton("Dlg_Cancel", false, () => DialogResult = false, isCancel: true);
        Loaded += (_, _) => _box.Focus();
    }

    /// <summary>Returns the entered password, or null if cancelled.</summary>
    public static string? Ask(Window owner, string fileName, bool wrong)
    {
        var d = new PasswordDialog(fileName, wrong);
        if (owner.IsLoaded) d.Owner = owner;
        return d.ShowDialog() == true ? d._result : null;
    }
}

/// <summary>Small themed prompt for a single line of text (e.g. bookmark names).</summary>
public sealed class InputDialog : ThemedDialog
{
    private readonly TextBox _box = new() { Width = 340, Margin = new Thickness(0, 8, 0, 0) };
    private string? _result;

    private InputDialog(string title, string label, string initial)
    {
        DialogTitle = title;
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = label });
        _box.Text = initial;
        panel.Children.Add(_box);
        Body = panel;
        AddButton("Dlg_OK", true, () => { _result = _box.Text.Trim(); DialogResult = true; }, isDefault: true);
        AddButton("Dlg_Cancel", false, () => DialogResult = false, isCancel: true);
        Loaded += (_, _) => { _box.Focus(); _box.SelectAll(); };
    }

    /// <summary>Returns the entered text (trimmed, non-empty) or null if cancelled.</summary>
    public static string? Ask(Window? owner, string title, string label, string initial)
    {
        var d = new InputDialog(title, label, initial);
        if (owner != null && owner.IsLoaded) d.Owner = owner;
        return d.ShowDialog() == true && !string.IsNullOrWhiteSpace(d._result) ? d._result : null;
    }
}
