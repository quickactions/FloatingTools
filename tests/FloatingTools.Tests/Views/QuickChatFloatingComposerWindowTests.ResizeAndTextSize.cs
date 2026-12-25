using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using FloatingTools.App.Models;
using FloatingTools.App.Notes;
using FloatingTools.App.Services;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;

namespace FloatingTools.Tests.Views;

/// <summary>
/// Resizing seen from Windows' side (which rectangles the window really takes, in device pixels), and the
/// draft's text size: a pinch, ordinary scrolling, and the two separate resets.
/// </summary>
public sealed partial class QuickChatFloatingComposerWindowTests
{
    private const int WmWindowPosChanged = 0x0047;
    private const int WmSizing = 0x0214;
    private const int WmEnterSizeMove = 0x0231;
    private const int WmExitSizeMove = 0x0232;

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr window, out PixelRect bounds);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, ref PixelRect bounds);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

    private static void InLanguage(bool hebrew, Action test)
    {
        NotesTextSource.Instance.Language = hebrew ? ApplicationDisplayLanguage.Hebrew : ApplicationDisplayLanguage.English;
        try { test(); }
        finally { NotesTextSource.Instance.Language = ApplicationDisplayLanguage.English; }
    }

    /// <summary>Every different rectangle the native window takes, in order.</summary>
    private static List<PixelRect> Watch(Window window, out IntPtr handle, out double scale)
    {
        var source = (HwndSource)PresentationSource.FromVisual(window)!;
        var native = source.Handle;
        handle = native;
        scale = source.CompositionTarget!.TransformToDevice.M11;
        var taken = new List<PixelRect>();
        source.AddHook((IntPtr _, int message, IntPtr _, IntPtr _, ref bool _) =>
        {
            if (message == WmWindowPosChanged && GetWindowRect(native, out var bounds) && (taken.Count == 0 || taken[^1] != bounds)) taken.Add(bounds);
            return IntPtr.Zero;
        });
        return taken;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EachStepOfTheGrip_IsOneNativeChange_AndTheOppositeCornerNeverMoves_GrowingAndShrinking(bool hebrew) =>
        WpfTestApplication.RunInTheme("Dark", () => InLanguage(hebrew, () =>
        {
            var (viewModel, _) = Create();
            var window = ShowWithArea(Detach(viewModel, Lines(6)), FarArea);
            try
            {
                window.Left = FarArea.Left + 500;
                Drain();
                var taken = Watch(window, out var handle, out var scale);
                GetWindowRect(handle, out var start);
                var sign = hebrew ? -1 : 1;
                window.BeginGripDrag(new Point(0, 0));
                // Out, then back in past where it started.
                foreach (var step in Enumerable.Range(1, 12).Concat(Enumerable.Range(-6, 18).Reverse()))
                {
                    taken.Clear();
                    window.UpdateGripDrag(new Point(sign * step * 4 / scale, step * 2 / scale));
                    Drain();
                    Assert.True(taken.Count <= 1, $"step {step} took {taken.Count} rectangles: {string.Join(" ", taken)}");
                    GetWindowRect(handle, out var now);
                    Assert.Equal(start.Top, now.Top);
                    Assert.Equal(hebrew ? start.Right : start.Left, hebrew ? now.Right : now.Left);
                    Assert.Equal(start.Width + step * 4, now.Width);
                    Assert.Equal(start.Height + step * 2, now.Height);
                }

                window.EndGripDrag();
            }
            finally
            {
                window.CloseForReal();
            }
        }));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheGrip_StopsAtTheUsableArea_WithoutMovingTheOppositeCorner(bool hebrew) =>
        WpfTestApplication.RunInTheme("Light", () => InLanguage(hebrew, () =>
        {
            var (viewModel, _) = Create();
            var window = ShowWithArea(Detach(viewModel, "x"), FarArea);
            try
            {
                window.Left = FarArea.Left + 500;
                Drain();
                var taken = Watch(window, out var handle, out _);
                GetWindowRect(handle, out var start);
                window.BeginGripDrag(new Point(0, 0));
                window.UpdateGripDrag(new Point(hebrew ? -5_000 : 5_000, 5_000));
                window.EndGripDrag();
                Drain();
                Assert.Single(taken);
                Assert.Equal(start.Top, taken[0].Top);
                Assert.Equal(hebrew ? start.Right : start.Left, hebrew ? taken[0].Right : taken[0].Left);
                Near(FarArea.Bottom, window.Top + window.ActualHeight);
                Near(hebrew ? FarArea.Left : FarArea.Right, hebrew ? window.Left : window.Left + window.ActualWidth);
            }
            finally
            {
                window.CloseForReal();
            }
        }));

    [Theory]
    [InlineData(false, "left")]
    [InlineData(false, "right")]
    [InlineData(false, "bottom")]
    [InlineData(true, "left")]
    [InlineData(true, "right")]
    [InlineData(true, "bottom")]
    public void AnEdgeDraggedPastTheUsableArea_StopsThere_AndIsNeverPulledBackInsideTheLoop(bool hebrew, string edge) =>
        WpfTestApplication.RunInTheme("Dark", () => InLanguage(hebrew, () =>
        {
            var (viewModel, _) = Create();
            var composer = Detach(viewModel, "x");
            var window = ShowWithArea(composer, FarArea);
            try
            {
                window.Left = FarArea.Left + 400;
                window.Top = FarArea.Top + 300;
                Drain();
                var taken = Watch(window, out var handle, out var scale);
                GetWindowRect(handle, out var start);
                SendMessage(handle, WmEnterSizeMove, IntPtr.Zero, IntPtr.Zero);
                var last = start;
                // What Windows does for a mouse move: propose a rectangle (WM_SIZING), then apply the answer.
                // (Inward only as far as Windows itself would propose: never under the minimum width.)
                foreach (var distance in new[] { 100, 300, 700, 1_100, 200, -15 })
                {
                    var wanted = edge switch
                    {
                        "left" => start with { Left = start.Left - distance },
                        "right" => start with { Right = start.Right + distance },
                        _ => start with { Bottom = start.Bottom + distance }
                    };
                    var side = edge switch { "left" => 1, "right" => 2, _ => 6 };
                    taken.Clear();
                    SendMessage(handle, WmSizing, new IntPtr(side), ref wanted);
                    SetWindowPos(handle, IntPtr.Zero, wanted.Left, wanted.Top, wanted.Width, wanted.Height, 0x0014);
                    Drain();
                    Assert.True(taken.Count <= 1, $"{edge} {distance}: {string.Join(" ", taken)}");
                    GetWindowRect(handle, out last);
                    if (edge != "left") Assert.Equal(start.Left, last.Left);
                    if (edge != "right") Assert.Equal(start.Right, last.Right);
                    if (edge != "bottom") Assert.Equal(start.Bottom, last.Bottom);
                    Assert.Equal(start.Top, last.Top);
                    Assert.True(last.Left >= FarArea.Left * scale - 1 && last.Right <= FarArea.Right * scale + 1 && last.Bottom <= FarArea.Bottom * scale + 1, $"{last}");
                }

                // An edit before the button is released waits: growth never joins the drag.
                var dragged = window.ActualHeight;
                composer.ActiveDraft!.Text = Lines(40);
                Drain();
                Near(dragged, window.ActualHeight);
                SendMessage(handle, WmExitSizeMove, IntPtr.Zero, IntPtr.Zero);
                Drain();
                Near(QuickChatFloatingComposerWindow.AutoGrowLimit, window.ActualHeight);     // once, afterwards
            }
            finally
            {
                window.CloseForReal();
            }
        }));

    // ---------------------------------------------------------------- text size

    private static bool Wheel(UIElement target, int delta)
    {
        var args = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta) { RoutedEvent = UIElement.PreviewMouseWheelEvent, Source = target };
        target.RaiseEvent(args);
        if (args.Handled) return true;
        // As the input system does: the bubbling event follows when the tunnelling one was not used.
        target.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta) { RoutedEvent = UIElement.MouseWheelEvent, Source = target });
        return false;
    }

    private static MenuItem Item(QuickChatFloatingComposerWindow window, string header) =>
        ((ContextMenu)window.Resources["FloatingComposerMenu"]).Items.OfType<MenuItem>().Single(item => (string)item.Header == header);

    private static void Click(MenuItem item)
    {
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));
        Drain();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void APinch_ChangesOnlyTheDraftsText_AndTheWindowFollowsIt(bool hebrew) =>
        WpfTestApplication.RunInTheme("Dark", () => InLanguage(hebrew, () =>
        {
            var (viewModel, _) = Create();
            var composer = Detach(viewModel, "one line");
            // A first open, which nobody has placed or sized.
            var window = new QuickChatFloatingComposerWindow(composer, null) { KeepOnScreen = false, UsableAreaOverride = FarArea, ShowActivated = false };
            try
            {
                window.Left = FarArea.Left + 20;
                window.Top = FarArea.Top + 20;
                window.Show();
                Drain();
                var text = (TextBox)window.FindName("DraftTextBox");
                var send = (Button)window.FindName("SendButton");
                var title = (TextBlock)window.FindName("HeaderText");
                var normal = text.FontSize;
                var (sendSize, titleSize, height, defaultHeight) = (send.RenderSize, title.FontSize, window.ActualHeight, window.DefaultSize.Height);
                var scroller = Descendants<ScrollViewer>(text).First();

                window.ModifierKeysProvider = () => ModifierKeys.Control;
                for (var step = 0; step < 7; step++) Assert.True(Wheel(scroller, 120));
                Drain();
                Assert.Equal(normal + 7, text.FontSize);
                Assert.Equal(sendSize, send.RenderSize);
                Assert.Equal(titleSize, title.FontSize);
                Assert.True(window.ActualHeight > height + 5, $"{window.ActualHeight} from {height}");
                Near(window.DefaultSize.Height, window.ActualHeight);                 // still exactly one line
                Assert.True(text.ExtentHeight <= text.ViewportHeight + 1, "the line fits");
                Near(QuickChatFloatingComposerWindow.DefaultWidth, window.ActualWidth);
                Assert.False(window.GeometryChosen);                                  // not a size the user chose

                // Small steps of a precision touchpad add up; back to the normal size the window is as it was.
                for (var step = 0; step < 28; step++) Assert.True(Wheel(scroller, -30));
                Drain();
                Assert.Equal(normal, text.FontSize);
                Near(height, window.ActualHeight);
                Near(defaultHeight, window.DefaultSize.Height);

                // Limits, in one long pinch each way.
                Wheel(scroller, 120 * 100);
                Assert.Equal(QuickChatFloatingComposerWindow.MaximumTextSize, text.FontSize);
                Wheel(scroller, -120 * 100);
                Assert.Equal(QuickChatFloatingComposerWindow.MinimumTextSize, text.FontSize);
                Assert.Equal("one line", composer.ActiveDraft!.Text);
            }
            finally
            {
                window.CloseForReal();
            }
        }));

    [Fact]
    public void TwoFingerScrolling_StillScrollsTheDraft_AndNeverChangesTheTextSize() => WpfTestApplication.RunInTheme("Light", () =>
    {
        var (viewModel, _) = Create();
        var window = ShowWithArea(Detach(viewModel, Lines(80)), FarArea);
        try
        {
            var text = (TextBox)window.FindName("DraftTextBox");
            var scroller = Descendants<ScrollViewer>(text).First();
            var normal = text.FontSize;
            text.ScrollToHome();
            Drain();
            foreach (var modifiers in new[] { ModifierKeys.None, ModifierKeys.Shift, ModifierKeys.Control | ModifierKeys.Shift })
            {
                window.ModifierKeysProvider = () => modifiers;
                var before = scroller.VerticalOffset;
                Assert.False(Wheel(scroller, -120));
                Drain();
                Assert.True(scroller.VerticalOffset > before, $"{modifiers}: {scroller.VerticalOffset} from {before}");
                Assert.Equal(normal, text.FontSize);
            }

            // A pinch does not scroll.
            window.ModifierKeysProvider = () => ModifierKeys.Control;
            text.ScrollToHome();
            Drain();
            Assert.True(Wheel(scroller, -120));
            Drain();
            Assert.Equal(0, scroller.VerticalOffset);
        }
        finally
        {
            window.CloseForReal();
        }
    });

    [Fact]
    public void ALargerText_GrowsTheWindowUpToTheLimit_KeepsTheSizeTheUserChose_AndWaitsWhileItIsResized() => WpfTestApplication.RunInTheme("Dark", () =>
    {
        var (viewModel, _) = Create();
        var composer = Detach(viewModel, Lines(12));
        var window = ShowWithArea(composer, FarArea);
        try
        {
            var grip = (FrameworkElement)window.FindName("ResizeGrip");
            var text = (TextBox)window.FindName("DraftTextBox");
            var normal = text.FontSize;

            // Taller than the text needs, by hand: a larger text that still fits changes nothing.
            Drag(grip, 60, 520 - window.ActualHeight);
            Drain();
            Near(520, window.ActualHeight);
            window.SetTextSize(normal + 4);
            Drain();
            Near(520, window.ActualHeight);
            Near(520, window.Bounds.Height);
            Near(QuickChatFloatingComposerWindow.DefaultWidth + 60, window.ActualWidth);

            // Small by hand: the larger text grows it, up to the automatic limit, and back; the chosen size stays.
            window.SetTextSize(normal);
            Drag(grip, 0, 200 - window.ActualHeight);
            Drain();
            Near(200, window.ActualHeight);
            window.SetTextSize(normal + 12);
            Drain();
            Near(QuickChatFloatingComposerWindow.AutoGrowLimit, window.ActualHeight);
            Near(200, window.Bounds.Height);

            // During a drag a pinch does nothing at all.
            window.BeginGripDrag(new Point(0, 0));
            window.UpdateGripDrag(new Point(0, -40));
            var during = window.ActualHeight;
            window.ModifierKeysProvider = () => ModifierKeys.Control;
            Assert.True(Wheel(text, 120));
            Drain();
            Assert.Equal(normal + 12, text.FontSize);
            Near(during, window.ActualHeight);
            window.EndGripDrag();
        }
        finally
        {
            window.CloseForReal();
        }
    });

    [Theory]
    [InlineData(false, "Reset size", "Reset text size")]
    [InlineData(true, "איפוס גודל", "איפוס גודל טקסט")]
    public void CtrlZeroResetsTheWindow_AndTheMenuItemResetsTheText_EachLeavingTheOtherAlone(bool hebrew, string resetSize, string resetText) =>
        WpfTestApplication.RunInTheme("Light", () => InLanguage(hebrew, () =>
        {
            var (viewModel, _) = Create();
            var composer = Detach(viewModel, "one line");
            var window = ShowWithArea(composer, FarArea);
            try
            {
                var grip = (FrameworkElement)window.FindName("ResizeGrip");
                var text = (TextBox)window.FindName("DraftTextBox");
                var normal = text.FontSize;
                var normalDefault = window.DefaultSize.Height;
                Drag(grip, 100, 120);
                window.SetTextSize(normal + 5);
                Drain();

                // Ctrl+0: the compact size, one whole line of the text as it is now.
                Assert.True(window.HandleShortcut(Key.D0, ModifierKeys.Control));
                Drain();
                Assert.Equal(normal + 5, text.FontSize);
                Near(QuickChatFloatingComposerWindow.DefaultWidth, window.ActualWidth);
                Near(window.DefaultSize.Height, window.ActualHeight);
                Assert.True(text.ExtentHeight <= text.ViewportHeight + 1, "one line fits");

                // Reset text size: the size the user gave the window stays.
                Drag(grip, 100, 120);
                Drain();
                var (width, height) = (window.ActualWidth, window.ActualHeight);
                Click(Item(window, resetText));
                Assert.Equal(normal, text.FontSize);
                Near(width, window.ActualWidth);
                Near(height, window.ActualHeight);
                Near(normalDefault, window.DefaultSize.Height);

                // The menu's own Reset size is still the window's.
                window.SetTextSize(normal + 3);
                Click(Item(window, resetSize));
                Assert.Equal(normal + 3, text.FontSize);
                Near(QuickChatFloatingComposerWindow.DefaultWidth, window.ActualWidth);
            }
            finally
            {
                window.CloseForReal();
            }
        }));

    [Fact]
    public void TheTextSize_IsKeptForTheSession_AcrossReturnAndTheNextDetach() => WpfTestApplication.Run(() =>
    {
        var (viewModel, _) = Create();
        using var presenter = OffScreenPresenter(viewModel);
        var composer = Detach(viewModel, "one");
        var window = Assert.IsType<QuickChatFloatingComposerWindow>(presenter.Window);
        Drain();
        window.SetTextSize(20);
        Drain();
        composer.ToggleCollapsedCommand.Execute(null);
        Drain();
        window.SetTextSize(12);                                       // folded: there is no text to size
        composer.ToggleCollapsedCommand.Execute(null);
        Drain();
        Assert.Equal(20, window.TextSize);

        Wait(composer.ReturnCommand.ExecuteAsync(null));
        Detach(viewModel, "two");
        var again = Assert.IsType<QuickChatFloatingComposerWindow>(presenter.Window);
        Drain();
        Assert.Equal(20, again.TextSize);
        Near(again.DefaultSize.Height, again.ActualHeight);           // opened at one line of that size
        var text = (TextBox)again.FindName("DraftTextBox");
        Assert.True(text.ExtentHeight <= text.ViewportHeight + 1);
    });
}
