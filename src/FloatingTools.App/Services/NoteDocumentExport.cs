using FloatingTools.App.Models;

namespace FloatingTools.App.Services;

/// <summary>
/// N9: how every export (PDF, Word, Markdown) shows a document block — one readable line with
/// its name. The document is never embedded, and no path (the original's or the Notes copy's)
/// is ever written.
/// </summary>
public static class NoteDocumentExport
{
    public static string Placeholder(DocumentNoteBlock document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return $"Document: {document.DisplayName}";
    }
}
