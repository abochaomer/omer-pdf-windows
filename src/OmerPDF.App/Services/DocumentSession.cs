using System.IO;
using System.Text.Json;
using OmerPDF.Core;
using OmerPDF.Editing;
using OmerPDF.Rendering;

namespace OmerPDF.App.Services;

/// <summary>
/// Everything about one open document: the in-memory working copy (bytes, without Omer PDF annotations),
/// the PDFium document used to display it, the editable annotations, the user's bookmarks and snapshot-based
/// undo/redo covering all of them. The file on disk is only written on Save.
///
/// Saving embeds the annotations so every viewer shows them, and also stores them inside the file; when the
/// file is opened again in Omer PDF they are lifted back out and stay fully editable.
/// <see cref="IsModified"/> compares the current state with the last saved/opened state, so undoing back to it
/// clears the flag.
/// </summary>
public sealed class DocumentSession : IDisposable
{
    private sealed record Snapshot(byte[] Bytes, List<Annotation> Annotations, List<UserBookmark> Bookmarks);

    private readonly Stack<Snapshot> _undo = new();
    private readonly Stack<Snapshot> _redo = new();
    private const int MaxUndo = 60;

    private byte[] _cleanBytes;
    private string _cleanAnnotations;
    private readonly UserBookmarkStore _bookmarkStore;

    public string FilePath { get; private set; }
    public string? Password { get; private set; }
    public byte[] Bytes { get; private set; }
    public PdfDocument Pdf { get; private set; }
    public List<Annotation> Annotations { get; private set; }
    public List<UserBookmark> Bookmarks { get; private set; }
    /// <summary>Size of the file as last read/written on disk.</summary>
    public long FileSize { get; private set; }
    /// <summary>True when editable Omer PDF annotations were restored from the file on open.</summary>
    public bool RestoredAnnotations { get; }

    public event EventHandler<PdfDocument>? DocumentReplaced;
    public event EventHandler? AnnotationsChanged;
    public event EventHandler? BookmarksChanged;
    /// <summary>Title / modified state changed.</summary>
    public event EventHandler? Changed;

    private DocumentSession(string path, byte[] bytes, PdfDocument pdf, string? password, List<Annotation> annotations, long fileSize, bool restored, UserBookmarkStore store)
    {
        FilePath = path; Bytes = bytes; Pdf = pdf; Password = password; Annotations = annotations; FileSize = fileSize;
        RestoredAnnotations = restored;
        _bookmarkStore = store;
        Bookmarks = store.Get(path);
        _cleanBytes = bytes;
        _cleanAnnotations = Serialize(annotations);
    }

    /// <summary>Opens a file. Throws <see cref="PdfPasswordException"/> if a (correct) password is needed.</summary>
    public static DocumentSession Open(string path, string? password = null, UserBookmarkStore? store = null)
    {
        var bytes = File.ReadAllBytes(path);
        password = string.IsNullOrEmpty(password) ? null : password;
        // validates the password / format first (fast, PDFium)
        using (PdfDocument.Open(bytes, path, password)) { }
        var annotations = new List<Annotation>();
        var working = bytes;
        bool restored = false;
        try
        {
            if (AnnotationWriter.TryExtract(bytes, password) is { } extracted)
            {
                working = extracted.Clean;
                annotations = extracted.Annotations;
                restored = true;
            }
        }
        catch (Exception ex) { Log.Error("Restoring editable annotations failed; opening as-is", ex); }
        var pdf = PdfDocument.Open(working, path, password);
        return new DocumentSession(path, working, pdf, password, annotations, bytes.Length, restored, store ?? UserBookmarkStore.Current);
    }

    private static string Serialize(List<Annotation> list) => JsonSerializer.Serialize(list);

    public bool IsModified => !ReferenceEquals(Bytes, _cleanBytes) || Serialize(Annotations) != _cleanAnnotations;
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    private Snapshot Current() => new(Bytes, Annotations.Select(a => a.Clone()).ToList(), Bookmarks.Select(b => b.Clone()).ToList());

