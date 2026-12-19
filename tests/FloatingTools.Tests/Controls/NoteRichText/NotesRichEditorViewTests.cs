using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FloatingTools.App.Controls;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Models;
using FloatingTools.App.Notes;
using FloatingTools.App.Notes.MathInput;
using FloatingTools.App.Services;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;
using FloatingTools.Tests.Views;
using Xunit.Abstractions;

namespace FloatingTools.Tests.Controls.NoteRichText;

/// <summary>
/// F2-B group F–I: the rich text editor inside the real Notes view. Structural edits
/// (capture, formula blocks, merges), focus, history routing, the reading position, layout
/// sizes, baseline, accessibility and performance, all in saved-text offsets.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed partial class NotesRichEditorViewTests(ITestOutputHelper output)
{
    // ------------------------------------------------------------------ F. switch

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FeatureSwitch_ChoosesOneEditorPerTextBlockWithTheSameMenu(bool rich)
        => Run(f =>
        {
            var editors = f.TextEditors().ToList();
            Assert.Equal(2, editors.Count);
            Assert.All(editors, editor => Assert.IsType(rich ? typeof(NoteRichTextEditor) : typeof(NoteDirectionalTextBox), editor));
            // No second editor and no extra user-facing controls: the same block menu.
            Assert.Equal(["Copy block", "Cut block", "Delete block", "Insert formula", "Insert table", "Capture image", "Add PDF…"],
                editors[0].ContextMenu!.Items.OfType<MenuItem>().Select(item => (string)item.Header));
            Assert.Equal(f.First.Text, ((INoteTextEditor)editors[0]).Text);
        }, rich, new TextNoteBlock { Text = "a $x^{2}$ b" }, Image(), new TextNoteBlock { Text = "after" });

    // ------------------------------------------------------------------ G. structural edits at saved offsets

    [Theory]
    [InlineData("a $x^{2}$ b $y$ c", 9, "a $x^{2}$", " b $y$ c")]          // after a formula
    [InlineData("a $x^{2}$ b $y$ c", 4, "a ", "$x^{2}$ b $y$ c")]          // inside one: snaps to the nearer boundary
    [InlineData(@"$a$\(b\)", 3, "$a$", @"\(b\)")]                         // between adjacent formulas
    [InlineData("$a$$b$", 3, @"\$a$", @"\$b$")]                           // prose that alone would be formulas stays prose
    [InlineData("שלום $x$ עולם", 8, "שלום $x$", " עולם")]                  // Hebrew around a formula
    public void CaptureIntoText_SplitsAtFormulaBoundariesAndUndoesAsOneStep(string text, int caret, string before, string after)
        => Run(f =>
        {
            var editor = f.Editor(f.First);
            f.FocusEditor(editor);
            editor.CaretIndex = caret;
            var originalFormulas = editor.FormulaElements.Count();

            var image = f.Capture(new NotesImageInsertionTarget.Text(f.First, editor.SelectionStart, editor.SelectionLength));

            Assert.NotNull(image);
            var texts = f.Vm.ActiveBlocks.OfType<TextNoteBlock>().ToList();
            Assert.Equal([before, after], texts.Select(block => block.Text));
            Assert.Equal(1, f.Vm.ActiveBlocks.IndexOf(image!));
            // Both parts render their formulas, originals following their formula.
            Assert.Equal(originalFormulas, texts.Sum(block => f.Editor(block).FormulaElements.Count()));
            Assert.All(texts, block => Assert.Equal(block.Text, f.Editor(block).Text));
            if (text.Contains("x^{2}"))
            {
                var owner = texts.Single(block => block.Text.Contains("x^{2}"));
                Assert.Equal("x^2", Assert.Single(owner.MathInputs!).Input);
                Assert.Equal("Formula: x^2", AutomationProperties(f.Editor(owner).FormulaElements.First()));
            }

            // Structural undo restores one block, its originals, and its rendered formulas.
            Assert.Equal(NotesHistoryAction.DocumentUndo, f.View.ResolveHistoryShortcut(Key.Z, ModifierKeys.Control));
            f.View.ExecuteDocumentHistoryAsync(NotesHistoryAction.DocumentUndo).GetAwaiter().GetResult(); f.Drain();
            var restored = Assert.Single(f.Vm.ActiveBlocks.OfType<TextNoteBlock>());
            Assert.Equal(text, restored.Text);
            Assert.Equal(InputsFor(text), restored.MathInputs);
            var restoredEditor = f.Editor(restored);
            Assert.Equal(text, restoredEditor.Text);
            Assert.Equal(originalFormulas, restoredEditor.FormulaElements.Count());
            if (text.Contains("x^{2}"))
                Assert.Equal("Formula: x^2", AutomationProperties(restoredEditor.FormulaElements.First()));
        }, true, new TextNoteBlock { Text = text, MathInputs = InputsFor(text) });

    [Fact]
    public void InsertFormulaFromTheTextMenu_ReplacesTheSelectionBetweenInlineFormulas()
        => Run(f =>
        {
            var editor = f.Editor(f.First);
            f.FocusEditor(editor);
            editor.Select(4, 3); // "mid" between $a$ and $b$

            f.ClickMenu(editor, "Insert formula");

            var blocks = f.Vm.ActiveBlocks;
            var formula = Assert.Single(blocks.OfType<FormulaNoteBlock>());
            var texts = blocks.OfType<TextNoteBlock>().ToList();
            Assert.Equal(["$a$ ", " $b$"], texts.Select(block => block.Text));
            Assert.Equal(blocks.IndexOf(texts[0]) + 1, blocks.IndexOf(formula));
            Assert.All(texts, block => Assert.Single(f.Editor(block).FormulaElements));
        }, true, new TextNoteBlock { Text = "$a$ mid $b$" });

    [Fact]
    public void DeletingTheImageBetweenTwoTexts_JoinsThemWithFormulasAndOriginals()
        => Run(f =>
        {
            var image = f.Vm.ActiveBlocks.OfType<ImageNoteBlock>().Single();
            f.Vm.SelectImage(image);
            f.Vm.DeleteSelectedImageAsync().GetAwaiter().GetResult(); f.Drain();

            var joined = Assert.Single(f.Vm.ActiveBlocks.OfType<TextNoteBlock>());
            var editor = f.Editor(joined);
            Assert.Equal(joined.Text, editor.Text);
            Assert.Equal(["x^2", "sqrt9"], joined.MathInputs!.Select(input => input.Input));
            Assert.Equal(["Formula: x^2", "Formula: sqrt9"], editor.FormulaElements.Select(AutomationProperties));
        }, true,
            new TextNoteBlock { Text = "a $x^{2}$", MathInputs = [new("x^{2}", "x^2")] },
            Image(),
            new TextNoteBlock { Text = "$\\sqrt{9}$ b", MathInputs = [new("\\sqrt{9}", "sqrt9")] });

    [Fact]
    public void BackspaceInAnEmptyRichBlock_MergesAndFocusesTheEndOfThePreviousText()
        => Run(f =>
        {
            var empty = f.Vm.ActiveBlocks.OfType<TextNoteBlock>().Last();
            Assert.Empty(empty.Text);
            var editor = f.Editor(empty);
            f.FocusEditor(editor);

            f.Key(editor, Key.Back);

            Assert.DoesNotContain(empty, f.Vm.ActiveBlocks);
            var previous = f.Editor(f.First);
            Assert.True(previous.IsKeyboardFocusWithin);
            Assert.Equal(f.First.Text.Length, previous.CaretIndex);
        }, true, new TextNoteBlock { Text = "a $x$" }, Image(), new TextNoteBlock());

    // ------------------------------------------------------------------ H. focus and history routing

    [Fact]
    public void InsertionZoneClick_FocusesTheRichEditorAtItsSavedEnd()
        => Run(f =>
        {
            var editor = f.Editor(f.First);
            f.FocusEditor(editor);
            editor.Select(0, 1);
            var image = f.Vm.ActiveBlocks.OfType<ImageNoteBlock>().Single();
            var zone = Descendants(f.View).OfType<Border>().Single(border => ReferenceEquals(border.Tag, image));

            zone.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
            f.Drain();

            Assert.True(editor.IsKeyboardFocusWithin);
            Assert.Equal(f.First.Text.Length, editor.CaretIndex);
            Assert.Equal(0, editor.SelectionLength);
        }, true, new TextNoteBlock { Text = "end $x^{2}$" }, Image());

    [Fact]
    public void GenuineTripleClick_SelectsTheLogicalLineWithItsFormula()
        => Run(f =>
        {
            var editor = f.Editor(f.First);
            f.FocusEditor(editor);
            for (var clicks = 1; clicks <= 3; clicks++)
            {
                var args = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseDownEvent };
                typeof(MouseButtonEventArgs).GetProperty(nameof(MouseButtonEventArgs.ClickCount))!.SetValue(args, clicks);
                editor.RaiseEvent(args);
            }
            f.Drain();

            Assert.Equal(0, editor.SelectionStart);
            Assert.Equal(f.First.Text.Length, editor.SelectionLength);
            Assert.All(editor.FormulaElements, formula => Assert.True(formula.IsHighlighted));
        }, true, new TextNoteBlock { Text = "a $x^{2}$ b" });

    [Fact]
    public void TypingUndoesInTheEditorAndStructuralEditsUndoInNotes()
        => Run(f =>
        {
            var editor = f.Editor(f.First);
            f.FocusEditor(editor);
            editor.CaretIndex = f.First.Text.Length;
            f.Type(editor, "zz");
            Assert.Equal("a $x$ bzz", f.First.Text);

            Assert.Equal(NotesHistoryAction.NativeUndo, f.View.ResolveHistoryShortcut(Key.Z, ModifierKeys.Control));
            ApplicationCommands.Undo.Execute(null, editor); f.Drain();
            Assert.Equal("a $x$ b", f.First.Text);
            Assert.Equal(NotesHistoryAction.NativeRedo, f.View.ResolveHistoryShortcut(Key.Y, ModifierKeys.Control));
            Assert.Equal(NotesHistoryAction.NativeRedo, f.View.ResolveHistoryShortcut(Key.Z, ModifierKeys.Control | ModifierKeys.Shift));
            ApplicationCommands.Redo.Execute(null, editor); f.Drain();
            Assert.Equal("a $x$ bzz", f.First.Text);
            Assert.Single(editor.FormulaElements);
        }, true, new TextNoteBlock { Text = "a $x$ b" });

    [Fact]
    public void LeavingTheWindowAndComingBack_KeepsFocusCaretAndSelection()
        => Run(f =>
        {
            var editor = f.Editor(f.First);
            f.FocusEditor(editor);
            editor.Select(2, 7); // exactly the formula

            var other = new Window { Width = 120, Height = 80, Left = -10000, Top = -10000,
                WindowStyle = WindowStyle.None, ShowInTaskbar = false };
            other.Show();
            other.Activate();
            f.Drain();
            Assert.False(editor.IsKeyboardFocusWithin);
            other.Close();
            f.Window.Activate();
            f.Drain();

            Assert.True(editor.IsKeyboardFocusWithin);
            Assert.Equal((2, 7), (editor.SelectionStart, editor.SelectionLength));
            Assert.True(Assert.Single(editor.FormulaElements).IsHighlighted);
        }, true, new TextNoteBlock { Text = "a $x^{2}$ b" });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnOutsideRebuild_KeepsThePageWhereTheReaderIs(bool focusedCaretOnScreen)
        => Run(f =>
        {
            var editor = f.Editor(f.First);
            f.Scroll.ScrollToVerticalOffset(f.Scroll.ScrollableHeight * 0.5); f.Drain();
            if (focusedCaretOnScreen)
            {
                f.FocusEditor(editor);
                editor.CaretIndex = editor.GetCharacterIndexFromPoint(f.Scroll.TranslatePoint(new Point(40, 80), editor), true);
                f.Drain();
            }
            var offset = f.Scroll.VerticalOffset;
            var firstFormula = editor.FormulaElements.First();
            var caret = editor.CaretIndex;

            // A structural undo, a join or a migration writes the block from outside.
            f.First.Text += " appended";
            f.Drain();

            Assert.Equal(f.First.Text, editor.Text);
            Assert.Equal(offset, f.Scroll.VerticalOffset, 1);
            Assert.Same(firstFormula, editor.FormulaElements.First());
            Assert.Equal(caret, editor.CaretIndex); // the caret stays at its saved offset
        }, true, new TextNoteBlock { Text = ReadingText });

    [Fact]
    public void UndoAfterScrollingAway_BringsTheRestoredTextBackIntoView()
        => Run(f =>
        {
            var editor = f.Editor(f.First);
            f.FocusEditor(editor);
            editor.CaretIndex = ReadingText.IndexOf("Line 3 ", StringComparison.Ordinal);
            f.Drain();
            f.Type(editor, "zz");
            f.Scroll.ScrollToVerticalOffset(f.Scroll.ScrollableHeight); f.Drain();

            ApplicationCommands.Undo.Execute(null, editor);
            f.Drain();
            f.Drain();

            Assert.Equal(ReadingText, f.First.Text);
            Assert.InRange(LineY(editor, f.Scroll, editor.CaretIndex), 0, f.Scroll.ViewportHeight);
        }, true, new TextNoteBlock { Text = ReadingText });

    [Fact]
    public void FormulaInspector_DeepInsideAVisibleLongBlock_DoesNotMoveTheNotesPage()
        => Run(f =>
        {
            var editor = f.Editor(f.First);
            var formula = editor.FormulaElements.Single(item => item.Latex == "x_{40}");
            var formulaTop = formula.TranslatePoint(new Point(), f.Scroll).Y;
            f.Scroll.ScrollToVerticalOffset(
                f.Scroll.VerticalOffset + formulaTop - f.Scroll.ViewportHeight / 2);
            f.Drain();
            var initial = f.Scroll.VerticalOffset;
            var observed = new List<double> { initial };
            f.Scroll.ScrollChanged += (_, e) =>
            {
                if (e.VerticalChange != 0) observed.Add(f.Scroll.VerticalOffset);
            };
            var inspector = editor.FormulaInspector;

            editor.OpenFormulaInspector(formula);
            f.Drain();
            Assert.True(inspector.Field.IsKeyboardFocused);
            // A long source grows the Inspector (it wraps), never the page.
            inspector.Field.Text = @"\frac{123456789012345678901234567890123456789012345678901234567890}{2}";
            f.Drain();
            Assert.True(inspector.Placement.Height > 40);
            inspector.Cancel(refocus: true);
            f.Drain();

            Assert.Equal(0, observed.Max(value => Math.Abs(value - initial)));
        }, true, new TextNoteBlock { Text = ReadingText });

    [Theory]
    [InlineData(false, 2, 0.15, false)]
    [InlineData(true, 40, 0.50, true)]
    [InlineData(false, 65, 0.85, false)]
    public void VisibleFormula_InspectorOpenAndCloseKeepTheViewportForDirectionFormulaAndCommitPath(
        bool rtl,
        int line,
        double viewportFraction,
        bool cancel)
        => Run(f =>
        {
            var editor = f.Editor(f.First);
            var formula = editor.FormulaElements.ElementAt(line);
            var formulaTop = formula.TranslatePoint(new Point(), f.Scroll).Y;
            var desiredTop = Math.Min(
                f.Scroll.ViewportHeight * viewportFraction,
                f.Scroll.ViewportHeight - formula.RenderSize.Height - 10);
            f.Scroll.ScrollToVerticalOffset(
                f.Scroll.VerticalOffset + formulaTop - desiredTop);
            f.Drain();
            var initial = f.Scroll.VerticalOffset;
            var observed = new List<double> { initial };
            f.Scroll.ScrollChanged += (_, e) =>
            {
                if (e.VerticalChange != 0) observed.Add(f.Scroll.VerticalOffset);
            };

            editor.OpenFormulaInspector(formula);
            f.Drain();
            if (cancel) editor.FormulaInspector.Cancel(refocus: true);
            else Assert.True(editor.FormulaInspector.Commit(refocus: true));
            f.Drain();

            Assert.Equal(0, observed.Max(value => Math.Abs(value - initial)));
            Assert.True(editor.IsKeyboardFocused);
        }, true, new TextNoteBlock { Text = SourceScrollText(rtl) });

    [Fact]
    public void FormulaAtTheViewportEdge_OpensTheInspectorAboveWithoutScrolling()
        => Run(f =>
        {
            var editor = f.Editor(f.First);
            var formula = editor.FormulaElements.ElementAt(50);
            var initialBounds = formula.TransformToAncestor(f.Scroll).TransformBounds(new Rect(formula.RenderSize));
            f.Scroll.ScrollToVerticalOffset(
                f.Scroll.VerticalOffset + initialBounds.Top
                - (f.Scroll.ViewportHeight - formula.RenderSize.Height - 4));
            f.Drain();
            var initial = f.Scroll.VerticalOffset;

            // Within the caret's scroll margin of the bottom edge: still not a single pixel.
            editor.OpenFormulaInspector(formula);
            f.Drain();

            var anchor = formula.TransformToAncestor(f.Scroll).TransformBounds(new Rect(formula.RenderSize));
            var placement = editor.FormulaInspector.Placement;
            Assert.Equal(initial, f.Scroll.VerticalOffset);
            editor.FormulaInspector.Cancel(refocus: true);
            f.Drain();
            Assert.Equal(initial, f.Scroll.VerticalOffset);
            Assert.True(placement.Bottom <= anchor.Top, $"above the formula: {placement} / {anchor}");
            Assert.InRange(placement.Top, 0, f.Scroll.ViewportHeight - placement.Height);
        }, true, new TextNoteBlock { Text = SourceScrollText(false) });

    [Fact]
    public void InspectorFocus_DoesNotNormalizeAdjacentTextBlocks()
        => Run(f =>
        {
            var blocks = f.Vm.ActiveBlocks.OfType<TextNoteBlock>().ToList();
            Assert.Equal(2, blocks.Count);
            var editor = f.Editor(blocks[0]);
            var formula = Assert.Single(editor.FormulaElements);
            f.FocusEditor(editor);
            f.Vm.ActiveBlocks.Remove(f.Vm.ActiveBlocks.OfType<ImageNoteBlock>().Single());
            f.Drain();
            Assert.Equal(2, f.Vm.ActiveBlocks.OfType<TextNoteBlock>().Count());

            editor.OpenFormulaInspector(formula);
            f.Drain();

            Assert.Equal(blocks, f.Vm.ActiveBlocks.OfType<TextNoteBlock>());
            Assert.Same(formula, editor.EditingFormula);
            Assert.True(editor.FormulaInspector.Field.IsKeyboardFocused);
            Assert.Equal("draft remains", blocks[1].Text);
        }, true,
            new TextNoteBlock { Text = "before $x$" },
            Image(),
            new TextNoteBlock { Text = "draft remains" });

    [Theory]
    [InlineData(30, 50)]
    [InlineData(100, 150)]
    public void EditorOperations_StayResponsiveInALongNote(int paragraphs, int formulas)
    {
        var block = new TextNoteBlock { Text = StressText(paragraphs, formulas) };
        var open = Stopwatch.StartNew();
        Run(f =>
        {
            open.Stop();
            var editor = f.Editor(f.First);
            f.FocusEditor(editor);
            editor.CaretIndex = block.Text.IndexOf(" end", StringComparison.Ordinal);
            f.Type(editor, "w"); // JIT warm-up

            var conversionTimes = new List<double>();
            void FastType(NoteRichTextEditor target, string text)
            {
                var source = PresentationSource.FromVisual(target)!;
                foreach (var character in text)
                {
                    SyntheticTyping.Prepare(target);
                    if (character == ' ') InputManager.Current.ProcessInput(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Space) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                    else TextCompositionManager.StartComposition(new TextComposition(InputManager.Current, target, character.ToString()));
                }
                f.Drain();
            }

            double Time(int count, Action step)
            {
                var watch = Stopwatch.StartNew();
                for (var i = 0; i < count; i++) step();
                return watch.Elapsed.TotalMilliseconds / count;
            }

            var typing = Time(10, () => f.Type(editor, "a"));
            var caret = Time(20, () => f.Key(editor, Key.Right));
            var selection = Time(20, () => { EditingCommands.SelectRightByCharacter.Execute(null, editor); f.Drain(); });
            var selectAll = Time(1, () => { ApplicationCommands.SelectAll.Execute(null, editor); f.Drain(); });
            editor.CaretIndex = block.Text.IndexOf(" end", StringComparison.Ordinal);
            var undo = Time(1, () => { ApplicationCommands.Undo.Execute(null, editor); f.Drain(); });
            var paste = Time(1, () =>
            {
                editor.InsertSpans(Enumerable.Range(0, 5).SelectMany(i => new InlineMathSpan[] { new InlineTextSpan(" p "), new InlineFormulaSpan($"y_{{{i}}}") }).ToList());
                f.Drain();
            });
            var scroll = Time(10, () => { f.Scroll.ScrollToVerticalOffset(f.Scroll.VerticalOffset + 300); f.Drain(); });
            var rebuild = Time(1, () => { f.First.Text += " outside"; f.Drain(); });

            // F2-C: the Space that converts a word, measured apart from ordinary typing.
            f.FocusEditor(editor);
            editor.CaretIndex = editor.Text.IndexOf(" end", StringComparison.Ordinal);
            var before = editor.FormulaElements.Count();
            var conversion = Time(5, () =>
            {
                f.Type(editor, "4בחירה2"); // not timed below: only the Space is
                var watch = System.Diagnostics.Stopwatch.StartNew();
                f.Key(editor, Key.Space);
                conversionTimes.Add(watch.Elapsed.TotalMilliseconds);
            });
            Assert.Equal(before + 5, editor.FormulaElements.Count());
            var fastStart = System.Diagnostics.Stopwatch.StartNew();
            FastType(editor, "sqrt9 איקסבריבוע 7איקס ");
            var fast = fastStart.Elapsed.TotalMilliseconds;
            Assert.Equal(before + 8, editor.FormulaElements.Count());

            output.WriteLine($"{paragraphs} paragraphs / {formulas} formulas (ms): open {open.ElapsedMilliseconds}, type {typing:0.0}/key, "
                + $"caret {caret:0.0}/move, select {selection:0.0}/step, select all {selectAll:0.0}, undo {undo:0.0}, paste {paste:0.0}, "
                + $"scroll {scroll:0.0}/step, outside rebuild {rebuild:0.0}, conversion Space {conversionTimes.Average():0.0} (max {conversionTimes.Max():0.0}), fast 3-word sequence {fast:0.0}");
            Assert.Equal(f.First.Text, editor.Text);
            Assert.InRange(caret, 0, 100);
            Assert.InRange(selection, 0, 100);
            Assert.InRange(undo, 0, 500);
            Assert.InRange(paste, 0, 500);
            Assert.InRange(scroll, 0, 150);
            Assert.InRange(rebuild, 0, 2000);
            Assert.InRange(conversionTimes.Average(), 0, 250);
        }, true, 560, block);
    }

    // ------------------------------------------------------------------ I. reading position, layouts, baseline, performance

    [Theory]
    [InlineData(300, 500, 560, 760)] // Side Standard -> Side Large
    [InlineData(560, 760, 300, 500)] // Side Large -> Side Standard
    [InlineData(460, 300, 720, 560)] // Top Standard -> Top Large
    [InlineData(300, 500, 460, 300)] // Side -> Top
    public void LayoutChange_KeepsTheTopVisibleLineOfRichText(double fromWidth, double fromHeight, double toWidth, double toHeight)
        => Run(f =>
        {
            f.Window.Height = fromHeight; f.Drain();
            Assert.True(f.Scroll.ScrollableHeight > 0);
            f.Scroll.ScrollToVerticalOffset(f.Scroll.ScrollableHeight * 0.45); f.Drain();
            var editor = f.Editor(f.First);
            var point = f.Scroll.TranslatePoint(new Point(24, 1), editor);
            var index = editor.GetLineStartIndex(Math.Max(0, editor.GetCharacterIndexFromPoint(point, true)));
            var y = LineY(editor, f.Scroll, index);

            f.View.CaptureLayoutChange();
            f.Window.Width = toWidth;
            f.Window.Height = toHeight;
            f.View.RestoreLayoutChange();
            f.Drain();

            Assert.InRange(Math.Abs(LineY(editor, f.Scroll, index) - y), 0, 2);
            Assert.True(f.Scroll.VerticalOffset > 0);
            Assert.Equal(ReadingText, f.First.Text); // the view never rewrites the saved text
        }, true, fromWidth, new TextNoteBlock { Text = ReadingText });

    [Fact]
    public void FocusedCaretAfterAFormula_SurvivesALayoutChange()
        => Run(f =>
        {
            var editor = f.Editor(f.First);
            var caret = ReadingText.IndexOf("$x_{40}$", StringComparison.Ordinal) + "$x_{40}$".Length;
            f.FocusEditor(editor);
            editor.CaretIndex = caret;
            f.Scroll.ScrollToVerticalOffset(LineY(editor, f.Scroll, caret) + f.Scroll.VerticalOffset - 80); f.Drain();

            f.View.CaptureLayoutChange();
            f.Window.Width = 560;
            f.View.RestoreLayoutChange();
            f.Drain();

            Assert.True(editor.IsKeyboardFocusWithin);
            Assert.Equal(caret, editor.CaretIndex);
            Assert.InRange(LineY(editor, f.Scroll, caret), 0, f.Scroll.ViewportHeight);
        }, true, new TextNoteBlock { Text = ReadingText });

    [Theory]
    [InlineData(@"x", false)]
    [InlineData(@"x^{2}", false)]
    [InlineData(@"\sqrt{x}", false)]
    [InlineData(@"\frac{1}{2}", false)]
    [InlineData(@"\binom{4}{2}", false)]
    [InlineData(@"A \cup B", false)]
    [InlineData(@"x \in A", false)]
    [InlineData(@"\frac{1}{2}", true)]
    [InlineData(@"\binom{4}{2}", true)]
    public void EveryFormula_PutsItsMathBaselineOnTheLinesTextBaseline(string latex, bool hebrew)
    {
        WpfTestApplication.Run(() =>
        {
            // Prose without descenders on both sides ("text", "מה"), so its lowest ink is the baseline.
            using var host = new RichEditorHost(hebrew ? $"מה ${latex}$ מה" : $"text ${latex}$ text");
            host.Editor.Background = Brushes.White;
            host.Editor.Foreground = Brushes.Black;
            host.Editor.CaretBrush = Brushes.Transparent; // the caret is not ink
            host.Window.Background = Brushes.White;
            host.Drain();
            var formula = Assert.Single(host.Formulas);
            var bounds = formula.TransformToAncestor(host.Window).TransformBounds(new Rect(formula.RenderSize));
            var proseBaseline = LowestInk(Render(host.Window), (int)bounds.Right + 4, (int)bounds.Right + 22, bounds) + 1;
            var mathBaseline = bounds.Top + formula.BaselineFromTop;
            output.WriteLine($"{latex}: math baseline {mathBaseline:0.0}, prose baseline {proseBaseline}, formula {bounds.Top:0.0}..{bounds.Bottom:0.0}");
            Assert.True(proseBaseline > 0, "the prose must be found");
            Assert.InRange(mathBaseline - proseBaseline, -1.5, 1.5);
        });
    }

    [Fact]
    public void TallFormulas_GrowTheirLineAndNeverOverlapNeighbouringLines()
    {
        WpfTestApplication.Run(() =>
        {
            var text = string.Join(" ", Enumerable.Repeat(@"words $\frac{1}{2}$ and $\sqrt{x}$ then $\binom{4}{2}$ more", 6));
            using var host = new RichEditorHost(text, width: 300);
            var formulas = host.Formulas.Select(formula => (Formula: formula,
                Bounds: formula.TransformToAncestor(host.Editor).TransformBounds(new Rect(formula.RenderSize)),
                Container: (InlineUIContainer)formula.Parent)).ToList();
            Assert.Equal(18, formulas.Count);
            Assert.True(formulas.Select(item => Math.Round(item.Bounds.Top)).Distinct().Count() > 3, "the paragraph must wrap");

            foreach (var (formula, bounds, container) in formulas)
            {
                // Prose on the lines above and below stays clear of the formula.
                if (container.ElementStart.GetLineStartPosition(-1) is { } previous)
                    Assert.True(previous.GetCharacterRect(LogicalDirection.Forward).Bottom <= bounds.Top + 0.5, $"{formula.Latex} overlaps the line above");
                if (container.ElementEnd.GetLineStartPosition(1) is { } next)
                    Assert.True(next.GetCharacterRect(LogicalDirection.Forward).Top >= bounds.Bottom - 0.5, $"{formula.Latex} overlaps the line below");
                // Formulas on other lines never touch.
                foreach (var other in formulas.Where(other => other.Formula != formula && Math.Abs(other.Bounds.Top - bounds.Top) > 1))
                    Assert.False(Rect.Intersect(bounds, other.Bounds) is { IsEmpty: false, Height: > 0.5 }, $"{formula.Latex} overlaps {other.Formula.Latex}");
            }
        });
    }

    [Theory]
    [InlineData("xx $x$ xx")]
    [InlineData("נ $x$ נ")]
    [InlineData("xx $x^{2}$ xx")]
    [InlineData("נ $A \\cup B$ נ")]
    public void InlineFormula_SitsOnTheTextBaseline(string text)
    {
        WpfTestApplication.Run(() =>
        {
            using var host = new RichEditorHost(text);
            host.Editor.Background = Brushes.White;
            host.Editor.Foreground = Brushes.Black;
            host.Editor.CaretBrush = Brushes.Transparent; // the caret is not ink
            host.Window.Background = Brushes.White;
            host.Drain();
            var formula = Assert.Single(host.Formulas);
            // The window, not the editor: rendering an RTL element alone mirrors it out of the bitmap.
            var bounds = formula.TransformToAncestor(host.Window).TransformBounds(new Rect(formula.RenderSize));
            var pixels = Render(host.Window);

            // A formula x and a prose x/נ have no descender: their lowest ink rows match.
            var formulaBottom = LowestInk(pixels, (int)bounds.Left + 1, (int)bounds.Right - 1, bounds);
            var proseBottom = host.Editor.FlowDirection == FlowDirection.RightToLeft
                ? LowestInk(pixels, (int)bounds.Right + 3, (int)bounds.Right + 14, bounds)
                : LowestInk(pixels, (int)bounds.Right + 4, (int)bounds.Right + 22, bounds);
            output.WriteLine($"{text}: formula ink bottom {formulaBottom}, prose ink bottom {proseBottom}");
            Assert.True(formulaBottom > 0 && proseBottom > 0, "both glyphs must be found");
            Assert.InRange(formulaBottom - proseBottom, -1.5, 1.5);
        });
    }

    [Theory]
    [InlineData(30, 50, 2500, 40)]
    [InlineData(100, 150, 4000, 60)]
    public void ManyParagraphsAndFormulas_LoadAndTypeWithinBudget(int paragraphs, int formulas, int loadBudgetMs, int keystrokeBudgetMs)
    {
        // The old TextBox editor on the same note is the reference for what Notes costs anyway.
        var (textBoxLoad, textBoxKey) = Measure(paragraphs, formulas, rich: false);
        var (load, perKey) = Measure(paragraphs, formulas, rich: true);
        output.WriteLine($"{paragraphs} paragraphs / {formulas} formulas: rich load {load} ms, {perKey:0.0} ms per key; "
            + $"TextBox load {textBoxLoad} ms, {textBoxKey:0.0} ms per key (each incl. view layout)");
        Assert.InRange(load, 0, loadBudgetMs);
        // A busy machine slows both editors alike: the budget scales with the TextBox's cost.
        Assert.InRange(perKey, 0, Math.Max(keystrokeBudgetMs, textBoxKey * 3));
    }

    private (long LoadMs, double KeyMs) Measure(int paragraphs, int formulas, bool rich)
    {
        var block = new TextNoteBlock { Text = StressText(paragraphs, formulas) };
        var result = (0L, 0.0);
        var load = Stopwatch.StartNew();
        Run(f =>
        {
            load.Stop();
            var editor = f.TextEditors().Single();
            if (rich) Assert.Equal(formulas, ((NoteRichTextEditor)editor).FormulaElements.Count());
            f.Window.Activate();
            editor.Focus();
            f.Drain();
            Assert.True(editor.IsKeyboardFocusWithin);
            ((INoteTextEditor)editor).CaretIndex = block.Text.IndexOf(" end", StringComparison.Ordinal);
            f.Type(editor, "w"); // warm-up: the first key pays for JIT
            var typing = Stopwatch.StartNew();
            const string typed = "abcdefghij";
            f.Type(editor, typed);
            typing.Stop();
            Assert.Contains("w" + typed + " end", f.First.Text);
            result = (load.ElapsedMilliseconds, typing.Elapsed.TotalMilliseconds / typed.Length);
        }, rich, 560, block);
        return result;
    }

    // ------------------------------------------------------------------ helpers

    private static readonly string ReadingText = string.Join("\n", Enumerable.Range(0, 70).Select(i =>
        $"Line {i} with $x_{{{i}}}$ and words שלום so it wraps in a narrow panel $\\frac{{{i}}}{{2}}$ end."));

    private static string SourceScrollText(bool rtl) => string.Join("\n", Enumerable.Range(0, 72).Select(i =>
    {
        var formula = (i % 3) switch
        {
            0 => $@"\sqrt{{{i + 1}}}",
            1 => $@"\frac{{{i + 1}}}{{2}}",
            _ => $@"\binom{{{i + 2}}}{{2}}",
        };
        var prose = i % 2 == 0
            ? "short"
            : "a deliberately long wrapped line with more words and Hebrew מילים for layout coverage";
        return rtl
            ? $"שורה {i} {prose} ${formula}$ סוף"
            : $"Line {i} {prose} ${formula}$ end";
    }));

    // Paragraphs of prose with the formulas spread across them (all distinct, so none is cached).
    private static string StressText(int paragraphs, int formulas) => string.Join("\n", Enumerable.Range(0, paragraphs).Select(i =>
    {
        var count = formulas / paragraphs + (i < formulas % paragraphs ? 1 : 0);
        return $"Paragraph {i} " + string.Join(" and ", Enumerable.Range(0, count).Select(j => $"$x_{{{i}}}^{{{j}}}$")) + " end";
    }));

    private static List<InlineMathInput>? InputsFor(string text) =>
        text.Contains("x^{2}", StringComparison.Ordinal) ? [new("x^{2}", "x^2")] : null;

    internal static ImageNoteBlock Image() => new() { AssetFileName = "missing-image.png" };

    private static string AutomationProperties(InlineFormulaElement element) =>
        System.Windows.Automation.AutomationProperties.GetName(element);

    private static double LineY(NoteRichTextEditor editor, ScrollViewer viewer, int index) =>
        editor.TranslatePoint(new Point(0, editor.GetRectFromCharacterIndex(index, false).Top), viewer).Y;

    private static (byte[] Pixels, int Width, int Height) Render(FrameworkElement element)
    {
        var width = (int)Math.Ceiling(element.ActualWidth);
        var height = (int)Math.Ceiling(element.ActualHeight);
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);
        var pixels = new byte[width * height * 4];
        bitmap.CopyPixels(pixels, width * 4, 0);
        return (pixels, width, height);
    }

    // The lowest dark row within the line that holds the formula (rows of its bounds, plus room for a descent).
    private static int LowestInk((byte[] Pixels, int Width, int Height) image, int left, int right, Rect line)
    {
        for (var y = Math.Min(image.Height - 1, (int)Math.Ceiling(line.Bottom) + 4); y >= Math.Max(0, (int)line.Top - 4); y--)
            for (var x = Math.Max(0, left); x <= Math.Min(image.Width - 1, right); x++)
            {
                var i = (y * image.Width + x) * 4;
                if (image.Pixels[i + 3] > 0 && image.Pixels[i] + image.Pixels[i + 1] + image.Pixels[i + 2] < 3 * 110)
                    return y;
            }
        return -1;
    }

    private void Run(Action<Fixture> test, bool rich, params NoteBlock[] blocks) => Run(test, rich, 340, blocks);

    private void Run(Action<Fixture> test, bool rich, double width, params NoteBlock[] blocks) =>
        WpfTestApplication.Run(() =>
        {
            using var fixture = new Fixture(blocks, rich, width);
            test(fixture);
        });

    internal sealed class Fixture : IDisposable
    {
        private readonly string _assets = Path.Combine(Path.GetTempPath(), $"notes-rich-ui-{Guid.NewGuid():N}");

        /// <param name="rich">true/false pins this view's editor; null leaves the product default (N4: rich).</param>
        internal Fixture(NoteBlock[] blocks, bool? rich, double width, bool readOnlyFutureFormat = false)
        {
            var note = new NoteDocument
            {
                Title = "Rich note",
                Blocks = new ObservableCollection<NoteBlock>(blocks)
            };
            Vm = new NotesToolViewModel(new Store(new NotesStorageState { Notes = [note], LastOpenedNoteId = note.Id, IsReadOnlyFutureFormat = readOnlyFutureFormat }),
                TimeSpan.FromHours(1), imageStore: new LocalNotesImageStore(_assets),
                screenImageCaptureService: new NotesCaptureImageRuntimeTests.FakeCapture());
            Vm.InitializeAsync().GetAwaiter().GetResult();
            View = new NotesToolView { DataContext = Vm };
            if (rich is { } pinned) NoteEditorFeatures.SetUseRichTextEditor(View, pinned);
            Window = new Window { Content = View, Width = width, Height = 420, Left = -10000, Top = -10000,
                WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false };
            Window.Show();
            Window.Activate();
            Drain();
        }

        internal NotesToolViewModel Vm { get; }
        internal NotesToolView View { get; }
        internal Window Window { get; }
        internal TextNoteBlock First => Vm.ActiveBlocks.OfType<TextNoteBlock>().First();
        internal ScrollViewer Scroll => (ScrollViewer)View.FindName("NotePageScrollViewer");

        internal IEnumerable<Control> TextEditors() =>
            Descendants(View).OfType<Control>().Where(control => control.Name == "TextBlockEditor");

        internal NoteRichTextEditor Editor(TextNoteBlock block) =>
            Descendants(View).OfType<NoteRichTextEditor>().Single(editor => ReferenceEquals(editor.DataContext, block));

        internal void FocusEditor(NoteRichTextEditor editor)
        {
            Window.Activate();
            editor.Focus();
            Drain();
            Assert.True(editor.IsKeyboardFocusWithin, "the routed input path needs keyboard focus in the editor");
        }

        internal void Type(IInputElement editor, string text)
        {
            foreach (var character in text)
            {
                SyntheticTyping.Prepare(editor);
                TextCompositionManager.StartComposition(new TextComposition(InputManager.Current, editor, character.ToString()));
                Drain();
            }
        }

        internal void Key(NoteRichTextEditor editor, Key key)
        {
            SyntheticTyping.Prepare(editor);
            var source = PresentationSource.FromVisual(editor)!;
            InputManager.Current.ProcessInput(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            Drain();
            Drain();
        }

        internal void ClickMenu(Control editor, string header)
        {
            var menu = editor.ContextMenu!;
            menu.PlacementTarget = editor;
            menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, header))
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Drain();
            Drain();
        }

        internal ImageNoteBlock? Capture(NotesImageInsertionTarget target)
        {
            var task = View.CaptureImageAsync(target);
            var dispatcher = Dispatcher.CurrentDispatcher;
            var frame = new DispatcherFrame();
            _ = task.ContinueWith(_ => dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,
                new Action(() => frame.Continue = false)), TaskScheduler.Default);
            var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            timeout.Tick += (_, _) => frame.Continue = false;
            timeout.Start();
            Dispatcher.PushFrame(frame);
            timeout.Stop();
            Assert.True(task.IsCompleted);
            Drain();
            return task.Result;
        }

        internal void Drain()
        {
            Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => { }));
            Window.UpdateLayout();
        }

        public void Dispose()
        {
            Window.Close();
            if (Directory.Exists(_assets)) Directory.Delete(_assets, recursive: true);
        }
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    private sealed class Store(NotesStorageState state) : INotesStore
    {
        public Task<NotesStorageState> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(state);
        public Task SaveAsync(NotesStorageState state, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
