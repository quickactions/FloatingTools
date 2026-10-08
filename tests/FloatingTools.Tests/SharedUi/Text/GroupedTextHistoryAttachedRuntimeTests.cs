using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using FloatingTools.App.Controls;
using FloatingTools.App.SharedUi.Text;

namespace FloatingTools.Tests.SharedUi.Text;

public sealed class GroupedTextHistoryAttachedRuntimeTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void PlainDirectionalAndNotesEditorsShareTheSameHistory(int editorKind) =>
        WpfTestApplication.Run(() =>
        {
            TextBox editor = editorKind switch
            {
                0 => new TextBox(),
                1 => new DirectionalTextBox(),
                _ => new NoteDirectionalTextBox()
            };
            GroupedTextHistory.SetIsEnabled(editor, true);
            var window = Show(editor);
            try
            {
                Type(editor, "שלום WPF words");
                var controller = Assert.IsType<GroupedTextUndoController>(
                    GroupedTextHistory.GetController(editor));
                Assert.False(editor.IsUndoEnabled);
                Assert.True(controller.Undo());
                Assert.Empty(editor.Text);
                Assert.True(controller.Redo());
                Assert.Equal("שלום WPF words", editor.Text);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void SubmitClearIsNotRecordedAndShiftEnterNewlineCanBeUndone() =>
        WpfTestApplication.Run(() =>
        {
            var editor = new TextBox { AcceptsReturn = true };
            GroupedTextHistory.SetEnterMode(editor, GroupedTextEnterMode.Submit);
            GroupedTextHistory.SetIsEnabled(editor, true);
            var window = Show(editor);
            try
            {
                Type(editor, "draft");
                var controller = GroupedTextHistory.GetController(editor)!;
                GroupedTextHistory.CloseGroup(editor);
                controller.PrepareEdit(GroupedTextEditKind.Enter);
                editor.SelectedText = "\n";
                editor.Select(editor.Text.Length, 0);
                Assert.True(controller.Undo());
                Assert.Equal("draft", editor.Text);

                editor.Text = string.Empty; // Existing submit handler clears the bound draft.
                Assert.False(controller.CanUndo);
                Assert.False(controller.CanRedo);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void ImplausibleChangeAfterTypingIntentResetsHistory() =>
        WpfTestApplication.Run(() =>
        {
            var editor = new TextBox();
            GroupedTextHistory.SetIsEnabled(editor, true);
            var window = Show(editor);
            try
            {
                Type(editor, "user input");
                var controller = GroupedTextHistory.GetController(editor)!;
                controller.PrepareEdit(GroupedTextEditKind.Typing);
                editor.Text = "programmatic replacement";
                Assert.False(controller.CanUndo);
                Assert.False(controller.CanRedo);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void ExplicitExternalReplacementIsOneUndoableGroup() =>
        WpfTestApplication.Run(() =>
        {
            var editor = new TextBox();
            GroupedTextHistory.SetIsEnabled(editor, true);
            var window = Show(editor);
            try
            {
                Type(editor, "previous draft");
                GroupedTextHistory.ExternalChange(editor, recordAsGroup: true);
                editor.Text = "captured text";
                var controller = GroupedTextHistory.GetController(editor)!;
                Assert.True(controller.Undo());
                Assert.Equal("previous draft", editor.Text);
                Assert.True(controller.Redo());
                Assert.Equal("captured text", editor.Text);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void NoOpExternalIntentDoesNotClaimLaterUserTyping() =>
        WpfTestApplication.Run(() =>
        {
            var editor = new TextBox();
            GroupedTextHistory.SetIsEnabled(editor, true);
            var window = Show(editor);
            try
            {
                Type(editor, "original");
                var controller = GroupedTextHistory.GetController(editor)!;
                GroupedTextHistory.ExternalChange(editor, recordAsGroup: true);
                editor.Text = "original";

                controller.PrepareEdit(GroupedTextEditKind.Typing);
                editor.Select(editor.Text.Length, 0);
                editor.SelectedText = "!";
                editor.Select(editor.Text.Length, 0);
                controller.PrepareEdit(GroupedTextEditKind.Typing);
                editor.SelectedText = "?";
                editor.Select(editor.Text.Length, 0);

                Assert.True(controller.Undo());
                Assert.Equal("original", editor.Text);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void ReadOnlyAndDisabledEditorsHaveNoController() =>
        WpfTestApplication.Run(() =>
        {
            var editor = new TextBox { IsReadOnly = true };
            GroupedTextHistory.SetIsEnabled(editor, true);
            Assert.Null(GroupedTextHistory.GetController(editor));

            editor.IsReadOnly = false;
            Assert.NotNull(GroupedTextHistory.GetController(editor));
            Assert.False(editor.IsUndoEnabled);
            editor.IsReadOnly = true;
            Assert.Null(GroupedTextHistory.GetController(editor));
            Assert.True(editor.IsUndoEnabled);

            editor.IsReadOnly = false;
            GroupedTextHistory.SetIsEnabled(editor, false);
            Assert.Null(GroupedTextHistory.GetController(editor));
            Assert.True(editor.IsUndoEnabled);
        });

    private static Window Show(TextBox editor)
    {
        var window = new Window
        {
            Content = editor, Width = 340, Height = 220,
            ShowActivated = false, ShowInTaskbar = false,
            Left = -10000, Top = -10000
        };
        window.Show();
        return window;
    }

    private static void Type(TextBox editor, string text)
    {
        var controller = GroupedTextHistory.GetController(editor)!;
        foreach (var character in text)
        {
            controller.PrepareEdit(GroupedTextEditKind.Typing);
            var insertion = editor.SelectionStart;
            editor.SelectedText = character.ToString();
            editor.Select(insertion + 1, 0);
        }
        editor.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => { }));
    }
}
