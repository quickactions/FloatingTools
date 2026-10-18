using System.Diagnostics;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Formatting;

namespace FloatingTools.App.Services.NotePdf;

/// <summary>Where the time of one export went, and how big the result is.</summary>
internal readonly record struct NotePdfRenderMetrics(
    int Pages,
    long BuildMilliseconds,
    long LayoutMilliseconds,
    long RecordMilliseconds,
    long WriteMilliseconds,
    long TotalMilliseconds,
    int Bytes);

internal sealed record NotePdfRender(NoteExportResult Result, NotePdfRenderMetrics Metrics);

/// <summary>
/// The Notes PDF export. WPF owns the layout: the note becomes one FlowDocument (the editor's
/// own presentation rules), WPF shapes its text, orders its bidi runs, wraps its lines and paginates
/// it onto A4 pages. Each page's drawing is then read out of WPF and written by Skia's PDF
/// backend: text as real, searchable text in embedded subset fonts; formulas as vector
/// geometry; images from their source bytes; links as annotations. The whole PDF is made in
/// memory, so a failure leaves nothing half-written.
/// </summary>
internal static class NotePdfRenderer
{
    public static NotePdfRender Render(NoteDocument note, NoteTextDefaults defaults, Func<GlyphTypeface, bool>? canEmbedFont = null)
    {
        var total = Stopwatch.StartNew();
        var stopwatch = Stopwatch.StartNew();
        using var source = NotePdfDocumentBuilder.Build(note, defaults);
        var build = stopwatch.ElapsedMilliseconds;

        var paginator = ((IDocumentPaginatorSource)source.Document).DocumentPaginator;
        paginator.PageSize = new Size(NotePdfLayout.PageWidthDips, NotePdfLayout.PageHeightDips);

        using var fonts = new PdfFontBook(canEmbedFont);
        var recorder = new PdfPageRecorder(fonts, source.LinkBrushes);
        var pages = new List<PdfPage>();
        long layout = 0, record = 0;
        try
        {
            // Walking the pages in order lays each one out once (counting the pages first would do it twice).
            for (var index = 0; ; index++)
            {
                stopwatch.Restart();
                using var page = paginator.GetPage(index);
                layout += stopwatch.ElapsedMilliseconds;
                if (page == DocumentPage.Missing) break;

                stopwatch.Restart();
                pages.Add(recorder.Record(page.Visual));
                record += stopwatch.ElapsedMilliseconds;
            }

            stopwatch.Restart();
            var info = new PdfDocumentInfo(GetTitle(note), "FloatingTools", "FloatingTools");
            var bytes = SkiaPdfWriter.Write(pages, fonts, info);
            var write = stopwatch.ElapsedMilliseconds;

            var metrics = new NotePdfRenderMetrics(pages.Count, build, layout, record, write, total.ElapsedMilliseconds, bytes.Length);
            return new NotePdfRender(new NoteExportResult(bytes, source.HasMissingOrUnreadableImages), metrics);
        }
        finally
        {
            foreach (var page in pages) page.Dispose();
        }
    }

    /// <summary>The note's title is the PDF's title (and its file name), never its content.</summary>
    internal static string GetTitle(NoteDocument note) =>
        string.IsNullOrWhiteSpace(note.Title) ? "Untitled note" : note.Title.Trim();
}
