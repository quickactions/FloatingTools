using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Formatting;
using FloatingTools.App.Notes.MathInput;

namespace FloatingTools.Tests.Controls.NoteRichText;

/// <summary>
/// N5 in the rich text editor: persisted formatting is shown, edits move it by the model's
/// rules (never by whatever Run RichTextBox typed into), and the formatting operations N6 will
/// call are each one undo step.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NoteRichTextFormattingTests
{
    private const double Dips = 96d / 72d;

    internal static TextNoteBlock Formatted(string text, NoteTextMark[] marks, NoteParagraphFormat[]? paragraphs = null)
    {
        var block = new TextNoteBlock { Text = text };
        var units = TextUnits.FromBlock(block);
        block.Formatting = NoteTextFormatting.From(TextFormatting.Create(marks, paragraphs ?? [], units), text, false);
        return block;
    }

    private static void With(TextNoteBlock block, Action<RichEditorHost> test) => WpfTestApplication.Run(() =>
    {
        using var host = new RichEditorHost(block);
        test(host);
    });

    private static IReadOnlyList<Run> Runs(RichEditorHost host) =>
        host.Editor.Document.Blocks.OfType<Paragraph>().SelectMany(paragraph => paragraph.Inlines.OfType<Run>()).ToList();

    // The Run holding saved-text characters [start, start + length): one Run, never split by them.
    private static Run RunAt(RichEditorHost host, string text) =>
        Runs(host).Single(run => run.Text.Contains(text, StringComparison.Ordinal));

    private static Brush LinkBrush => (Brush)Application.Current.FindResource("NotesPaperLink");

    private static string Marks(RichEditorHost host) => TextFormattingModelTestsBridge.Describe(host.Editor.Formatting);

    private static void AssertStored(RichEditorHost host)
    {
        // Whatever the editor shows is what the block stores, for exactly its text.
        var stored = TextBlockFormatting.Resolve(host.Block);
        Assert.Equal(host.Editor.Formatting.Marks, stored.Marks);
        Assert.Equal(host.Editor.Formatting.Paragraphs, stored.Paragraphs);
        if (!host.Editor.Formatting.IsEmpty) Assert.True(host.Block.Formatting!.Describes(host.Block.Text, host.Block.MathEscapes));
    }

    // Every Run shows exactly the model's style for its units.
    private static void AssertRunsShowTheModel(RichEditorHost host)
    {
        var units = host.Editor.Units;
        var paragraphs = host.Editor.Document.Blocks.OfType<Paragraph>().ToList();
        Assert.Equal(units.ParagraphCount, paragraphs.Count);
        for (var index = 0; index < paragraphs.Count; index++)
        {
            var unit = units.ParagraphRange(index).Start;
            foreach (var inline in paragraphs[index].Inlines)
            {
                if (inline is InlineUIContainer) { unit++; continue; }
                var run = Assert.IsType<Run>(inline);
                foreach (var character in Enumerable.Range(unit, run.Text.Length))
                {
                    var style = host.Editor.Formatting.StyleAt(character);
                    Assert.Equal(style.Bold ? FontWeights.Bold : FontWeights.Normal, run.FontWeight);
                    Assert.Equal(style.Italic ? FontStyles.Italic : FontStyles.Normal, run.FontStyle);
                    Assert.Equal(style.Link is not null, ReferenceEquals(run.Foreground, LinkBrush));
                }

                unit += run.Text.Length;
            }
        }
    }

    // ------------------------------------------------------------------ rendering

    [Fact]
    public void Load_ShowsBoldItalicSizeFamilyAndLinks_InRunsNotPerCharacter() => With(
        Formatted("Bold Ital Big Serif Link plain",
        [
            NoteTextMark.Bold(0, 4), NoteTextMark.Italic(5, 4), NoteTextMark.FontSize(10, 3, 20),
            NoteTextMark.FontFamily(14, 5, "Georgia"), NoteTextMark.Link(20, 4, "https://example.com/")
        ]),
        host =>
        {
            Assert.Equal(FontWeights.Bold, RunAt(host, "Bold").FontWeight);
            Assert.Equal(FontStyles.Italic, RunAt(host, "Ital").FontStyle);
            Assert.Equal(20 * Dips, RunAt(host, "Big").FontSize, 3);
            Assert.StartsWith("Georgia", RunAt(host, "Serif").FontFamily.Source);
            var link = RunAt(host, "Link");
            Assert.Same(LinkBrush, link.Foreground);
            Assert.Equal(TextDecorations.Underline, link.TextDecorations);
            var plain = RunAt(host, " plain");
            Assert.Equal(FontWeights.Normal, plain.FontWeight);
            Assert.Equal(host.Editor.FontSize, plain.FontSize);
            Assert.Equal(DependencyProperty.UnsetValue, plain.ReadLocalValue(TextElement.FontWeightProperty));
            Assert.True(Runs(host).Count <= 10, $"{Runs(host).Count} runs");
            Assert.Equal("Bold Ital Big Serif Link plain", host.Editor.Text);
        });

    [Fact]
    public void BoldAndItalic_Overlapping_ShowBothWhereTheyMeet() => With(
        Formatted("aaaaabbbbbccccc", [NoteTextMark.Bold(0, 10), NoteTextMark.Italic(5, 10)]),
        host =>
        {
            var both = RunAt(host, "bbbbb");
            Assert.Equal(FontWeights.Bold, both.FontWeight);
            Assert.Equal(FontStyles.Italic, both.FontStyle);
            Assert.Equal(FontStyles.Normal, RunAt(host, "aaaaa").FontStyle);
            Assert.Equal(FontWeights.Normal, RunAt(host, "ccccc").FontWeight);
        });

    [Fact]
    public void AFontThatIsNotInstalled_FallsBackToTheNotesFont() => With(
        Formatted("Missing font here", [NoteTextMark.FontFamily(0, 7, "NoSuchFamily Xyz 9")]),
        host =>
        {
            var run = RunAt(host, "Missing");
            Assert.Equal("NoSuchFamily Xyz 9, Segoe UI", run.FontFamily.Source);
            host.Drain();
            Assert.True(host.Editor.ActualHeight > 0);
            Assert.False(host.Editor.GetRectFromCharacterIndex(3, false).IsEmpty);
        });

    [Theory]
    [InlineData("English one\nEnglish two\nEnglish three", false)]
    [InlineData("שורה ראשונה\nשורה שנייה\nשורה שלישית", true)]
    public void ParagraphAlignment_IsPhysical_InBothDirections(string text, bool rightToLeft) => With(
        Formatted(text, [],
        [
            new NoteParagraphFormat { Index = 0, Align = "left" },
            new NoteParagraphFormat { Index = 1, Align = "center" }
        ]),
        host =>
        {
            var paragraphs = host.Editor.Document.Blocks.OfType<Paragraph>().ToList();
            Assert.Equal(rightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight, host.Editor.FlowDirection);
            // A FlowDocument's alignment is relative to its direction: physical left is "Right" in RTL.
            Assert.Equal(rightToLeft ? TextAlignment.Right : TextAlignment.Left, paragraphs[0].TextAlignment);
            Assert.Equal(TextAlignment.Center, paragraphs[1].TextAlignment);
            // Auto: no override; the block's own (direction-based) alignment.
            Assert.Equal(DependencyProperty.UnsetValue, paragraphs[2].ReadLocalValue(Block.TextAlignmentProperty));
            Assert.Equal(host.Editor.Document.TextAlignment, paragraphs[2].TextAlignment);
        });

    [Fact]
    public void MixedDirectionText_KeepsItsAutomaticDirection_WithFormatting() => With(
        Formatted("Hello שלום world", [NoteTextMark.Bold(6, 4)]),
        host =>
        {
            Assert.Equal(FlowDirection.LeftToRight, host.Editor.FlowDirection);
            Assert.Equal(FontWeights.Bold, RunAt(host, "שלום").FontWeight);
            Assert.Equal(DependencyProperty.UnsetValue, RunAt(host, "שלום").ReadLocalValue(FrameworkElement.FlowDirectionProperty));
        });

    [Fact]
    public void AFormulaInsideFormatting_IsDrawnUnchanged_BetweenFormattedText() => With(
        Formatted("a $x^{2}$ b", [NoteTextMark.Bold(0, 5)]),
        host =>
        {
            var paragraph = host.Editor.Document.Blocks.OfType<Paragraph>().Single();
            var inlines = paragraph.Inlines.ToList();
            Assert.Equal(3, inlines.Count);
            Assert.Equal(FontWeights.Bold, Assert.IsType<Run>(inlines[0]).FontWeight);
            var formula = Assert.IsType<InlineFormulaElement>(Assert.IsType<InlineUIContainer>(inlines[1]).Child);
            Assert.Equal("x^{2}", formula.Latex);
            Assert.Equal(FontWeights.Bold, Assert.IsType<Run>(inlines[2]).FontWeight);
            Assert.Equal("a $x^{2}$ b", host.Block.Text);
        });

    [Fact]
    public void CaretSelectionAndRects_AreUnchangedByRunBoundaries() => With(
        Formatted("abcdefghij $y$ klm", [NoteTextMark.Bold(3, 3), NoteTextMark.Italic(5, 4), NoteTextMark.Link(12, 3, "https://a.example/")]),
        host =>
        {
            var text = host.Editor.Text;
            foreach (var offset in new[] { 0, 2, 3, 4, 5, 6, 9, 10, 11, 14, 15, text.Length })
            {
                host.Editor.CaretIndex = offset;
                Assert.Equal(offset, host.Editor.CaretIndex);
                Assert.False(host.Editor.GetRectFromCharacterIndex(offset, false).IsEmpty);
            }

            host.Editor.Select(2, 6);
            Assert.Equal((2, 6), (host.Editor.SelectionStart, host.Editor.SelectionLength));
            host.Editor.Select(10, 5); // across the formula
            Assert.Equal((10, 5), (host.Editor.SelectionStart, host.Editor.SelectionLength));
        });

    // ------------------------------------------------------------------ operations and history

    [Fact]
    public void ToggleBold_IsOneUndoStep_AndRedoRestoresIt() => With(new TextNoteBlock { Text = "Hello world" }, host =>
    {
        host.Focus();
        host.Editor.Select(0, 5);
        Assert.True(host.Editor.ToggleBold());
        Assert.Equal("bold[0,5)", Marks(host));
        Assert.Equal(FontWeights.Bold, RunAt(host, "Hello").FontWeight);
        AssertStored(host);

        host.Execute(ApplicationCommands.Undo);
        Assert.Equal("", Marks(host));
        Assert.Null(host.Block.Formatting);
        AssertRunsShowTheModel(host);

        host.Execute(ApplicationCommands.Redo);
        Assert.Equal("bold[0,5)", Marks(host));
        AssertRunsShowTheModel(host);
        AssertStored(host);
    });

    [Fact]
    public void TypingBeforeAFormattingChange_StaysItsOwnStep() => With(new TextNoteBlock { Text = "abc" }, host =>
    {
        host.Focus();
        host.Editor.CaretIndex = 3;
        host.Type("def");
        host.Editor.Select(0, 6);
        host.Editor.ToggleItalic();

        host.Execute(ApplicationCommands.Undo);
        Assert.Equal("abcdef", host.Block.Text);
        Assert.Equal("", Marks(host));
        host.Execute(ApplicationCommands.Undo);
        Assert.Equal("abc", host.Block.Text);
    });

    [Fact]
    public void EveryFormattingOperation_IsOneStep() => With(new TextNoteBlock { Text = "one two\nthree" }, host =>
    {
        host.Focus();
        host.Editor.Select(0, 3);
        Assert.True(host.Editor.SetFontSize(18));
        Assert.True(host.Editor.SetFontFamily("Georgia"));
        Assert.True(host.Editor.SetLink("https://example.com/"));
        host.Editor.Select(8, 0);
        Assert.True(host.Editor.SetParagraphAlignment(NoteParagraphAlignment.Center));
        Assert.Equal("link[0,3)https://example.com/ fontSize[0,3)18 fontFamily[0,3)Georgia", Marks(host));
        Assert.Equal(NoteParagraphAlignment.Center, host.Editor.Formatting.AlignmentOf(1));
        Assert.Equal(TextAlignment.Center, host.Editor.Document.Blocks.OfType<Paragraph>().Last().TextAlignment);
        AssertStored(host);

        host.Execute(ApplicationCommands.Undo);
        Assert.Equal(NoteParagraphAlignment.Auto, host.Editor.Formatting.AlignmentOf(1));
        host.Execute(ApplicationCommands.Undo);
        Assert.Equal("fontSize[0,3)18 fontFamily[0,3)Georgia", Marks(host));
        host.Execute(ApplicationCommands.Undo);
        Assert.Equal("fontSize[0,3)18", Marks(host));
        host.Execute(ApplicationCommands.Undo);
        Assert.Equal("", Marks(host));
        Assert.Equal("one two\nthree", host.Block.Text);
    });

    [Fact]
    public void Operations_RejectUnusableValues_AndAReadOnlyEditor() => With(new TextNoteBlock { Text = "abc" }, host =>
    {
        host.Editor.Select(0, 3);
        Assert.False(host.Editor.SetLink("javascript:alert(1)"));
        Assert.False(host.Editor.SetFontFamily("C:\\evil.ttf"));
        Assert.False(host.Editor.SetFontSize(double.NaN));
        host.Editor.IsReadOnly = true;
        Assert.False(host.Editor.ToggleBold());
        Assert.False(host.Editor.CanFormat);
        Assert.Null(host.Block.Formatting);
    });

    [Fact]
    public void State_TellsTheToolbarWhatTheSelectionIs() => With(
        Formatted("Hello world", [NoteTextMark.Bold(0, 5), NoteTextMark.Link(6, 5, "https://a.example/")]),
        host =>
        {
            host.Editor.Select(0, 5);
            var bold = host.Editor.GetFormattingState();
            Assert.True(bold.Bold);
            Assert.False(bold.HasLink);
            host.Editor.Select(3, 5);
            Assert.Null(host.Editor.GetFormattingState().Bold);
            host.Editor.CaretIndex = 8;
            Assert.Equal("https://a.example/", host.Editor.GetFormattingState().Link);
        });

    // ------------------------------------------------------------------ typing

    [Fact]
    public void TypingAtTheEndOfBold_ContinuesBold() => With(Formatted("Bold plain", [NoteTextMark.Bold(0, 4)]), host =>
    {
        host.Focus();
        host.Editor.CaretIndex = 4;
        host.Type("er");
        Assert.Equal("Bolder plain", host.Block.Text);
        Assert.Equal("bold[0,6)", Marks(host));
        AssertRunsShowTheModel(host);
        AssertStored(host);
    });

    [Fact]
    public void TypingInsideARun_NeverRebuildsAnything() => With(Formatted("Bold text here", [NoteTextMark.Bold(0, 9)]), host =>
    {
        host.Focus();
        host.Editor.CaretIndex = 2;
        var rebuilds = host.Editor.FormattingRebuilds;
        host.Type("xyz");
        Assert.Equal(rebuilds, host.Editor.FormattingRebuilds);
        Assert.Equal("bold[0,12)", Marks(host));
    });

    [Fact]
    public void TypingRightAfterALink_IsNotPartOfIt() => With(Formatted("see link", [NoteTextMark.Link(4, 4, "https://a.example/")]), host =>
    {
        host.Focus();
        host.Editor.CaretIndex = 8;
        host.Type("ed");
        Assert.Equal("see linked", host.Block.Text);
        Assert.Equal("link[4,8)https://a.example/", Marks(host));
        AssertRunsShowTheModel(host); // every typed character is shown as plain text, not as the link
    });

    [Fact]
    public void ToggledAtTheCaret_TheNextTypedTextIsBold_UntilTheCaretMoves() => With(new TextNoteBlock { Text = "ab cd" }, host =>
    {
        host.Focus();
        host.Editor.CaretIndex = 2;
        Assert.True(host.Editor.ToggleBold());
        Assert.True(host.Editor.GetFormattingState().Bold);
        Assert.Null(host.Block.Formatting); // nothing changed yet: no undo step either
        host.Type("XY");
        Assert.Equal("abXY cd", host.Block.Text);
        Assert.Equal("bold[2,4)", Marks(host));
        AssertRunsShowTheModel(host);

        host.Editor.ToggleItalic();
        host.Editor.CaretIndex = 0; // moving away forgets it
        host.Type("Z");
        Assert.Equal("bold[3,5)", Marks(host));
    });

    [Fact]
    public void TypingOverASelection_TakesItsFirstCharactersFormatting() => With(Formatted("old bold word", [NoteTextMark.Bold(4, 4)]), host =>
    {
        host.Focus();
        host.Editor.Select(4, 4);
        host.Type("new");
        Assert.Equal("old new word", host.Block.Text);
        Assert.Equal("bold[4,7)", Marks(host));
        AssertRunsShowTheModel(host);
    });

    [Fact]
    public void Enter_KeepsBoldAndAlignment_BackspaceJoinsIntoTheFirstParagraph() => With(
        Formatted("Title", [NoteTextMark.Bold(0, 5)], [new NoteParagraphFormat { Index = 0, Align = "center" }]),
        host =>
        {
            host.Focus();
            host.Editor.CaretIndex = 5;
            host.Type("\nNext");
            Assert.Equal("Title\r\nNext", host.Block.Text);
            Assert.Equal("bold[0,11)", Marks(host));
            Assert.Equal(NoteParagraphAlignment.Center, host.Editor.Formatting.AlignmentOf(1));
            AssertRunsShowTheModel(host);
            AssertStored(host);

            host.Editor.SetParagraphAlignment(NoteParagraphAlignment.Right);
            host.Editor.CaretIndex = 7;
            host.Key(Key.Back); // joins "Next" into the centered first paragraph
            Assert.Equal("TitleNext", host.Block.Text);
            Assert.Equal(NoteParagraphAlignment.Center, host.Editor.Formatting.AlignmentOf(0));
            Assert.Single(host.Editor.Document.Blocks);
            AssertStored(host);
        });

    [Fact]
    public void DeleteAcrossALineBreak_JoinsTheParagraphs() => With(
        Formatted("one\r\ntwo", [NoteTextMark.Italic(5, 3)], [new NoteParagraphFormat { Index = 1, Align = "right" }]),
        host =>
        {
            host.Focus();
            host.Editor.CaretIndex = 3;
            host.Key(Key.Delete);
            Assert.Equal("onetwo", host.Block.Text);
            Assert.Equal("italic[3,6)", Marks(host));
            Assert.Equal(NoteParagraphAlignment.Auto, host.Editor.Formatting.AlignmentOf(0));
            AssertRunsShowTheModel(host);
        });

    [Fact]
    public void RealWindowsTyping_BackspaceAndDelete_KeepFormattingRight() => With(Formatted("12345 x", [NoteTextMark.Bold(0, 5)]), host =>
    {
        host.Focus();
        host.Editor.CaretIndex = 5;
        Win32KeyInput.Type(host.Window, "67");
        Assert.Equal("1234567 x", host.Block.Text);
        Assert.Equal("bold[0,7)", Marks(host));
        Win32KeyInput.Press(host.Window, Win32KeyInput.Backspace);
        Assert.Equal("bold[0,6)", Marks(host));
        host.Editor.CaretIndex = 0;
        Win32KeyInput.Press(host.Window, Win32KeyInput.Delete);
        Assert.Equal("23456 x", host.Block.Text);
        Assert.Equal("bold[0,5)", Marks(host));
        Win32KeyInput.Press(host.Window, 0x0D); // Enter
        Assert.Equal("\r\n23456 x", host.Block.Text);
        AssertRunsShowTheModel(host);
        AssertStored(host);
    });

    [Fact]
    public void RealWindowsTyping_ReplacesASelection_UndoesIt_AndConvertsNextToFormatting() => With(
        Formatted("price 100 total", [NoteTextMark.Bold(6, 3)]),
        host =>
        {
            host.Focus();
            host.Editor.Select(6, 3);
            Win32KeyInput.Type(host.Window, "250");             // typed over the bold selection
            Assert.Equal("price 250 total", host.Block.Text);
            Assert.Equal("bold[6,9)", Marks(host));
            host.Execute(ApplicationCommands.Undo);
            Assert.Equal("price 100 total", host.Block.Text);
            Assert.Equal("bold[6,9)", Marks(host));
            AssertRunsShowTheModel(host);

            host.Editor.CaretIndex = 9;                          // right after the bold number
            host.Type("sqrt9");                                  // letters (layout independent), then a real Space
            Win32KeyInput.Press(host.Window, 0x20);
            // Typed right after the bold number, "sqrt9" and its space continue bold; "100sqrt9" is one
            // word (100·√9), and the formula replacing it takes the first replaced unit's formatting.
            Assert.Equal(@"price $100 \cdot \sqrt{9}$  total", host.Block.Text);
            Assert.Equal("bold[6,8)", Marks(host));
            AssertRunsShowTheModel(host);
            AssertStored(host);
        });

    [Fact]
    public void CopyAndPasteThroughTheSystemClipboard_KeepFormatting() => With(
        Formatted("copy THIS text", [NoteTextMark.Bold(5, 4), NoteTextMark.Link(5, 4, "https://a.example/")]),
        host =>
        {
            host.Focus();
            host.Editor.Select(5, 4);
            try
            {
                host.Editor.CopySelection();
                host.Editor.CaretIndex = host.Editor.Text.Length;
                host.Type(" ");
                host.Editor.PasteClipboard();
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                return; // another program holds the clipboard; the private format itself is covered above
            }

            host.Drain();
            Assert.Equal("copy THIS text THIS", host.Block.Text);
            Assert.Equal("bold[5,9) link[5,9)https://a.example/ bold[15,19) link[15,19)https://a.example/", Marks(host));
            AssertRunsShowTheModel(host);
        });

    // ------------------------------------------------------------------ formulas

    [Fact]
    public void ShorthandConversionInsideBold_TheFormulaIsCoveredToo() => With(Formatted("x ", [NoteTextMark.Bold(0, 2)]), host =>
    {
        host.Focus();
        host.Editor.CaretIndex = 2;
        host.Type("sqrt9 ");
        Assert.Equal(@"x $\sqrt{9}$ ", host.Block.Text);
        Assert.Single(host.Formulas);
        Assert.Equal("bold[0,4)", Marks(host));
        AssertRunsShowTheModel(host);
        AssertStored(host);

        host.Execute(ApplicationCommands.Undo); // the conversion alone
        Assert.Equal("x sqrt9 ", host.Block.Text);
        Assert.Equal("bold[0,8)", Marks(host));
    });

    [Fact]
    public void InspectorCommitAndConvertToText_KeepTheFormulasFormatting() => With(Formatted("a $x$ b", [NoteTextMark.Italic(0, 5)]), host =>
    {
        var formula = host.Formulas.Single();
        host.Editor.OpenFormulaInspector(formula);
        host.Drain();
        host.Editor.FormulaInspector.Field.Text = "y^{2}";
        Assert.True(host.Editor.FormulaInspector.Commit(refocus: true));
        host.Drain();
        Assert.Equal("a $y^{2}$ b", host.Block.Text);
        Assert.Equal("italic[0,5)", Marks(host));

        host.Editor.ConvertToText(host.Formulas.Single());
        host.Drain();
        Assert.Equal("a y^{2} b", host.Block.Text);
        Assert.Equal("italic[0,9)", Marks(host));
        AssertRunsShowTheModel(host);
        AssertStored(host);
    });

    // ------------------------------------------------------------------ clipboard (Notes to Notes)

    [Fact]
    public void CopyAndPasteWithinNotes_KeepsMarksLinksFormulasAndAlignment() => WpfTestApplication.Run(() =>
    {
        // Units: a b ␠ [x] ␠ c d ⏎ l i n e ␠ t w o — bold "ab[x]", italic "[x] cd", a link on "line".
        using var source = new RichEditorHost(Formatted("ab $x$ cd\nline two",
            [NoteTextMark.Bold(0, 4), NoteTextMark.Italic(3, 4), NoteTextMark.Link(8, 4, "https://a.example/")],
            [new NoteParagraphFormat { Index = 1, Align = "center" }]));
        source.Editor.Select(1, source.Editor.Text.Length - 1);
        var data = source.Editor.CreateDataObject(source.Editor.SelectionSpans(), source.Editor.SelectionFormatting());
        source.Dispose();

        using var target = new RichEditorHost(new TextNoteBlock { Text = "[]" });
        target.Focus();
        target.Editor.CaretIndex = 1;
        var clip = NoteRichTextEditor.ReadClipboard(data)!.Value;
        target.Editor.InsertSpans(clip.Spans, clip.Formatting);

        Assert.Equal("[b $x$ cd\nline two]", target.Block.Text);
        Assert.Equal("bold[1,4) italic[3,7) link[8,12)https://a.example/", Marks(target));
        Assert.Equal(NoteParagraphAlignment.Center, target.Editor.Formatting.AlignmentOf(1));
        Assert.Equal("x", target.Formulas.Single().Latex);
        AssertRunsShowTheModel(target);
        AssertStored(target);
    });

    [Fact]
    public void PlainTextFromElsewhere_IsFormattedLikeTypingThere() => With(Formatted("bold", [NoteTextMark.Bold(0, 4)]), host =>
    {
        host.Focus();
        host.Editor.CaretIndex = 4;
        var data = new DataObject();
        data.SetText("ER and $x$", TextDataFormat.UnicodeText);
        var clip = NoteRichTextEditor.ReadClipboard(data)!.Value;
        Assert.Null(clip.Formatting);
        host.Editor.InsertSpans(clip.Spans, clip.Formatting);
        Assert.Equal("boldER and $x$", host.Block.Text);
        Assert.Equal("bold[0,12)", Marks(host));
    });

    [Fact]
    public void ThePrivateFormat_StillGivesOtherAppsPlainText_AndOlderBuildsTheirFields() => With(
        Formatted("Hi $x$", [NoteTextMark.Bold(0, 2)]),
        host =>
        {
            host.Editor.Select(0, host.Editor.Text.Length);
            var data = host.Editor.CreateDataObject(host.Editor.SelectionSpans(), host.Editor.SelectionFormatting());
            Assert.Equal("Hi $x$", data.GetText());
            var json = (string)data.GetData(NoteRichTextEditor.ClipboardFormat)!;
            // The N4 reader's own fields are still there; the formatting is one more property.
            var older = System.Text.Json.JsonSerializer.Deserialize<InlineMathContent>(json,
                new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
            Assert.Equal("Hi $x$", older.Text);
            Assert.Contains("\"formatting\"", json, StringComparison.Ordinal);
        });

    [Fact]
    public void Cut_IsOneStep_AndUndoBringsTheFormattingBack() => With(Formatted("keep CUT keep", [NoteTextMark.Bold(5, 3)]), host =>
    {
        host.Focus();
        host.Editor.Select(5, 4);
        try { host.Editor.CutSelection(); }
        catch (System.Runtime.InteropServices.COMException) { return; } // another program holds the clipboard
        Assert.Equal("keep keep", host.Block.Text);
        Assert.Equal("", Marks(host));
        host.Execute(ApplicationCommands.Undo);
        Assert.Equal("keep CUT keep", host.Block.Text);
        Assert.Equal("bold[5,8)", Marks(host));
        AssertRunsShowTheModel(host);
    });

    // ------------------------------------------------------------------ outside writes

    [Fact]
    public void FormattingWrittenFromOutside_IsShown() => With(new TextNoteBlock { Text = "outside" }, host =>
    {
        host.Block.Formatting = NoteTextFormatting.From(
            TextFormatting.Create([NoteTextMark.Bold(0, 3)], [], TextUnits.FromProse("outside")), "outside", false);
        host.Drain();
        Assert.Equal("bold[0,3)", Marks(host));
        Assert.Equal(FontWeights.Bold, RunAt(host, "out").FontWeight);
    });

    [Fact]
    public void ANewerBuildsFormatting_IsKept_AndCannotBeChangedHere() => WpfTestApplication.Run(() =>
    {
        var opaque = NoteTextFormattingJsonConverter.Parse(System.Text.Json.JsonDocument.Parse("""{ "version": 7 }""").RootElement);
        var block = new TextNoteBlock { Text = "future", Formatting = opaque };
        using var host = new RichEditorHost(block);
        host.Editor.Select(0, 3);
        Assert.False(host.Editor.CanFormat);
        Assert.False(host.Editor.ToggleBold());
        host.Focus();
        host.Editor.CaretIndex = 6;
        host.Type("!");
        Assert.Equal("future!", block.Text);
        Assert.Same(opaque, block.Formatting);
    });
}

/// <summary>Shares the model tests' compact description of marks.</summary>
internal static class TextFormattingModelTestsBridge
{
    public static string Describe(TextFormatting formatting) => FloatingTools.Tests.Notes.Formatting.TextFormattingModelTests.Describe(formatting);
}
