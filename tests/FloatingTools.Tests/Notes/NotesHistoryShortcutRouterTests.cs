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
