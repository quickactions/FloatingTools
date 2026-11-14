using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using FloatingTools.App.Notes.PdfReader;
using FloatingTools.Tests.Services.Pdf.Reader;
using static FloatingTools.Tests.Views.PdfReader.PdfReaderHarness;

namespace FloatingTools.Tests.Views.PdfReader;

/// <summary>N12: fit width, 100 %, the +/− steps, Ctrl+wheel (and pinch, which Windows sends as Ctrl+wheel), limits, anchoring, resizing.</summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NotesPdfReaderZoomTests
{
    private static double FitWidth(PdfReaderHarness h) => (h.Scroller.ViewportWidth - 2 * PdfReaderLayout.SideMargin) / (612 * PdfReaderLayout.DipsPerPoint);

    [Fact]
    public void ADocumentOpensAtFitWidth() => WpfTestApplication.Run(() =>
    {
        using var h = new PdfReaderHarness(PdfFixtures.NumberedPages(3), width: 520);
        var reader = h.Open();
        Assert.True(reader.IsFitWidth);
        Assert.Equal(FitWidth(h), reader.Zoom, 3);
        Assert.Equal("Fit", h.ReaderView.ReaderZoomText.Text);
        var page = h.Pages.Layout!.PageRect(0);
        Assert.Equal(h.Scroller.ViewportWidth - 2 * PdfReaderLayout.SideMargin, page.Width, 1);
    });

    [Fact]
    public void FitWidth_FollowsThePanelWidth_AManualZoomDoesNot() => WpfTestApplication.Run(() =>
    {
        using var h = new PdfReaderHarness(PdfFixtures.NumberedPages(3), width: 520);
        var reader = h.Open();
        h.Window.Width = 860;
        h.WaitUntil(() => Math.Abs(reader.Zoom - FitWidth(h)) < 0.001, describe: () => $"{reader.Zoom} vs {FitWidth(h)}");
        Assert.True(reader.IsFitWidth);

        h.Click(h.ReaderView.ReaderZoomInButton);
        h.Drain();
        var chosen = reader.Zoom;
        Assert.False(reader.IsFitWidth);
        h.Window.Width = 440;
        h.Drain();
        Assert.Equal(chosen, reader.Zoom);
        Assert.False(reader.IsFitWidth);
        Assert.True(h.Scroller.ScrollableWidth > 0, "a page wider than the reader scrolls sideways");
    });

    [Fact]
    public void ThePlusAndMinusButtons_StepThroughStableZooms_WithinTheLimits() => WpfTestApplication.Run(() =>
    {
        using var h = new PdfReaderHarness(PdfFixtures.NumberedPages(2));
        var reader = h.Open();
        reader.ActualSize();
        Assert.Equal(1, reader.Zoom);
        Assert.Equal("100%", h.ReaderView.ReaderZoomText.Text);
        h.Click(h.ReaderView.ReaderZoomInButton);
        Assert.Equal(1.1, reader.Zoom, 3);
        h.Click(h.ReaderView.ReaderZoomOutButton);
        h.Click(h.ReaderView.ReaderZoomOutButton);
        Assert.Equal(0.9, reader.Zoom, 3);

        for (var step = 0; step < 30; step++) reader.ZoomIn();
        h.Drain();
        Assert.Equal(PdfReaderZoom.Max, reader.Zoom);
        Assert.False(h.ReaderView.ReaderZoomInButton.IsEnabled);
        for (var step = 0; step < 30; step++) reader.ZoomOut();
        h.Drain();
        Assert.Equal(PdfReaderZoom.Min, reader.Zoom);
        Assert.False(h.ReaderView.ReaderZoomOutButton.IsEnabled);
    });

    [Fact]
    public void FromFitWidth_ThePlusStep_GoesToTheNextStableStep() =>
        Assert.Equal(1.25, PdfReaderZoom.StepIn(1.13)); // not 1.23 or some other fraction

    [Fact]
    public void CtrlWheel_Zooms_AndDoesNotScroll_PlainWheelScrolls() => WpfTestApplication.Run(() =>
    {
        using var h = new PdfReaderHarness(PdfFixtures.NumberedPages(10));
        var reader = h.Open();
        reader.ActualSize();
        h.Drain();
        h.ScrollToPage(2);

        h.Wheel(+120, modifiers: ModifierKeys.Control); // a notch, or one pinch step
        Assert.Equal(1.1, reader.Zoom, 3);
        h.Wheel(-120, modifiers: ModifierKeys.Control);
        Assert.Equal(1.0, reader.Zoom, 3);
        h.Wheel(-240, modifiers: ModifierKeys.Control); // two notches at once
        Assert.Equal(0.8, reader.Zoom, 3);

        var before = h.Scroller.VerticalOffset;
        h.Wheel(-120);
        h.WaitUntil(() => h.Scroller.VerticalOffset > before + 10);
        Assert.Equal(0.8, reader.Zoom, 3);
    });

    [Theory]
    [InlineData(40, 60)]
    [InlineData(200, 300)]
    [InlineData(380, 500)]
    public void ZoomingAtThePointer_KeepsTheContentUnderIt(double x, double y) => WpfTestApplication.Run(() =>
    {
        using var h = new PdfReaderHarness(PdfFixtures.NumberedPages(10), width: 440, height: 640);
        var reader = h.Open();
        reader.ActualSize();
        h.Drain();
        h.ScrollToPage(3, 0.3);
        var pointer = new Point(Math.Min(x, h.Scroller.ViewportWidth - 1), Math.Min(y, h.Scroller.ViewportHeight - 1));
        Point Column() => new(h.Scroller.HorizontalOffset + pointer.X, h.Scroller.VerticalOffset + pointer.Y);
        var (page, fraction) = h.Pages.Layout!.ToPage(Column());

        for (var round = 0; round < 3; round++)
        {
            h.Wheel(+120, pointer, ModifierKeys.Control);
            h.Wheel(+120, pointer, ModifierKeys.Control);
            h.Wheel(-120, pointer, ModifierKeys.Control);
            var now = h.Pages.Layout!.ToColumn(page, fraction);
            Assert.True(Math.Abs(now.Y - Column().Y) < 1.5, $"round {round}: content moved {now.Y - Column().Y:0.##} DIP vertically");
            if (h.Scroller.ScrollableWidth > 0 && h.Scroller.HorizontalOffset > 0 && h.Scroller.HorizontalOffset < h.Scroller.ScrollableWidth)
                Assert.True(Math.Abs(now.X - Column().X) < 1.5, $"round {round}: content moved {now.X - Column().X:0.##} DIP sideways");
        }

        Assert.NotEqual(0, h.Scroller.VerticalOffset); // never back to the top
    });

    [Fact]
    public void TheZoomKeys_ZoomThePdf_OnlyWhileTheReaderHasTheKeyboard() => WpfTestApplication.Run(() =>
    {
        using var h = new PdfReaderHarness(PdfFixtures.NumberedPages(3));
        var reader = h.Open();
        reader.ActualSize();
        Assert.True(h.Key(Key.OemPlus, ModifierKeys.Control));
        Assert.Equal(1.1, reader.Zoom, 3);
        Assert.True(h.Key(Key.Subtract, ModifierKeys.Control));
        Assert.Equal(1.0, reader.Zoom, 3);
        Assert.True(h.Key(Key.D0, ModifierKeys.Control));
        Assert.True(reader.IsFitWidth);

        // Outside the reader (its search box excepted, focus elsewhere in the panel) the keys are not the reader's.
        Wait(h.Vm.CloseReaderAsync());
        Assert.False(h.Key(Key.OemPlus, ModifierKeys.Control, h.Card()));
    });

    [Fact]
    public void TheZoomMenu_OffersFitWidthAndSizes() => WpfTestApplication.Run(() =>
    {
        using var h = new PdfReaderHarness(PdfFixtures.NumberedPages(2));
        var reader = h.Open();
        var menu = h.ReaderView.ReaderZoomButton.ContextMenu!;
        h.Click(h.ReaderView.ReaderZoomButton);
        h.Drain();
        Assert.True(menu.IsOpen);
        Assert.True(h.ReaderView.ReaderFitWidthMenuItem.IsChecked);
        var twoHundred = menu.Items.OfType<System.Windows.Controls.MenuItem>().Single(item => Equals(item.Header, "200%"));
        twoHundred.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
        menu.IsOpen = false;
        h.Drain();
        Assert.Equal(2, reader.Zoom);
        Assert.Equal("200%", h.ReaderView.ReaderZoomText.Text);
        h.ReaderView.ReaderFitWidthMenuItem.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
        h.Drain();
        Assert.True(reader.IsFitWidth);
    });

    [Fact]
    public void HighZoom_RendersOnlyTheVisiblePartSharp_WithinTheBudget() => WpfTestApplication.Run(() =>
    {
        using var h = new PdfReaderHarness(PdfFixtures.NumberedPages(6), width: 900, height: 700);
        var reader = h.Open();
        reader.SetZoom(4);
        h.Drain();
        h.WaitForVisiblePages();
        var cache = h.Pages.Cache!;
        var page = h.VisiblePages().First();
        var target = PdfRenderCache.TargetPixelsPerPoint(4, h.Pages.DpiScale);
        var fullPixels = 612 * target * 792 * target;
        if (fullPixels > cache.Policy.BaseMaxPixels)
        {
            h.WaitUntil(() => cache.Get(page)?.Detail is not null, TimeSpan.FromSeconds(10));
            var detail = cache.Get(page)!.Detail!;
            Assert.Equal(target, detail.PixelsPerPoint, 3);
            Assert.True(detail.Region.PixelCount <= cache.Policy.MaxTilePixels);
            Assert.True(cache.Get(page)!.Base!.Region.PixelCount <= cache.Policy.BaseMaxPixels + 10_000);
        }
        else
        {
            Assert.Equal(target, cache.Get(page)!.Base!.PixelsPerPoint, 3);
        }

        Assert.True(cache.CachedBytes <= cache.Policy.MaxCacheBytes);
    });
}
