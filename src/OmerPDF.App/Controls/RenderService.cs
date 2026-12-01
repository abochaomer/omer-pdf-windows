using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OmerPDF.Core;
using OmerPDF.Rendering;

namespace OmerPDF.App.Controls;

/// <summary>One unit of rendering work. The callback runs on the UI thread with a frozen bitmap.</summary>
public sealed class RenderRequest
{
    public required PdfDocument Document { get; init; }
    public required int PageIndex { get; init; }
    /// <summary>Size of the whole page in device pixels.</summary>
    public required int FullWidth { get; init; }
    public required int FullHeight { get; init; }
    /// <summary>Part of the page to render (device pixels). Defaults to the whole page.</summary>
    public int ClipX { get; init; }
    public int ClipY { get; init; }
    public int ClipWidth { get; init; }
    public int ClipHeight { get; init; }
    public int Rotation { get; init; }
    public ReadingMode Mode { get; init; }
    public double DpiScale { get; init; } = 1;
    /// <summary>Lower runs first.</summary>
    public int Priority { get; init; }
    /// <summary>Returns false if the result is no longer wanted (checked before and after rendering).</summary>
    public required Func<bool> IsWanted { get; init; }
    public required Action<BitmapSource> Completed { get; init; }
}

/// <summary>
/// Single background thread that renders pages. PDFium is single-threaded anyway, so one worker gives
/// maximum throughput without lock contention and keeps the UI thread free. Requests are prioritised
/// (visible pages first) and stale ones are skipped.
/// </summary>
public sealed class RenderService
{
    public static RenderService Instance { get; } = new();

    private readonly object _gate = new();
    private readonly List<RenderRequest> _queue = new();
    private readonly Thread _thread;
    private readonly Dispatcher _ui;

    private RenderService()
    {
        _ui = Dispatcher.CurrentDispatcher;
        _thread = new Thread(Loop) { IsBackground = true, Name = "OmerPDF Render", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    public void Enqueue(RenderRequest request)
    {
        lock (_gate)
        {
            _queue.Add(request);
            Monitor.Pulse(_gate);
        }
    }

    /// <summary>Drops queued requests that are no longer wanted (cheap; called after big scrolls/zooms).</summary>
    public void Prune()
    {
        lock (_gate) _queue.RemoveAll(r => !SafeWanted(r));
    }

    private static bool SafeWanted(RenderRequest r)
    {
        try { return !r.Document.IsDisposed && r.IsWanted(); } catch { return false; }
    }

    private void Loop()
    {
        while (true)
        {
            RenderRequest? job;
            lock (_gate)
            {
                while (_queue.Count == 0) Monitor.Wait(_gate);
                int best = 0;
                for (int i = 1; i < _queue.Count; i++) if (_queue[i].Priority < _queue[best].Priority) best = i;
                job = _queue[best];
                _queue.RemoveAt(best);
            }
            // IsWanted touches UI state: evaluate it on the UI thread.
            bool wanted = false;
            try { wanted = _ui.Invoke(() => SafeWanted(job)); } catch { }
            if (!wanted) continue;
            try
            {
                int cw = job.ClipWidth > 0 ? job.ClipWidth : job.FullWidth;
                int ch = job.ClipHeight > 0 ? job.ClipHeight : job.FullHeight;
                if (cw <= 0 || ch <= 0) continue;
                var buffer = job.Document.Render(job.PageIndex, job.FullWidth, job.FullHeight, job.Rotation, job.ClipX, job.ClipY, cw, ch);
                if (job.Mode != ReadingMode.Normal)
                {
                    var t = job.Document.GetTransform(job.PageIndex, job.Rotation);
                    var rects = job.Document.GetImageRects(job.PageIndex).Select(r =>
                    {
                        var d = t.ToDevice(r);
                        return new RectD(d.X * job.FullWidth - job.ClipX, d.Y * job.FullHeight - job.ClipY,
                                         d.Width * job.FullWidth, d.Height * job.FullHeight);
                    }).ToList();
                    ColorFilter.Apply(buffer, cw, ch, job.Mode, rects);
                }
                double dpi = 96 * job.DpiScale;
                var bmp = BitmapSource.Create(cw, ch, dpi, dpi, PixelFormats.Bgra32, null, buffer, cw * 4);
                bmp.Freeze();
                _ui.BeginInvoke(() => { if (SafeWanted(job)) job.Completed(bmp); }, DispatcherPriority.Render);
            }
            catch (ObjectDisposedException) { }
            catch (Exception ex) { Log.Error($"Render failed (page {job.PageIndex + 1})", ex); }
        }
    }
}
