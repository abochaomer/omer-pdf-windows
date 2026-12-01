namespace OmerPDF.Rendering;

/// <summary>A node of the document outline (bookmarks) tree.</summary>
public sealed class OutlineItem
{
    public string Title { get; init; } = "";
    public int PageIndex { get; init; } = -1;
    public List<OutlineItem> Children { get; } = new();
}
