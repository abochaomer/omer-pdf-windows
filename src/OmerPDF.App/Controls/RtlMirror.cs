using System.Windows;
using System.Windows.Media;
using OmerPDF.App.Services;

namespace OmerPDF.App.Controls;

/// <summary>
/// Attached property for directional icons (undo, redo, arrows): when the UI is Arabic (right-to-left) the
/// element is mirrored horizontally with a ScaleX=-1 render transform; in English it is shown as designed.
/// Usage: c:RtlMirror.IsEnabled="True"
/// </summary>
public static class RtlMirror
{
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(RtlMirror), new PropertyMetadata(false, OnChanged));

    public static bool GetIsEnabled(DependencyObject d) => (bool)d.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(DependencyObject d, bool value) => d.SetValue(IsEnabledProperty, value);

    private static readonly List<WeakReference<UIElement>> Elements = new();

    static RtlMirror() => Loc.LanguageChanged += (_, _) =>
    {
        Elements.RemoveAll(w => !w.TryGetTarget(out _));
        foreach (var w in Elements) if (w.TryGetTarget(out var e)) Apply(e);
    };

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement el || !(bool)e.NewValue) return;
        Elements.Add(new WeakReference<UIElement>(el));
        Apply(el);
    }

    private static void Apply(UIElement e)
    {
        e.RenderTransformOrigin = new Point(0.5, 0.5);
        e.RenderTransform = Loc.FlowDirection == FlowDirection.RightToLeft ? new ScaleTransform(-1, 1) : Transform.Identity;
    }
}
