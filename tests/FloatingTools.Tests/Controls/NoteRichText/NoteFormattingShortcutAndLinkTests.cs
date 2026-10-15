using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Formatting;
using static FloatingTools.Tests.Controls.NoteRichText.NoteFormattingToolbarTests;

namespace FloatingTools.Tests.Controls.NoteRichText;

/// <summary>
/// N6: Ctrl+B, Ctrl+I and Ctrl+K on a real Rich Editor selection (with or without the toolbar,
/// one undo step each), and inline links: Ctrl+Click opens them through the app's launcher
/// (a recorder in tests: no browser ever opens), a plain click only places the caret.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NoteFormattingShortcutAndLinkTests
{
    // ------------------------------------------------------------------ shortcuts

    // Ctrl+B and Ctrl+I are RichTextBox's own gestures for ToggleBold and ToggleItalic (the real
    // keys are pressed in NoteFormattingToolbarRealInputTests); Ctrl+K is the editor's.
    [Fact]
    public void CtrlK_IsTheLinkCommandsGesture() =>
        Assert.Contains(NoteRichTextEditor.EditLinkCommand.InputGestures.OfType<KeyGesture>(), gesture => gesture is { Key: Key.K, Modifiers: ModifierKeys.Control });

    [Fact]
    public void CtrlB_AndCtrlI_FormatTheSelection_AsOneUndoStepEach_WithOrWithoutTheToolbar() => Run((f, editor) =>
    {
        editor.Select(32, 4);
        f.Drain();
        editor.FormattingToolbar.Dismiss(); // no toolbar: the shortcuts do not need it
        f.Drain();

        EditingCommands.ToggleBold.Execute(null, editor);
        f.Drain();
        Assert.Equal("bold[32,36)", Marks(editor));
        EditingCommands.ToggleItalic.Execute(null, editor);
        f.Drain();
        Assert.Equal("bold[32,36) italic[32,36)", Marks(editor));
        Assert.Equal((32, 4), (editor.SelectionStart, editor.SelectionLength));
        Assert.False(editor.FormattingToolbar.IsShown, "Esc holds for the same selection");


        ApplicationCommands.Undo.Execute(null, editor);
        f.Drain();
        Assert.Equal("bold[32,36)", Marks(editor));
        ApplicationCommands.Undo.Execute(null, editor);
        f.Drain();
        Assert.Equal(string.Empty, Marks(editor));
    }, new TextNoteBlock { Text = TwoLines });

    [Fact]
    public void CtrlB_WithNothingSelected_MakesTheTextTypedNextBold() => Run((f, editor) =>
    {
        editor.CaretIndex = editor.Text.Length;
        EditingCommands.ToggleBold.Execute(null, editor);
        f.Type(editor, "xy");
        Assert.EndsWith("wordsxy", f.First.Text, StringComparison.Ordinal);
        var end = editor.Text.Length;
        Assert.Equal($"bold[{end - 2},{end})", Marks(editor));
        Assert.False(editor.FormattingToolbar.IsShown);
    }, new TextNoteBlock { Text = TwoLines });

    [Fact]
    public void OtherFormattingShortcuts_AndAReadOnlyNote_ChangeNothing() => Run((f, editor) =>
    {
        editor.Select(32, 4);
        foreach (var command in new[] { EditingCommands.ToggleUnderline, EditingCommands.AlignCenter, EditingCommands.IncreaseFontSize })
        {
            Assert.False(command.CanExecute(null, editor));
            command.Execute(null, editor);
        }

        f.Drain();
        Assert.Equal(string.Empty, Marks(editor));

        editor.IsReadOnly = true;
        Assert.False(EditingCommands.ToggleBold.CanExecute(null, editor));
        Assert.False(NoteRichTextEditor.EditLinkCommand.CanExecute(null, editor));
        EditingCommands.ToggleBold.Execute(null, editor);
        f.Drain();
        Assert.Equal(string.Empty, Marks(editor));
        Assert.False(editor.FormattingToolbar.IsShown);
    }, new TextNoteBlock { Text = TwoLines });

    [Fact]
    public void CtrlK_WithASelection_OpensTheLinkField_ToolbarOrNot() => Run((f, editor) =>
    {
        editor.Select(32, 4);
        f.Drain();
        editor.FormattingToolbar.Dismiss();
        f.Drain();

        NoteRichTextEditor.EditLinkCommand.Execute(null, editor);
        f.Drain();
        var toolbar = editor.FormattingToolbar;
        Assert.True(toolbar.IsShown);
        Assert.Equal(NoteFormattingToolbar.ToolbarFlyout.Link, toolbar.OpenFlyout);
        Assert.True(toolbar.LinkField.IsKeyboardFocused);

        toolbar.LinkField.Text = "https://example.com/k";
        NoteFormattingToolbarActionTests.Key(f, toolbar.LinkField, Key.Enter);
        Assert.Equal("link[32,36)https://example.com/k", Marks(editor));
        ApplicationCommands.Undo.Execute(null, editor);
        f.Drain();
        Assert.Equal(string.Empty, Marks(editor));
    }, new TextNoteBlock { Text = TwoLines });

    [Fact]
    public void CtrlK_InsideALink_EditsThatLink_ElsewhereItDoesNothing() => Run((f, editor) =>
    {
        editor.CaretIndex = 34; // inside "Bold", which is linked
        NoteRichTextEditor.EditLinkCommand.Execute(null, editor);
        f.Drain();
        var toolbar = editor.FormattingToolbar;
        Assert.Equal((32, 4), (editor.SelectionStart, editor.SelectionLength)); // the whole link
        Assert.Equal(NoteFormattingToolbar.ToolbarFlyout.Link, toolbar.OpenFlyout);
        Assert.Equal("https://linked.example/", toolbar.LinkField.Text);
        NoteFormattingToolbarActionTests.Key(f, toolbar.LinkField, Key.Escape);

        editor.CaretIndex = 10; // plain text, nothing selected: no empty link text is ever added
        var text = f.First.Text;
        NoteRichTextEditor.EditLinkCommand.Execute(null, editor);
        f.Drain();
        Assert.Equal(NoteFormattingToolbar.ToolbarFlyout.None, toolbar.OpenFlyout);
        Assert.False(toolbar.IsShown);
        Assert.Equal(text, f.First.Text);
        Assert.Equal("link[32,36)https://linked.example/", Marks(editor));
    }, NoteRichTextFormattingTests.Formatted(TwoLines, [NoteTextMark.Link(32, 4, "https://linked.example/")]));

    // ------------------------------------------------------------------ keyboard access

    [Fact]
    public void KeyboardMode_TheStripIsReachable_EnterActs_ArrowsMove_EscGoesBackToTheText() => Run((f, editor) =>
    {
        editor.Select(32, 4);
        f.Drain();
        var toolbar = editor.FormattingToolbar;
        Assert.False(toolbar.BoldButton.Focusable, "a click never takes the keyboard from the text");

        Assert.True(toolbar.EnterKeyboardMode()); // what Alt+F10 does
        f.Drain();
        Assert.True(toolbar.BoldButton.IsKeyboardFocused);
        Assert.True(toolbar.IsShown);

        NoteFormattingToolbarActionTests.Key(f, toolbar.BoldButton, Key.Enter);
        Assert.Equal("bold[32,36)", Marks(editor));
        Assert.True(toolbar.BoldButton.IsKeyboardFocused, "the keyboard stays on the toolbar");

        NoteFormattingToolbarActionTests.Key(f, toolbar.BoldButton, Key.Right);
        Assert.True(toolbar.ItalicButton.IsKeyboardFocused);

        // A list opened from the keyboard takes it; Enter applies the focused row.
        toolbar.SizeButton.Focus();
        NoteFormattingToolbarActionTests.Key(f, toolbar.SizeButton, Key.Enter);
        Assert.Equal(NoteFormattingToolbar.ToolbarFlyout.Size, toolbar.OpenFlyout);
        var focused = Assert.IsType<NoteFormattingToolbarButton>(Keyboard.FocusedElement);
        Assert.Equal("Default (11.25)", ((NoteFormattingToolbar.ToolbarOption)focused.DataContext).Label);
        NoteFormattingToolbarActionTests.Key(f, focused, Key.Down);
        var next = Assert.IsType<NoteFormattingToolbarButton>(Keyboard.FocusedElement);
        Assert.Equal("8", ((NoteFormattingToolbar.ToolbarOption)next.DataContext).Label);
        NoteFormattingToolbarActionTests.Key(f, next, Key.Escape); // Esc closes the list first
        Assert.Equal(NoteFormattingToolbar.ToolbarFlyout.None, toolbar.OpenFlyout);
        Assert.True(toolbar.SizeButton.IsKeyboardFocused);

        NoteFormattingToolbarActionTests.Key(f, toolbar.SizeButton, Key.Escape); // then back to the text
        Assert.True(editor.IsKeyboardFocusWithin);
        Assert.False(toolbar.IsKeyboardMode);
        Assert.False(toolbar.BoldButton.Focusable);
        Assert.Equal((32, 4), (editor.SelectionStart, editor.SelectionLength));
        Assert.True(toolbar.IsShown);
    }, new TextNoteBlock { Text = TwoLines });

    // ------------------------------------------------------------------ opening links

    private static Point PointOn(NoteRichTextEditor editor, int savedOffset)
    {
        editor.CaretIndex = savedOffset;
        var from = editor.CaretPosition.GetCharacterRect(LogicalDirection.Forward);
        editor.CaretIndex = savedOffset + 1;
        var to = editor.CaretPosition.GetCharacterRect(LogicalDirection.Backward);
        return new Point((from.Left + to.Left) / 2, (from.Top + from.Bottom) / 2);
    }

    [Fact]
    public void CtrlClick_OpensTheLink_APlainClickOnlyPlacesTheCaret() => Run((f, editor) =>
    {
        TestLinkLauncher.Instance.Clear();
        var point = PointOn(editor, 33);
        editor.CaretIndex = 5;
        f.Drain();

        Assert.False(editor.TryOpenLinkAt(point, 1, ModifierKeys.None), "a plain click is a caret click");
        Assert.False(editor.TryOpenLinkAt(point, 2, ModifierKeys.Control), "a double-click is not an open");
        Assert.Empty(TestLinkLauncher.Instance.Opened);

        Assert.True(editor.TryOpenLinkAt(point, 1, ModifierKeys.Control));
        Assert.Equal(["https://linked.example/"], TestLinkLauncher.Instance.Opened);
        Assert.Equal(5, editor.CaretIndex); // the Ctrl+Click did nothing else

        // Off the link, Ctrl+Click is an ordinary click.
        Assert.False(editor.TryOpenLinkAt(PointOn(editor, 2), 1, ModifierKeys.Control));
        Assert.Single(TestLinkLauncher.Instance.Opened);
    }, NoteRichTextFormattingTests.Formatted(TwoLines, [NoteTextMark.Link(32, 4, "https://linked.example/")]));

    [Fact]
    public void HoveringALink_SaysHowToOpenIt() => Run((f, editor) =>
    {
        editor.UpdateLinkHover(PointOn(editor, 33));
        Assert.Equal("https://linked.example/", editor.HoveredLink);
        Assert.Equal("Ctrl+Click to open link\nhttps://linked.example/", editor.ToolTip);

        editor.UpdateLinkHover(PointOn(editor, 3));
        Assert.Null(editor.HoveredLink);
        Assert.Null(editor.ToolTip);
    }, NoteRichTextFormattingTests.Formatted(TwoLines, [NoteTextMark.Link(32, 4, "https://linked.example/")]));

    [Theory]
    [InlineData("http://example.com/a", true)]
    [InlineData("https://example.com/a?b=c#d", true)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("file:///C:/Windows/notepad.exe", false)]
    [InlineData("mailto:a@b.c", false)]
    [InlineData("ftp://example.com/", false)]
    [InlineData("https://exa mple.com/", false)]
    public void OnlyHttpAndHttps_EverReachTheLauncher(string url, bool opens) => WpfTestApplication.Run(() =>
    {
        TestLinkLauncher.Instance.Clear();
        Assert.Equal(opens, NoteLinks.TryOpen(url));
        Assert.Equal(opens ? new[] { url } : Array.Empty<string>(), TestLinkLauncher.Instance.Opened);
    });

    [Theory]
    [InlineData("https://example.com/a", "https://example.com/a")]
    [InlineData("  http://example.com  ", "http://example.com")]
    [InlineData("example.com/page", "https://example.com/page")]
    [InlineData("www.example.co.il", "https://www.example.co.il")]
    [InlineData("example.com:8080/x", "https://example.com:8080/x")]
    [InlineData("javascript:alert(1)", null)]
    [InlineData("mailto:a@b.c", null)]
    [InlineData("ftp://example.com", null)]
    [InlineData("localhost:3000", null)]
    [InlineData("just words", null)]
    [InlineData("word", null)]
    [InlineData("//example.com", null)]
    [InlineData("", null)]
    public void TheLinkField_AcceptsWebAddressesOnly(string input, string? expected) =>
        Assert.Equal(expected, NoteLinkInput.Normalize(input));
}
