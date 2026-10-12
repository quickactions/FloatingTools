using FloatingTools.App.Models;
using FloatingTools.App.Notes.MathInput;

namespace FloatingTools.Tests.Notes.MathInput;

/// <summary>Inline formulas inside TextNoteBlock.Text: parsing, serializing, storage gaps and inputs.</summary>
public sealed class InlineMathTextTests
{
    private static InlineFormulaSpan F(string latex, string? input = null) =>
        new(latex, input is null ? null : new InlineMathInput(latex, input));

    private static InlineTextSpan T(string text) => new(text);

    private static void AssertRoundTrip(params InlineMathSpan[] spans)
    {
        var saved = InlineMathText.Serialize(spans);
        var parsed = InlineMathText.Parse(saved.Text, saved.Inputs, saved.Escapes);
        Assert.Equal(Coalesce(spans), parsed);
        Assert.Equal(saved, InlineMathText.Serialize(parsed)); // stable
    }

    private static List<InlineMathSpan> Coalesce(IEnumerable<InlineMathSpan> spans)
    {
        var list = new List<InlineMathSpan>();
        foreach (var span in spans)
        {
            if (span is InlineTextSpan { Text.Length: 0 }) continue;
            if (span is InlineTextSpan text && list is [.., InlineTextSpan previous]) list[^1] = T(previous.Text + text.Text);
            else list.Add(span);
        }

        return list;
    }

    [Fact]
    public void TextWithFormulas_ParsesIntoTextAndFormulaSpansWithOriginals()
    {
        var spans = InlineMathText.Parse(@"נחשב $\binom{4}{2}$ ואז $x^{2}$ ו-\(x^2\)",
            [new(@"\binom{4}{2}", "4בחירה2"), new("x^{2}", "xבריבוע")]);

        Assert.Equal<InlineMathSpan>(
            [T("נחשב "), F(@"\binom{4}{2}", "4בחירה2"), T(" ואז "), F("x^{2}", "xבריבוע"), T(" ו-"), F("x^2")],
            spans);
        Assert.Equal(["4בחירה2", "xבריבוע", "x^2"], spans.OfType<InlineFormulaSpan>().Select(formula => formula.EditableSource));
        Assert.Equal([MathInputKind.Shorthand, MathInputKind.Shorthand, MathInputKind.Latex],
            spans.OfType<InlineFormulaSpan>().Select(formula => formula.Kind));
    }

    [Theory]
    [InlineData("costs $20")]
    [InlineData("costs 20$")]
    [InlineData("from $5 and $10")]
    [InlineData("a $ b $ c")]
    [InlineData("$$")]
    [InlineData("$$x$$")]
    [InlineData("$a$$b$")]
    [InlineData("$ x$")]
    [InlineData("$x $")]
    [InlineData("$x$2")]
    [InlineData("₪20 או $20 ו-$5.")]
    [InlineData(@"\(")]
    [InlineData(@"\(x")]
    [InlineData(@"\( \)")]
    [InlineData(@"C:\Users\name\file.txt")]
    [InlineData(@"\\server\share")]
    [InlineData(@"regex \d+ and \w")]
    [InlineData("$x\n$")]
    [InlineData("")]
    public void ProseThatIsNotAFormula_StaysExactlyAsWritten(string text)
    {
        var spans = InlineMathText.Parse(text);
        Assert.All(spans, span => Assert.IsType<InlineTextSpan>(span));
        Assert.Equal(text, string.Concat(spans.Cast<InlineTextSpan>().Select(span => span.Text)));
    }

