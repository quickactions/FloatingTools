using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Documents;
using System.Windows.Input;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Models;
using FloatingTools.App.Notes;
using FloatingTools.App.Notes.MathInput;

namespace FloatingTools.Tests.Controls.NoteRichText;

/// <summary>F2-B: the rich text editor as a view over TextNoteBlock's saved text.</summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NoteRichTextEditorTests
{
    private const string Hebrew = @"נחשב $\binom{4}{2}$ ואז $x^{2}$ ונשווה";

    private static List<InlineMathInput> HebrewInputs() => [new(@"\binom{4}{2}", "4בחירה2"), new("x^{2}", "xבריבוע")];

    private static void With(string text, Action<RichEditorHost> test, List<InlineMathInput>? inputs = null, bool escapes = false, double width = 480) =>
        WpfTestApplication.Run(() =>
        {
            using var host = new RichEditorHost(text, inputs, escapes, width);
            test(host);
        });

    // ------------------------------------------------------------------ A. build from saved text

    [Theory]
    [InlineData("plain text only", 0)]
    [InlineData("one $x^{2}$ formula", 1)]
    [InlineData(@"נחשב $\binom{4}{2}$ ואז $x^{2}$ ונשווה ל-$\sqrt{9}$.", 3)]
    [InlineData(@"$a$\(b\)\(c\)", 3)]                      // adjacent formulas
    [InlineData(@"\(\frac{1}{2}\)2 apples", 1)]             // a formula followed by a digit
    [InlineData("line one\r\nline $y$ two\r\n\r\nfour", 1)] // TextBox line breaks
    [InlineData(@"regex \$ and C:\path and \\(x\\)", 0)]   // legacy prose stays prose
    public void SavedText_BuildsParagraphsRunsAndFormulas_AndUnchangedTextStaysByteIdentical(string text, int formulas) => With(text, host =>
    {
        Assert.Equal(formulas, host.Formulas.Count);
        Assert.Equal(text, host.Editor.Text);
        Assert.Equal(text, host.Block.Text);
        Assert.Equal(text.Split('\n').Length, host.Editor.Document.Blocks.Count);
        Assert.All(host.Formulas, formula => Assert.Equal(FlowDirection.LeftToRight, formula.FlowDirection));
    });

    [Fact]
    public void EscapedBlockAndOriginalInputs_LoadIntoTheSameFormulas() => WpfTestApplication.Run(() =>
    {
        var saved = InlineMathText.Serialize([new InlineTextSpan("literal $x$ and "), new InlineFormulaSpan("y", new InlineMathInput("y", "וואי"))]);
        Assert.True(saved.Escapes);
        using var host = new RichEditorHost(saved.Text, saved.Inputs.ToList(), saved.Escapes);
        var formula = Assert.Single(host.Formulas);
        Assert.Equal("y", formula.Latex);
        Assert.Equal("וואי", formula.Input?.Input);
        Assert.Equal<InlineMathSpan>([new InlineTextSpan("literal $x$ and "), new InlineFormulaSpan("y", new InlineMathInput("y", "וואי"))], host.Editor.Spans);
    });

    [Theory]
    [InlineData(@"a \(x\) b", 2, 7)]                    // \(…\) where Serialize would write $…$
    [InlineData(@"p \\$ q \$ $y$ r", 11, 14)]           // escape pairs before the formula
    public void StoredTextNotInSerializeForm_PositionsIndexTheStoredText(string text, int formulaStart, int formulaEnd) =>
        With(text, host =>
        {
            Assert.Equal(text, host.Editor.Text);
            host.Editor.CaretIndex = formulaEnd;
            Assert.Equal(formulaEnd, host.Editor.CaretIndex);
            host.Editor.Select(formulaStart, formulaEnd - formulaStart);
            Assert.Equal((formulaStart, formulaEnd - formulaStart), (host.Editor.SelectionStart, host.Editor.SelectionLength));
            Assert.True(Assert.Single(host.Formulas).IsHighlighted);
            // Inside the formula's stored source: the nearer boundary.
            host.Editor.CaretIndex = formulaStart + 1;
            Assert.Equal(formulaStart, host.Editor.CaretIndex);
            Assert.Equal(text, host.Block.Text);

            // An edit writes the saved form; positions then follow it.
            host.Editor.CaretIndex = text.Length;
            host.Type("Z");
            var saved = InlineMathText.Parse(host.Block.Text, host.Block.MathInputs, host.Block.MathEscapes);
            Assert.Single(saved.OfType<InlineFormulaSpan>());
            Assert.EndsWith("Z", ((InlineTextSpan)saved[^1]).Text);
            Assert.Equal(host.Block.Text.Length, host.Editor.CaretIndex);
        }, escapes: text.Contains("\\$"));

    // ------------------------------------------------------------------ B. serialize back

    [Fact]
    public void TypingBeforeBetweenAndAfterFormulas_WritesBackSavedTextAndKeepsOriginals() => With(Hebrew, host =>
    {
        host.Editor.CaretIndex = 0;
        host.Type("אז ");
        host.Editor.CaretIndex = Hebrew.Length + 3;
        host.Type(" סוף");
        var between = host.Block.Text.IndexOf("ואז", StringComparison.Ordinal);
        host.Editor.CaretIndex = between;
        host.Type("ו");

        Assert.Equal(@"אז נחשב $\binom{4}{2}$ וואז $x^{2}$ ונשווה סוף", host.Block.Text);
        Assert.Equal(HebrewInputs(), host.Block.MathInputs);
        Assert.False(host.Block.MathEscapes);
        Assert.Equal(2, host.Formulas.Count);
    }, HebrewInputs());

    [Theory]
    [InlineData(Key.Back)]
    [InlineData(Key.Delete)]
    public void BackspaceAfterOrDeleteBeforeAFormula_RemovesItWholeAndItsOriginal(Key key) => With(Hebrew, host =>
    {
        var start = Hebrew.IndexOf('$');
        host.Editor.CaretIndex = key == Key.Back ? Hebrew.IndexOf("$ ואז", StringComparison.Ordinal) + 1 : start;
        host.Key(key);

        Assert.Equal("נחשב  ואז $x^{2}$ ונשווה", host.Block.Text);
        Assert.Equal([new InlineMathInput("x^{2}", "xבריבוע")], host.Block.MathInputs);
        Assert.Single(host.Formulas);
        Assert.Equal(start, host.Editor.CaretIndex);
    }, HebrewInputs());

    [Fact]
    public void ReplacingASelectionThatSpansAFormula_RemovesTheWholeFormula() => With("abc $x^{2}$ def", host =>
    {
        host.Editor.Select(2, 11); // "c $x^{2}$ d": from inside "abc" to inside "def"
        host.Type("Z");
        Assert.Equal("abZef", host.Block.Text);
        Assert.Empty(host.Formulas);
    });

    // ------------------------------------------------------------------ C. position mapping

    [Fact]
    public void EveryDocumentPosition_MapsToASavedOffsetAndBack() => With(@"א $x^{2}$ ב \(y\)3" + "\r\n" + @"$a$\(b\) c", host =>
    {
        var document = host.Editor.Document;
        var count = 0;
        for (var position = document.ContentStart.GetInsertionPosition(LogicalDirection.Forward);
             position is not null;
             position = position.GetNextInsertionPosition(LogicalDirection.Forward))
        {
            host.Editor.CaretPosition = position;
            var offset = host.Editor.CaretIndex;
            host.Editor.CaretIndex = offset;
            Assert.Equal(offset, host.Editor.CaretIndex);
            count++;
        }

        Assert.True(count > 10);
    });

    [Theory]
    [InlineData(4, 4)]   // at the formula start
    [InlineData(5, 4)]   // just inside: nearer the start
    [InlineData(6, 4)]   // the middle of 7 characters (tie): the start
    [InlineData(8, 11)]  // nearer the end
    [InlineData(11, 11)] // at the end
    public void OffsetsInsideAFormula_SnapToItsNearerBoundary(int offset, int snapped) => With("abc $x^{2}$ def", host =>
    {
        host.Editor.CaretIndex = offset;
        Assert.Equal(snapped, host.Editor.CaretIndex);
    });

    [Fact]
    public void OffsetsInsideALineBreakOrAnEscape_SnapBackward() => WpfTestApplication.Run(() =>
    {
        using (var host = new RichEditorHost("ab\r\ncd"))
        {
            host.Editor.CaretIndex = 3; // between \r and \n
            Assert.Equal(2, host.Editor.CaretIndex);
        }

        var saved = InlineMathText.Serialize([new InlineTextSpan(@"path\"), new InlineFormulaSpan("x")]);
        Assert.Equal(@"path\\$x$", saved.Text);
        using (var host = new RichEditorHost(saved.Text, null, saved.Escapes))
        {
            host.Editor.CaretIndex = 5; // between the two written backslashes
            Assert.Equal(4, host.Editor.CaretIndex);
            host.Editor.CaretIndex = 6;
            Assert.Equal(6, host.Editor.CaretIndex);
        }
    });

    [Fact]
    public void Selections_NeverHoldHalfAFormula() => With("abc $x^{2}$ def $y$", host =>
    {
        host.Editor.Select(6, 3); // inside the first formula
        Assert.Equal(4, host.Editor.SelectionStart);
        Assert.Equal(7, host.Editor.SelectionLength);
        host.Editor.Select(0, host.Editor.Text.Length);
        Assert.Equal("abc $x^{2}$ def $y$", NoteRichTextEditor.PortableText(host.Editor.SelectionSpans()));
    });

    // ------------------------------------------------------------------ caret and selection commands

    [Theory]
    [InlineData("abc $x^{2}$ def", false)]
    [InlineData(@"אבג $x^{2}$ דהו", true)]
    public void ArrowsCrossAFormulaInOneStep_ShiftArrowsSelectItWhole(string text, bool rtl) => With(text, host =>
    {
        Assert.Equal(rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight, host.Editor.FlowDirection);
        host.Editor.CaretIndex = 4;
        // Logical forward is Right in LTR text and Left in RTL text.
        host.Key(rtl ? Key.Left : Key.Right);
        Assert.Equal(11, host.Editor.CaretIndex);
        host.Key(rtl ? Key.Right : Key.Left);
        Assert.Equal(4, host.Editor.CaretIndex);

        host.Execute(rtl ? EditingCommands.SelectLeftByCharacter : EditingCommands.SelectRightByCharacter);
        Assert.Equal((4, 7), (host.Editor.SelectionStart, host.Editor.SelectionLength));
        Assert.True(host.Formulas.Single().IsHighlighted);

        host.Execute(ApplicationCommands.SelectAll);
        Assert.Equal((0, text.Length), (host.Editor.SelectionStart, host.Editor.SelectionLength));
    });

    // ------------------------------------------------------------------ D. undo / redo

    [Fact]
    public void GroupedTypingUndo_RestoresTextAroundFormulasAndRedoReappliesIt() => With(Hebrew, host =>
    {
        host.Editor.CaretIndex = Hebrew.Length;
        host.Type(" ועוד מילים");
        Assert.EndsWith("ונשווה ועוד מילים", host.Block.Text);

        host.Execute(ApplicationCommands.Undo);
        Assert.Equal(Hebrew, host.Block.Text);
        Assert.Equal(HebrewInputs(), host.Block.MathInputs);
        Assert.Equal(2, host.Formulas.Count);
        Assert.Equal(Hebrew.Length, host.Editor.CaretIndex);

        host.Execute(ApplicationCommands.Redo);
        Assert.EndsWith("ונשווה ועוד מילים", host.Block.Text);
        Assert.Equal(2, host.Formulas.Count);
    }, HebrewInputs());

    [Fact]
    public void UndoOfAFormulaDeletion_RestoresTheFormulaAndItsOriginal() => With(Hebrew, host =>
    {
        host.Editor.CaretIndex = Hebrew.IndexOf("$ ואז", StringComparison.Ordinal) + 1;
        host.Key(Key.Back);
        Assert.Single(host.Formulas);

        host.Execute(ApplicationCommands.Undo);
        Assert.Equal(Hebrew, host.Block.Text);
        Assert.Equal(HebrewInputs(), host.Block.MathInputs);
        Assert.Equal("4בחירה2", host.Formulas[0].Input?.Input);
        host.Execute(ApplicationCommands.Redo);
        Assert.Equal("נחשב  ואז $x^{2}$ ונשווה", host.Block.Text);
    }, HebrewInputs());

    [Fact]
    public void PasteDeleteAndSelectionReplacement_AreEachOneUndoStepRestoringSelection() => With(Hebrew, host =>
    {
        IReadOnlyList<InlineMathInput> inputs = HebrewInputs();
        // Paste (with a formula and its original) is one step.
        host.Editor.CaretIndex = 5;
        host.Editor.InsertSpans([new InlineTextSpan("עוד "), new InlineFormulaSpan("y", new InlineMathInput("y", "וואי")), new InlineTextSpan(" ")]);
        host.Drain();
        Assert.Equal(3, host.Formulas.Count);
        host.Execute(ApplicationCommands.Undo);
        Assert.Equal(Hebrew, host.Block.Text);
        Assert.Equal(inputs, host.Block.MathInputs);
        host.Execute(ApplicationCommands.Redo);
        Assert.Equal("וואי", host.Formulas[0].Input?.Input);
        host.Execute(ApplicationCommands.Undo);

        // Typing over a selection that holds a formula: one step, the selection comes back.
        var start = Hebrew.IndexOf("ואז", StringComparison.Ordinal);
        host.Editor.Select(start, Hebrew.Length - start);
        host.Type("סוף");
        Assert.Equal(Hebrew[..start] + "סוף", host.Block.Text);
        Assert.Single(host.Block.MathInputs!);
        host.Execute(ApplicationCommands.Undo);
        Assert.Equal(Hebrew, host.Block.Text);
        Assert.Equal(inputs, host.Block.MathInputs);
        Assert.Equal((start, Hebrew.Length - start), (host.Editor.SelectionStart, host.Editor.SelectionLength));

        // Delete before a formula removes it whole; undo restores it and its original.
        host.Editor.CaretIndex = 5;
        host.Key(Key.Delete);
        Assert.Equal("נחשב  ואז $x^{2}$ ונשווה", host.Block.Text);
        host.Execute(ApplicationCommands.Undo);
        Assert.Equal(Hebrew, host.Block.Text);
        Assert.Equal("4בחירה2", host.Formulas[0].Input?.Input);
    }, HebrewInputs());

    [Fact]
    public void ExternalWrites_ReloadTheViewAndResetTheTextHistory() => With("abc", host =>
    {
        host.Type("d");
        host.Block.Text = "new $z$ text";
        host.Drain();
        Assert.Equal("new $z$ text", host.Editor.Text);
        Assert.Single(host.Formulas);
        Assert.False(host.Editor.History.CanUndo);
    });

    // ------------------------------------------------------------------ E. clipboard

    [Fact]
    public void CopyGivesOtherAppsCanonicalTextAndPasteBackRestoresFormulasWithOriginals() => With(Hebrew, host =>
    {
        host.Execute(ApplicationCommands.SelectAll);
        host.Execute(ApplicationCommands.Copy);
        Assert.Equal(Hebrew, Retry(Clipboard.GetText));
        Assert.True(Retry(() => Clipboard.ContainsData(NoteRichTextEditor.ClipboardFormat)));

        host.Editor.CaretIndex = host.Editor.Text.Length;
        host.Execute(ApplicationCommands.Paste);
        Assert.Equal(Hebrew + Hebrew, host.Block.Text);
        Assert.Equal([.. HebrewInputs(), .. HebrewInputs()], host.Block.MathInputs);
        Assert.Equal(4, host.Formulas.Count);

        host.Execute(ApplicationCommands.Undo);
        Assert.Equal(Hebrew, host.Block.Text);
    }, HebrewInputs());

    [Fact]
    public void CutIsOneStepAndPlainTextPasteParsesOnlyRealFormulas() => With("abc $x^{2}$ def", host =>
    {
        host.Editor.Select(4, 7);
        host.Execute(ApplicationCommands.Cut);
        Assert.Equal("abc  def", host.Block.Text);
        Assert.Equal("$x^{2}$", Retry(Clipboard.GetText));
        host.Execute(ApplicationCommands.Undo);
        Assert.Equal("abc $x^{2}$ def", host.Block.Text);

        Retry(() => Clipboard.SetText(@"from notepad $\frac{1}{2}$ costs \$5 and $5 and C:\path"));
        host.Editor.CaretIndex = host.Editor.Text.Length;
        host.Execute(ApplicationCommands.Paste);
        Assert.Equal(@"abc $x^{2}$ deffrom notepad $\frac{1}{2}$ costs \$5 and $5 and C:\path", host.Block.Text);
        Assert.Equal(2, host.Formulas.Count);
    });

    [Theory]
    [InlineData(@"price \$5 and $5 or $6", 0)]                 // prices and an escaped dollar stay text
    [InlineData(@"C:\dir\$x$ and \\$y$", 0)]                   // a "$" after a backslash opens nothing
    [InlineData(@"a $ b $ c and $$x$$", 0)]                    // spaced or doubled dollars are not inline math
    [InlineData(@"half \(\frac{1}{2}\) and $x^{2}$.", 2)]      // both delimiters, punctuation after
    [InlineData(@"unclosed $x and \(y", 0)]
    public void PlainTextPaste_ReadsLegacyDollarsAndBackslashesLiterally(string pasted, int formulas) =>
        With("", host =>
        {
            var data = new DataObject();
            data.SetText(pasted, TextDataFormat.UnicodeText);
            host.Editor.InsertSpans(NoteRichTextEditor.ReadDataObject(data)!);
            host.Drain();
            Assert.Equal(formulas, host.Formulas.Count);
            // What was pasted means exactly what it meant in the plain text.
            Assert.Equal(InlineMathText.Parse(pasted), InlineMathText.Parse(host.Block.Text, host.Block.MathInputs, host.Block.MathEscapes));
        });

    [Fact]
    public void PastingMultipleLines_MakesParagraphsWithTheirLineBreaks() => With("start", host =>
    {
        Retry(() => Clipboard.SetText("one\r\ntwo $y$\r\nthree"));
        host.Editor.CaretIndex = 5;
        host.Execute(ApplicationCommands.Paste);
        Assert.Equal("startone\r\ntwo $y$\r\nthree", host.Block.Text);
        Assert.Equal(3, host.Editor.Document.Blocks.Count);
        Assert.Equal(host.Block.Text.Length, host.Editor.CaretIndex);
    });

    // ------------------------------------------------------------------ F. direction

    [Theory]
    [InlineData("שלום עולם", true)]
    [InlineData("hello world", false)]
    [InlineData(@"שלום $x^{2}$", true)]
    [InlineData(@"hello $x^{2}$", false)]
    [InlineData(@"$x^{2}$ שלום", true)]          // the formula's Latin letters never decide
    [InlineData(@"123 $x$ שלום world", true)]
    [InlineData(@"(1) $x$, hello", false)]
    [InlineData(@"$x$", false)]                    // neutral: Notes shows it left to right
    [InlineData(@"נחשב $\binom{4}{2}$ with English ואז $x^{2}$.", true)]
    [InlineData(@"Compute $x^{2}$ ואז שלום", false)]
    [InlineData(@"שלום, $x$! (וגם) $y$?", true)]   // punctuation beside formulas
    [InlineData(@"3 + $x$ = 5 שווה", true)]        // numbers beside a formula
    [InlineData(@"$\frac{1}{2}$ is half", false)]  // formula at the start
    [InlineData(@"חצי הוא $\frac{1}{2}$", true)]   // formula at the end
    public void BlockDirection_FollowsTheNotesPolicyOnTheProseOnly(string text, bool rtl) => With(text, host =>
    {
        Assert.Equal(rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight, host.Editor.FlowDirection);
        // FlowDocument alignment is relative to the flow: Left means lines start on the
        // direction's own side (right for RTL), which is where the TextBox editor puts them.
        Assert.Equal(TextAlignment.Left, host.Editor.Document.TextAlignment);
        Assert.All(host.Formulas, formula => Assert.Equal(FlowDirection.LeftToRight, formula.FlowDirection));

        // The same policy as the TextBox editor, applied to the prose a reader sees.
        var prose = string.Concat(InlineMathText.Parse(text).OfType<InlineTextSpan>().Select(span => span.Text));
        var textBox = new FloatingTools.App.Controls.NoteDirectionalTextBox { Text = prose };
        Assert.Equal(textBox.FlowDirection, host.Editor.FlowDirection);
        Assert.Equal(textBox.TextAlignment == TextAlignment.Right, host.Editor.FlowDirection == FlowDirection.RightToLeft);
    });

    // ------------------------------------------------------------------ H. rendering

    [Fact]
    public void RenderingIsCachedPerLatexAndUnrenderableFormulasShowTheirSource() => WpfTestApplication.Run(() =>
    {
        using var first = new RichEditorHost(@"$x^{2}$ and $x^{2}$ and $\nosuchcommand$");
        var renders = InlineFormulaRendering.RenderCount;
        using var second = new RichEditorHost(@"$x^{2}$ again");
        Assert.Equal(renders, InlineFormulaRendering.RenderCount);

        var broken = first.Formulas.Single(formula => formula.Latex == @"\nosuchcommand");
        Assert.True(broken.IsFallback);
        Assert.True(broken.ActualWidth > 10);
        Assert.Equal(@"$x^{2}$ and $x^{2}$ and $\nosuchcommand$", first.Block.Text);
    });

    [Fact]
    public void AnOutsideWriteDuringAnImeComposition_WaitsForTheCompositionToEnd() => With(Hebrew, host =>
    {
        host.Focus();
        var composition = new TextComposition(InputManager.Current, host.Editor, string.Empty);
        host.Editor.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice, composition)
            { RoutedEvent = TextCompositionManager.PreviewTextInputStartEvent });
        Assert.True(host.Editor.IsComposing);
        var paragraphs = host.Editor.Document.Blocks.Count;

        host.Block.Text = "replaced $y$\nsecond line";
        host.Drain();
        // Rebuilding now would destroy the IME's composition text: the view waits.
        Assert.Equal(paragraphs, host.Editor.Document.Blocks.Count);
        Assert.Equal(2, host.Formulas.Count);

        host.Editor.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice, composition)
            { RoutedEvent = TextCompositionManager.TextInputEvent });
        host.Drain();
        Assert.False(host.Editor.IsComposing);
        Assert.Equal("replaced $y$\nsecond line", host.Block.Text);
        Assert.Equal(host.Block.Text, host.Editor.Text);
        Assert.Equal("y", Assert.Single(host.Formulas).Latex);
    }, HebrewInputs());

    [Fact]
    public void AReloadReusesTheEditorsFormulaElements() => With(Hebrew, host =>
    {
        var before = host.Formulas.ToList();
        var renders = InlineFormulaRendering.RenderCount;

        // An outside write (structural undo, a join) rebuilds the document.
        host.Block.MathInputs = HebrewInputs();
        host.Block.Text = "שורה חדשה\n" + Hebrew;
        host.Drain();

        Assert.Equal(before, host.Formulas); // the same elements, nothing redrawn
        Assert.Equal(renders, InlineFormulaRendering.RenderCount);
        Assert.Equal(["4בחירה2", "xבריבוע"], host.Formulas.Select(formula => formula.Input!.Input));
    }, HebrewInputs());

    [Fact]
    public void AFontSizeChange_RedrawsFormulasInPlaceWithoutTouchingTheText() => With(Hebrew, host =>
    {
        var formula = host.Formulas[0];
        var height = formula.ActualHeight;
        host.Editor.CaretIndex = 5;

        host.Editor.FontSize = 22;
        host.Drain();

        Assert.Same(formula, host.Formulas[0]);
        Assert.True(formula.ActualHeight > height * 1.3, $"{height} -> {formula.ActualHeight}");
        Assert.Equal(22, formula.FontSize);
        Assert.Equal(Hebrew, host.Block.Text);
        Assert.Equal(5, host.Editor.CaretIndex);
        Assert.True(host.Editor.History.CanUndo is false);
    }, HebrewInputs());

    // ------------------------------------------------------------------ I. accessibility

    [Fact]
    public void Formulas_AreInTheAutomationTreeWithTheirNames() => With(Hebrew, host =>
    {
        var peer = UIElementAutomationPeer.CreatePeerForElement(host.Editor);
        var names = (peer.GetChildren() ?? []).Select(child => child.GetName()).ToList();
        Assert.Contains("Formula: 4בחירה2", names);
        Assert.Contains("Formula: xבריבוע", names);
    }, HebrewInputs());

    internal static T Retry<T>(Func<T> action)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { return action(); }
            catch (System.Runtime.InteropServices.COMException) when (attempt < 10) { Thread.Sleep(50); }
        }
    }

    internal static void Retry(Action action) => Retry(() => { action(); return 0; });
}
