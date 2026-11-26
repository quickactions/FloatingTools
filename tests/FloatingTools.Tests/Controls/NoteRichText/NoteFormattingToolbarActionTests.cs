using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Formatting;
using FloatingTools.App.Services;
using static FloatingTools.Tests.Controls.NoteRichText.NoteFormattingToolbarTests;

namespace FloatingTools.Tests.Controls.NoteRichText;

/// <summary>
/// N6: every toolbar action, through the toolbar's own controls, formats exactly the selection
/// the toolbar was shown for: the model, the rendered Runs and Undo/Redo agree, the selection
/// and the text's keyboard are kept, and nothing but a real change is ever recorded.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NoteFormattingToolbarActionTests
{
    private const double Dips = 96d / 72d;

    private static NoteFormattingToolbar Shown(NotesRichEditorViewTests.Fixture f, NoteRichTextEditor editor, int start, int length)
    {
        editor.Select(start, length);
        f.Drain();
        var toolbar = editor.FormattingToolbar;
        Assert.True(toolbar.IsShown);
        return toolbar;
    }

    private static Run RunOf(NoteRichTextEditor editor, string text) =>
        editor.Document.Blocks.OfType<Paragraph>().SelectMany(paragraph => paragraph.Inlines.OfType<Run>())
            .First(run => run.Text.Contains(text, StringComparison.Ordinal));

    private static void Undo(NotesRichEditorViewTests.Fixture f, NoteRichTextEditor editor)
    {
        ApplicationCommands.Undo.Execute(null, editor);
        f.Drain();
    }

    private static void Redo(NotesRichEditorViewTests.Fixture f, NoteRichTextEditor editor)
    {
        ApplicationCommands.Redo.Execute(null, editor);
        f.Drain();
    }

    /// <summary>Clicks a row of the open size or alignment list, as the mouse does.</summary>
    internal static void Choose(NotesRichEditorViewTests.Fixture f, NoteFormattingToolbar toolbar, string label)
    {
        var list = toolbar.OpenFlyout == NoteFormattingToolbar.ToolbarFlyout.Size ? toolbar.SizeOptions : toolbar.AlignOptions;
        var option = ((IEnumerable<NoteFormattingToolbar.ToolbarOption>)list.ItemsSource).Single(item => item.Label == label);
        list.UpdateLayout();
        Press(f, Child<NoteFormattingToolbarButton>(list.ItemContainerGenerator.ContainerFromItem(option))!);
    }

    internal static T? Child<T>(DependencyObject? parent) where T : DependencyObject
    {
        if (parent is null) return null;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match) return match;
            if (Child<T>(child) is { } nested) return nested;
        }

        return null;
    }

    internal static void Key(NotesRichEditorViewTests.Fixture f, IInputElement target, Key key)
    {
        var source = PresentationSource.FromVisual((Visual)target)!;
        InputManager.Current.ProcessInput(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        f.Drain();
    }

    // ------------------------------------------------------------------ bold, italic, mixed

    [Fact]
    public void Italic_AppliesShowsAndUndoesAsOneStep() => Run((f, editor) =>
    {
        var toolbar = Shown(f, editor, 32, 4);
        Press(f, toolbar.ItalicButton);
        Assert.Equal("italic[32,36)", Marks(editor));
        Assert.Equal(FontStyles.Italic, RunOf(editor, "Bold").FontStyle);
        Assert.Equal(FormattingButtonState.On, toolbar.ItalicButton.State);
        Assert.True(editor.IsKeyboardFocusWithin);
        Assert.Equal((32, 4), (editor.SelectionStart, editor.SelectionLength));

        Undo(f, editor);
        Assert.Equal(string.Empty, Marks(editor));
        Assert.Equal(FontStyles.Normal, RunOf(editor, "Bold").FontStyle);
        Redo(f, editor);
        Assert.Equal("italic[32,36)", Marks(editor));
    }, new TextNoteBlock { Text = TwoLines });

    [Fact]
    public void MixedBold_ShowsAsMixed_AndAClickMakesAllOfItBold_InOneStep() => Run((f, editor) =>
    {
        var toolbar = Shown(f, editor, 32, 10); // "Bold me pl": only "Bo" is bold
        Assert.Equal(FormattingButtonState.Mixed, toolbar.BoldButton.State);
        Assert.Equal(FormattingButtonState.Off, toolbar.ItalicButton.State);

        Press(f, toolbar.BoldButton);
        Assert.Equal("bold[32,42)", Marks(editor));
        Assert.Equal(FormattingButtonState.On, toolbar.BoldButton.State);
        Press(f, toolbar.BoldButton); // all bold: the click takes it off
        Assert.Equal(string.Empty, Marks(editor));

        Undo(f, editor);
        Assert.Equal("bold[32,42)", Marks(editor));
        Undo(f, editor);
        Assert.Equal("bold[32,34)", Marks(editor));
    }, NoteRichTextFormattingTests.Formatted(TwoLines, [NoteTextMark.Bold(32, 2)]));

    // ------------------------------------------------------------------ the selection a click formats

    [Fact]
    public void ASelectionMadeJustBeforeAClick_IsTheOneFormatted() => Run((f, editor) =>
    {
        var toolbar = Shown(f, editor, 32, 4);
        editor.Select(2, 5); // the toolbar has not looked again yet
        Press(f, toolbar.BoldButton);
        Assert.Equal("bold[2,7)", Marks(editor));
        Assert.Equal((2, 5), (editor.SelectionStart, editor.SelectionLength));
    }, new TextNoteBlock { Text = TwoLines });

    [Fact]
    public void WhileTheLinkFieldHasTheKeyboard_TheSelectionItWasOpenedForIsTheTarget() => Run((f, editor) =>
    {
        var toolbar = Shown(f, editor, 32, 4);
        toolbar.Open(NoteFormattingToolbar.ToolbarFlyout.Link);
        f.Drain();
        Assert.True(toolbar.LinkField.IsKeyboardFocused);
        editor.Select(0, 0); // lost while the keyboard was away from the text
        toolbar.LinkField.Text = "https://example.com/";
        Key(f, toolbar.LinkField, System.Windows.Input.Key.Enter);
        Assert.Equal("link[32,36)https://example.com/", Marks(editor));
        Assert.Equal((32, 4), (editor.SelectionStart, editor.SelectionLength));
    }, new TextNoteBlock { Text = TwoLines });

    // ------------------------------------------------------------------ font size

    [Fact]
    public void FontSize_FromTheList_ShowsTheSize_AndDefaultTakesItAway() => Run((f, editor) =>
    {
        var toolbar = Shown(f, editor, 32, 4);
        Assert.Equal("Size", toolbar.SizeLabel.Text);
        toolbar.SizeButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        f.Drain();
        Assert.Equal(NoteFormattingToolbar.ToolbarFlyout.Size, toolbar.OpenFlyout);
        Assert.True(editor.IsKeyboardFocusWithin, "a list opened with the mouse leaves the keyboard in the text");
        Assert.Equal(["Default (11.25)", "8", "9", "10", "11", "12", "14", "16", "18", "20", "24", "28", "32", "36", "48", "72"],
            toolbar.SizeChoices.Select(option => option.Label));
        Assert.True(toolbar.SizeChoices[0].IsCurrent);

        Choose(f, toolbar, "18");
        Assert.Equal("fontSize[32,36)18", Marks(editor));
        Assert.Equal(18 * Dips, RunOf(editor, "Bold").FontSize, 3);
        Assert.Equal("18", toolbar.SizeLabel.Text);
        Assert.Equal(NoteFormattingToolbar.ToolbarFlyout.None, toolbar.OpenFlyout);
        Assert.Equal((32, 4), (editor.SelectionStart, editor.SelectionLength));

        toolbar.Open(NoteFormattingToolbar.ToolbarFlyout.Size);
        f.Drain();
        Assert.Equal("18", toolbar.SizeChoices.Single(option => option.IsCurrent).Label);
        Choose(f, toolbar, "Default (11.25)");
        Assert.Equal(string.Empty, Marks(editor));
        Assert.Equal(editor.FontSize, RunOf(editor, "Bold").FontSize, 3);

        Undo(f, editor);
        Assert.Equal("fontSize[32,36)18", Marks(editor));
        Undo(f, editor);
        Assert.Equal(string.Empty, Marks(editor));
    }, new TextNoteBlock { Text = TwoLines });

    [Fact]
    public void ACustomStoredSize_IsShownAsItIs_NeverRounded() => Run((f, editor) =>
    {
        var toolbar = Shown(f, editor, 32, 4);
        Assert.Equal("13.5", toolbar.SizeLabel.Text);
        toolbar.Open(NoteFormattingToolbar.ToolbarFlyout.Size);
        f.Drain();
        Assert.Contains(toolbar.SizeChoices, option => option.Label == "13.5" && option.IsCurrent);
        toolbar.CloseFlyout(refocus: true);
        f.Drain();
        Assert.Equal("fontSize[32,36)13.5", Marks(editor)); // opening the list changed nothing

        var mixed = Shown(f, editor, 30, 6); // across sized and unsized text
        Assert.Equal("–", mixed.SizeLabel.Text);
        Assert.Equal(FormattingButtonState.Mixed, mixed.SizeButton.State);
    }, NoteRichTextFormattingTests.Formatted(TwoLines, [NoteTextMark.FontSize(32, 4, 13.5)]));

    // ------------------------------------------------------------------ font family

    private static string AnInstalledFamily() =>
        NoteFontCatalog.InstalledFamilies.FirstOrDefault(name => name == "Georgia")
        ?? NoteFontCatalog.InstalledFamilies.First(name => name != "Segoe UI");

    [Fact]
    public void FontFamily_SearchAndEnter_AppliesIt_TheKeyboardComesBackToTheSelection() => Run((f, editor) =>
    {
        var family = AnInstalledFamily();
        var toolbar = Shown(f, editor, 32, 4);
        Assert.Equal("Font", toolbar.FontLabel.Text);
        toolbar.FontButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        f.Drain();
        Assert.True(toolbar.FontSearch.IsKeyboardFocused, "the font list is searchable at once");
        Assert.Equal("Default (Segoe UI)", toolbar.FontChoices[0].Label);
        Assert.True(toolbar.FontChoices[0].IsCurrent);
        Assert.True(toolbar.FontChoices.Count > 3, "installed fonts are listed");

        toolbar.FontSearch.Text = family[..4];
        f.Drain();
        Assert.All(toolbar.FontChoices, option => Assert.Contains(family[..4], option.Label, StringComparison.CurrentCultureIgnoreCase));
        while (toolbar.FontList.SelectedItem is NoteFormattingToolbar.ToolbarOption { } selected && selected.Label != family)
            Key(f, toolbar.FontSearch, System.Windows.Input.Key.Down);
        Key(f, toolbar.FontSearch, System.Windows.Input.Key.Enter);

        Assert.Equal($"fontFamily[32,36){family}", Marks(editor));
        Assert.StartsWith(family, RunOf(editor, "Bold").FontFamily.Source, StringComparison.Ordinal);
        Assert.Equal(family, toolbar.FontLabel.Text);
        Assert.Equal(NoteFormattingToolbar.ToolbarFlyout.None, toolbar.OpenFlyout);
        Assert.True(editor.IsKeyboardFocusWithin);
        Assert.Equal((32, 4), (editor.SelectionStart, editor.SelectionLength));

        toolbar.Open(NoteFormattingToolbar.ToolbarFlyout.Font);
        f.Drain();
        Assert.Contains(toolbar.FontChoices, option => option.Label == family && option.IsCurrent);
        Assert.True(toolbar.ChooseFont("Default (Segoe UI)"));
        f.Drain();
        Assert.Equal(string.Empty, Marks(editor));

        Undo(f, editor);
        Assert.Equal($"fontFamily[32,36){family}", Marks(editor));
    }, new TextNoteBlock { Text = TwoLines });

    [Fact]
    public void FontFamily_EscOrAPressElsewhere_ChangesNothing_AndAMissingFontStillShows() => Run((f, editor) =>
    {
        var toolbar = Shown(f, editor, 32, 4);
        Assert.Equal("Not An Installed Font", toolbar.FontLabel.Text);
        toolbar.Open(NoteFormattingToolbar.ToolbarFlyout.Font);
        f.Drain();
        Assert.Contains(toolbar.FontChoices, option => option.Label == "Not An Installed Font" && option.IsCurrent);

        Key(f, toolbar.FontSearch, System.Windows.Input.Key.Escape);
        Assert.Equal(NoteFormattingToolbar.ToolbarFlyout.None, toolbar.OpenFlyout);
        Assert.True(editor.IsKeyboardFocusWithin);
        Assert.Equal((32, 4), (editor.SelectionStart, editor.SelectionLength));

        toolbar.Open(NoteFormattingToolbar.ToolbarFlyout.Font);
        f.Drain();
        editor.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            { RoutedEvent = UIElement.PreviewMouseDownEvent }); // a press in the text
        f.Drain();
        Assert.Equal(NoteFormattingToolbar.ToolbarFlyout.None, toolbar.OpenFlyout);
        Assert.Equal("fontFamily[32,36)Not An Installed Font", Marks(editor));
    }, NoteRichTextFormattingTests.Formatted(TwoLines, [NoteTextMark.FontFamily(32, 4, "Not An Installed Font")]));

    // ------------------------------------------------------------------ alignment

    [Fact]
    public void Alignment_AppliesToEveryParagraphTheSelectionTouches_KeepingTheSelection() => Run((f, editor) =>
    {
        var toolbar = Shown(f, editor, 20, 20); // from the first line into the second
        Assert.Equal(FormattingButtonState.Mixed, toolbar.AlignButton.State); // right, then auto
        toolbar.Open(NoteFormattingToolbar.ToolbarFlyout.Alignment);
        f.Drain();
        Assert.Equal(["Default (Auto)", "Left", "Center", "Right"], toolbar.AlignmentChoices.Select(option => option.Label));
        Assert.DoesNotContain(toolbar.AlignmentChoices, option => option.IsCurrent);

        Choose(f, toolbar, "Center");
        Assert.Equal(NoteParagraphAlignment.Center, editor.Formatting.AlignmentOf(0));
        Assert.Equal(NoteParagraphAlignment.Center, editor.Formatting.AlignmentOf(1));
        Assert.All(editor.Document.Blocks.OfType<Paragraph>(), paragraph => Assert.Equal(TextAlignment.Center, paragraph.TextAlignment));
        Assert.Equal((20, 20), (editor.SelectionStart, editor.SelectionLength)); // never collapsed
        Assert.Equal(FormattingButtonState.Off, toolbar.AlignButton.State);

        toolbar.Open(NoteFormattingToolbar.ToolbarFlyout.Alignment);
        f.Drain();
        Choose(f, toolbar, "Default (Auto)");
        Assert.Empty(editor.Formatting.Paragraphs);

        Undo(f, editor);
        Assert.Equal(NoteParagraphAlignment.Center, editor.Formatting.AlignmentOf(1));
        Undo(f, editor);
        Assert.Equal(NoteParagraphAlignment.Right, editor.Formatting.AlignmentOf(0));
        Assert.Equal(NoteParagraphAlignment.Auto, editor.Formatting.AlignmentOf(1));
    }, NoteRichTextFormattingTests.Formatted(TwoLines, [], [new NoteParagraphFormat { Index = 0, Align = "right" }]));

    // ------------------------------------------------------------------ links

    [Fact]
    public void Link_Create_TypedInTheField_EnterCommits_TheKeyboardAndSelectionComeBack() => Run((f, editor) =>
    {
        var toolbar = Shown(f, editor, 32, 4);
        Press(f, toolbar.LinkButton);
        Assert.Equal(NoteFormattingToolbar.ToolbarFlyout.Link, toolbar.OpenFlyout);
        Assert.True(toolbar.LinkField.IsKeyboardFocused);
        Assert.Equal(string.Empty, toolbar.LinkField.Text);
        Assert.Equal(Visibility.Collapsed, toolbar.RemoveLinkButton.Visibility);

        toolbar.LinkField.Text = "https://example.com/page";
        Key(f, toolbar.LinkField, System.Windows.Input.Key.Enter);

        Assert.Equal("link[32,36)https://example.com/page", Marks(editor));
        Assert.Equal(NoteFormattingToolbar.ToolbarFlyout.None, toolbar.OpenFlyout);
        Assert.True(editor.IsKeyboardFocusWithin);
        Assert.Equal((32, 4), (editor.SelectionStart, editor.SelectionLength));
        Assert.Equal(FormattingButtonState.On, toolbar.LinkButton.State);
        Assert.Equal(TextDecorations.Underline, RunOf(editor, "Bold").TextDecorations);

        Undo(f, editor);
        Assert.Equal(string.Empty, Marks(editor));
    }, new TextNoteBlock { Text = TwoLines });

    [Fact]
    public void Link_Edit_ShowsTheCurrentAddress_AndRemoveTakesTheLinkAway() => Run((f, editor) =>
    {
        var toolbar = Shown(f, editor, 32, 4);
        Assert.Equal(FormattingButtonState.On, toolbar.LinkButton.State);
        Press(f, toolbar.LinkButton);
        Assert.Equal("https://old.example/", toolbar.LinkField.Text);
        Assert.Equal(Visibility.Visible, toolbar.RemoveLinkButton.Visibility);

        toolbar.LinkField.Text = "http://new.example/";
        Key(f, toolbar.LinkField, System.Windows.Input.Key.Enter);
        Assert.Equal("link[32,36)http://new.example/", Marks(editor));

        Press(f, toolbar.LinkButton);
        Press(f, toolbar.RemoveLinkButton);
        Assert.Equal(string.Empty, Marks(editor));
        Assert.Equal(NoteFormattingToolbar.ToolbarFlyout.None, toolbar.OpenFlyout);

        Undo(f, editor);
        Assert.Equal("link[32,36)http://new.example/", Marks(editor));
        Undo(f, editor);
        Assert.Equal("link[32,36)https://old.example/", Marks(editor));
    }, NoteRichTextFormattingTests.Formatted(TwoLines, [NoteTextMark.Link(32, 4, "https://old.example/")]));

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("mailto:someone@example.com")]
    [InlineData("ftp://files.example.com/a")]
    [InlineData("file:///C:/secret.txt")]
    [InlineData("not a link")]
    [InlineData("")]
    public void Link_AnUnusableAddress_IsMarkedAndNeverCommitted(string input) => Run((f, editor) =>
    {
        var toolbar = Shown(f, editor, 32, 4);
        toolbar.Open(NoteFormattingToolbar.ToolbarFlyout.Link);
        f.Drain();
        toolbar.LinkField.Text = input;
        Key(f, toolbar.LinkField, System.Windows.Input.Key.Enter);

        Assert.True(toolbar.IsLinkInvalid);
        Assert.Equal(NoteFormattingToolbar.ToolbarFlyout.Link, toolbar.OpenFlyout);
        Assert.True(toolbar.LinkField.IsKeyboardFocused);
        Assert.Equal(string.Empty, Marks(editor));

        toolbar.LinkField.Text = "example.com/fixed"; // usable now: the mark clears as the draft is fixed
        f.Drain();
        Assert.False(toolbar.IsLinkInvalid);
        Key(f, toolbar.LinkField, System.Windows.Input.Key.Enter);
        Assert.Equal("link[32,36)https://example.com/fixed", Marks(editor));
    }, new TextNoteBlock { Text = TwoLines });

    [Fact]
    public void Link_EscOrAPressElsewhere_Cancels_AndNothingIsRecorded() => Run((f, editor) =>
    {
        var toolbar = Shown(f, editor, 32, 4);
        toolbar.Open(NoteFormattingToolbar.ToolbarFlyout.Link);
        f.Drain();
        toolbar.LinkField.Text = "https://draft.example/";
        Key(f, toolbar.LinkField, System.Windows.Input.Key.Escape);
        Assert.Equal(NoteFormattingToolbar.ToolbarFlyout.None, toolbar.OpenFlyout);
        Assert.True(editor.IsKeyboardFocusWithin);
        Assert.Equal((32, 4), (editor.SelectionStart, editor.SelectionLength));
        Assert.True(toolbar.IsShown, "Esc closed the field, not the toolbar");

        toolbar.Open(NoteFormattingToolbar.ToolbarFlyout.Link);
        f.Drain();
        toolbar.LinkField.Text = "https://draft.example/";
        f.View.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            { RoutedEvent = UIElement.PreviewMouseDownEvent }); // a press anywhere else
        f.Drain();
        Assert.Equal(NoteFormattingToolbar.ToolbarFlyout.None, toolbar.OpenFlyout);
        Assert.Equal(string.Empty, Marks(editor));

        // Opening and closing the toolbar's surfaces is not an edit: there is nothing to undo.
        var before = f.First.Text;
        Undo(f, editor);
        Assert.Equal(before, f.First.Text);
        Assert.Equal(string.Empty, Marks(editor));
    }, new TextNoteBlock { Text = TwoLines });

    [Fact]
    public void Link_LeavingTheAppWhileTyping_KeepsTheDraft_ComingBackShowsItAgain() => Run((f, editor) =>
    {
        var toolbar = Shown(f, editor, 32, 4);
        toolbar.Open(NoteFormattingToolbar.ToolbarFlyout.Link);
        f.Drain();
        toolbar.LinkField.Text = "https://half.typed/";

        Keyboard.ClearFocus(); // Alt+Tab: the window loses the keyboard
        f.Drain();
        Assert.False(toolbar.IsShown);
        Assert.Equal(NoteFormattingToolbar.ToolbarFlyout.Link, toolbar.OpenFlyout);

        toolbar.LinkField.Focus(); // what activation restores
        f.Drain();
        Assert.True(toolbar.IsShown);
        Assert.Equal("https://half.typed/", toolbar.LinkField.Text);
        Key(f, toolbar.LinkField, System.Windows.Input.Key.Enter);
        Assert.Equal("link[32,36)https://half.typed/", Marks(editor));
    }, new TextNoteBlock { Text = TwoLines });

    // ------------------------------------------------------------------ formulas

    [Fact]
    public void AcrossAFormula_EveryKindFormatsTheProse_TheFormulaStaysExactlyAsItWas() => Run((f, editor) =>
    {
        var block = f.First;
        var (text, inputs) = (block.Text, block.MathInputs!.ToList());
        var formula = editor.FormulaElements.Single();
        var (latex, input, size) = (formula.Latex, formula.Input, formula.ActualHeight);
        var family = AnInstalledFamily();

        var toolbar = Shown(f, editor, 0, editor.Text.Length); // text + formula + text
        Press(f, toolbar.BoldButton);
        Press(f, toolbar.ItalicButton);
        toolbar.Open(NoteFormattingToolbar.ToolbarFlyout.Size);
        f.Drain();
        Choose(f, toolbar, "24");
        toolbar.Open(NoteFormattingToolbar.ToolbarFlyout.Font);
        f.Drain();
        Assert.True(toolbar.ChooseFont(family));
        f.Drain();

        Assert.Equal(text, block.Text);
        Assert.Equal(inputs, block.MathInputs);
        var after = editor.FormulaElements.Single();
        Assert.Equal(latex, after.Latex);
        Assert.Equal(input, after.Input);
        Assert.Equal("4בחירה2", after.Input!.Input);
        Assert.Equal(size, after.ActualHeight, 1); // drawn unchanged: no size or font inside WpfMath
        var length = TextUnits.FromBlock(block).Length;
        Assert.Equal($"bold[0,{length}) italic[0,{length}) fontSize[0,{length})24 fontFamily[0,{length}){family}", Marks(editor));
        Assert.Equal(24 * Dips, RunOf(editor, "before").FontSize, 3);
        Assert.Equal(FontWeights.Bold, RunOf(editor, "after").FontWeight);
    }, new TextNoteBlock
    {
        Text = @"before $\binom{4}{2}$ after",
        MathInputs = [new InlineMathInput(@"\binom{4}{2}", "4בחירה2")]
    });

    // ------------------------------------------------------------------ bidi

    [Theory]
    [InlineData("שלום עולם זו שורה בעברית", 5, 4)]
    [InlineData("An English line of text", 3, 7)]
    [InlineData("שלום world ומילים mixed", 5, 5)]
    public void HebrewEnglishAndMixedText_TheToolbarSitsByTheSelection_ButtonsNeverMirror(string line, int start, int length) => Run((f, editor) =>
    {
        var toolbar = Shown(f, editor, line.Length + 1 + start, length); // on the second line: room above
        Assert.Equal(FlowDirection.LeftToRight, toolbar.FlowDirection);
        Assert.Equal(ToolbarSide.Above, toolbar.Side);
        AssertInsidePage(f, toolbar);
        var first = FirstLine(f, editor);
        var last = editor.TransformToAncestor(f.Scroll).TransformBounds(editor.Selection.End.GetCharacterRect(LogicalDirection.Backward));
        var centre = (first.Left + last.Left) / 2;
        Assert.InRange(centre, toolbar.StripBounds.Left - 1, toolbar.StripBounds.Right + 1); // over the selection, in either direction
        // The AI button (after Alignment) shows only in a Notes with AI: none here.
        var buttons = toolbar.StripButtons.Children.OfType<NoteFormattingToolbarButton>().Where(button => button.Visibility == Visibility.Visible).ToList();
        Assert.Equal([toolbar.BoldButton, toolbar.ItalicButton, toolbar.LinkButton, toolbar.SizeButton, toolbar.FontButton, toolbar.AlignButton], buttons);
        Assert.Equal(Visibility.Collapsed, toolbar.AiButton.Visibility);
        Assert.True(buttons.Select(button => button.TranslatePoint(new Point(), toolbar.StripButtons).X).SequenceEqual(
            buttons.Select(button => button.TranslatePoint(new Point(), toolbar.StripButtons).X).Order()), "left to right, whatever the text");

        Press(f, toolbar.BoldButton);
        Assert.Equal($"bold[{line.Length + 1 + start},{line.Length + 1 + start + length})", Marks(editor));
    }, new TextNoteBlock { Text = line + "\n" + line });

    [Fact]
    public void ExplicitLeftAndRight_ArePhysical_InHebrewToo() => Run((f, editor) =>
    {
        var toolbar = Shown(f, editor, 0, 4);
        Assert.Equal(FlowDirection.RightToLeft, editor.FlowDirection);
        toolbar.Open(NoteFormattingToolbar.ToolbarFlyout.Alignment);
        f.Drain();
        Choose(f, toolbar, "Left");
        var paragraph = (Paragraph)editor.Document.Blocks.FirstBlock;
        // A right-to-left FlowDocument's "Right" is the physical left edge.
        Assert.Equal(TextAlignment.Right, paragraph.TextAlignment);
        Assert.Equal(NoteParagraphAlignment.Left, editor.Formatting.AlignmentOf(0));
    }, new TextNoteBlock { Text = "שלום עולם\nשורה שנייה" });

    // ------------------------------------------------------------------ clipboard, persistence

    [Fact]
    public void FormattingAppliedWithTheToolbar_SurvivesCopyAndPasteInNotes() => Run((f, editor) =>
    {
        var toolbar = Shown(f, editor, 32, 4);
        Press(f, toolbar.BoldButton);
        toolbar.Open(NoteFormattingToolbar.ToolbarFlyout.Link);
        f.Drain();
        toolbar.LinkField.Text = "https://example.com/";
        Key(f, toolbar.LinkField, System.Windows.Input.Key.Enter);

        // What Copy puts on the clipboard, and what Paste reads back (the private Notes format),
        // pasted at the end of the text.
        var data = editor.CreateDataObject(editor.SelectionSpans(), editor.SelectionFormatting());
        editor.CaretIndex = editor.Text.Length;
        var clip = NoteRichTextEditor.ReadClipboard(data)!.Value;
        editor.InsertSpans(clip.Spans, clip.Formatting);
        f.Drain();

        var start = editor.Text.Length - 4;
        Assert.EndsWith("wordsBold", f.First.Text, StringComparison.Ordinal);
        Assert.Equal($"bold[32,36) link[32,36)https://example.com/ bold[{start},{start + 4}) link[{start},{start + 4})https://example.com/", Marks(editor));
        Assert.Equal("Bold", NoteRichTextEditor.PortableText(clip.Spans)); // other apps get the plain text
    }, new TextNoteBlock { Text = TwoLines });

    [Fact]
    public async Task FormattingAppliedWithTheToolbar_SurvivesANoteSwitchAndARestart()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"n6-persist-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "notes.json");
        try
        {
            NoteDocument? saved = null;
            WpfTestApplication.Run(() =>
            {
                using var f = new NotesRichEditorViewTests.Fixture([new TextNoteBlock { Text = TwoLines }], rich: null, 460);
                var editor = f.Editor(f.First);
                f.FocusEditor(editor);
                var toolbar = Shown(f, editor, 32, 4);
                Press(f, toolbar.BoldButton);
                toolbar.Open(NoteFormattingToolbar.ToolbarFlyout.Alignment);
                f.Drain();
                Choose(f, toolbar, "Center");

                // Another note and back: the block is shown again from what it saved.
                var note = f.Vm.ActiveNote!;
                f.Vm.NewNoteCommand.Execute(null);
                f.Drain();
                f.Vm.SelectNoteCommand.Execute(note);
                f.Drain();
                f.Drain();
                var again = f.Editor(f.First);
                Assert.NotSame(editor, again);
                Assert.Equal("bold[32,36)", Marks(again));
                Assert.Equal(TextAlignment.Center, ((Paragraph)again.Document.Blocks.LastBlock).TextAlignment);
                saved = note;
            });

            // The fixture's note has no id (an unsaved note); a stored one does.
            saved!.Id = Guid.NewGuid();
            var store = new JsonNotesStore(path);
            await store.SaveAsync(new NotesStorageState { Notes = [saved], LastOpenedNoteId = saved.Id });
            var reloaded = await new JsonNotesStore(path).LoadAsync();
            var block = reloaded.Notes.Single().Blocks.OfType<TextNoteBlock>().Single(text => text.Text == TwoLines);
            var formatting = TextBlockFormatting.Resolve(block);
            Assert.Equal("bold[32,36)", TextFormattingModelTestsBridge.Describe(formatting));
            Assert.Equal(NoteParagraphAlignment.Center, formatting.AlignmentOf(1));
            Assert.Equal(NoteParagraphAlignment.Auto, formatting.AlignmentOf(0));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
