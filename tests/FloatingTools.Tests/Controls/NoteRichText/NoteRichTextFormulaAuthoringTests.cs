using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.MathInput;

namespace FloatingTools.Tests.Controls.NoteRichText;

/// <summary>F2-C: typing shorthand into formulas, explicit LaTeX, and editing in the Formula Inspector.</summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NoteRichTextFormulaAuthoringTests
{
    private static void With(string text, Action<RichEditorHost> test, List<InlineMathInput>? inputs = null) =>
        WpfTestApplication.Run(() =>
        {
            using var host = new RichEditorHost(text, inputs);
            host.Editor.CaretIndex = text.Length;
            test(host);
        });

    private static IReadOnlyList<InlineMathSpan> Saved(RichEditorHost host) =>
        InlineMathText.Parse(host.Block.Text, host.Block.MathInputs, host.Block.MathEscapes);

    private static InlineFormulaSpan Formula(string latex, string input) =>
        input == latex ? new InlineFormulaSpan(latex) : new InlineFormulaSpan(latex, new InlineMathInput(latex, input));

    // ------------------------------------------------------------------ A. auto-conversion

    [Theory]
    [InlineData("4בחירה2", @"\binom{4}{2}")]
    [InlineData("4מעל2", @"\binom{4}{2}")]
    [InlineData("sqrt9", @"\sqrt{9}")]
    [InlineData("sqrt(9)", @"\sqrt{9}")]
    [InlineData("xבריבוע", "x^{2}")]
    [InlineData("איקסבריבוע", "x^{2}")]
    [InlineData("7איקס", "7x")]
    [InlineData("6ווי", "6y")]
    [InlineData("3דאבליו", "3w")]
    [InlineData("2זאד", "2z")]
    [InlineData("xשורש9", @"x \cdot \sqrt{9}")]
    [InlineData("איקסשורש9", @"x \cdot \sqrt{9}")]
    [InlineData("2שורש5", @"2 \cdot \sqrt{5}")]
    [InlineData("1over2", @"\frac{1}{2}")]
    [InlineData("AאיחודB", @"A \cup B")]
    [InlineData("AunionB", @"A \cup B")]
    [InlineData("AחיתוךB", @"A \cap B")]
    [InlineData("AintersectionB", @"A \cap B")]
    [InlineData("xשייךA", @"x \in A")]
    [InlineData("AמוכלB", @"A \subseteq B")]
    public void HighConfidenceShorthand_ConvertsOnSpaceAndKeepsTheSpace(string typed, string latex) => With("", host =>
    {
        host.Type(typed + " ");

        Assert.Equal<InlineMathSpan>([Formula(latex, typed), new InlineTextSpan(" ")], Saved(host));
        Assert.Equal(host.Block.Text.Length, host.Editor.CaretIndex); // after the formula and the space
        Assert.Single(host.Formulas);
        host.Type("x");
        Assert.EndsWith(" x", host.Block.Text); // typing goes on after the formula
    });

    [Theory]
    [InlineData("שלום 4בחירה2 עולם", "שלום ", @"\binom{4}{2}", "4בחירה2", " עולם")]
    [InlineData("ראו 4בחירה2, ואז", "ראו ", @"\binom{4}{2}", "4בחירה2", ", ואז")]       // punctuation stays prose
    [InlineData("זה 4בחירה2. סוף", "זה ", @"\binom{4}{2}", "4בחירה2", ". סוף")]
    [InlineData("see sqrt9) ok", "see ", @"\sqrt{9}", "sqrt9", ") ok")]                 // an unmatched ')' stays prose
    [InlineData("ושורש9 כאן", "ו", @"\sqrt{9}", "שורש9", " כאן")]                     // a Hebrew prefix stays prose
    [InlineData("ל-4בחירה2 כאן", "ל-", @"\binom{4}{2}", "4בחירה2", " כאן")]
    public void ConversionKeepsProseAroundTheMathExactly(string typed, string before, string latex, string input, string after) => With("", host =>
    {
        host.Type(typed);

        Assert.Equal<InlineMathSpan>([new InlineTextSpan(before), Formula(latex, input), new InlineTextSpan(after)], Saved(host));
    });

    [Fact]
    public void AWordSplitAcrossRuns_StillConverts() => With("ab ", host =>
    {
        // Typing can split a word over several Runs: the saved-text mapping does not care.
        var paragraph = (Paragraph)host.Editor.Document.Blocks.FirstBlock;
        paragraph.Inlines.Add(new Run("4בח"));
        paragraph.Inlines.Add(new Run("ירה2"));
        host.Drain();
        host.Editor.CaretIndex = host.Editor.Text.Length;
        Assert.True(paragraph.Inlines.OfType<Run>().Count() >= 2);

        host.Type(" ");

        Assert.Equal<InlineMathSpan>([new InlineTextSpan("ab "), Formula(@"\binom{4}{2}", "4בחירה2"), new InlineTextSpan(" ")], Saved(host));
    });

    [Fact]
    public void TypingRightAfterAFormula_AndOnALaterLine_Converts() => With("$x$", host =>
    {
        host.Type("sqrt9 \n4בחירה2 ");

        var saved = Saved(host);
        Assert.Equal(3, saved.OfType<InlineFormulaSpan>().Count());
        Assert.Equal(@"\sqrt{9}", ((InlineFormulaSpan)saved[1]).Latex);
        Assert.Contains(saved, span => span is InlineFormulaSpan { Latex: @"\binom{4}{2}" });
    });

    [Fact]
    public void FastTyping_ConvertsEveryWord() => With("", host =>
    {
        host.TypeFast("4בחירה2 sqrt9 איקסבריבוע ");

        Assert.Equal<InlineMathSpan>(
        [
            Formula(@"\binom{4}{2}", "4בחירה2"), new InlineTextSpan(" "), Formula(@"\sqrt{9}", "sqrt9"),
            new InlineTextSpan(" "), Formula("x^{2}", "איקסבריבוע"), new InlineTextSpan(" "),
        ], Saved(host));
        Assert.Equal(host.Block.Text.Length, host.Editor.CaretIndex);
    });

    // ------------------------------------------------------------------ B. false positives

    [Theory]
    [InlineData("x")]
    [InlineData("12")]
    [InlineData("x=5")]
    [InlineData("a-b")]
    [InlineData("1/2")]
    [InlineData("4C2")]
    [InlineData("5!")]
    [InlineData("sin30")]
    [InlineData("x_1")]
    [InlineData("7x")]
    [InlineData("2x")]
    [InlineData("ab")]
    [InlineData("H2O")]
    [InlineData("A4")]
    [InlineData("CO2")]
    [InlineData("MP3")]
    [InlineData("3D")]
    [InlineData("4G")]
    [InlineData("2B")]
    [InlineData("cost")]
    [InlineData("sine")]
    [InlineData("logo")]
    [InlineData("lime")]
    [InlineData("tank")]
    [InlineData("alpha")]
    [InlineData("pi")]
    [InlineData("https://example.com/sqrt9")]
    [InlineData("name@example.com")]
    [InlineData(@"C:\notes\sqrt9")]
    [InlineData("$20")]
    [InlineData("שלום")]
    public void MediumLowAndUnknownWords_StayProse(string typed) => With("", host =>
    {
        host.Type(typed + " ");

        Assert.Empty(host.Formulas);
        Assert.Equal<InlineMathSpan>([new InlineTextSpan(typed + " ")], Saved(host));
    });

    // ------------------------------------------------------------------ explicit LaTeX

    [Theory]
    [InlineData("$x^2$", "x^2")]
    [InlineData(@"\(x^2\)", "x^2")]
    [InlineData(@"area $\frac{1}{2}$", @"\frac{1}{2}")]
    public void ExplicitLatex_ConvertsWhenItsClosingDelimiterIsTyped(string typed, string latex) => With("", host =>
    {
        host.Type(typed + " done");

        var formula = Assert.Single(Saved(host).OfType<InlineFormulaSpan>());
        Assert.Equal(new InlineFormulaSpan(latex), formula); // LaTeX typed: no separate original
        Assert.EndsWith(" done", host.Block.Text);
    });

    [Theory]
    [InlineData("costs $20 and $30 today")]
    [InlineData("$ x$ spaced")]
    [InlineData("broken $\\frac{1$ here")]
    [InlineData("$$x$$ display")]
    public void PricesSpacesAndBrokenLatex_StayProse(string typed) => With("", host =>
    {
        host.Type(typed);

        Assert.Empty(host.Formulas);
        Assert.Equal(typed, string.Concat(Saved(host).OfType<InlineTextSpan>().Select(span => span.Text)));
    });

    // ------------------------------------------------------------------ C. original input

    [Fact]
    public void OriginalInputs_PersistReloadAndStayWithIdenticalFormulas() => WpfTestApplication.Run(() =>
    {
        var block = new TextNoteBlock();
        using (var host = new RichEditorHost(block))
            host.Type("4בחירה2 7איקס sqrt9 איקסבריבוע ו-4מעל2 ");

        Assert.Equal(
        [
            new InlineMathInput(@"\binom{4}{2}", "4בחירה2"),
            new InlineMathInput("7x", "7איקס"),
            new InlineMathInput(@"\sqrt{9}", "sqrt9"),
            new InlineMathInput("x^{2}", "איקסבריבוע"),
            new InlineMathInput(@"\binom{4}{2}", "4מעל2")
        ], block.MathInputs);
        using var reloaded = new RichEditorHost(block);
        Assert.Equal(["4בחירה2", "7איקס", "sqrt9", "איקסבריבוע", "4מעל2"],
            reloaded.Formulas.Select(formula => formula.Input!.Input));
    });

    // ------------------------------------------------------------------ D. the Formula Inspector

    private static FormulaInspector Inspector(RichEditorHost host) => host.Editor.FormulaInspector;

    private static void Open(RichEditorHost host, InlineFormulaElement formula)
    {
        host.Editor.OpenFormulaInspector(formula);
        host.Drain();
    }

    [Theory]
    [InlineData("4בחירה2 ", "4בחירה2", true)]   // shorthand: what the user typed, read right to left
    [InlineData("7איקס ", "7איקס", true)]
    [InlineData("sqrt9 ", "sqrt9", false)]
    [InlineData("AאיחודB ", "AאיחודB", true)]
    [InlineData("איקסבריבוע ", "איקסבריבוע", true)]
    [InlineData("$x^2$ ", "x^2", false)]          // explicit LaTeX: without delimiters
    public void Inspector_ShowsWhatTheUserTyped(string typed, string source, bool rightToLeft) => With("", host =>
    {
        host.Type(typed);
        var formula = Assert.Single(host.Formulas);
        var saved = (host.Block.Text, host.Block.MathInputs);
        var size = formula.RenderSize;

        Open(host, formula);

        var field = Inspector(host).Field;
        Assert.Same(formula, Assert.Single(host.Formulas)); // still rendered, the same formula
        Assert.Equal(size, formula.RenderSize);             // the document never changes shape
        Assert.Empty(LogicalTreeHelper.GetChildren(formula).OfType<object>());
        Assert.True(formula.IsActive);
        Assert.Equal(source, field.Text);
        Assert.Equal(rightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight, field.FlowDirection);
        Assert.Equal("Formula source", System.Windows.Automation.AutomationProperties.GetName(field));
        Assert.True(field.IsKeyboardFocused);
        Assert.Equal(field.Text.Length, field.CaretIndex);
        Assert.Equal(saved, (host.Block.Text, host.Block.MathInputs)); // nothing saved changes while editing
    });

    [Fact]
    public void Inspector_WithoutAnOriginalShowsTheLatexLeftToRightInACodeFace() => With(@"ראו $\binom{4}{2}$ כעת", host =>
    {
        Open(host, Assert.Single(host.Formulas));
        var field = Inspector(host).Field;
        Assert.Equal(@"\binom{4}{2}", field.Text);
        Assert.Equal(FlowDirection.LeftToRight, field.FlowDirection);
        Assert.Contains("Mono", field.FontFamily.Source, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(host.Editor.FontSize * 0.9, field.FontSize, 3);
    });

    [Fact]
    public void HebrewShorthand_UsesProseTypographyAndNaturalRtl() => With("", host =>
    {
        host.Type("7איקס ");
        Open(host, Assert.Single(host.Formulas));
        var field = Inspector(host).Field;
        Assert.Equal(FlowDirection.RightToLeft, field.FlowDirection);
        Assert.Equal(host.Editor.FontFamily, field.FontFamily);
        Assert.Equal(host.Editor.FontSize, field.FontSize, 3);
    });

    [Fact]
    public void EnterCommitsAnEditAsOneUndoStepAndEscCancelsWithoutOne() => With("", host =>
    {
        host.Type("ראו 4בחירה2 ");
        var formula = Assert.Single(host.Formulas);
        var before = host.Block.Text;

        // Esc: unchanged, nothing recorded.
        Open(host, formula);
        host.TypeIntoFocused("9");
        Assert.Equal("4בחירה29", Inspector(host).Field.Text);
        host.KeyToFocused(Key.Escape);
        Assert.False(Inspector(host).IsOpen);
        Assert.False(formula.IsActive);
        Assert.Equal(before, host.Block.Text);
        Assert.True(host.Editor.IsKeyboardFocused);

        // Edit and Enter: the new formula, its new original, one step.
        Open(host, Assert.Single(host.Formulas));
        Inspector(host).Field.Text = "5בחירה3";
        host.KeyToFocused(Key.Enter);
        var updated = Assert.Single(host.Formulas);
        Assert.False(Inspector(host).IsOpen);
        Assert.False(updated.IsActive);
        Assert.True(host.Editor.IsKeyboardFocused);
        Assert.Equal(host.Block.Text.Length - " ".Length, host.Editor.CaretIndex); // just after the formula
        Assert.Equal(Formula(@"\binom{5}{3}", "5בחירה3"), updated.Span);
        Assert.Equal([new InlineMathInput(@"\binom{5}{3}", "5בחירה3")], host.Block.MathInputs);

        host.Execute(ApplicationCommands.Undo);
        Assert.Equal(before, host.Block.Text);
        Assert.Equal("4בחירה2", Assert.Single(host.Formulas).Input!.Input);
        host.Execute(ApplicationCommands.Redo);
        Assert.Equal("5בחירה3", Assert.Single(host.Formulas).Input!.Input);
        host.Execute(ApplicationCommands.Undo);
        host.Execute(ApplicationCommands.Undo); // then the conversion, back to the typed word
        Assert.Equal("ראו 4בחירה2 ", host.Block.Text);
    });

    [Fact]
    public void ADraftThatIsNotUnderstoodStaysOpenMarkedAndUnsaved() => With("", host =>
    {
        host.Type("4בחירה2 ");
        var formula = Assert.Single(host.Formulas);
        var saved = host.Block.Text;
        Open(host, formula);
        var inspector = Inspector(host);
        inspector.Field.Text = "4בחירה";

        host.KeyToFocused(Key.Enter);

        Assert.True(inspector.IsOpen);   // never deleted, never turned into text
        Assert.True(inspector.IsInvalid);
        Assert.True(inspector.Field.IsKeyboardFocused);
        Assert.Equal("4בחירה", inspector.Field.Text);
        Assert.Equal(Color.FromRgb(0xB7, 0x79, 0x1F), Assert.IsType<SolidColorBrush>(inspector.Field.BorderBrush).Color);
        Assert.Equal(new Thickness(0, 0, 0, 1.5), inspector.Field.BorderThickness);
        Assert.Equal(Visibility.Visible, inspector.Status.Visibility);
        Assert.Equal(saved, host.Block.Text);

        // The mark follows the draft: understood again, it clears without a commit.
        inspector.Field.Text = "4בחירה3";
        host.Drain();
        Assert.False(inspector.IsInvalid);
        Assert.Equal(Visibility.Collapsed, inspector.Status.Visibility);
        inspector.Field.Text = "4בחירה";
        host.KeyToFocused(Key.Enter);
        host.KeyToFocused(Key.Escape);
        Assert.False(inspector.IsOpen);
        Assert.Equal(Formula(@"\binom{4}{2}", "4בחירה2"), Assert.Single(host.Formulas).Span);
        Assert.Equal(saved, host.Block.Text);
    });

    [Fact]
    public void ALatexFormulaIsEditedAsLatex_UnrenderableLatexStaysOpen() => With(@"a $x^{2}$ b", host =>
    {
        Open(host, Assert.Single(host.Formulas));
        Inspector(host).Field.Text = @"\frac{1}{";
        host.KeyToFocused(Key.Enter);
        Assert.True(Inspector(host).IsInvalid);
        Inspector(host).Field.Text = @"\frac{1}{3}";
        host.KeyToFocused(Key.Enter);
        Assert.Equal(@"a $\frac{1}{3}$ b", host.Block.Text);
        Assert.True(host.Block.MathInputs is null or { Count: 0 });
    });

    [Fact]
    public void ClickingAwayCommits_AndEditingFormulaBCommitsAFirst() => With("", host =>
    {
        host.Type("4בחירה2 ו-sqrt9 ");
        var (a, b) = (host.Formulas[0], host.Formulas[1]);
        Open(host, a);
        Inspector(host).Field.Text = "5בחירה3";

        Open(host, b); // e.g. a double-click on B
        Assert.Equal(@"\binom{5}{3}", host.Formulas[0].Latex);
        Assert.Same(b, Inspector(host).Formula);
        Assert.Equal("sqrt9", Inspector(host).Field.Text);
        Assert.Single(host.Formulas, formula => formula.IsActive);

        Inspector(host).Field.Text = "sqrt16";
        // A press anywhere else in the window (here: the prose).
        PressProse(host);
        Assert.False(Inspector(host).IsOpen);
        Assert.Equal(@"\sqrt{16}", host.Formulas[1].Latex);
        Assert.DoesNotContain(host.Formulas, formula => formula.IsActive);
    });

    [Fact]
    public void AnInvalidDraftInA_IsCancelledWhenBOpens_NeverTrapping() => With("", host =>
    {
        host.Type("4בחירה2 ו-sqrt9 ");
        var saved = host.Block.Text;
        Open(host, host.Formulas[0]);
        Inspector(host).Field.Text = "4בחירה";
        host.KeyToFocused(Key.Enter);
        Assert.True(Inspector(host).IsInvalid);

        Open(host, host.Formulas[1]);

        Assert.Equal(saved, host.Block.Text); // A is exactly as it was
        Assert.Same(host.Formulas[1], Inspector(host).Formula);
        Assert.False(Inspector(host).IsInvalid);
        Assert.Equal("sqrt9", Inspector(host).Field.Text);
        Assert.True(Inspector(host).Field.IsKeyboardFocused);
        Assert.False(host.Formulas[0].IsActive);
        Assert.True(host.Formulas[1].IsActive);
    });

    [Fact]
    public void AStrayPressKeepsAnInvalidDraft_ASecondPressCancelsIt() => With("", host =>
    {
        host.Type("ab 4בחירה2 cd");
        var saved = host.Block.Text;
        Open(host, host.Formulas[0]);
        Inspector(host).Field.Text = "4בחירה";

        PressProse(host);
        Assert.True(Inspector(host).IsOpen);
        Assert.True(Inspector(host).IsInvalid);
        Assert.Equal("4בחירה", Inspector(host).Field.Text);

        PressProse(host);
        Assert.False(Inspector(host).IsOpen);
        Assert.Equal(saved, host.Block.Text);
    });

    [Fact]
    public void EscInTheTextDismissesAnInspectorLeftOpenByAStrayPress() => With("", host =>
    {
        host.Type("ab 4בחירה2 cd");
        Open(host, host.Formulas[0]);
        Inspector(host).Field.Text = "4בחירה";
        PressProse(host);
        host.Focus();
        host.Key(Key.Escape);
        Assert.False(Inspector(host).IsOpen);
    });

    [Fact]
    public void AnEmptyDraftRemovesTheFormulaAsOneStep() => With("", host =>
    {
        host.Type("a 4בחירה2 b");
        var saved = host.Block.Text;
        Open(host, host.Formulas[0]);
        Inspector(host).Field.Text = "  ";
        host.KeyToFocused(Key.Enter);
        Assert.Empty(host.Formulas);
        Assert.Equal("a  b", host.Block.Text);
        host.Execute(ApplicationCommands.Undo);
        Assert.Equal(saved, host.Block.Text);
    });

    [Fact]
    public void KeyboardPath_F2OrEnterOnASelectedFormulaEditsIt() => With("", host =>
    {
        host.Type("ab 4בחירה2 ");
        var formulaLength = host.Block.Text.Length - 4; // "ab " + formula + " "
        host.Editor.Select(3, formulaLength); // the formula
        host.Key(Key.F2);
        Assert.True(Inspector(host).IsOpen);
        Assert.True(host.Editor.Selection.IsEmpty); // editing is not a selection
        host.KeyToFocused(Key.Escape);

        host.Editor.Select(3, formulaLength);
        host.Key(Key.Enter);
        Assert.True(Inspector(host).IsOpen);
        Assert.DoesNotContain('\n', host.Block.Text); // Enter edited, it did not break the line
        host.KeyToFocused(Key.Escape);

        host.Editor.CaretIndex = 3 + formulaLength; // caret right after the formula
        host.Key(Key.F2);
        Assert.True(Inspector(host).IsOpen);
        host.KeyToFocused(Key.Escape);
    });

    [Fact]
    public void ARebuildOfTheBlockDropsTheDraftAndKeepsTheSavedFormula() => With("", host =>
    {
        host.Type("4בחירה2 ");
        var saved = host.Block.Text;
        Open(host, host.Formulas[0]);
        Inspector(host).Field.Text = "5בחירה3";
        host.Block.Text = saved + "x"; // an outside write (another view, a restore)
        host.Drain();
        Assert.False(Inspector(host).IsOpen);
        Assert.Equal(saved + "x", host.Block.Text);
    });

    // ------------------------------------------------------------------ Convert to text (Inspector)

    private static void ClickConvert(RichEditorHost host)
    {
        Inspector(host).ConvertButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        host.Drain();
    }

    [Theory]
    [InlineData("ראו 4בחירה4 כאן", "4בחירה4", FlowDirection.RightToLeft)]
    [InlineData("compute sqrt9 now", "sqrt9", FlowDirection.LeftToRight)]
    public void ConvertToText_TurnsTheFormulaIntoItsDraftAsOrdinaryText(string typed, string source, FlowDirection direction) => With("", host =>
    {
        host.Type(typed);
        var formula = Assert.Single(host.Formulas);
        var expected = typed;
        Assert.Equal(direction, host.Editor.FlowDirection);
        Open(host, formula);
        Assert.True(Inspector(host).ConvertButton.IsEnabled);
        Assert.Equal("Convert to text", System.Windows.Automation.AutomationProperties.GetName(Inspector(host).ConvertButton));

        ClickConvert(host);

        Assert.Empty(host.Formulas);
        Assert.Equal(expected, host.Block.Text);                       // ordinary prose, no $…$
        Assert.True(host.Block.MathInputs is null or { Count: 0 });    // nothing of the formula remains
        Assert.False(Inspector(host).IsOpen);
        Assert.True(host.Editor.IsKeyboardFocused);
        Assert.Equal(typed.IndexOf(source, StringComparison.Ordinal) + source.Length, host.Editor.CaretIndex);
    });

    [Theory]
    [InlineData("5בחירה3")]   // an edited, understood draft
    [InlineData("4בחירה")]    // a draft that is not understood: kept as prose on purpose
    public void ConvertToText_UsesTheDraftAsShown(string draft) => With("", host =>
    {
        host.Type("ראו 4בחירה4 כאן");
        Open(host, host.Formulas[0]);
        Inspector(host).Field.Text = draft;
        if (draft == "4בחירה")
        {
            host.KeyToFocused(Key.Enter);
            Assert.True(Inspector(host).IsInvalid);
        }

        ClickConvert(host);

        Assert.Equal($"ראו {draft} כאן", host.Block.Text);
        Assert.Empty(host.Formulas);
        Assert.Equal("ראו ".Length + draft.Length, host.Editor.CaretIndex);
    });

    [Fact]
    public void ConvertToText_ALatexFormulaBecomesItsLatexWithoutDelimiters() => With(@"see $\binom{4}{2}$ here", host =>
    {
        Open(host, host.Formulas[0]);
        ClickConvert(host);
        Assert.Equal(@"see \binom{4}{2} here", host.Block.Text);
        Assert.Empty(host.Formulas);
        Assert.Equal(@"see \binom{4}{2}".Length, host.Editor.CaretIndex);
    });

    [Fact]
    public void ConvertToText_IsUnavailableForAnEmptyDraft() => With("a $x$ b", host =>
    {
        Open(host, host.Formulas[0]);
        Inspector(host).Field.Text = "   ";
        host.Drain();
        Assert.False(Inspector(host).ConvertButton.IsEnabled);
        Inspector(host).ConvertToText(); // even called directly, nothing happens
        Assert.Equal("a $x$ b", host.Block.Text);
        Assert.True(Inspector(host).IsOpen);
        Inspector(host).Field.Text = "y";
        host.Drain();
        Assert.True(Inspector(host).ConvertButton.IsEnabled);
    });

    [Fact]
    public void ConvertToText_IsOneUndoStep_UndoRestoresFormulaAndOriginal_RedoConvertsAgain() => With("", host =>
    {
        host.Type("ראו 4בחירה4 כאן");
        var asFormula = (host.Block.Text, host.Block.MathInputs?.ToList());
        Open(host, host.Formulas[0]);
        ClickConvert(host);
        var asText = host.Block.Text;

        host.Execute(ApplicationCommands.Undo);
        Assert.Equal(asFormula.Text, host.Block.Text);
        Assert.Equal(asFormula.Item2, host.Block.MathInputs);
        Assert.Equal(Formula(@"\binom{4}{4}", "4בחירה4"), Assert.Single(host.Formulas).Span);

        host.Execute(ApplicationCommands.Redo);
        Assert.Equal(asText, host.Block.Text);
        Assert.Empty(host.Formulas);
    });

    [Fact]
    public void ConvertToText_ThenSpace_ConvertsTheWordAgain_ThereIsNoNeverConvertFlag() => With("", host =>
    {
        host.Type("ראו 4בחירה4");
        host.Type(" ");
        Open(host, host.Formulas[0]);
        ClickConvert(host);
        Assert.Equal("ראו 4בחירה4 ", host.Block.Text);
        Assert.Equal("ראו 4בחירה4".Length, host.Editor.CaretIndex); // 4בחירה4|

        host.Type(" "); // the ordinary typing path, High confidence: a formula again

        Assert.Equal(Formula(@"\binom{4}{4}", "4בחירה4"), Assert.Single(host.Formulas).Span);
        Assert.Equal([new InlineMathInput(@"\binom{4}{4}", "4בחירה4")], host.Block.MathInputs);
    });

    [Fact]
    public void ConvertToText_IsReachableWithTabAndEnter() => With("", host =>
    {
        host.Type("compute sqrt9 now");
        Open(host, host.Formulas[0]);
        Win32KeyInput.Press(host.Window, 0x09); // Tab: from the source to the action
        host.Drain();
        Assert.True(Inspector(host).ConvertButton.IsKeyboardFocused);
        Win32KeyInput.Press(host.Window, 0x0D); // Enter on the action
        host.Drain();
        Assert.Equal("compute sqrt9 now", host.Block.Text);
        Assert.Empty(host.Formulas);
        Assert.False(Inspector(host).IsOpen);
    });

    [Fact]
    public void EscOnTheActionRow_CancelsTheEdit() => With("", host =>
    {
        host.Type("ab 4בחירה2 cd");
        var saved = host.Block.Text;
        Open(host, host.Formulas[0]);
        Inspector(host).Field.Text = "5בחירה3";
        Win32KeyInput.Press(host.Window, 0x09);
        host.Drain();
        Assert.True(Inspector(host).ConvertButton.IsKeyboardFocused);
        Win32KeyInput.Press(host.Window, 0x1B);
        host.Drain();
        Assert.False(Inspector(host).IsOpen);
        Assert.Equal(saved, host.Block.Text);
    });

    private static void PressProse(RichEditorHost host)
    {
        ((Paragraph)host.Editor.Document.Blocks.FirstBlock).RaiseEvent(
            new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseDownEvent });
        host.Drain();
    }

    // ------------------------------------------------------------------ convert to text, menu

    [Fact]
    public void ConvertToText_IsTheExplicitWayBackToProseAsOneStep() => With("", host =>
    {
        host.Type("ראו 4בחירה2 ו-$x^2$ ");
        var saved = host.Block.Text;

        Assert.Equal(2, host.Formulas.Count);

        // Shorthand goes back to what the user typed; explicit LaTeX to its source.
        host.Editor.ConvertToText(host.Formulas[0]);
        Assert.Equal<InlineMathSpan>([new InlineTextSpan("ראו 4בחירה2 ו-"), new InlineFormulaSpan("x^2"), new InlineTextSpan(" ")], Saved(host));
        host.Editor.ConvertToText(host.Formulas[0]);
        Assert.Empty(host.Formulas);
        Assert.Equal<InlineMathSpan>([new InlineTextSpan("ראו 4בחירה2 ו-x^2 ")], Saved(host));

        host.Execute(ApplicationCommands.Undo);
        host.Execute(ApplicationCommands.Undo);
        Assert.Equal(saved, host.Block.Text);
    });

    [Fact]
    public void ContextMenu_OffersTheFormulaActionsOnAFormulaOnly() => With("", host =>
    {
        host.Type("4בחירה2 ");
        var menu = new ContextMenu();
        menu.Items.Add(new MenuItem { Header = "Copy block" });
        host.Editor.AddFormulaMenuItems(menu, host.Formulas[0]);
        Assert.Equal(["Edit formula", "Convert to text", "Copy formula source"],
            menu.Items.OfType<MenuItem>().Take(3).Select(item => (string)item.Header));

        ((MenuItem)menu.Items[2]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal("4בחירה2", NoteRichTextEditorTests.Retry(Clipboard.GetText));
    });

    // ------------------------------------------------------------------ E. history

    [Fact]
    public void UndoAfterConversion_RestoresTheTypedWordAndRedoConvertsAgain() => With("", host =>
    {
        host.Type("ראו 4בחירה2 ");

        host.Execute(ApplicationCommands.Undo);
        Assert.Equal("ראו 4בחירה2 ", host.Block.Text);
        Assert.Empty(host.Formulas);
        Assert.Equal(host.Block.Text.Length, host.Editor.CaretIndex);

        host.Execute(ApplicationCommands.Redo);
        Assert.Single(host.Formulas);

        host.Execute(ApplicationCommands.Undo);
        host.Execute(ApplicationCommands.Undo); // then the typing itself
        Assert.Equal(string.Empty, host.Block.Text);
    });

    [Fact]
    public void TypingAndUndoInsideTheInspector_NeverTouchTheBlocksHistory() => With("", host =>
    {
        host.Type("4בחירה2 ");
        var saved = host.Block.Text;
        Open(host, host.Formulas[0]);
        host.TypeIntoFocused("x");
        var field = Inspector(host).Field;
        Assert.Equal("4בחירה2x", field.Text);

        ApplicationCommands.Undo.Execute(null, field); // the field's own undo
        host.Drain();
        Assert.Equal("4בחירה2", field.Text);
        Assert.Equal(saved, host.Block.Text);
        Assert.Single(host.Formulas);
        Assert.True(Inspector(host).IsOpen);
        host.KeyToFocused(Key.Escape);
        Assert.Equal(Formula(@"\binom{4}{2}", "4בחירה2"), host.Formulas[0].Span);
        host.Execute(ApplicationCommands.Undo); // the block's last step is still the conversion
        Assert.Equal("4בחירה2 ", host.Block.Text);
        Assert.Empty(host.Formulas);
    });

    // ------------------------------------------------------------------ F. direction

    [Theory]
    [InlineData("נחשב 4בחירה2 ואז", FlowDirection.RightToLeft)]
    [InlineData("compute sqrt9 then", FlowDirection.LeftToRight)]
    [InlineData("4בחירה2 אחר כך", FlowDirection.RightToLeft)] // the formula never decides
    public void ConvertedFormulas_KeepTheBlockDirectionAndDrawLeftToRight(string typed, FlowDirection direction) => With("", host =>
    {
        host.Type(typed);
        Assert.Equal(direction, host.Editor.FlowDirection);
        Assert.Equal(FlowDirection.LeftToRight, Assert.Single(host.Formulas).FlowDirection);

        Open(host, host.Formulas[0]);
        Assert.Equal(direction, host.Editor.FlowDirection); // editing a source never changes it
        host.KeyToFocused(Key.Escape);
    });

    // ------------------------------------------------------------------ G. clipboard

    [Fact]
    public void InTheInspector_SelectAllCopyCutAndPasteActOnTheSourceOnly() => With("", host =>
    {
        host.Type("ab 4בחירה2 cd");
        var saved = host.Block.Text;
        Open(host, host.Formulas[0]);
        var field = Inspector(host).Field;

        ApplicationCommands.SelectAll.Execute(null, field);
        Assert.Equal("4בחירה2", field.SelectedText);
        ApplicationCommands.Copy.Execute(null, field);
        Assert.Equal("4בחירה2", NoteRichTextEditorTests.Retry(Clipboard.GetText));

        NoteRichTextEditorTests.Retry(() => Clipboard.SetText("$x$ sqrt9"));
        field.CaretIndex = field.Text.Length;
        ApplicationCommands.Paste.Execute(null, field);
        host.Drain();
        Assert.Equal("4בחירה2$x$ sqrt9", field.Text); // plain text in the field: no formula spans

        field.Select(0, "4בחירה2".Length);
        ApplicationCommands.Cut.Execute(null, field);
        host.Drain();
        Assert.Equal("$x$ sqrt9", field.Text);
        Assert.Equal("4בחירה2", NoteRichTextEditorTests.Retry(Clipboard.GetText));
        Assert.Equal(saved, host.Block.Text);
        Assert.Single(host.Formulas);
        host.KeyToFocused(Key.Escape);
    });

    // ------------------------------------------------------------------ IME

    [Fact]
    public void NothingConvertsWhileAnImeCompositionIsOpen() => With("", host =>
    {
        host.Type("4בחירה2");
        host.Focus();
        var composition = new TextComposition(InputManager.Current, host.Editor, string.Empty);
        host.Editor.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice, composition)
            { RoutedEvent = TextCompositionManager.PreviewTextInputStartEvent });
        Assert.True(host.Editor.IsComposing);

        host.Key(Key.Space);
        Assert.Empty(host.Formulas);

        host.Editor.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice, composition)
            { RoutedEvent = TextCompositionManager.TextInputEvent });
        host.Drain();
        Assert.False(host.Editor.IsComposing);
        host.Type(" ");
        Assert.Empty(host.Formulas); // the composed word was not followed by a typed space
    });
}