    [Fact]
    public void Gap1_ProseEndingInABackslashBeforeAFormula_RoundTrips()
    {
        AssertRoundTrip(T(@"path\"), F("x^{2}"));
        AssertRoundTrip(T(@"two\\"), F(@"\frac{1}{2}"), T(" end"));
        AssertRoundTrip(T(@"a\"), F("x"), T("2"));     // and a digit after: \( \)
        // Only this case (prose ending in a backslash directly before a formula) needs the marker.
        var escaped = InlineMathText.Serialize([T(@"path\"), F("x^{2}")]);
        Assert.Equal(@"path\\$x^{2}$", escaped.Text);
        Assert.True(escaped.Escapes);
    }

    [Fact]
    public void Gap2_AdjacentFormulas_AreTwoFormulasNotDisplayMath()
    {
        var saved = InlineMathText.Serialize([F("a"), F("b"), F("c")]);
        Assert.Equal(@"$a$\(b\)\(c\)", saved.Text);
        Assert.DoesNotContain("$$", saved.Text);
        AssertRoundTrip(F("a"), F("b"), F("c"));
        AssertRoundTrip(T("x "), F("a", "A"), F("b", "B"), T(" y"));
    }

    [Fact]
    public void Gap3_FormulaFollowedByADigit_UsesParenthesisDelimiters()
    {
        var saved = InlineMathText.Serialize([F(@"\frac{1}{2}"), T("2 apples")]);
        Assert.Equal(@"\(\frac{1}{2}\)2 apples", saved.Text);
        AssertRoundTrip(F(@"\frac{1}{2}"), T("2 apples"));
        AssertRoundTrip(T("x"), F("y"), T("3"));
    }

    [Fact]
    public void LiteralDollarsAndBackslashesInProse_RoundTripBesideFormulas()
    {
        AssertRoundTrip(T("costs $20, "), F("x"), T(" or 20$ and $ alone"));
        AssertRoundTrip(T(@"escaped \$ and \\$ and \( and \\( "), F("y"), T(@" \) $"));
        AssertRoundTrip(T("$"), F("x"), T("$"));
        AssertRoundTrip(F("x"), T("$ after"));
        AssertRoundTrip(T("price$"), F("x"));
        AssertRoundTrip(T("₪20 ו-$30 "), F(@"\binom{4}{2}", "4בחירה2"), T(" שקלים"));
    }

    [Fact]
    public void FormulasThatCannotSitBetweenDollars_UseParentheses()
    {
        AssertRoundTrip(F(" x "));     // spaces inside
        AssertRoundTrip(F(@"x\"));     // ends with a backslash
        AssertRoundTrip(F(@"a\$b"));   // a TeX dollar inside
        Assert.Equal(@"\( x \)", InlineMathText.Serialize([F(" x ")]).Text);
    }

    [Fact]
    public void RandomSpanSequences_AlwaysRoundTrip()
    {
        string[] prose = ["a", " ", "$", @"\", "(", ")", "2", "x", "\n", "₪", "ש", "$$", @"\(", @"\)", @"\$"];
        string[] latex = ["x", "x^{2}", @"\frac{1}{2}", @"\binom{4}{2}", " y ", @"a\$b", @"x \cdot \sqrt{9}", @"\left(a\right)", "2", @"z\"];
        var random = new Random(20261010);
        for (var sample = 0; sample < 3000; sample++)
        {
            var spans = new List<InlineMathSpan>();
            for (var count = random.Next(1, 7); count > 0; count--)
            {
                if (random.Next(3) == 0)
                {
                    var formula = latex[random.Next(latex.Length)];
                    spans.Add(random.Next(2) == 0 ? F(formula) : F(formula, "input" + sample));
                }
                else
                {
                    spans.Add(T(string.Concat(Enumerable.Range(0, random.Next(1, 5)).Select(_ => prose[random.Next(prose.Length)]))));
                }
            }

            var saved = InlineMathText.Serialize(spans);
            Assert.True(Coalesce(spans).SequenceEqual(InlineMathText.Parse(saved.Text, saved.Inputs, saved.Escapes)),
                $"sample {sample}: {string.Join(" | ", spans)} → {saved.Text}");
        }
    }

    // ------------------------------------------------------------------ original inputs

    [Fact]
    public void RepeatedFormulas_KeepEachOwnOriginalInOrder()
    {
        var spans = new InlineMathSpan[] { F("x^{2}", "xבריבוע"), T(" ו "), F("x^{2}", "xsquared"), T(" ו "), F("x^{2}") };
        var saved = InlineMathText.Serialize(spans);
        Assert.Equal([new InlineMathInput("x^{2}", "xבריבוע"), new InlineMathInput("x^{2}", "xsquared")], saved.Inputs);
        Assert.Equal(["xבריבוע", "xsquared", "x^{2}"],
            InlineMathText.Parse(saved.Text, saved.Inputs).OfType<InlineFormulaSpan>().Select(formula => formula.EditableSource));

        // A LaTeX-typed formula before an identical shorthand one holds its place in the inputs.
        var latexFirst = new InlineMathSpan[] { F("x^{2}"), T(" ו "), F("x^{2}", "xבריבוע") };
        var placeheld = InlineMathText.Serialize(latexFirst);
        Assert.Equal([new InlineMathInput("x^{2}", "x^{2}", InlineMathInput.LatexKind), new InlineMathInput("x^{2}", "xבריבוע")], placeheld.Inputs);
        Assert.Equal(latexFirst, InlineMathText.Parse(placeheld.Text, placeheld.Inputs));
    }

    [Fact]
    public void DeletedInsertedAndStaleFormulas_NeverDamageTheTextAndAtWorstReopenAsLatex()
    {
        IReadOnlyList<InlineMathInput> inputs = [new(@"\binom{4}{2}", "4בחירה2"), new("x^{2}", "xבריבוע"), new(@"\sqrt{9}", "sqrt9")];

        // The first formula was deleted (by an older build, say): the others keep theirs.
        var deleted = InlineMathText.Parse(@"$x^{2}$ ו $\sqrt{9}$", inputs);
        Assert.Equal(["xבריבוע", "sqrt9"], deleted.OfType<InlineFormulaSpan>().Select(formula => formula.EditableSource));

        // A new LaTeX formula was inserted in front: it has no input and takes none.
        var inserted = InlineMathText.Parse(@"$y$ $\binom{4}{2}$ $x^{2}$", inputs);
        Assert.Equal(["y", "4בחירה2", "xבריבוע"], inserted.OfType<InlineFormulaSpan>().Select(formula => formula.EditableSource));

        // Stale: the formula's LaTeX changed outside the editor; it reopens as its LaTeX.
        var stale = InlineMathText.Parse(@"$\binom{5}{2}$", inputs);
        Assert.Equal(@"\binom{5}{2}", stale.OfType<InlineFormulaSpan>().Single().EditableSource);

        // Serializing drops inputs no formula uses.
        Assert.Empty(InlineMathText.Serialize(stale).Inputs);
    }

    [Fact]
    public void InputsOfANewerKind_RoundTripUnchanged()
    {
        IReadOnlyList<InlineMathInput> inputs = [new(@"\int_{0}^{1} x", "the integral from 0 to 1 of x", "ai")];
        var spans = InlineMathText.Parse(@"see $\int_{0}^{1} x$", inputs);
        Assert.Equal("the integral from 0 to 1 of x", ((InlineFormulaSpan)spans[1]).EditableSource);
        Assert.Equal(inputs, InlineMathText.Serialize(spans).Inputs);
    }

    [Fact]
    public void SplitAndJoinInputs_FollowTheirFormulas()
    {
        IReadOnlyList<InlineMathInput> inputs = [new("a", "A1"), new("b", "B1"), new("a", "A2")];
        var (before, after) = InlineMathText.SplitInputs("$a$ $b$", " $a$ text", inputs);
        Assert.Equal([new InlineMathInput("a", "A1"), new InlineMathInput("b", "B1")], before);
        Assert.Equal([new InlineMathInput("a", "A2")], after);
        Assert.Equal(inputs, InlineMathText.JoinInputs(before, after));
        Assert.Equal((null, null), InlineMathText.SplitInputs("x", "y", null));
    }

    [Theory]
    [InlineData(@"a \(x\) b", false)]          // not the form Serialize writes ($x$)
    [InlineData(@"p \\$ q \$ $y$ r", true)]     // escape pairs and an escaped dollar
    [InlineData(@"C:\dir\ \(z\)", false)]
    public void Locate_GivesOffsetsOfTheStoredText(string text, bool escapes)
    {
        var located = InlineMathText.Locate(text, null, escapes);

        Assert.Equal(InlineMathText.Parse(text, null, escapes), located.Spans);
        Assert.Equal(text, located.Content.Text);
        for (var index = 0; index < located.Spans.Count; index++)
        {
            var offsets = located.Offsets[index];
            if (located.Spans[index] is InlineFormulaSpan formula)
            {
                // A formula's range is its delimited source in the stored text.
                Assert.Equal(formula.Latex, InlineMathText.Parse(text[offsets[0]..offsets[1]], null, escapes).OfType<InlineFormulaSpan>().Single().Latex);
                continue;
            }

            var prose = ((InlineTextSpan)located.Spans[index]).Text;
            Assert.Equal(prose.Length + 1, offsets.Length);
            for (var position = 0; position < prose.Length; position++)
            {
                // Each prose character is read from its own stored range (one char, or an escape).
                Assert.True(offsets[position] < offsets[position + 1]);
                Assert.Equal(prose[position], text[offsets[position + 1] - 1]);
            }
        }
    }

    [Fact]
    public void Split_NeverChangesWhatAPartMeans()
    {
        // "$a$$b$" is all prose ("$$" is never inline math); alone, each half would be a formula.
        var (before, after) = InlineMathText.Split("$a$$b$", null, false, 3, 3);
        Assert.Equal<InlineMathSpan>([new InlineTextSpan("$a$")], InlineMathText.Parse(before.Text, before.Inputs, before.Escapes));
        Assert.Equal<InlineMathSpan>([new InlineTextSpan("$b$")], InlineMathText.Parse(after.Text, after.Inputs, after.Escapes));
        Assert.True(before.Escapes && after.Escapes);

        // Between two formulas that touch: each part keeps its stored characters.
        (before, after) = InlineMathText.Split(@"$a$\(b\)", null, false, 3, 3);
        Assert.Equal(("$a$", @"\(b\)"), (before.Text, after.Text));

        // An ordinary cut keeps the stored characters, and inputs follow their formulas.
        IReadOnlyList<InlineMathInput> inputs = [new("x^{2}", "x^2"), new("y", "why")];
        (before, after) = InlineMathText.Split(@"a \(x^{2}\) b $y$ c", inputs, false, 12, 12);
        Assert.Equal(@"a \(x^{2}\) ", before.Text);
        Assert.Equal([new InlineMathInput("x^{2}", "x^2")], before.Inputs);
        Assert.Equal("b $y$ c", after.Text);
        Assert.Equal([new InlineMathInput("y", "why")], after.Inputs);
        Assert.False(before.Escapes || after.Escapes);

        // The removed selection is gone from both parts.
        (before, after) = InlineMathText.Split("one $x$ two", null, false, 3, 8);
        Assert.Equal(("one", "two"), (before.Text, after.Text));
    }

    [Fact]
    public void Split_InsideAFormulasSourceCutsTheCharactersAsTyped()
    {
        // Only the plain TextBox editor can put the caret there: its user sees source text.
        var (before, after) = InlineMathText.Split("a $x^{2}$ b", [new("x^{2}", "x^2")], false, 5, 5);
        Assert.Equal(("a $x^", "{2}$ b"), (before.Text, after.Text));
        Assert.Empty(before.Inputs);
        Assert.Empty(after.Inputs);
    }

    [Theory]
    [InlineData("a $x^{2}$", "$\\sqrt{9}$ b")]   // "$" right after the closing "$" would open nothing
    [InlineData("ends with \\", "$x$ b")]          // a backslash would escape the next "$"
    [InlineData("cost $", "$x$")]
    public void Join_KeepsBothSidesMeaningAtTheSeam(string firstText, string secondText)
    {
        var first = new TextNoteBlock { Text = firstText };
        var second = new TextNoteBlock { Text = secondText };
        var expected = InlineMathText.Parse(firstText).Concat(InlineMathText.Parse(secondText)).ToList();

        InlineMathText.Join(first, second);

        var joined = InlineMathText.Parse(first.Text, first.MathInputs, first.MathEscapes);
        Assert.Equal(expected.OfType<InlineFormulaSpan>(), joined.OfType<InlineFormulaSpan>());
        Assert.Equal(string.Concat(expected.OfType<InlineTextSpan>().Select(span => span.Text)),
            string.Concat(joined.OfType<InlineTextSpan>().Select(span => span.Text)));
    }

    [Fact]
    public void Join_DoesNotMoveAnInputToAnEarlierIdenticalFormula()
    {
        var first = new TextNoteBlock { Text = "$x$ and " };
        var second = new TextNoteBlock { Text = "$x$", MathInputs = [new("x", "איקס")] };

        InlineMathText.Join(first, second);

        var formulas = InlineMathText.Parse(first.Text, first.MathInputs, first.MathEscapes).OfType<InlineFormulaSpan>().ToList();
        Assert.Null(formulas[0].Input);
        Assert.Equal("איקס", formulas[1].Input!.Input);
    }

    // ------------------------------------------------------------------ source / rendered mode

    private static readonly Func<string, bool> AnyLatexRenders = _ => true;

    [Fact]
    public void SourceMode_ShowsWhatTheUserTyped()
    {
        var shorthand = InlineFormulaSpan.From(ShorthandMathInterpreter.Default.Interpret("7איקס")!);
        Assert.Equal("7איקס", shorthand.EditableSource);
        Assert.Equal("7x", shorthand.Latex);
        Assert.Equal("איקסבריבוע", InlineFormulaSpan.From(ShorthandMathInterpreter.Default.Interpret("איקסבריבוע")!).EditableSource);
        Assert.Equal("x^2", InlineMathText.Parse("$x^2$").OfType<InlineFormulaSpan>().Single().EditableSource);
        // Input that already is the LaTeX stores no redundant original.
        Assert.Null(InlineFormulaSpan.From(new MathInterpretation("x", "x", MathInputKind.Shorthand, MathConfidence.Low)).Input);
    }

    [Fact]
    public void CommittingADraft_UpdatesUnchangedRemovesOrStaysInvalid()
    {
        var formula = InlineFormulaSpan.From(ShorthandMathInterpreter.Default.Interpret("4בחירה2")!);
        var interpreter = ShorthandMathInterpreter.Default;

        var updated = Assert.IsType<InlineFormulaCommit.Updated>(InlineFormulaSourceEdit.Commit(formula, "5בחירה3", interpreter, AnyLatexRenders));
        Assert.Equal(@"\binom{5}{3}", updated.Formula.Latex);
        Assert.Equal("5בחירה3", updated.Formula.EditableSource);
        Assert.IsType<InlineFormulaCommit.Unchanged>(InlineFormulaSourceEdit.Commit(formula, " 4בחירה2 ", interpreter, AnyLatexRenders));
        Assert.IsType<InlineFormulaCommit.Removed>(InlineFormulaSourceEdit.Commit(formula, "  ", interpreter, AnyLatexRenders));
        // Not understood: the draft is kept exactly, nothing is guessed (not even as LaTeX).
        var invalid = Assert.IsType<InlineFormulaCommit.Invalid>(InlineFormulaSourceEdit.Commit(formula, @"4בחירה \frac", interpreter, AnyLatexRenders));
        Assert.Equal(@"4בחירה \frac", invalid.Draft);
        // An explicit edit may use Medium/Low forms.
        Assert.Equal(@"\frac{1}{2}", Assert.IsType<InlineFormulaCommit.Updated>(InlineFormulaSourceEdit.Commit(formula, "1/2", interpreter, AnyLatexRenders)).Formula.Latex);

        var latex = new InlineFormulaSpan("x^2");
        Assert.Equal(@"\frac{x}{2}", Assert.IsType<InlineFormulaCommit.Updated>(InlineFormulaSourceEdit.Commit(latex, @"\frac{x}{2}", interpreter, AnyLatexRenders)).Formula.Latex);
        Assert.IsType<InlineFormulaCommit.Invalid>(InlineFormulaSourceEdit.Commit(latex, @"\nosuch", interpreter, _ => false));
    }
}
