using FloatingTools.App.Models;

namespace FloatingTools.App.Notes;

/// <summary>
/// Where a new image block goes, resolved when the action is invoked rather than from
/// whatever has focus when a long-running import (such as a screen capture) finishes.
/// </summary>
public abstract record NotesImageInsertionTarget
{
    private NotesImageInsertionTarget()
    {
    }

    /// <summary>At the caret or replacing the selection, splitting the text like a paste.</summary>
    public sealed record Text(TextNoteBlock Block, int SelectionStart, int SelectionLength)
        : NotesImageInsertionTarget;

    /// <summary>Directly after a structural block, such as a selected image.</summary>
    public sealed record AfterBlock(NoteBlock Block) : NotesImageInsertionTarget;

    /// <summary>An insertion zone: before <see cref="Before"/>, or at the end when null.</summary>
    public sealed record Boundary(NoteBlock? Before) : NotesImageInsertionTarget;
}