    /// <summary>Call before any modification so it can be undone.</summary>
    public void Checkpoint()
    {
        _undo.Push(Current());
        if (_undo.Count > MaxUndo)
        {
            var keep = _undo.Take(MaxUndo).Reverse().ToList();
            _undo.Clear();
            foreach (var s in keep) _undo.Push(s);
        }
        _redo.Clear();
    }

    private void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

    // ------------------------------------------------------------ annotations

    public void AddAnnotation(Annotation a)
    {
        Checkpoint();
        Annotations.Add(a);
        AnnotationsChanged?.Invoke(this, EventArgs.Empty);
        RaiseChanged();
    }

    public void RemoveAnnotation(Annotation a)
    {
        Checkpoint();
        Annotations.RemoveAll(x => x.Id == a.Id);
        AnnotationsChanged?.Invoke(this, EventArgs.Empty);
        RaiseChanged();
    }

    /// <summary>Replaces an annotation with an edited copy (move, resize, text edit, colour).</summary>
    public void UpdateAnnotation(Annotation updated, bool checkpoint = true)
    {
        if (checkpoint) Checkpoint();
        int i = Annotations.FindIndex(x => x.Id == updated.Id);
        if (i >= 0) Annotations[i] = updated; else Annotations.Add(updated);
        AnnotationsChanged?.Invoke(this, EventArgs.Empty);
        RaiseChanged();
    }

    // ------------------------------------------------------------ user bookmarks (undoable, stored in bookmarks.json)

    public UserBookmark AddBookmark(string name, int page)
    {
        Checkpoint();
        var b = new UserBookmark { Name = name, Page = page };
        Bookmarks.Add(b);
        Bookmarks = Bookmarks.OrderBy(x => x.Page).ThenBy(x => x.Created).ToList();
        BookmarksUpdated();
        return b;
    }

    public void RenameBookmark(Guid id, string name)
    {
        var b = Bookmarks.FirstOrDefault(x => x.Id == id);
        if (b == null || b.Name == name) return;
        Checkpoint();
        b.Name = name;
        BookmarksUpdated();
    }

    public void RemoveBookmark(Guid id)
    {
        if (Bookmarks.All(x => x.Id != id)) return;
        Checkpoint();
        Bookmarks.RemoveAll(x => x.Id == id);
        BookmarksUpdated();
    }

    private void BookmarksUpdated()
    {
        // bookmarks describe the file on disk: persist now only if the pages match it, otherwise on Save
        if (ReferenceEquals(Bytes, _cleanBytes)) _bookmarkStore.Set(FilePath, Bookmarks);
        BookmarksChanged?.Invoke(this, EventArgs.Empty);
        RaiseChanged();
    }

    // ------------------------------------------------------------ page operations

    /// <summary>Applies a page re-ordering (also deletes, duplicates and rotations) to the working copy.</summary>
    public void ApplyPageOrder(IReadOnlyList<PageSpec> specs)
    {
        var newBytes = PdfEditor.ApplyPageOrder(Bytes, Password, specs);
        Checkpoint();
        // annotations and bookmarks follow their page (first occurrence); those on deleted pages are dropped
        int NewIndex(int oldPage) => specs.Select((s, i) => (s, i)).Where(x => x.s.Source == oldPage).Select(x => x.i).DefaultIfEmpty(-1).First();
        var remapped = new List<Annotation>();
        foreach (var a in Annotations)
        {
            int target = NewIndex(a.Page);
            if (target < 0) continue;
            var c = a.Clone(); c.Page = target; remapped.Add(c);
        }
        Annotations = remapped;
        Bookmarks = Bookmarks.Select(b => { var c = b.Clone(); c.Page = NewIndex(b.Page); return c; }).Where(b => b.Page >= 0).ToList();
        ReplaceBytes(newBytes);
        AnnotationsChanged?.Invoke(this, EventArgs.Empty);
        BookmarksChanged?.Invoke(this, EventArgs.Empty);
        RaiseChanged();
    }

