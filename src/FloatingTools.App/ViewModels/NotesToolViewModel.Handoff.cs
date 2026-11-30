using FloatingTools.App.Models;
using FloatingTools.App.Notes.MathInput;
using FloatingTools.App.Services.Operations;

namespace FloatingTools.App.ViewModels;

/// <summary>Text from another tool becoming a note.</summary>
public partial class NotesToolViewModel
{
    /// <summary>
    /// A new note holding <paramref name="text"/> as plain paragraphs (no formatting, "$" kept
    /// as text, never read as a formula), titled from its first line and opened. The note the
    /// user was in is saved and left as it was: nothing existing is overwritten.
    /// </summary>
    public async Task<OperationResult<Guid>> AddTextNoteAsync(string text, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(text))
            return OperationResult<Guid>.Failure(OperationStatus.InvalidInput, "There is no text to add.");
        if (IsReadOnly || HasLoadFailure)
            return OperationResult<Guid>.Failure(OperationStatus.Unavailable, "Notes cannot be changed right now.");
        cancellationToken.ThrowIfCancellationRequested();

        var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Trim();
        var content = InlineMathText.Serialize([new InlineTextSpan(normalized)]);
        var block = new TextNoteBlock
        {
            MathEscapes = content.Escapes,
            Text = content.Text
        };
        try
        {
            ShowNotePage();
            var note = await _collection.AddImportedNoteAsync([block], "Captured text");
            return OperationResult<Guid>.Success(note.Id);
        }
        catch (Exception)
        {
            return OperationResult<Guid>.Failure(OperationStatus.Failed, "Could not add the note.");
        }
    }
}
