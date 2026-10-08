using System.Windows;
using System.Reflection;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using FloatingTools.App.Controls;
using FloatingTools.App.SharedUi.Text;
using FloatingTools.App.Models;

namespace FloatingTools.Tests.SharedUi.Text;

public sealed class GroupedTextUndoControllerRuntimeTests
{
    [Theory]
    [InlineData("I want to go to the store today")]
    [InlineData("אני רוצה ללכת היום לקניות")]
    [InlineData("שלום WPF 123 and hello")]
    public void BodyEditor_GroupsContinuousTypingAndRestoresThroughBothRedoShortcuts(string text) =>
        RunWithEditor(editor =>
        {
            Type(editor, text);
            var history = Assert.IsType<GroupedTextUndoController>(GroupedTextHistory.GetController(editor));
            Assert.False(editor.IsUndoEnabled);
            Assert.True(history.HandleShortcut(Key.Z, ModifierKeys.Control));
            Assert.Empty(editor.Text);
            Assert.True(history.HandleShortcut(Key.Y, ModifierKeys.Control));
            Assert.Equal(text, editor.Text);
            Assert.True(history.HandleShortcut(Key.Z, ModifierKeys.Control));
            Assert.True(history.HandleShortcut(Key.Z, ModifierKeys.Control | ModifierKeys.Shift));
            Assert.Equal(text, editor.Text);
        });

    [Fact]
    public void BodyEditor_LongParagraphHasSeveralGroupedUndoSteps() =>
        RunWithEditor(editor =>
        {
            var text = string.Concat(Enumerable.Repeat("example word and more text ", 9));
            Type(editor, text);
            var history = GroupedTextHistory.GetController(editor)!;
            var steps = 0;
            while (history.Undo()) steps++;

            Assert.InRange(steps, 3, 7);
            Assert.Empty(editor.Text);
            while (history.Redo()) { }
            Assert.Equal(text, editor.Text);
        });

    [Fact]
    public void BodyEditor_WpfUndoRedoCommandsUseGroupedHistoryDespiteNativeUndoBeingDisabled() =>
        RunWithEditor(editor =>
        {
            Type(editor, "command text");
            Assert.False(editor.IsUndoEnabled);
            Assert.True(ApplicationCommands.Undo.CanExecute(null, editor));
            ApplicationCommands.Undo.Execute(null, editor);
            Assert.Empty(editor.Text);
            Assert.True(ApplicationCommands.Redo.CanExecute(null, editor));
            ApplicationCommands.Redo.Execute(null, editor);
            Assert.Equal("command text", editor.Text);
        });

    [Fact]
    public void BodyEditor_UndoRedoUpdatesTheBoundNoteBlockWithoutLosingItsBinding() =>
        RunWithEditor(editor =>
        {
            var block = new TextNoteBlock();
            BindingOperations.SetBinding(editor, TextBox.TextProperty, new Binding(nameof(TextNoteBlock.Text))
            {
                Source = block,
                Mode = BindingMode.TwoWay,
                UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged
            });

            Type(editor, "bound note");
            Assert.Equal("bound note", block.Text);
            Assert.True(GroupedTextHistory.GetController(editor)!.Undo());
            Assert.Empty(block.Text);
            Assert.True(GroupedTextHistory.GetController(editor)!.Redo());
            Assert.Equal("bound note", block.Text);
            Assert.NotNull(BindingOperations.GetBindingExpression(editor, TextBox.TextProperty));
        });

    [Fact]
    public void BodyEditor_ClipboardCommandsCloseTypingAndEachCreateOneHistoryStep() =>
        RunWithEditor(editor =>
        {
            Type(editor, "first");
            RaisePreviewCommand(editor, ApplicationCommands.Paste);
            editor.SelectedText = " second";
            editor.Select(editor.Text.Length, 0);

            var history = GroupedTextHistory.GetController(editor)!;
            Assert.True(history.Undo());
            Assert.Equal("first", editor.Text);
            Assert.True(history.Redo());
            Assert.Equal("first second", editor.Text);

            Drain();
            editor.Select(5, 7);
            RaisePreviewCommand(editor, ApplicationCommands.Cut);
            editor.SelectedText = "";
            editor.Select(5, 0);
            Assert.True(history.Undo());
            Assert.Equal("first second", editor.Text);
            Assert.True(history.Undo());
            Assert.Equal("first", editor.Text);
        });

    [Fact]
    public void BodyEditor_CaretMoveClosesGroupAndNewTypingClearsRedoBranch() =>
        RunWithEditor(editor =>
        {
            Type(editor, "first");
            Drain();
            editor.CaretIndex = 0;
            Type(editor, "X");
            var history = GroupedTextHistory.GetController(editor)!;
            Assert.True(history.Undo());
            Assert.Equal("first", editor.Text);
            Assert.True(history.Undo());
            Assert.Empty(editor.Text);
            Assert.True(history.Redo());
            Assert.Equal("first", editor.Text);
            Type(editor, "!");
            Assert.False(history.CanRedo);
        });

