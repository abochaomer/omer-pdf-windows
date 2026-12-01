using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OmerPDF.App.Views;
using OmerPDF.Core;

namespace OmerPDF.App.Services;

/// <summary>
/// Development self-check: OmerPDF.exe --ui-snapshot outDir a.pdf b.pdf
/// Opens the files, puts every document in the review-round state (bookmarks sidebar with a bookmark, two-page
/// book layout, text tool with the font picker) in Arabic and in English, plus the print options dialog, and
/// saves each window as a PNG. Nothing the user has saved is changed (the test bookmark is removed, the language
/// setting is not written).
/// </summary>
public static class UiSnapshot
{
    public static async Task RunAsync(MainWindow window, string outDir, string[] files)
    {
        Directory.CreateDirectory(outDir);
        var startLang = Loc.Language;
        try
        {
            foreach (var f in files) window.OpenFile(f);
            await Task.Delay(1500);
            foreach (var lang in new[] { AppLanguage.Arabic, AppLanguage.English })
            {
                Loc.Apply(lang);
                foreach (var tab in window.Tabs.OfType<ViewModels.DocumentTabViewModel>().ToList())
                {
                    window.Select(tab);
                    await Task.Delay(400);
                    var doc = window.ActiveDocument!;
                    var bm = doc.Session.AddBookmark(lang == AppLanguage.Arabic ? "الفصل الأول" : "Chapter one", Math.Min(1, doc.Session.Pdf.PageCount - 1));
                    doc.UiTestState();
                    await Task.Delay(2500);
                    Save(window, Path.Combine(outDir, $"ui-{lang}-{Path.GetFileNameWithoutExtension(doc.Session.FilePath)}.png"));
                    doc.Session.RemoveBookmark(bm.Id);
                }
                var dlg = PrintOptionsDialog.CreateForTest(12, 2);
                dlg.Show();
                await Task.Delay(800);
                Save(dlg, Path.Combine(outDir, $"ui-{lang}-print.png"));
                dlg.Close();
            }
            Log.Info("ui-snapshot done");
        }
        catch (Exception ex) { Log.Error("ui-snapshot", ex); File.WriteAllText(Path.Combine(outDir, "ui-snapshot-error.txt"), ex.ToString()); }
        finally
        {
            Loc.Apply(startLang);
            Application.Current.Shutdown(0);
        }
    }

    private static void Save(Window w, string path)
    {
        var root = (FrameworkElement)w.Content;
        int width = (int)Math.Ceiling(root.ActualWidth), height = (int)Math.Ceiling(root.ActualHeight);
        var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        var bg = new DrawingVisual();
        using (var dc = bg.RenderOpen()) dc.DrawRectangle(w.Background ?? Brushes.White, null, new Rect(0, 0, width, height));
        rtb.Render(bg);
        rtb.Render(root);
        // RenderTargetBitmap draws a right-to-left root mirrored; flip it back so the PNG matches the screen
        BitmapSource img = w.FlowDirection == FlowDirection.RightToLeft ? new TransformedBitmap(rtb, new ScaleTransform(-1, 1)) : rtb;
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(img));
        using var fs = File.Create(path);
        enc.Save(fs);
    }
}
