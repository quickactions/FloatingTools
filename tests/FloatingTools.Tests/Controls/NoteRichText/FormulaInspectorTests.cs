using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.MathInput;

namespace FloatingTools.Tests.Controls.NoteRichText;

/// <summary>
/// The Formula Inspector: real typing through the message loop, one Inspector per Notes
/// view across blocks, A→B handover (valid commits, invalid cancels), selection without
/// sticky grey, readable Notes-paper ink, and placement that never moves the page.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class FormulaInspectorTests
{
    // ------------------------------------------------------------------ typing (root cause A)

    [Fact]
    public void TypingDigitsAndDeletingInTheInspector_GoesThroughTheRealKeyDownToCharacterPath() => WpfTestApplication.Run(() =>
    {
        using var host = new RichEditorHost("a $\\binom{4}{2}$ b", [new(@"\binom{4}{2}", "4בחירה2")]);
        host.Editor.OpenFormulaInspector(host.Formulas[0]);
        host.Drain();
        var field = host.Editor.FormulaInspector.Field;
        Assert.True(field.IsKeyboardFocused);

        Win32KeyInput.Type(host.Window, "57");
        Assert.Equal("4בחירה257", field.Text);
        Win32KeyInput.Press(host.Window, Win32KeyInput.Backspace);
        Assert.Equal("4בחירה25", field.Text);
        Win32KeyInput.Press(host.Window, Win32KeyInput.Home);
        Win32KeyInput.Press(host.Window, Win32KeyInput.Delete);
        Assert.Equal("בחירה25", field.Text);
        Win32KeyInput.Type(host.Window, "6");
        Win32KeyInput.Press(host.Window, Win32KeyInput.End);
        Win32KeyInput.Press(host.Window, Win32KeyInput.Backspace);
        Win32KeyInput.Type(host.Window, "3");
        Assert.Equal("6בחירה23", field.Text);

        // Selection replacement: typing over a selection replaces it.
        field.SelectAll();
        Win32KeyInput.Type(host.Window, "9");
        Assert.Equal("9", field.Text);
        Assert.Equal("a $\\binom{4}{2}$ b", host.Block.Text); // nothing applied yet
    });

    [Fact]
    public void AHandledKeyDownAboveTheField_SwallowsTypedCharacters_TheDefectThisPathCatches() => WpfTestApplication.Run(() =>
    {
        // The old inline source box sat inside the formula, which marked every KeyDown
        // handled: WPF then reports the key message as handled, TranslateMessage never runs,
        // no WM_CHAR, no character. Deletion still worked (TextBox acts on KeyDown itself).
        using var host = new RichEditorHost("a $x$ b");
        host.Editor.OpenFormulaInspector(host.Formulas[0]);
        host.Drain();
        var field = host.Editor.FormulaInspector.Field;
        var swallow = new KeyEventHandler((_, e) => e.Handled = true);
        ((UIElement)VisualTreeHelper.GetParent(host.Editor.FormulaInspector)).AddHandler(UIElement.KeyDownEvent, swallow);

        Win32KeyInput.Type(host.Window, "12");
        Assert.Equal("x", field.Text);
        Win32KeyInput.Press(host.Window, Win32KeyInput.Backspace);
        Assert.Equal(string.Empty, field.Text);

        ((UIElement)VisualTreeHelper.GetParent(host.Editor.FormulaInspector)).RemoveHandler(UIElement.KeyDownEvent, swallow);
        Win32KeyInput.Type(host.Window, "12");
        Assert.Equal("12", field.Text);
    });

    // ------------------------------------------------------------------ one Inspector, A→B

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void OpeningB_ResolvesA_AndOneInspectorServesEveryBlock(bool crossBlock, bool invalidA) => WpfTestApplication.Run(() =>
    {
        using var fixture = new NotesRichEditorViewTests.Fixture(
            crossBlock
                ? [new TextNoteBlock { Text = "$x$" }, new ImageNoteBlock { AssetFileName = "missing.png" }, new TextNoteBlock { Text = "$y$" }]
                : [new TextNoteBlock { Text = "$x$ and $y$" }], true, 480);
        var editors = fixture.TextEditors().OfType<NoteRichTextEditor>().ToList();
        var (first, second) = (editors[0], editors[^1]);
        var a = first.FormulaElements.First();
        var b = second.FormulaElements.Last();
        Assert.Same(first.FormulaInspector, second.FormulaInspector); // one per Notes view

        first.OpenFormulaInspector(a);
        fixture.Drain();
        var inspector = first.FormulaInspector;
        inspector.Field.Text = invalidA ? @"\notacommand{" : "z";
        if (invalidA) Assert.False(inspector.Commit(refocus: true));

        // A double-click on B: opens immediately, never refused.
        var bounds = b.TransformToAncestor(second).TransformBounds(new Rect(b.RenderSize));
        var point = new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
        second.HandleFormulaPress(point, 1, ModifierKeys.None);
        second.EndFormulaDrag();
        second.HandleFormulaPress(point, 2, ModifierKeys.None);
        fixture.Drain();

        Assert.Equal(invalidA ? "x" : "z", first.FormulaElements.First().Latex);
        Assert.Same(b, inspector.Formula);
        Assert.Same(second, inspector.Editor);
        Assert.Equal("y", inspector.Field.Text);
        Assert.False(inspector.IsInvalid);
        Assert.True(inspector.Field.IsKeyboardFocused);
        Assert.Single(editors.SelectMany(editor => editor.FormulaElements), formula => formula.IsActive);
        Assert.True(b.IsActive);
        Assert.True(second.Selection.IsEmpty);
        Assert.Single(AdornerLayer.GetAdornerLayer(fixture.Scroll)!.GetAdorners(fixture.Scroll)!);
    });

    [Theory]
    [InlineData("key")]
    [InlineData("menu")]
    public void TheKeyboardAndMenuRoutes_AlsoHandOverFromAToB(string route) => WpfTestApplication.Run(() =>
    {
        using var fixture = new NotesRichEditorViewTests.Fixture(
            [new TextNoteBlock { Text = "$x$" }, new ImageNoteBlock { AssetFileName = "missing.png" }, new TextNoteBlock { Text = "$y$" }], true, 480);
        var editors = fixture.TextEditors().OfType<NoteRichTextEditor>().ToList();
        var (first, second) = (editors[0], editors[1]);
        var b = second.FormulaElements.Single();
        first.OpenFormulaInspector(first.FormulaElements.Single());
        fixture.Drain();
        first.FormulaInspector.Field.Text = "z";
        if (route == "key")
        {
            fixture.FocusEditor(second);
            second.CaretPosition = ((InlineUIContainer)b.Parent).ElementEnd;
            fixture.Key(second, Key.F2);
        }
        else
        {
            var menu = new ContextMenu();
            second.AddFormulaMenuItems(menu, b);
            menu.Items.OfType<MenuItem>().First().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        }
        fixture.Drain();

        Assert.Equal("z", first.FormulaElements.Single().Latex);
        Assert.Same(b, second.FormulaInspector.Formula);
        Assert.Single(editors.SelectMany(editor => editor.FormulaElements), formula => formula.IsActive);
    });

    [Fact]
    public void CrossBlockDoubleClick_KeepsItsTargetWhenCommittingAMovesB() => WpfTestApplication.Run(() =>
    {
        using var fixture = new NotesRichEditorViewTests.Fixture(
        [
            new TextNoteBlock { Text = "words before and before and $x$" },
            new ImageNoteBlock { AssetFileName = "missing.png" },
            new TextNoteBlock { Text = "$y$" }
        ], true, 340);
        var editors = fixture.TextEditors().OfType<NoteRichTextEditor>().ToList();
        var b = editors[1].FormulaElements.First();
        editors[0].OpenFormulaInspector(editors[0].FormulaElements.First());
        fixture.Drain();
        // A tall result pushes the next block down when it is applied.
        editors[0].FormulaInspector.Field.Text = @"\frac{\frac{1}{2}}{\frac{3}{\frac{4}{5}}}";
        var oldBounds = b.TransformToAncestor(editors[1]).TransformBounds(new Rect(b.RenderSize));
        var oldPoint = new Point(oldBounds.Left + oldBounds.Width / 2, oldBounds.Top + oldBounds.Height / 2);
        var pointInWindow = editors[1].TranslatePoint(oldPoint, fixture.Window);

        // The first press commits A (after the press), which moves B.
        editors[1].RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseDownEvent });
        editors[1].HandleFormulaPress(oldPoint, 1, ModifierKeys.None);
        editors[1].EndFormulaDrag();
        fixture.Drain();
        var secondPoint = fixture.Window.TranslatePoint(pointInWindow, editors[1]);
        Assert.True(Math.Abs(secondPoint.Y - oldPoint.Y) > 5, "Applying A must move the second block for this regression.");
        Assert.True(editors[1].HandleFormulaPress(secondPoint, 2, ModifierKeys.None));
        fixture.Drain();

        Assert.Same(b, editors[1].FormulaInspector.Formula);
        Assert.Single(editors.SelectMany(editor => editor.FormulaElements), formula => formula.IsActive);
    });

    // ------------------------------------------------------------------ selection

    [Theory]
    [InlineData(false, 0.1, 2)]
    [InlineData(false, 0.9, 5)]
    [InlineData(true, 0.1, 5)]
    [InlineData(true, 0.9, 2)]
    public void SingleFormulaPress_PlacesACaretAtTheNearerEdgeWithoutSelection(bool rtl, double fraction, int expected) =>
        WpfTestApplication.Run(() =>
        {
            using var host = new RichEditorHost(rtl ? "ש $x$ ש" : "a $x$ b");
            var formula = host.Formulas[0];
            var bounds = formula.TransformToAncestor(host.Editor).TransformBounds(new Rect(formula.RenderSize));
            Assert.True(host.Editor.HandleFormulaPress(new Point(bounds.Left + bounds.Width * fraction,
                bounds.Top + bounds.Height / 2), 1, ModifierKeys.None));
            host.Editor.EndFormulaDrag();
            host.Drain();
            Assert.True(host.Editor.Selection.IsEmpty);
            Assert.Equal(expected, host.Editor.CaretIndex);
            Assert.False(formula.IsHighlighted);
            Assert.False(formula.IsActive);
        });

    [Fact]
    public void OpeningTheInspector_LeavesNoGreySelectionBehind() => WpfTestApplication.Run(() =>
    {
        using var host = new RichEditorHost("a $x$ b");
        host.Editor.Select(2, 3); // the formula as an object
        Assert.True(host.Formulas[0].IsHighlighted);
        host.Editor.OpenFormulaInspector(host.Formulas[0]);
        host.Drain();
        Assert.True(host.Editor.Selection.IsEmpty);
        Assert.False(host.Formulas[0].IsHighlighted);
        Assert.True(host.Formulas[0].IsActive);
        host.Editor.FormulaInspector.Cancel(refocus: true);
        host.Drain();
        Assert.True(host.Editor.Selection.IsEmpty);
        Assert.False(host.Formulas[0].IsActive);
    });

    [Fact]
    public void DragStartingOnAFormulaAndShiftSelection_StillSelectAPlusB() => WpfTestApplication.Run(() =>
    {
        using var host = new RichEditorHost("a $x$ + $y$ end");
        var bounds = host.Formulas[0].TransformToAncestor(host.Editor).TransformBounds(new Rect(host.Formulas[0].RenderSize));
        host.Editor.HandleFormulaPress(new Point(bounds.Left + 0.1, bounds.Top + bounds.Height / 2), 1, ModifierKeys.None);
        var end = ((InlineUIContainer)host.Formulas[1].Parent).ElementEnd.GetCharacterRect(LogicalDirection.Forward);
        host.Editor.ExtendFormulaDrag(new Point(end.Left + 1, end.Top + end.Height / 2));
        host.Editor.EndFormulaDrag();
        Assert.Equal("$x$ + $y$", host.Block.Text.Substring(host.Editor.SelectionStart, host.Editor.SelectionLength));
        Assert.All(host.Formulas, formula => Assert.True(formula.IsHighlighted));
        Assert.All(host.Formulas, formula => Assert.False(formula.IsActive));

        host.Editor.CaretIndex = 2;
        for (var i = 0; i < 3; i++) host.Execute(EditingCommands.SelectRightByCharacter);
        Assert.True(host.Formulas[0].IsHighlighted);
        Assert.False(host.Formulas[1].IsHighlighted);
    });

    [Fact]
    public void ADeliberateSelectionUsesOnlyTheNativeSelectionLayer() => WpfTestApplication.Run(() =>
    {
        using var host = new RichEditorHost("text $x$ and $y$ end");
        host.Window.Background = Brushes.White;
        host.Editor.Background = Brushes.White;
        host.Editor.Foreground = Brushes.Black;
        host.Editor.CaretBrush = Brushes.Transparent;
        host.Editor.SelectionBrush = new SolidColorBrush(Color.FromRgb(0xB8, 0xBC, 0xC4));
        host.Editor.SelectionOpacity = 0.65;
        host.Execute(ApplicationCommands.SelectAll);
        Assert.All(host.Formulas, formula => Assert.True(formula.IsHighlighted));
        host.Drain();
        var selected = Render(host.Window);
        var bounds = host.Formulas[0].TransformToAncestor(host.Window).TransformBounds(new Rect(host.Formulas[0].RenderSize));
        Assert.Contains(PixelsIn(selected, bounds), color => color.R is > 180 and < 230 && color.G is > 180 and < 230);
        // The selection marker paints nothing of its own over WPF's selection.
        foreach (var formula in host.Formulas) formula.IsHighlighted = false;
        host.Drain();
        Assert.Equal(selected.Data, Render(host.Window).Data);
    });

    [Fact]
    public void OpeningAFormulaInAnotherBlock_LeavesADeliberateSelectionAlone() => WpfTestApplication.Run(() =>
    {
        using var fixture = new NotesRichEditorViewTests.Fixture(
        [
            new TextNoteBlock { Text = "$x$ plus $y$" },
            new ImageNoteBlock { AssetFileName = "missing.png" },
            new TextNoteBlock { Text = "$z$" }
        ], true, 480);
        var editors = fixture.TextEditors().OfType<NoteRichTextEditor>().ToList();
        var (a, c) = (editors[0], editors[1]);
        fixture.FocusEditor(a);
        a.Select(0, a.Text.Length);
        c.OpenFormulaInspector(c.FormulaElements.Single());
        fixture.Drain();
        Assert.Equal(a.Text.Length, a.SelectionLength);
        Assert.All(a.FormulaElements, formula => Assert.False(formula.IsActive));
        Assert.True(c.FormulaElements.Single().IsActive);
    });

    // ------------------------------------------------------------------ appearance

    [Theory]
    [InlineData("Dark", false)]
    [InlineData("Dark", true)]
    [InlineData("Light", false)]
    [InlineData("Light", true)]
    public void TheInspectorIsReadableNotesPaperInEveryTheme(string theme, bool shorthand) =>
        WpfTestApplication.RunInTheme(theme, () =>
        {
            using var host = new RichEditorHost(@"$\binom{4}{2}$",
                shorthand ? [new InlineMathInput(@"\binom{4}{2}", "4בחירה2")] : null);
            host.Window.Background = Brushes.White;
            host.Editor.OpenFormulaInspector(host.Formulas[0]);
            host.Drain();
            var inspector = host.Editor.FormulaInspector;
            var field = inspector.Field;
            var surface = Assert.IsType<Border>(inspector.FindName("InspectorSurface"));

            Assert.Equal(Colors.White, Assert.IsType<SolidColorBrush>(surface.Background).Color);
            Assert.Equal(new Thickness(1), surface.BorderThickness);
            Assert.Equal(new CornerRadius(6), surface.CornerRadius);
            Assert.Null(surface.Effect);
            Assert.Equal(168, inspector.ActualWidth); // a short source: the compact step
            Assert.Equal(Color.FromRgb(32, 33, 36), Assert.IsType<SolidColorBrush>(field.Foreground).Color);
            Assert.Equal(Color.FromRgb(32, 33, 36), Assert.IsType<SolidColorBrush>(field.CaretBrush).Color);
            Assert.Equal(Color.FromRgb(0xB8, 0xBC, 0xC4), Assert.IsType<SolidColorBrush>(field.SelectionBrush).Color);
            Assert.Equal(new Thickness(0, 0, 0, 1), field.BorderThickness); // a subtle underline, no box
            Assert.Equal(0, Assert.IsType<SolidColorBrush>(field.Background).Color.A);

            field.CaretBrush = Brushes.Transparent;
            host.Drain();
            var bounds = field.TransformToAncestor(host.Window).TransformBounds(new Rect(field.RenderSize));
            Assert.True(PixelsIn(Render(host.Window), bounds).Count(color => color.R < 80 && color.G < 80 && color.B < 80) > 10,
                "the source renders in dark ink on the white paper");
        });

    // ------------------------------------------------------------------ size: stepped, grow-only

    private const string MediumLatex = @"\frac{12345}{6789012}";                 // 21 code characters
    private const string LongLatex = @"\frac{1234567890123}{4567890123456789}";  // well past the last step

    private static FormulaInspector OpenOn(RichEditorHost host, int formula = 0)
    {
        host.Editor.OpenFormulaInspector(host.Formulas[formula]);
        host.Drain();
        return host.Editor.FormulaInspector;
    }

    [Theory]
    [InlineData("$x^{2}$", null, 168)]
    [InlineData(@"$\binom{4}{2}$", "4בחירה2", 168)]
    [InlineData("$" + MediumLatex + "$", null, 200)]
    [InlineData("$" + LongLatex + "$", null, 232)]
    public void TheInspectorOpensAtTheStepItsSourceNeeds(string text, string? input, double width) => WpfTestApplication.Run(() =>
    {
        var inputs = input is null ? null : new List<InlineMathInput> { new(InlineMathText.Parse(text).OfType<InlineFormulaSpan>().Single().Latex, input) };
        using var host = new RichEditorHost(text, inputs, width: 600);
        var inspector = OpenOn(host);
        Assert.Equal(width, inspector.StepWidth);
        Assert.Equal(width, inspector.ActualWidth);
        Assert.True(inspector.ActualWidth <= FormulaInspector.WidthSteps[^1]);
    });

    [Fact]
    public void WhileEditing_TheInspectorGrowsByStepsAndNeverShrinks() => WpfTestApplication.Run(() =>
    {
        using var host = new RichEditorHost("$x^{2}$", width: 600);
        var inspector = OpenOn(host);
        var widths = new List<double>();
        void Draft(string text)
        {
            inspector.Field.Text = text;
            inspector.Field.CaretIndex = text.Length;
            host.Drain();
            widths.Add(inspector.ActualWidth);
        }

        Draft("x^{3}");
        Draft(MediumLatex);
        Draft(LongLatex);
        Draft(LongLatex + LongLatex); // past the maximum: it scrolls instead
        Draft("x");                   // shorter again: the same edit keeps its width
        Assert.Equal([168, 200, 232, 232, 232], widths);

        // A new edit starts from its own source again.
        inspector.Cancel(refocus: true);
        host.Drain();
        Assert.Equal(168, OpenOn(host).ActualWidth);
    });

    [Fact]
    public void TypingWithinAStep_NeverMovesOrResizesTheInspector() => WpfTestApplication.Run(() =>
    {
        using var host = new RichEditorHost("a $x^{2}$ b", width: 600);
        var inspector = OpenOn(host);
        var placement = inspector.Placement;
        foreach (var digit in "1234")
        {
            Win32KeyInput.Type(host.Window, digit.ToString());
            host.Drain();
            Assert.Equal(placement, inspector.Placement);
        }

        Assert.Equal("x^{2}1234", inspector.Field.Text);
    });

    [Fact]
    public void ANarrowPage_ShrinksTheInspectorToFitInsideIt() => WpfTestApplication.Run(() =>
    {
        using var host = new RichEditorHost("$x^{2}$", width: 150);
        var inspector = OpenOn(host);
        var page = host.Editor.ActualWidth;
        Assert.True(page < 168 + 12, $"the page is narrower than the compact step: {page}");
        Assert.Equal(page - 12, inspector.ActualWidth, 1); // 6 DIP margins
        Assert.InRange(inspector.Placement.Left, 6 - 0.5, 6 + 0.5);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALongSourceStaysOneLine_HeightConstant_CaretVisibleAtTheEnd(bool rtl) => WpfTestApplication.Run(() =>
    {
        // RTL: a long Hebrew original; LTR: long LaTeX.
        var inputs = rtl ? new List<InlineMathInput> { new("x^{2}", string.Concat(Enumerable.Repeat("איקסבריבוע", 6))) } : null;
        // The same kind of source, short: shorthand uses the prose face, LaTeX the code face.
        using var shortHost = rtl
            ? new RichEditorHost("$x^{2}$", [new InlineMathInput("x^{2}", "איקסבריבוע")], width: 600)
            : new RichEditorHost("$y$", width: 600);
        var compactHeight = OpenOn(shortHost).ActualHeight;
        shortHost.Dispose();

        using var host = new RichEditorHost(rtl ? "$x^{2}$" : "$" + LongLatex + LongLatex + "$", inputs, width: 600);
        var inspector = OpenOn(host);
        var field = inspector.Field;
        Assert.Equal(rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight, field.FlowDirection);
        Assert.Equal(TextWrapping.NoWrap, field.TextWrapping);
        Assert.Equal(232, inspector.ActualWidth);
        Assert.Equal(compactHeight, inspector.ActualHeight, 1); // one line, however long
        Assert.Equal(field.Text.Length, field.CaretIndex);
        AssertCaretVisible(field);

        // Home shows the start; End the end again: the line follows its caret.
        Win32KeyInput.Press(host.Window, Win32KeyInput.Home);
        host.Drain();
        Assert.Equal(0, field.CaretIndex);
        AssertCaretVisible(field);
        Win32KeyInput.Press(host.Window, Win32KeyInput.End);
        host.Drain();
        AssertCaretVisible(field);
        Assert.Equal(compactHeight, inspector.ActualHeight, 1);
    });

    private static void AssertCaretVisible(TextBox field)
    {
        var line = (ScrollViewer)field.Template.FindName("PART_ContentHost", field);
        // Within the field's own box (its text keeps a small inner margin).
        var caret = field.GetRectFromCharacterIndex(field.CaretIndex);
        Assert.True(caret.X >= 0 && caret.X <= field.ActualWidth,
            $"caret x {caret.X}, field {field.ActualWidth}, offset {line.HorizontalOffset}, extent {line.ExtentWidth}");
        Assert.True(line.ExtentWidth > line.ViewportWidth, "the source is longer than the field");
    }

    [Fact]
    public void TheInspectorSitsBelowTheFormulaAndFollowsItsReadingDirection() => WpfTestApplication.Run(() =>
    {
        // On screen (window coordinates): just below, start edges aligned in reading order.
        static (Rect Formula, Rect Inspector) OnScreen(RichEditorHost host)
        {
            host.Editor.OpenFormulaInspector(host.Formulas[0]);
            host.Drain();
            var inspector = host.Editor.FormulaInspector;
            return (host.Formulas[0].TransformToAncestor(host.Window).TransformBounds(new Rect(host.Formulas[0].RenderSize)),
                inspector.TransformToAncestor(host.Window).TransformBounds(new Rect(inspector.RenderSize)));
        }

        using (var ltr = new RichEditorHost("compute $x$ now", width: 600))
        {
            var (formula, inspector) = OnScreen(ltr);
            Assert.InRange(inspector.Top - formula.Bottom, 0, 8);
            Assert.InRange(inspector.Left, formula.Left - 1, formula.Left + 1);
        }

        using var rtl = new RichEditorHost("נחשב $x$ עכשיו", width: 600);
        var (rtlFormula, rtlInspector) = OnScreen(rtl);
        Assert.Equal(FlowDirection.RightToLeft, rtl.Editor.FlowDirection);
        Assert.InRange(rtlInspector.Top - rtlFormula.Bottom, 0, 8);
        Assert.InRange(rtlInspector.Right, rtlFormula.Right - 1, rtlFormula.Right + 1);
        // The Inspector itself is never mirrored: its paper and rows read left to right.
        Assert.Equal(FlowDirection.LeftToRight, rtl.Editor.FormulaInspector.FlowDirection);
    });

    private static (byte[] Data, int Width, int Height) Render(FrameworkElement element)
    {
        var width = (int)Math.Ceiling(element.ActualWidth);
        var height = (int)Math.Ceiling(element.ActualHeight);
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);
        var data = new byte[width * height * 4];
        bitmap.CopyPixels(data, width * 4, 0);
        return (data, width, height);
    }

    private static IEnumerable<Color> PixelsIn((byte[] Data, int Width, int Height) pixels, Rect bounds)
    {
        for (var y = Math.Max(0, (int)bounds.Top + 2); y < Math.Min(pixels.Height, bounds.Bottom - 2); y++)
        for (var x = Math.Max(0, (int)bounds.Left + 2); x < Math.Min(pixels.Width, bounds.Right - 2); x++)
        {
            var i = (y * pixels.Width + x) * 4;
            yield return Color.FromArgb(pixels.Data[i + 3], pixels.Data[i + 2], pixels.Data[i + 1], pixels.Data[i]);
        }
    }
}
