namespace OmerPDF.App.Views;

public enum ToolKind { Merge, Split, ImagesToPdf, PdfToImages, Compress, Organize, Security }

/// <summary>Entry point for the offline PDF toolkit windows (see ToolWindows.Impl.cs, OrganizeTool.cs).</summary>
public static partial class ToolWindows
{
    public static void Show(ToolKind kind, DocumentView? context)
    {
        bool handled = false;
        ShowImpl(kind, context, ref handled);
    }

    static partial void ShowImpl(ToolKind kind, DocumentView? context, ref bool handled);
}