    [Fact]
    public void BodyEditor_ReplacementPasteCutBackspaceAndDeleteUseNaturalSteps() =>
        RunWithEditor(editor =>
        {
            Type(editor, "helo");
            var history = GroupedTextHistory.GetController(editor)!;
            history.PrepareEdit(GroupedTextEditKind.Backspace);
            editor.Select(editor.Text.Length - 1, 1);
            editor.SelectedText = "";
            editor.Select(editor.Text.Length, 0);
            Type(editor, "lo");
            Assert.True(history.Undo());
            Assert.Empty(editor.Text);
            Assert.True(history.Redo());
            Assert.Equal("hello", editor.Text);

            Drain();
            editor.SelectAll();
            history.PrepareEdit(GroupedTextEditKind.Typing);
            editor.SelectedText = "new";
            editor.Select(3, 0);
            Assert.True(history.Undo());
            Assert.Equal("hello", editor.Text);
            Assert.True(history.Redo());

            history.PrepareEdit(GroupedTextEditKind.Paste);
            editor.SelectedText = " pasted";
            editor.Select(editor.Text.Length, 0);
            Assert.True(history.Undo());
            Assert.Equal("new", editor.Text);
            Assert.True(history.Redo());

            Drain();
            editor.Select(4, 6);
            history.PrepareEdit(GroupedTextEditKind.Cut);
            editor.SelectedText = "";
            editor.Select(4, 0);
            Assert.True(history.Undo());
            Assert.Equal("new pasted", editor.Text);

            Drain();
            editor.Select(0, 1);
            history.PrepareEdit(GroupedTextEditKind.Delete);
            editor.SelectedText = "";
            editor.Select(0, 0);
            Assert.True(history.Undo());
            Assert.Equal("new pasted", editor.Text);
        });

    [Fact]
    public void BodyEditor_HideResizeAndReloadPreserveHistoryButExternalTextClearsIt() =>
        WpfTestApplication.Run(() =>
        {
            var editor = CreateEditor();
            var window = CreateWindow(editor);
            try
            {
                window.Show();
                Type(editor, "keep history");
                var history = GroupedTextHistory.GetController(editor)!;
                window.Hide();
                window.Width = 680;
                window.Height = 300;
                window.Show();
                Assert.True(history.Undo());
                Assert.Empty(editor.Text);
                Assert.True(history.Redo());
                Assert.Equal("keep history", editor.Text);

                editor.Text = "external normalized text";
                Assert.False(history.CanUndo);
                Assert.False(history.CanRedo);
            }
            finally
            {
                window.Close();
            }
        });

    [Fact]
    public void BodyEditor_SwitchingToAnotherBlockWithIdenticalTextClearsItsHistory() =>
        RunWithEditor(editor =>
        {
            editor.DataContext = new TextNoteBlock();
            Type(editor, "same text");
            Assert.True(GroupedTextHistory.GetController(editor)!.CanUndo);

            editor.DataContext = new TextNoteBlock { Text = "same text" };
            Assert.Equal("same text", editor.Text);
            Assert.False(GroupedTextHistory.GetController(editor)!.CanUndo);
            Assert.False(GroupedTextHistory.GetController(editor)!.CanRedo);
        });

    [Fact]
    public void SearchLikeEditorRetainsNativeHistoryAndAReplacementEditorStartsEmpty() =>
        WpfTestApplication.Run(() =>
        {
            var body = CreateEditor();
            var window = CreateWindow(body);
            try
            {
                window.Show();
                Type(body, "first note");
                window.Content = CreateEditor();
                Drain();
                var replacement = (NoteDirectionalTextBox)window.Content;
                Assert.False(GroupedTextHistory.GetController(replacement)!.CanUndo);
                Assert.False(GroupedTextHistory.GetController(body)!.IsPauseTimerRunning);
            }
            finally { window.Close(); }

            var search = new NoteDirectionalTextBox();
            Assert.True(search.IsUndoEnabled);
            Assert.Null(GroupedTextHistory.GetController(search));
        });

    private static void RunWithEditor(Action<NoteDirectionalTextBox> assertion) =>
        WpfTestApplication.Run(() =>
        {
            var editor = CreateEditor();
            var window = CreateWindow(editor);
            try
            {
                window.Show();
                assertion(editor);
            }
            finally { window.Close(); }
        });

    private static NoteDirectionalTextBox CreateEditor()
    {
        var editor = new NoteDirectionalTextBox();
        GroupedTextHistory.SetIsEnabled(editor, true);
        return editor;
    }

    private static Window CreateWindow(UIElement content) => new()
    {
        Content = content, Width = 340, Height = 220,
        ShowActivated = false, ShowInTaskbar = false,
        Left = -10000, Top = -10000
    };

    private static void Type(NoteDirectionalTextBox editor, string text)
    {
        var history = GroupedTextHistory.GetController(editor)!;
        foreach (var character in text)
        {
            history.PrepareEdit(GroupedTextEditKind.Typing);
            var insertion = editor.SelectionStart;
            editor.SelectedText = character.ToString();
            editor.Select(insertion + 1, 0);
        }
    }

    private static void Drain() => Dispatcher.CurrentDispatcher.Invoke(
        DispatcherPriority.ApplicationIdle, new Action(() => { }));

    private static void RaisePreviewCommand(UIElement editor, RoutedCommand command) =>
        editor.RaiseEvent(CreatePreviewCommandArgs(command));

    private static ExecutedRoutedEventArgs CreatePreviewCommandArgs(RoutedCommand command)
    {
        // WPF constructs this event internally; invoke that constructor so the
        // test exercises the real routed-command preview path without clipboard I/O.
        var args = (ExecutedRoutedEventArgs)Activator.CreateInstance(
            typeof(ExecutedRoutedEventArgs),
            BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null,
            args: [command, null],
            culture: null)!;
        args.RoutedEvent = CommandManager.PreviewExecutedEvent;
        return args;
    }
}
