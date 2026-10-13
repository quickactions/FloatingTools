using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Models;

namespace FloatingTools.Tests.Controls.NoteRichText;

/// <summary>
/// The Inspector belongs to its formula while the Notes page scrolls: attached while any of
/// the formula is visible, hidden with a return chip (draft and caret kept) while none is,
/// typing reveals it, Enter/Esc never move the page, and the wheel over it scrolls the page.
/// Every scroll offset the page passes through is recorded, not only the final one.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class FormulaInspectorLifecycleTests
{
    private const double Margin = 6;
    private const double Gap = 4;

    private static readonly string LongBlock = string.Join("\n", Enumerable.Range(0, 70).Select(i =>
        $"Line {i} with $x_{{{i}}}$ and words שלום so it wraps in a narrow panel end."));

    private sealed class Page : IDisposable
    {
        public Page()
        {
            Fixture = new NotesRichEditorViewTests.Fixture([new TextNoteBlock { Text = LongBlock }], true, 360);
            Editor = Fixture.Editor(Fixture.First);
            Formula = Editor.FormulaElements.Single(item => item.Latex == "x_{30}");
            Scroll.ScrollChanged += (_, e) =>
            {
                if (e.VerticalChange != 0) Offsets.Add(Scroll.VerticalOffset);
            };
        }

        public NotesRichEditorViewTests.Fixture Fixture { get; }
        public NoteRichTextEditor Editor { get; }
        public InlineFormulaElement Formula { get; set; }
        public ScrollViewer Scroll => Fixture.Scroll;
        public FormulaInspector Inspector => Editor.FormulaInspector;
        public List<double> Offsets { get; } = [];

        public Rect Anchor => Formula.TransformToAncestor(Scroll).TransformBounds(new Rect(Formula.RenderSize));

        /// <summary>Puts the formula's top at <paramref name="top"/> in the viewport.</summary>
        public void ScrollFormulaTo(double top)
        {
            Scroll.ScrollToVerticalOffset(Scroll.VerticalOffset + Anchor.Top - top);
            Drain();
        }

        public void Open()
        {
            ScrollFormulaTo(Scroll.ViewportHeight / 3);
            Fixture.FocusEditor(Editor);
            Editor.OpenFormulaInspector(Formula);
            Drain();
            Assert.True(Inspector.Field.IsKeyboardFocused);
        }

        public void Drain()
        {
            Fixture.Drain();
            Fixture.Drain();
        }

        /// <summary>The offsets recorded from now on.</summary>
        public void Track() => Offsets.Clear();

        public void Dispose() => Fixture.Dispose();
    }

    private static void AssertAttached(Page page)
    {
        var inspector = page.Inspector;
        Assert.Equal(FormulaOffscreen.None, inspector.Offscreen);
        Assert.Equal(1, inspector.Opacity);
        Assert.True(inspector.IsHitTestVisible);
        Assert.False(inspector.Chip!.IsShown);
        var anchor = page.Anchor;
        var placement = inspector.Placement;
        Assert.True(Math.Abs(placement.Top - (anchor.Bottom + Gap)) <= 1 || Math.Abs(placement.Bottom - (anchor.Top - Gap)) <= 1,
            $"next to the formula: {placement} / {anchor}");
    }

    private static void AssertHidden(Page page, FormulaOffscreen side)
    {
        var inspector = page.Inspector;
        Assert.True(inspector.IsOpen);
        Assert.Equal(side, inspector.Offscreen);
        Assert.Equal(0, inspector.Opacity);
        Assert.False(inspector.IsHitTestVisible);
        var chip = inspector.Chip!;
        Assert.True(chip.IsShown);
        Assert.Equal(side == FormulaOffscreen.Above, chip.PointsUp);
        Assert.Equal(side == FormulaOffscreen.Above ? "↑ Formula" : "↓ Formula", chip.Text);
        var bounds = chip.TransformToVisual(page.Scroll).TransformBounds(new Rect(chip.RenderSize)); // the chip is over the page, not in it
        if (side == FormulaOffscreen.Above) Assert.Equal(Margin, bounds.Top, 1);
        else Assert.Equal(page.Scroll.ViewportHeight - Margin, bounds.Bottom, 1);
    }

    [Fact]
    public void APartlyVisibleFormula_KeepsItsInspectorAttached() => WpfTestApplication.Run(() =>
    {
        using var page = new Page();
        page.Open();
        var height = page.Formula.RenderSize.Height;

        page.ScrollFormulaTo(-height / 2); // cut by the top edge: the Inspector below it
        AssertAttached(page);
        Assert.True(page.Inspector.Placement.Top > page.Anchor.Bottom);

        page.ScrollFormulaTo(page.Scroll.ViewportHeight - height / 2); // cut by the bottom edge: above it
        AssertAttached(page);
        Assert.True(page.Inspector.Placement.Bottom < page.Anchor.Top);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AFormulaScrolledOutOfView_HidesItsInspectorWithAChip_AndScrollingBackRestoresIt(bool above) =>
        WpfTestApplication.Run(() =>
        {
            using var page = new Page();
            page.Open();
            var inspector = page.Inspector;
            inspector.Field.Text = "x_{31}";
            inspector.Field.CaretIndex = 3;
            var shown = page.Anchor.Top;

            page.ScrollFormulaTo(above ? -page.Formula.RenderSize.Height - 30 : page.Scroll.ViewportHeight + 30);
            AssertHidden(page, above ? FormulaOffscreen.Above : FormulaOffscreen.Below);
            Assert.False(inspector.Chip!.IsWarning);
            Assert.True(inspector.Field.IsKeyboardFocused); // the edit is still the keyboard's
            Assert.Equal("x_{31}", inspector.Field.Text);

            page.ScrollFormulaTo(shown);
            AssertAttached(page);
            Assert.Equal("x_{31}", inspector.Field.Text);
            Assert.Equal(3, inspector.Field.CaretIndex);
            Assert.True(inspector.Field.IsKeyboardFocused);
        });

    [Fact]
    public void AHiddenDraftThatIsNotUnderstood_ShowsAnAmberChip() => WpfTestApplication.Run(() =>
    {
        using var page = new Page();
        page.Open();
        page.Inspector.Field.Text = @"\notacommand{";
        page.ScrollFormulaTo(page.Scroll.ViewportHeight + 30);
        AssertHidden(page, FormulaOffscreen.Below);
        Assert.True(page.Inspector.Chip!.IsWarning);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheChip_ScrollsTheLeastThatShowsFormulaAndInspector_AndReturnsTheCaret(bool above) => WpfTestApplication.Run(() =>
    {
        using var page = new Page();
        page.Open();
        var inspector = page.Inspector;
        inspector.Field.CaretIndex = 2;
        page.ScrollFormulaTo(above ? -200 : page.Scroll.ViewportHeight + 200);
        var start = page.Scroll.VerticalOffset;
        page.Track();

        inspector.Chip!.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
        page.Drain();

        AssertAttached(page);
        var anchor = page.Anchor;
        var placement = inspector.Placement;
        if (above)
        {
            Assert.Equal(Margin, anchor.Top, 1);                    // just enough: the formula at the top
            Assert.True(placement.Top > anchor.Bottom);             // and its Inspector below it
        }
        else
        {
            Assert.Equal(page.Scroll.ViewportHeight - Margin, anchor.Bottom, 1);
            Assert.True(placement.Bottom < anchor.Top);
        }

        // One move, straight to the target: no transient position beyond it.
        var end = page.Scroll.VerticalOffset;
        Assert.All(page.Offsets, offset => Assert.InRange(offset, Math.Min(start, end) - 0.5, Math.Max(start, end) + 0.5));
        Assert.True(inspector.Field.IsKeyboardFocused);
        Assert.Equal(2, inspector.Field.CaretIndex);
    });

    [Fact]
    public void TypingWhileHidden_RevealsTheFormula_AndTypesTheKeyOnce() => WpfTestApplication.Run(() =>
    {
        using var page = new Page();
        page.Open();
        var field = page.Inspector.Field;
        page.ScrollFormulaTo(-150);
        AssertHidden(page, FormulaOffscreen.Above);
        var start = page.Scroll.VerticalOffset;
        page.Track();

        Win32KeyInput.Type(page.Fixture.Window, "7");
        page.Drain();

        Assert.Equal("x_{30}7", field.Text);
        AssertAttached(page);
        Assert.Equal(Margin, page.Anchor.Top, 1);
        var end = page.Scroll.VerticalOffset;
        Assert.All(page.Offsets, offset => Assert.InRange(offset, Math.Min(start, end) - 0.5, Math.Max(start, end) + 0.5));
    });

    [Fact]
    public void EnterWhileHidden_CommitsWithoutMovingThePage() => WpfTestApplication.Run(() =>
    {
        using var page = new Page();
        page.Open();
        page.Inspector.Field.Text = "x_{99}";
        page.ScrollFormulaTo(page.Scroll.ViewportHeight + 40);
        AssertHidden(page, FormulaOffscreen.Below);
        page.Track();

        Win32KeyInput.Press(page.Fixture.Window, 0x0D);
        page.Drain();

        Assert.False(page.Inspector.IsOpen);
        Assert.Contains(page.Editor.FormulaElements, formula => formula.Latex == "x_{99}");
        Assert.Empty(page.Offsets);
        Assert.True(page.Editor.IsKeyboardFocused);
    });

    [Fact]
    public void EscWhileHidden_CancelsWithoutMovingThePage() => WpfTestApplication.Run(() =>
    {
        using var page = new Page();
        page.Open();
        page.Inspector.Field.Text = "x_{99}";
        page.ScrollFormulaTo(-120);
        AssertHidden(page, FormulaOffscreen.Above);
        page.Track();

        Win32KeyInput.Press(page.Fixture.Window, 0x1B);
        page.Drain();

        Assert.False(page.Inspector.IsOpen);
        Assert.Contains(page.Editor.FormulaElements, formula => formula.Latex == "x_{30}");
        Assert.DoesNotContain(page.Editor.FormulaElements, formula => formula.Latex == "x_{99}");
        Assert.Empty(page.Offsets);
        Assert.False(page.Inspector.Chip?.IsShown ?? false);
    });

    [Fact]
    public void AResizedPage_ReconsidersTheHiddenFormula() => WpfTestApplication.Run(() =>
    {
        using var page = new Page();
        page.Open();
        page.ScrollFormulaTo(page.Scroll.ViewportHeight + 20);
        AssertHidden(page, FormulaOffscreen.Below);

        page.Fixture.Window.Height += 200; // the formula is inside the taller page now
        page.Drain();
        AssertAttached(page);

        page.Fixture.Window.Height -= 260;
        page.Drain();
        Assert.NotEqual(FormulaOffscreen.Above, page.Inspector.Offscreen);
        if (page.Inspector.Offscreen == FormulaOffscreen.None) AssertAttached(page);
        else AssertHidden(page, FormulaOffscreen.Below);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheWheelOverTheInspectorOrItsChip_ScrollsTheNotesPage(bool overChip) => WpfTestApplication.Run(() =>
    {
        using var page = new Page();
        page.Open();
        if (overChip)
        {
            page.ScrollFormulaTo(-100);
            AssertHidden(page, FormulaOffscreen.Above);
        }

        var start = page.Scroll.VerticalOffset;
        UIElement target = overChip ? page.Inspector.Chip! : page.Inspector.Field;
        var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120) { RoutedEvent = UIElement.PreviewMouseWheelEvent };
        target.RaiseEvent(wheel);
        Assert.True(wheel.Handled);

        // The page scrolls (smoothly, over a few frames).
        var clock = Stopwatch.StartNew();
        while (page.Scroll.VerticalOffset <= start && clock.ElapsedMilliseconds < 2000) page.Drain();
        Assert.True(page.Scroll.VerticalOffset > start, "the wheel over the Inspector moved the page");
        Assert.True(page.Inspector.IsOpen);
    });
}
