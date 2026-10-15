using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Models;

namespace FloatingTools.Tests.Controls.NoteRichText;

/// <summary>
/// N6: the contextual formatting toolbar's lifecycle in the real Notes view — when it appears
/// and where, what hides it, and that it follows its selection through scrolling and layout
/// changes without ever moving the page.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NoteFormattingToolbarTests
{
    internal const string TwoLines = "A first line of plain text here\nBold me please and more words";

    internal static void Run(Action<NotesRichEditorViewTests.Fixture, NoteRichTextEditor> test, params TextNoteBlock[] blocks) =>
        Run(460, test, blocks);

    internal static void Run(double width, Action<NotesRichEditorViewTests.Fixture, NoteRichTextEditor> test, params TextNoteBlock[] blocks) =>
        WpfTestApplication.Run(() =>
        {
            using var f = new NotesRichEditorViewTests.Fixture(blocks, rich: null, width);
            var editor = f.Editor(f.First);
            f.FocusEditor(editor);
            test(f, editor);
        });

    /// <summary>What a real click on a toolbar button does: the press reaches the window first, then the click.</summary>
    internal static void Press(NotesRichEditorViewTests.Fixture f, ButtonBase button)
    {
        button.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            { RoutedEvent = UIElement.PreviewMouseDownEvent });
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        f.Drain();
    }

    internal static string Marks(NoteRichTextEditor editor) => TextFormattingModelTestsBridge.Describe(editor.Formatting);

    /// <summary>The selection's first line in the page viewport's coordinates.</summary>
    internal static Rect FirstLine(NotesRichEditorViewTests.Fixture f, NoteRichTextEditor editor) =>
        editor.TransformToAncestor(f.Scroll).TransformBounds(editor.Selection.Start.GetCharacterRect(LogicalDirection.Forward));

    internal static void AssertInsidePage(NotesRichEditorViewTests.Fixture f, NoteFormattingToolbar toolbar)
    {
        Assert.True(toolbar.IsShown);
        var strip = toolbar.StripBounds;
        Assert.InRange(strip.Left, 0, f.Scroll.ViewportWidth - strip.Width);
        Assert.InRange(strip.Top, 0, f.Scroll.ViewportHeight - strip.Height);
    }

    internal static TextNoteBlock Long(int lines = 60) => new()
    {
        Text = string.Join("\n", Enumerable.Range(0, lines).Select(index => $"Line {index} has several words in it to select"))
    };

    // ------------------------------------------------------------------ appearing

    [Fact]
    public void NoSelection_NoToolbar_ASelectionShowsItAboveTheText_CollapsingHidesIt() => Run((f, editor) =>
    {
        var toolbar = editor.FormattingToolbar;
        editor.CaretIndex = 30;
        f.Drain();
        Assert.False(toolbar.IsShown);

        editor.Select(32, 4); // "Bold" on the second line
        f.Drain();
        Assert.True(toolbar.IsShown);
        Assert.Same(editor, toolbar.Editor);
        Assert.Equal(ToolbarSide.Above, toolbar.Side);
        Assert.True(toolbar.StripBounds.Bottom <= FirstLine(f, editor).Top, $"above the selection: {toolbar.StripBounds}");
        AssertInsidePage(f, toolbar);

        editor.CaretIndex = 34;
        f.Drain();
        Assert.False(toolbar.IsShown);
        Assert.False(toolbar.HasSession);
    }, new TextNoteBlock { Text = TwoLines });

    [Fact]
    public void AtTheTopOfThePage_ItGoesBelowTheSelection_NeverOverIt() => Run((f, editor) =>
    {
        editor.Select(2, 5); // "first", on the page's first line
        f.Drain();
        var toolbar = editor.FormattingToolbar;
        Assert.Equal(ToolbarSide.Below, toolbar.Side);
        var line = FirstLine(f, editor);
        Assert.True(toolbar.StripBounds.Top >= line.Bottom, $"below the selection: {toolbar.StripBounds} / {line}");
        AssertInsidePage(f, toolbar);
    }, new TextNoteBlock { Text = TwoLines });

    [Fact]
    public void NotWhileTheMouseIsStillSelecting_ItAppearsOnRelease() => Run((f, editor) =>
    {
        var held = MouseButtonState.Pressed;
        NoteRichTextEditor.LeftButton = () => held;
        try
        {
            editor.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent });
            editor.Select(32, 4); // the drag extends the selection
            f.Drain();
            Assert.False(editor.FormattingToolbar.IsShown);

            held = MouseButtonState.Released;
            editor.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent });
            f.Drain();
            Assert.True(editor.FormattingToolbar.IsShown);
        }
        finally
        {
            NoteRichTextEditor.LeftButton = () => Mouse.LeftButton;
        }
    }, new TextNoteBlock { Text = TwoLines });

    [Fact]
    public void NothingToFormat_NoToolbar_AFormulaAloneOrOnlyALineBreak() => Run((f, editor) =>
    {
        var toolbar = editor.FormattingToolbar;
        var formula = editor.FormulaElements.Single();
        var container = (InlineUIContainer)formula.Parent;
        editor.Selection.Select(container.ElementStart, container.ElementEnd); // the formula alone
        f.Drain();
        Assert.False(toolbar.IsShown);

        editor.Select(editor.Text.IndexOf('\n'), 1); // the line break alone
        f.Drain();
        Assert.False(toolbar.IsShown);

        editor.Select(0, editor.Text.IndexOf('\n')); // prose and the formula: N5 formats around it
        f.Drain();
        Assert.True(toolbar.IsShown);
    }, new TextNoteBlock { Text = "see $x^{2}$ here\nnext" });

    [Fact]
    public void AReadOnlyNote_HasNoToolbar() => WpfTestApplication.Run(() =>
    {
        using var f = new NotesRichEditorViewTests.Fixture([new TextNoteBlock { Text = TwoLines }], rich: null, 460, readOnlyFutureFormat: true);
        var editor = f.Editor(f.First);
        f.FocusEditor(editor);
        editor.Select(32, 4);
        f.Drain();
        Assert.True(editor.IsReadOnly);
        Assert.False(editor.FormattingToolbar.IsShown);
    });

    [Fact]
    public void TheLegacyEditor_NeverShowsTheToolbar() => WpfTestApplication.Run(() =>
    {
        using var f = new NotesRichEditorViewTests.Fixture([new TextNoteBlock { Text = TwoLines }], rich: false, 460);
        var box = Assert.IsType<FloatingTools.App.Controls.NoteDirectionalTextBox>(f.TextEditors().Single());
        f.Window.Activate();
        box.Focus();
        box.Select(32, 4);
        f.Drain();
        Assert.Empty(f.TextEditors().OfType<NoteRichTextEditor>());
        Assert.False(NoteFormattingToolbar.Existing(f.Scroll) is { HasSession: true });
        Assert.Null(AdornerLayer.GetAdornerLayer(f.Scroll)?.GetAdorners(f.Scroll));
    });

    // ------------------------------------------------------------------ hiding

    [Fact]
    public void TheKeyboardLeavingTheText_HidesIt_ComingBackShowsItAgain() => Run((f, editor) =>
    {
        editor.Select(32, 4);
        f.Drain();
        var toolbar = editor.FormattingToolbar;
        Assert.True(toolbar.IsShown);

        f.View.Focus(); // Notes itself (the page): not this text
        f.Drain();
        Assert.False(toolbar.IsShown);
        Assert.Equal((32, 4), (editor.SelectionStart, editor.SelectionLength)); // the selection itself is untouched

        Keyboard.ClearFocus(); // another window or tool has the keyboard
        f.Drain();
        Assert.False(toolbar.IsShown);

        editor.Focus();
        f.Drain();
        Assert.True(toolbar.IsShown);
    }, new TextNoteBlock { Text = TwoLines });

    [Fact]
    public void Esc_HidesItForThisSelection_AnotherSelectionBringsItBack() => Run((f, editor) =>
    {
        editor.Select(32, 4);
        f.Drain();
        var toolbar = editor.FormattingToolbar;

        Assert.True(EscapeHandled(f, editor), "the first Esc belongs to the toolbar");
        Assert.False(toolbar.IsShown);
        Assert.Equal((32, 4), (editor.SelectionStart, editor.SelectionLength));
        Assert.False(EscapeHandled(f, editor), "a second Esc goes on to Notes (the panel closes, as before N6)");

        editor.Select(37, 2);
        f.Drain();
        Assert.True(toolbar.IsShown);
    }, new TextNoteBlock { Text = TwoLines });

    internal static bool EscapeHandled(NotesRichEditorViewTests.Fixture f, UIElement target)
    {
        var source = PresentationSource.FromVisual(target)!;
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        InputManager.Current.ProcessInput(args);
        f.Drain();
        return args.Handled;
    }

    [Fact]
    public void TheFormulaInspector_HidesIt_AndItNeverCoversTheInspector() => Run((f, editor) =>
    {
        editor.Select(0, editor.Text.IndexOf('\n'));
        f.Drain();
        var toolbar = editor.FormattingToolbar;
        Assert.True(toolbar.IsShown);

        editor.OpenFormulaInspector(editor.FormulaElements.Single());
        f.Drain();
        Assert.True(editor.FormulaInspector.IsOpen);
        Assert.False(toolbar.IsShown);

        // While it is open, a selection made in the text still has no toolbar.
        editor.Select(0, 3);
        f.Drain();
        Assert.False(toolbar.IsShown);

        editor.FormulaInspector.Cancel(refocus: true);
        f.Drain();
        editor.Select(0, 3);
        f.Drain();
        Assert.True(toolbar.IsShown);
    }, new TextNoteBlock { Text = "see $x^{2}$ here\nnext" });

    [Fact]
    public void AnotherNote_HidesIt() => Run((f, editor) =>
    {
        editor.Select(32, 4);
        f.Drain();
        var toolbar = editor.FormattingToolbar;
        Assert.True(toolbar.IsShown);

        f.Vm.NewNoteCommand.Execute(null);
        f.Drain();
        f.Drain();
        Assert.False(toolbar.IsShown);
    }, new TextNoteBlock { Text = TwoLines });

    // ------------------------------------------------------------------ following the selection

    [Fact]
    public void Scrolling_MovesItWithTheSelection_OutOfViewItHides_BackInViewItReturns() => Run((f, editor) =>
    {
        var start = editor.Text.IndexOf("Line 20 ", StringComparison.Ordinal) + 8;
        editor.Select(start, 3);
        f.Drain();
        f.Scroll.ScrollToVerticalOffset(FirstLineOffset(f, editor) - f.Scroll.ViewportHeight / 2);
        f.Drain();
        var toolbar = editor.FormattingToolbar;
        Assert.True(toolbar.IsShown);
        var before = toolbar.StripBounds;
        var offset = f.Scroll.VerticalOffset;

        f.Scroll.ScrollToVerticalOffset(offset + 40);
        f.Drain();
        Assert.True(toolbar.IsShown);
        Assert.Equal(before.Top - 40, toolbar.StripBounds.Top, 1);
        Assert.Equal(before.Left, toolbar.StripBounds.Left);

        f.Scroll.ScrollToVerticalOffset(offset + f.Scroll.ViewportHeight + 200); // the selection is above the page now
        f.Drain();
        Assert.False(toolbar.IsShown);
        Assert.True(toolbar.HasSession, "hidden, not dismissed");

        f.Scroll.ScrollToVerticalOffset(offset);
        f.Drain();
        Assert.True(toolbar.IsShown);
        Assert.Equal(before, toolbar.StripBounds);
        Assert.Equal((start, 3), (editor.SelectionStart, editor.SelectionLength));
    }, Long());

    internal static double FirstLineOffset(NotesRichEditorViewTests.Fixture f, NoteRichTextEditor editor) =>
        f.Scroll.VerticalOffset + FirstLine(f, editor).Top;

    [Fact]
    public void ResizingThePage_KeepsItNextToTheSelectionAndInsideThePage() => Run((f, editor) =>
    {
        editor.Select(32, 4);
        f.Drain();
        var toolbar = editor.FormattingToolbar;
        AssertInsidePage(f, toolbar);

        foreach (var width in new[] { 320.0, 620.0, 290.0 })
        {
            f.Window.Width = width;
            f.Drain();
            f.Drain();
            AssertInsidePage(f, toolbar);
            var line = FirstLine(f, editor);
            Assert.True(toolbar.StripBounds.Bottom <= line.Top + 0.5 || toolbar.StripBounds.Top >= line.Bottom - 0.5,
                $"next to the selection, never over it: {toolbar.StripBounds} / {line}");
        }
    }, new TextNoteBlock { Text = TwoLines });

    [Fact]
    public void ShowingAndUsingIt_NeverMovesThePage() => Run((f, editor) =>
    {
        var start = editor.Text.IndexOf("Line 30 ", StringComparison.Ordinal) + 8;
        editor.Select(start, 3);
        f.Drain();
        f.Scroll.ScrollToVerticalOffset(FirstLineOffset(f, editor) - 120);
        f.Drain();
        var offset = f.Scroll.VerticalOffset;
        var toolbar = editor.FormattingToolbar;
        Assert.True(toolbar.IsShown);

        Press(f, toolbar.BoldButton);
        toolbar.Open(NoteFormattingToolbar.ToolbarFlyout.Size);
        f.Drain();
        toolbar.ApplyFontSize(36); // the selected line grows: the content above it stays where it was
        f.Drain();
        toolbar.Open(NoteFormattingToolbar.ToolbarFlyout.Link);
        f.Drain();
        toolbar.CloseFlyout(refocus: true);
        f.Drain();

        Assert.Equal(offset, f.Scroll.VerticalOffset);
        Assert.Equal((start, 3), (editor.SelectionStart, editor.SelectionLength));
        Assert.True(editor.IsKeyboardFocusWithin);
    }, Long());

    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void ItIsNotesPaper_InBothThemes(string theme) => WpfTestApplication.RunInTheme(theme, () =>
    {
        using var f = new NotesRichEditorViewTests.Fixture([new TextNoteBlock { Text = TwoLines }], rich: null, 460);
        var editor = f.Editor(f.First);
        f.FocusEditor(editor);
        editor.Select(32, 4);
        f.Drain();
        var toolbar = editor.FormattingToolbar;
        var strip = (Border)toolbar.FindName("Strip");
        Assert.Equal(System.Windows.Media.Colors.White, Assert.IsType<System.Windows.Media.SolidColorBrush>(strip.Background).Color);
        Assert.Equal(System.Windows.Media.Color.FromRgb(32, 33, 36),
            Assert.IsType<System.Windows.Media.SolidColorBrush>(toolbar.BoldButton.Foreground).Color);
    });
}