    public void RotatePages(IEnumerable<int> pages, int degrees)
    {
        var set = pages.ToHashSet();
        ApplyPageOrder(Enumerable.Range(0, Pdf.PageCount).Select(i => new PageSpec(i, set.Contains(i) ? degrees : 0)).ToList());
    }

    public void DeletePages(IEnumerable<int> pages)
    {
        var set = pages.ToHashSet();
        var specs = Enumerable.Range(0, Pdf.PageCount).Where(i => !set.Contains(i)).Select(i => new PageSpec(i)).ToList();
        if (specs.Count == 0) throw new PdfEditException(PdfError.KeepOnePage);
        ApplyPageOrder(specs);
    }

    public void DuplicatePages(IEnumerable<int> pages)
    {
        var set = pages.ToHashSet();
        var specs = new List<PageSpec>();
        for (int i = 0; i < Pdf.PageCount; i++) { specs.Add(new PageSpec(i)); if (set.Contains(i)) specs.Add(new PageSpec(i)); }
        ApplyPageOrder(specs);
    }

    public void MovePage(int from, int to)
    {
        var order = Enumerable.Range(0, Pdf.PageCount).ToList();
        order.RemoveAt(from);
        order.Insert(Math.Clamp(to, 0, order.Count), from);
        ApplyPageOrder(order.Select(i => new PageSpec(i)).ToList());
    }

    private void ReplaceBytes(byte[] bytes)
    {
        var old = Pdf;
        Bytes = bytes;
        Pdf = PdfDocument.Open(bytes, FilePath, Password);
        DocumentReplaced?.Invoke(this, Pdf);
        old.Dispose();
    }

    // ------------------------------------------------------------ undo / redo

    public void Undo() => Restore(_undo, _redo);
    public void Redo() => Restore(_redo, _undo);

    private void Restore(Stack<Snapshot> from, Stack<Snapshot> to)
    {
        if (from.Count == 0) return;
        to.Push(Current());
        var s = from.Pop();
        Annotations = s.Annotations.Select(a => a.Clone()).ToList();
        Bookmarks = s.Bookmarks.Select(b => b.Clone()).ToList();
        if (!ReferenceEquals(s.Bytes, Bytes)) ReplaceBytes(s.Bytes);
        if (ReferenceEquals(Bytes, _cleanBytes)) _bookmarkStore.Set(FilePath, Bookmarks);
        AnnotationsChanged?.Invoke(this, EventArgs.Empty);
        BookmarksChanged?.Invoke(this, EventArgs.Empty);
        RaiseChanged();
    }

    // ------------------------------------------------------------ saving

    /// <summary>Flattened copy (annotations drawn, no editable data) - used by tools and printing.</summary>
    public byte[] BuildOutput() => AnnotationWriter.Apply(Bytes, Password, Annotations, keepEditable: false);

    /// <summary>
    /// Writes the document (annotations embedded and kept editable) to <paramref name="path"/> (default: current
    /// file). The write is atomic: a temp file is written then moved over the target.
    /// </summary>
    public void Save(string? path = null)
    {
        path ??= FilePath;
        var output = AnnotationWriter.Apply(Bytes, Password, Annotations, keepEditable: true);
        var tmp = path + ".omerpdf.tmp";
        File.WriteAllBytes(tmp, output);
        File.Move(tmp, path, overwrite: true);
        FilePath = path;
        FileSize = output.Length;
        // the current state is now the saved state (no reload needed: Bytes stay the clean base)
        _cleanBytes = Bytes;
        _cleanAnnotations = Serialize(Annotations);
        _bookmarkStore.Set(FilePath, Bookmarks);
        RaiseChanged();
    }

    public void Dispose() => Pdf.Dispose();
}
