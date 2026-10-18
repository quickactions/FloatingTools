using System.Windows.Media;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Formatting;
using FloatingTools.App.Services.NotePdf;

namespace FloatingTools.App.Services;

public static class NotePdfExporter
{
    /// <summary>With the built-in Notes defaults (the app passes the user's own: WindowsNoteExportService).</summary>
    public static NoteExportResult Create(NoteDocument note) => Create(note, NoteTextDefaults.BuiltIn);

    /// <summary>
    /// The note as an A4 PDF: its content in order, laid out by WPF with the rules the Notes
    /// editor draws by, as real (searchable) text, vector formulas and images from their source
    /// files. The note's title is the PDF's title, not part of its content. Text without its own
    /// font, size or alignment uses the Notes <paramref name="defaults"/> (N7). Needs a WPF (STA)
    /// thread. A note that cannot be rendered throws <see cref="InvalidOperationException"/>, and
    /// nothing is produced.
    /// </summary>
    public static NoteExportResult Create(NoteDocument note, NoteTextDefaults defaults) => Create(note, defaults, null);

    internal static NoteExportResult Create(NoteDocument note, NoteTextDefaults defaults, Func<GlyphTypeface, bool>? canEmbedFont)
    {
        ArgumentNullException.ThrowIfNull(note);
        ArgumentNullException.ThrowIfNull(defaults);
        try
        {
            return NotePdfRenderer.Render(note, defaults, canEmbedFont).Result;
        }
        catch (Exception exception) when (exception is not (OutOfMemoryException or StackOverflowException or ThreadAbortException))
        {
            throw new InvalidOperationException("The note could not be rendered as a PDF.", exception);
        }
    }
}
