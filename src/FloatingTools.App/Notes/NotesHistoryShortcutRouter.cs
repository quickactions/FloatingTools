using System.Windows.Input;

namespace FloatingTools.App.Notes;

public enum NotesHistoryAction
{
    None,
    NativeUndo,
    NativeRedo,
    DocumentUndo,
    DocumentRedo
}

public static class NotesHistoryShortcutRouter
{
    public static NotesHistoryAction Route(
        Key key,
        ModifierKeys modifiers,
        bool isTextInputFocused,
        bool isNoteTextEditor,
        bool canDocumentUndo,
        bool canDocumentRedo,
        bool isTableCellEditor = false)
    {
        var undo = key == Key.Z && modifiers == ModifierKeys.Control;
        var redo = (key == Key.Y && modifiers == ModifierKeys.Control)
            || (key == Key.Z && modifiers == (ModifierKeys.Control | ModifierKeys.Shift));
        if (!undo && !redo) return NotesHistoryAction.None;

        // In a table cell, a structural step (a row or column added or removed) that no text edit
        // has followed is the latest change: the document history undoes it. Any text edit since
        // makes the step stale (it can no longer act), and the cell's own text history owns the key.
        if (isTextInputFocused && isTableCellEditor)
        {
            if (undo && canDocumentUndo) return NotesHistoryAction.DocumentUndo;
            if (redo && canDocumentRedo) return NotesHistoryAction.DocumentRedo;
        }

        if (isTextInputFocused)
        {
            if (undo) return NotesHistoryAction.NativeUndo;
            return modifiers == ModifierKeys.Control || isNoteTextEditor
                ? NotesHistoryAction.NativeRedo
                : NotesHistoryAction.None;
        }

        if (undo && canDocumentUndo) return NotesHistoryAction.DocumentUndo;
        if (redo && canDocumentRedo) return NotesHistoryAction.DocumentRedo;
        return NotesHistoryAction.None;
    }
}
