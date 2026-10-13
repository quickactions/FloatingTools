using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Models;

namespace FloatingTools.Tests.Controls.NoteRichText;

/// <summary>
/// The source field's sideways scrolling: a thin bar that appears only when the source
/// overflows, its thumb, and WM_MOUSEHWHEEL (tilt wheels and precision-touchpad horizontal
/// scrolling, which WPF itself ignores) over the field. Directions are checked on screen, in
/// both a left-to-right and a right-to-left field, never assumed from offsets.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class FormulaInspectorSourceScrollTests
{
    private const string LongLatex = @"\frac{1234567890123}{4567890123456789}\frac{1234567890123}{4567890123456789}";
    private static readonly string LongHebrew = string.Concat(Enumerable.Repeat("איקסבריבוע", 6));

    private static (RichEditorHost Host, FormulaInspector Inspector) Open(bool rtl, bool longSource = true)
    {
        var host = rtl
            ? new RichEditorHost("a $x^{2}$ b", [new InlineMathInput("x^{2}", longSource ? LongHebrew : "איקסבריבוע")], width: 600)
            : new RichEditorHost(longSource ? "a $" + LongLatex + "$ b" : "a $x^{2}$ b", width: 600);
        host.Editor.OpenFormulaInspector(host.Formulas[0]);
        host.Drain();
        return (host, host.Editor.FormulaInspector);
    }

    private static ScrollViewer Line(FormulaInspector inspector) => inspector.SourceLine!;
    private static ScrollBar Bar(FormulaInspector inspector) => inspector.SourceScrollBar!;
    private static Thumb Thumb(FormulaInspector inspector) => ((Track)Bar(inspector).Template.FindName("PART_Track", Bar(inspector))).Thumb;

    private static double ScreenX(UIElement element) => element.PointToScreen(new Point()).X;

    private static double CharacterScreenX(TextBox field, int index) =>
        field.PointToScreen(field.GetRectFromCharacterIndex(index).TopLeft).X;

    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

    /// <summary>WM_MOUSEHWHEEL as Windows delivers it: delta in the high word, screen point in lParam.</summary>
    private static void HorizontalWheel(Window window, UIElement over, int delta)
    {
        var point = over.PointToScreen(new Point(over.RenderSize.Width / 2, over.RenderSize.Height / 2));
        var lParam = ((int)Math.Round(point.Y) << 16) | ((int)Math.Round(point.X) & 0xFFFF);
        SendMessage(new WindowInteropHelper(window).Handle, 0x020E, (IntPtr)(delta << 16), (IntPtr)lParam);
        Pump(window);
    }

    private static void Pump(Window window)
    {
        System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () => { });
        window.UpdateLayout();
    }

    private static void DragThumb(Thumb thumb, double dx)
    {
        thumb.RaiseEvent(new DragStartedEventArgs(0, 0));
        thumb.RaiseEvent(new DragDeltaEventArgs(dx, 0));
        thumb.RaiseEvent(new DragCompletedEventArgs(dx, 0, false));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AShortSource_ShowsNoScrollbar(bool rtl) => WpfTestApplication.Run(() =>
    {
        var (host, inspector) = Open(rtl, longSource: false);
        using var _ = host;
        Assert.Equal(0, Line(inspector).ScrollableWidth);
        Assert.NotEqual(Visibility.Visible, Bar(inspector).Visibility);
        Assert.Equal(168, inspector.ActualWidth);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALongSource_ShowsTheThinBar_WithoutAnyTallerOrWiderInspector(bool rtl) => WpfTestApplication.Run(() =>
    {
        var (shortHost, shortInspector) = Open(rtl, longSource: false);
        var compactHeight = shortInspector.ActualHeight;
        shortHost.Dispose();

        var (host, inspector) = Open(rtl);
        using var _ = host;
        var bar = Bar(inspector);
        Assert.Equal(Visibility.Visible, bar.Visibility);
        Assert.Equal(4, bar.ActualHeight);
        Assert.True(Thumb(inspector).ActualWidth < bar.ActualWidth, "the thumb shows how much is visible");
        Assert.Equal(compactHeight, inspector.ActualHeight, 1);   // the bar has its own reserved row
        Assert.Equal(232, inspector.ActualWidth);                 // the last step; scrolling never widens it
        Assert.False(bar.Focusable);
        Assert.Null(bar.Template.FindName("PART_LineLeftButton", bar)); // no arrow buttons
    });

    [Fact]
    public void EditingTheSourceShorter_HidesTheBarAgain() => WpfTestApplication.Run(() =>
    {
        var (host, inspector) = Open(rtl: false);
        using var _ = host;
        Assert.Equal(Visibility.Visible, Bar(inspector).Visibility);
        inspector.Field.Text = "x";
        host.Drain();
        Assert.Equal(0, Line(inspector).ScrollableWidth);
        Assert.NotEqual(Visibility.Visible, Bar(inspector).Visibility);
        Assert.Equal(232, inspector.ActualWidth); // the width of this edit stays
    });

    [Fact]
    public void DraggingTheThumb_ScrollsTheSource_AndNeverClosesOrCommits() => WpfTestApplication.Run(() =>
    {
        var (host, inspector) = Open(rtl: false);
        using var _ = host;
        var saved = host.Block.Text;
        Win32KeyInput.Press(host.Window, Win32KeyInput.Home);
        host.Drain();
        Assert.Equal(0, Line(inspector).HorizontalOffset);
        var thumb = Thumb(inspector);

        // The press reaches the window first (click-away handling) and must leave the edit alone.
        thumb.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseDownEvent });
        DragThumb(thumb, 40);
        host.Drain();

        Assert.True(Line(inspector).HorizontalOffset > 0);
        Assert.Equal(Line(inspector).HorizontalOffset, Bar(inspector).Value, 1);
        Assert.True(inspector.IsOpen);
        Assert.Equal(LongLatex, inspector.Field.Text);
        Assert.Equal(saved, host.Block.Text);
        Assert.True(inspector.Field.IsKeyboardFocused);
        Assert.Equal(232, inspector.ActualWidth);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HomeAndEnd_MoveTheBarWithTheCaret(bool rtl) => WpfTestApplication.Run(() =>
    {
        var (host, inspector) = Open(rtl);
        using var _ = host;
        var line = Line(inspector);
        Assert.InRange(line.HorizontalOffset - line.ScrollableWidth, -1, 1); // opened at the end (the caret may sit a fraction past it)

        Win32KeyInput.Press(host.Window, Win32KeyInput.Home);
        host.Drain();
        Assert.Equal(0, line.HorizontalOffset, 1);
        Assert.Equal(Bar(inspector).Minimum, Bar(inspector).Value, 1);

        Win32KeyInput.Press(host.Window, Win32KeyInput.End);
        host.Drain();
        Assert.InRange(line.HorizontalOffset - line.ScrollableWidth, -1, 1);
        Assert.InRange(Bar(inspector).Value - Bar(inspector).Maximum, -1, 1);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ArrowKeys_ScrollTheLineWhenTheCaretLeavesIt(bool rtl) => WpfTestApplication.Run(() =>
    {
        var (host, inspector) = Open(rtl);
        using var _ = host;
        var field = inspector.Field;
        Win32KeyInput.Press(host.Window, Win32KeyInput.Home);
        host.Drain();
        Assert.Equal(0, Line(inspector).HorizontalOffset, 1);

        // Forward through the text: Right in a left-to-right line, Left in a right-to-left one.
        for (var i = 0; i < 40; i++) Win32KeyInput.Press(host.Window, rtl ? Win32KeyInput.Left : Win32KeyInput.Right);
        host.Drain();

        Assert.Equal(40, field.CaretIndex);
        Assert.True(Line(inspector).HorizontalOffset > 0, "the line followed its caret");
        var caret = field.GetRectFromCharacterIndex(field.CaretIndex);
        Assert.InRange(caret.X, 0, field.ActualWidth);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheHorizontalWheel_ScrollsTheSourceOnScreen_TextAndThumbMovingLikeThePage(bool rtl) => WpfTestApplication.Run(() =>
    {
        var (host, inspector) = Open(rtl);
        using var _ = host;
        var field = inspector.Field;
        // Start where there is room to go RIGHT on screen: the left end of a left-to-right line,
        // the right end (its start) of a right-to-left one.
        Win32KeyInput.Press(host.Window, rtl ? Win32KeyInput.Home : Win32KeyInput.Home);
        host.Drain();
        if (rtl)
        {
            // A right-to-left line at its start shows its right end: the room is to the LEFT.
            Win32KeyInput.Press(host.Window, Win32KeyInput.End);
            host.Drain();
        }

        var probe = rtl ? field.Text.Length / 2 : 5;
        var text = CharacterScreenX(field, probe);
        var thumb = ScreenX(Thumb(inspector));

        HorizontalWheel(host.Window, field, 120); // "scroll right"

        Assert.True(CharacterScreenX(field, probe) < text - 10, "the text moves left as the view moves right");
        Assert.True(ScreenX(Thumb(inspector)) > thumb, "the thumb moves right with the view");
        var right = Line(inspector).HorizontalOffset;

        HorizontalWheel(host.Window, field, -120); // and back
        Assert.Equal(text, CharacterScreenX(field, probe), 1);
        Assert.NotEqual(right, Line(inspector).HorizontalOffset);
        Assert.True(inspector.IsOpen);
        Assert.Equal(232, inspector.ActualWidth);
    });

    [Fact]
    public void TheHorizontalWheel_OnlyActsOverTheSourceField_AndOnlyWhenItOverflows() => WpfTestApplication.Run(() =>
    {
        var (host, inspector) = Open(rtl: false);
        using var _ = host;
        Win32KeyInput.Press(host.Window, Win32KeyInput.Home);
        host.Drain();

        HorizontalWheel(host.Window, inspector.ConvertButton, 120); // over the Inspector, not its field
        Assert.Equal(0, Line(inspector).HorizontalOffset);

        // The vertical wheel over the field never scrolls it sideways (it goes to the page).
        var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120) { RoutedEvent = UIElement.PreviewMouseWheelEvent };
        inspector.Field.RaiseEvent(wheel);
        host.Drain();
        Assert.Equal(0, Line(inspector).HorizontalOffset);

        inspector.Field.Text = "x";
        host.Drain();
        Assert.False(inspector.ScrollSourceSideways(120)); // nothing to scroll: left to the window
    });

    [Fact]
    public void SeveralNotchesBeforeLayout_AllCount() => WpfTestApplication.Run(() =>
    {
        var (host, inspector) = Open(rtl: false);
        using var _ = host;
        Win32KeyInput.Press(host.Window, Win32KeyInput.Home);
        host.Drain();
        inspector.ScrollSourceSideways(60);
        inspector.ScrollSourceSideways(60); // a touchpad sends many small deltas in one frame
        host.Drain();
        var twoHalves = Line(inspector).HorizontalOffset;

        Win32KeyInput.Press(host.Window, Win32KeyInput.Home);
        host.Drain();
        inspector.ScrollSourceSideways(120);
        host.Drain();
        Assert.Equal(Line(inspector).HorizontalOffset, twoHalves, 1);
    });

    [Fact]
    public void InTheNotesPage_TheBarAndHorizontalWheelNeverMoveThePage_TheVerticalWheelStillDoes() => WpfTestApplication.Run(() =>
    {
        var text = string.Join("\n", Enumerable.Range(0, 40).Select(i => $"Line {i} with $x_{{{i}}}$ and words end."))
            + "\nlong $" + LongLatex + "$ here\n" + string.Join("\n", Enumerable.Range(0, 30).Select(i => $"More {i}."));
        using var fixture = new NotesRichEditorViewTests.Fixture([new TextNoteBlock { Text = text }], true, 360);
        var editor = fixture.Editor(fixture.First);
        var formula = editor.FormulaElements.Single(item => item.Latex == LongLatex);
        var scroll = fixture.Scroll;
        scroll.ScrollToVerticalOffset(scroll.VerticalOffset + formula.TranslatePoint(new Point(), scroll).Y - 60);
        fixture.Drain();
        fixture.FocusEditor(editor);
        editor.OpenFormulaInspector(formula);
        fixture.Drain();
        var inspector = editor.FormulaInspector;
        Assert.Equal(Visibility.Visible, Bar(inspector).Visibility);
        var page = scroll.VerticalOffset;
        var moved = new List<double>();
        scroll.ScrollChanged += (_, e) => { if (e.VerticalChange != 0) moved.Add(scroll.VerticalOffset); };

        HorizontalWheel(fixture.Window, inspector.Field, -120);
        DragThumb(Thumb(inspector), -30);
        fixture.Drain();
        Assert.Empty(moved);
        Assert.Equal(page, scroll.VerticalOffset);
        Assert.True(inspector.IsOpen);

        // The vertical wheel over the bar itself goes to the page.
        var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120) { RoutedEvent = UIElement.PreviewMouseWheelEvent };
        Bar(inspector).RaiseEvent(wheel);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (scroll.VerticalOffset <= page && clock.ElapsedMilliseconds < 2000) fixture.Drain();
        Assert.True(scroll.VerticalOffset > page);
    });
}
