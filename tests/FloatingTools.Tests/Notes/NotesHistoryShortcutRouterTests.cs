using System.Windows.Input;
using FloatingTools.App.Notes;

namespace FloatingTools.Tests.Notes;

public sealed class NotesHistoryShortcutRouterTests
{
    [Theory]
    [InlineData(Key.Z, ModifierKeys.Control, true, false, NotesHistoryAction.NativeUndo)]
    [InlineData(Key.Y, ModifierKeys.Control, true, false, NotesHistoryAction.NativeRedo)]
    [InlineData(Key.Z, ModifierKeys.Control | ModifierKeys.Shift, true, true, NotesHistoryAction.NativeRedo)]
    [InlineData(Key.Z, ModifierKeys.Control | ModifierKeys.Shift, true, false, NotesHistoryAction.None)]
    [InlineData(Key.Z, ModifierKeys.Control, false, false, NotesHistoryAction.DocumentUndo)]
    [InlineData(Key.Y, ModifierKeys.Control, false, false, NotesHistoryAction.DocumentRedo)]
    [InlineData(Key.Z, ModifierKeys.Control | ModifierKeys.Shift, false, false, NotesHistoryAction.DocumentRedo)]
    [InlineData(Key.N, ModifierKeys.Control, false, false, NotesHistoryAction.None)]
    [InlineData(Key.N, ModifierKeys.Control | ModifierKeys.Shift, false, false, NotesHistoryAction.None)]
    public void Route_KeepsTextHistorySeparateFromDocumentHistory(
        Key key, ModifierKeys modifiers, bool textFocused, bool noteEditor, NotesHistoryAction expected)
    {
        Assert.Equal(expected, NotesHistoryShortcutRouter.Route(
            key, modifiers, textFocused, noteEditor, true, true));
    }

    [Theory]
    // A table structure step no typing has followed: the document history owns the key.
    [InlineData(Key.Z, ModifierKeys.Control, true, false, NotesHistoryAction.DocumentUndo)]
    [InlineData(Key.Y, ModifierKeys.Control, false, true, NotesHistoryAction.DocumentRedo)]
    [InlineData(Key.Z, ModifierKeys.Control | ModifierKeys.Shift, false, true, NotesHistoryAction.DocumentRedo)]
    // Typed since (the step is stale, it cannot act): the cell's own text history.
    [InlineData(Key.Z, ModifierKeys.Control, false, false, NotesHistoryAction.NativeUndo)]
    [InlineData(Key.Y, ModifierKeys.Control, false, false, NotesHistoryAction.NativeRedo)]
    [InlineData(Key.Z, ModifierKeys.Control | ModifierKeys.Shift, false, false, NotesHistoryAction.NativeRedo)]
    public void InATableCell_TheLatestHistoryOwnsTheKey(
        Key key, ModifierKeys modifiers, bool canDocumentUndo, bool canDocumentRedo, NotesHistoryAction expected)
    {
        Assert.Equal(expected, NotesHistoryShortcutRouter.Route(
            key, modifiers, isTextInputFocused: true, isNoteTextEditor: true, canDocumentUndo, canDocumentRedo, isTableCellEditor: true));
        // Outside a table nothing changes: a focused editor's text history always owns the key.
        Assert.NotEqual(NotesHistoryAction.DocumentUndo, NotesHistoryShortcutRouter.Route(
            key, modifiers, isTextInputFocused: true, isNoteTextEditor: true, canDocumentUndo, canDocumentRedo));
    }

    [Fact]
    public void ExhaustedTextHistory_NeverFallsThroughToStructuralUndo()
    {
        // Native CanUndo is deliberately not an input: exhausted native history
        // must not change the routing decision.
        Assert.Equal(NotesHistoryAction.NativeUndo, NotesHistoryShortcutRouter.Route(
            Key.Z, ModifierKeys.Control, true, false, true, true));
    }

    [Fact]
    public void UnavailableStructuralHistory_DoesNothing()
    {
        Assert.Equal(NotesHistoryAction.None, NotesHistoryShortcutRouter.Route(
            Key.Z, ModifierKeys.Control, false, false, false, true));
        Assert.Equal(NotesHistoryAction.None, NotesHistoryShortcutRouter.Route(
            Key.Y, ModifierKeys.Control, false, false, true, false));
    }
}
