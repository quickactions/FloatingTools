using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.PdfReader;
using FloatingTools.App.Services.Pdf;
using FloatingTools.App.ViewModels;
using FloatingTools.Tests.Services.Pdf.Reader;
using static FloatingTools.Tests.Views.PdfReader.PdfReaderHarness;

namespace FloatingTools.Tests.Views.PdfReader;

/// <summary>N11: reading a Notes document inside FloatingTools — open, back, card actions, pages, virtualization, errors.</summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NotesPdfReaderTests
{
    // ------------------------------------------------------------------ open and back

    [Fact]
    public void Read_OpensTheReaderInPlaceOfTheNote_WithTheFirstPagesDrawn() => WpfTestApplication.Run(() =>
    {
        using var h = new PdfReaderHarness(PdfFixtures.NumberedPages(12));
        Assert.False(h.Engine.IsStarted); // nothing native until a document is read
        var reader = h.Open();

        Assert.True(h.Vm.IsReaderPage);
        Assert.True(h.ReaderView.IsVisible);
        Assert.Equal(PdfReaderStatus.Ready, reader.Status);
        Assert.Equal("Lecture.pdf", h.ReaderView.ReaderTitle.Text);
        Assert.Equal("1 / 12", h.ReaderView.ReaderPageIndicator.Text);
        Assert.True(reader.IsFitWidth);
        Assert.True(h.Pages.IsKeyboardFocused, "the pages take the keyboard (Page Down, Ctrl+F…)");
        Assert.All(h.VisiblePages(), page => Assert.NotNull(h.Pages.Cache!.Get(page)!.Base));
    });

    [Fact]
    public void Back_ReturnsToTheNote_ClosesTheDocument_AndFocusesItsCard() => WpfTestApplication.Run(() =>
    {
        using var h = new PdfReaderHarness(PdfFixtures.NumberedPages(3));
        var reader = h.Open();
        var session = reader.Session!;

        h.Click(h.ReaderView.ReaderBackButton);
        h.WaitUntil(() => session.IsDisposed && h.Card().IsKeyboardFocused);

        Assert.False(h.Vm.IsReaderPage);
        Assert.Null(h.Vm.ActiveReader);
        Assert.Equal(0, h.Engine.OpenSessionCount);
        Assert.Same(h.Document, h.Vm.SelectedDocumentBlock);
        Assert.Contains(h.Document, h.Vm.ActiveBlocks); // the note is untouched
        using (new FileStream(h.AssetPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { } // released
    });

    [Fact]
    public void OpeningAnotherNote_ClosesTheReader() => WpfTestApplication.Run(() =>
    {
        using var h = new PdfReaderHarness(PdfFixtures.NumberedPages(3));
        var session = h.Open().Session!;
        h.Vm.NewNoteCommand.Execute(null);
        h.WaitUntil(() => session.IsDisposed);
        Assert.False(h.Vm.IsReaderPage);
        Assert.Null(h.Vm.ActiveReader);
    });

    [Fact]
    public void TheCard_OffersReadAndOpenExternally_AndRemove() => WpfTestApplication.Run(() =>
    {
        using var h = new PdfReaderHarness(PdfFixtures.NumberedPages(1));
        var card = h.Card();
        var read = Descendants(card).OfType<Button>().Single(button => button.Name == "DocumentReadButton");
        var open = Descendants(card).OfType<Button>().Single(button => button.Name == "DocumentOpenButton");
        Assert.Equal("Read", read.Content);
        Assert.True(read.IsVisible && read.IsEnabled);
        Assert.Equal("Open externally", open.Content);
        Assert.True(open.IsVisible);
        Assert.Equal(["Read", "Open externally", "Remove"], card.ContextMenu!.Items.OfType<MenuItem>().Select(item => (string)item.Header));
        Assert.True(read.TranslatePoint(new Point(0, 0), card).X + read.ActualWidth <= open.TranslatePoint(new Point(0, 0), card).X + 0.5,
            "Read comes before Open externally");
        Assert.True(card.ActualWidth <= 460.5);
    });

    [Fact]
    public void ReadOnTheCard_AndTheMenu_AndEnter_OpenTheReader_ButASingleClickOnlySelects() => WpfTestApplication.Run(() =>
    {
        using var h = new PdfReaderHarness(PdfFixtures.NumberedPages(1));
        var card = h.Card();
        card.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
        h.Drain();
        Assert.False(h.Vm.IsReaderPage);
        Assert.Same(h.Document, h.Vm.SelectedDocumentBlock);

        Descendants(card).OfType<Button>().Single(button => button.Name == "DocumentReadButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        h.WaitUntil(() => h.Vm.ActiveReader?.IsReady == true);
        Wait(h.Vm.CloseReaderAsync());

        var menu = h.Card().ContextMenu!;
        menu.PlacementTarget = h.Card();
        menu.Items.OfType<MenuItem>().First(item => Equals(item.Header, "Read")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        h.WaitUntil(() => h.Vm.ActiveReader?.IsReady == true);
        Wait(h.Vm.CloseReaderAsync());

        h.Card().Focus();
        h.Key(Key.Enter, target: h.Card());
        h.WaitUntil(() => h.Vm.ActiveReader?.IsReady == true);
        Assert.Empty(h.Documents.Opened); // never another app
    });

    [Fact]
    public void AMissingCopy_CannotBeRead_AndTheCardStays() => WpfTestApplication.Run(() =>
    {
        using var h = new PdfReaderHarness(pdf: null);
        h.Vm.SelectDocument(h.Document);
        var card = h.Card();
        Assert.False(h.Document.IsAvailable);
        Assert.False(Descendants(card).OfType<Button>().Single(button => button.Name == "DocumentReadButton").IsEnabled);
        Assert.Null(Wait(h.View.ReadDocumentAsync(h.Document)));
        Assert.False(h.Vm.IsReaderPage);
        Assert.Single(h.Documents.Problems);
        Assert.Contains(h.Document, h.Vm.ActiveBlocks);
    });

    [Fact]
    public void ReadOnlyNotes_CanStillBeRead() => WpfTestApplication.Run(() =>
    {
        using var h = new PdfReaderHarness(PdfFixtures.NumberedPages(2), readOnly: true);
        Assert.True(h.Vm.IsReadOnly);
        var reader = h.Open();
        Assert.True(reader.IsReady);
        h.ScrollToPage(1);
        Wait(h.Vm.CloseReaderAsync());
        Assert.Contains(h.Document, h.Vm.ActiveBlocks);
    });

    // ------------------------------------------------------------------ errors

    [Theory]
    [InlineData("corrupt", "This PDF can't be read")]
    [InlineData("password", "This PDF is password-protected")]
    [InlineData("truncated", "This PDF can't be read")]
    public void AnUnreadablePdf_ShowsWhyInTheReader_AndBackStillWorks(string kind, string title) => WpfTestApplication.Run(() =>
    {
        var bytes = kind switch
        {
            "corrupt" => PdfFixtures.Corrupt(),
            "password" => PdfFixtures.PasswordProtected(),
            _ => PdfFixtures.Truncated()
        };
        using var h = new PdfReaderHarness(bytes);
        var reader = h.Open(waitForPages: false);
        h.WaitUntil(() => reader.IsFailed);
        Assert.Equal(title, h.ReaderView.ReaderFailureTitle.Text);
        Assert.True(h.ReaderView.ReaderFailurePanel.IsVisible);
        Assert.True(h.ReaderView.ReaderFailureOpenExternallyButton.IsVisible); // the external app may manage (passwords)
        Assert.False(h.ReaderView.ReaderZoomInButton.IsVisible);

        h.Click(h.ReaderView.ReaderFailureBackButton);
        h.WaitUntil(() => !h.Vm.IsReaderPage);
        Assert.Contains(h.Document, h.Vm.ActiveBlocks);
        Assert.Equal(0, h.Engine.OpenSessionCount);
    });

    [Fact]
    public void ACopyDeletedAfterTheCardShowed_FailsAsUnavailable() => WpfTestApplication.Run(() =>
    {
        using var h = new PdfReaderHarness(PdfFixtures.NumberedPages(1));
        var reader = new NotePdfReaderViewModel(h.Document, h.AssetPath + ".gone", h.Engine, h.State, h.Clipboard, _ => Task.CompletedTask);
        Wait(reader.LoadAsync());
        Assert.True(reader.IsFailed);
        Assert.Equal("Document unavailable", reader.FailureTitle);
        Assert.False(reader.CanOpenExternally);
    });

    [Fact]
    public void ADamagedPage_IsMarkedOnThatPageOnly() => WpfTestApplication.Run(() =>
    {
        // The second page's content stream is missing from the file (object 6 is absent).
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [4 0 R 5 0 R] /Count 2 >>",
            "<< /Length 44 >>\nstream\nBT /F1 18 Tf 72 700 Td (First page) Tj ET\nendstream",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> >> >> /Contents 3 0 R >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 99 0 R >>"
        };
        using var h = new PdfReaderHarness(PdfFixtures.Write(objects));
        var reader = h.Open();
        Assert.Equal(2, reader.PageCount);
        h.ScrollToPage(1);
        h.WaitUntil(() => h.Pages.Cache!.Get(1) is not null);
        Assert.NotNull(h.Pages.Cache!.Get(0)!.Base); // a page without content is just blank: PDFium draws it
    });

    // ------------------------------------------------------------------ pages and virtualization

    [Fact]
    public void Pages_AreInOrder_Centred_WithTheirAspectRatio_BeforeAnyBitmapArrives() => WpfTestApplication.Run(() =>
    {
        using var h = new PdfReaderHarness(PdfFixtures.Pages(new FixturePage(612, 792), new FixturePage(842, 595), new FixturePage(300, 500)));
        h.Open(waitForPages: false);
        h.WaitUntil(() => h.Pages.Layout is { PageCount: 3 });
        var layout = h.Pages.Layout!;
        var rects = Enumerable.Range(0, 3).Select(layout.PageRect).ToList();
        Assert.True(rects[0].Bottom < rects[1].Top && rects[1].Bottom < rects[2].Top);
        Assert.Equal(792d / 612, rects[0].Height / rects[0].Width, 3);
        Assert.Equal(595d / 842, rects[1].Height / rects[1].Width, 3);
        Assert.Equal(500d / 300, rects[2].Height / rects[2].Width, 3);
        foreach (var rect in rects) Assert.Equal(layout.ExtentWidth / 2, rect.X + rect.Width / 2, 1);
        Assert.Equal(layout.ExtentHeight, h.Pages.DesiredSize.Height, 1); // the whole column is scrollable at once
        Assert.True(rects[1].Top - rects[0].Bottom <= 12, "no giant gaps between pages");
    });

    [Fact]
    public void ALongDocument_KeepsOnlyPagesNearTheViewport() => WpfTestApplication.Run(() =>
    {
        using var h = new PdfReaderHarness(PdfFixtures.NumberedPages(80));
        h.Open();
        var policy = h.Pages.Cache!.Policy;
        Assert.True(h.Pages.Cache.CachedPageCount <= h.VisiblePages().Count() + policy.PrefetchAfter + policy.PrefetchBefore);

        h.ScrollToPage(60);
        h.WaitForVisiblePages();
        var visible = h.VisiblePages().ToList();
        Assert.All(h.Pages.Cache.CachedPages, page => Assert.InRange(page, visible.First() - policy.KeepAround, visible.Last() + policy.KeepAround));
        Assert.DoesNotContain(0, h.Pages.Cache.CachedPages);
        Assert.True(h.Pages.Cache.CachedBytes <= policy.MaxCacheBytes);
    });

    [Fact]
    public void ScrollingFast_CancelsStaleRenders_AndNeverPublishesThem() => WpfTestApplication.Run(() =>
    {
        using var h = new PdfReaderHarness(PdfFixtures.NumberedPages(120));
        h.Open();
        for (var page = 0; page < 120; page += 3)
        {
            var rect = h.Pages.Layout!.PageRect(page);
            h.Scroller.ScrollToVerticalOffset(rect.Y);
            h.Scroller.UpdateLayout(); // no idle time: requests pile up and go stale
        }

        h.Drain();
        h.WaitForVisiblePages();
        var visible = h.VisiblePages().ToList();
        var cache = h.Pages.Cache!;
        Assert.All(cache.CachedPages, page => Assert.InRange(page, visible.First() - cache.Policy.KeepAround, visible.Last() + cache.Policy.KeepAround));
        Assert.True(cache.RenderedCount < 60, $"{cache.RenderedCount} renders for 120 pages scrolled past");
        Assert.True(cache.PendingCount <= visible.Count + cache.Policy.PrefetchAfter + cache.Policy.PrefetchBefore + 2);
    });

    [Fact]
    public void ThePageIndicator_FollowsScrolling() => WpfTestApplication.Run(() =>
    {
        using var h = new PdfReaderHarness(PdfFixtures.NumberedPages(20));
        var reader = h.Open();
        h.ScrollToPage(9, 0.2);
        h.WaitUntil(() => reader.CurrentPageNumber == 10, describe: () => reader.PageIndicator);
        Assert.Equal("10 / 20", h.ReaderView.ReaderPageIndicator.Text);
    });

    [Fact]
    public void PageDown_ScrollsTheReader() => WpfTestApplication.Run(() =>
    {
        using var h = new PdfReaderHarness(PdfFixtures.NumberedPages(10));
        h.Open();
        Assert.True(h.Pages.IsKeyboardFocused);
        var before = h.Scroller.VerticalOffset;
        h.Key(Key.PageDown);
        h.WaitUntil(() => h.Scroller.VerticalOffset > before + h.Scroller.ViewportHeight / 2, describe: () => $"PageDown: offset {h.Scroller.VerticalOffset}, focus {Keyboard.FocusedElement}");
        h.Key(Key.End);
        h.WaitUntil(() => Math.Abs(h.Scroller.VerticalOffset - h.Scroller.ScrollableHeight) < 1, describe: () => $"offset {h.Scroller.VerticalOffset} of {h.Scroller.ScrollableHeight}, focus {Keyboard.FocusedElement}");
        Assert.True(h.Vm.IsReaderPage); // the note's keys did nothing
    });

    [Fact]
    public void NotesShortcuts_DoNothingWhileReading() => WpfTestApplication.Run(() =>
    {
        using var h = new PdfReaderHarness(PdfFixtures.NumberedPages(2));
        h.Open();
        Assert.Same(h.Document, h.Vm.SelectedDocumentBlock); // still "selected" behind the reader
        h.Key(Key.Delete);
        h.Key(Key.Back);
        h.Key(Key.Z, ModifierKeys.Control);
        h.Key(Key.N, ModifierKeys.Control);
        Assert.Contains(h.Document, h.Vm.ActiveBlocks);
        Assert.Same(h.Note, h.Vm.ActiveNote);
        Assert.True(h.Vm.IsReaderPage);
    });

    [Theory]
    [InlineData(380, 640)]
    [InlineData(900, 700)]
    [InlineData(1200, 420)]
    public void TheReader_FitsTheNotesArea_InNarrowAndWidePanels(double width, double height) => WpfTestApplication.Run(() =>
    {
        using var h = new PdfReaderHarness(PdfFixtures.NumberedPages(4), width, height, fileName: "A long lecture title that keeps going — Discrete Probability, part 3.pdf");
        var reader = h.Open();
        var header = h.ReaderView.ReaderHeader;
        Assert.True(header.ActualWidth <= h.View.ActualWidth + 0.5);
        foreach (var button in new[] { h.ReaderView.ReaderBackButton, h.ReaderView.ReaderZoomOutButton, h.ReaderView.ReaderZoomInButton, h.ReaderView.ReaderSearchButton, h.ReaderView.ReaderOpenExternallyButton })
        {
            var bounds = button.TransformToAncestor(h.View).TransformBounds(new Rect(button.RenderSize));
            Assert.True(button.IsVisible && bounds.Left >= -0.5 && bounds.Right <= h.View.ActualWidth + 0.5, $"{button.Name} at {bounds} in {h.View.ActualWidth}");
        }

        Assert.True(h.ReaderView.ReaderTitle.ActualWidth > 30, "the name keeps some room (trimmed)");
        var page = h.Pages.Layout!.PageRect(0);
        Assert.True(page.Width <= h.Scroller.ViewportWidth, "fit width: no sideways scrolling");
        Assert.Equal(0, h.Scroller.ScrollableWidth, 0);
        Assert.True(reader.IsFitWidth);
    });
}

/// <summary>N11: the reader in both themes and both interface directions.</summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NotesPdfReaderAppearanceTests
{
    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void InEitherTheme_TheChromeFollowsTheTheme_AndPagesStayWhite(string theme) => WpfTestApplication.RunInTheme(theme, () =>
    {
        using var h = new PdfReaderHarness(PdfFixtures.NumberedPages(2));
        h.Open();
        var primary = (System.Windows.Media.SolidColorBrush)h.ReaderView.FindResource("FloatingToolsBrushForegroundPrimary");
        var surface = (System.Windows.Media.SolidColorBrush)h.ReaderView.FindResource("FloatingToolsBrushSurfaceBase");
        Assert.Equal(primary.Color, ((System.Windows.Media.SolidColorBrush)h.ReaderView.ReaderTitle.Foreground).Color);
        var luminance = (0.2126 * surface.Color.R + 0.7152 * surface.Color.G + 0.0722 * surface.Color.B) / 255;
        Assert.True(theme == "Dark" ? luminance < 0.35 : luminance > 0.6, $"{theme}: surface {surface.Color}");
        var page = h.Pages.Cache!.Get(0)!.Base!.Bitmap;
        var pixels = FloatingTools.Tests.Services.Pdf.Reader.PdfiumEngineTests.Pixels(page);
        Assert.Equal(0xFFFFFFFFu, pixels[0]); // the page itself is paper-white in both themes
    });

    [Fact]
    public void ARightToLeftInterface_MirrorsTheChrome_ButNeverThePages() => WpfTestApplication.Run(() =>
    {
        using var h = new PdfReaderHarness(PdfFixtures.NumberedPages(2), fileName: "הרצאה 3 - הסתברות בדידה.pdf");
        h.Vm.UiFlowDirection = FlowDirection.RightToLeft;
        h.Open();
        Assert.Equal(FlowDirection.RightToLeft, h.ReaderView.ReaderHeader.FlowDirection);
        var back = h.ReaderView.ReaderBackButton.TransformToAncestor(h.ReaderView).TransformBounds(new Rect(h.ReaderView.ReaderBackButton.RenderSize));
        Assert.True(back.Left > h.ReaderView.ActualWidth / 2, $"Back sits at the start (right) edge: {back}");
        Assert.Equal(FlowDirection.LeftToRight, h.Scroller.FlowDirection); // a PDF page is never mirrored
        Assert.Equal(FlowDirection.RightToLeft, h.ReaderView.ReaderTitle.FlowDirection); // a Hebrew name reads right to left
        h.Vm.UiFlowDirection = FlowDirection.LeftToRight;
        h.Drain();
        Assert.Equal(FlowDirection.LeftToRight, h.ReaderView.ReaderHeader.FlowDirection);
    });
}

/// <summary>
/// Presses routed as WPF's input system delivers them — PreviewMouseDown tunnelling from the
/// window through every page-level handler, then MouseDown bubbling — must reach the reader's
/// buttons (the N9 lesson: a page handler once swallowed Open externally's press).
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NotesPdfReaderRoutedInputTests
{
    private static void Press(PdfReaderHarness h, Button button)
    {
        var target = Descendants(button).OfType<UIElement>().LastOrDefault() ?? button;
        var reached = false;
        MouseButtonEventHandler handler = (_, e) => reached |= e.ChangedButton == MouseButton.Left;
        button.AddHandler(UIElement.MouseLeftButtonDownEvent, handler, handledEventsToo: true);
        try
        {
            var press = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseDownEvent };
            target.RaiseEvent(press);
            Assert.False(press.Handled, $"something took the press before {button.Name}");
            target.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = Mouse.MouseDownEvent });
            Assert.True(reached, $"{button.Name} never received the press");
        }
        finally
        {
            button.RemoveHandler(UIElement.MouseLeftButtonDownEvent, handler);
        }

        h.Click(button); // the release half needs a real pointer: finish as UI Automation does
    }

    [Fact]
    public void APressOnRead_ReachesTheButton_AndOpensTheReader() => WpfTestApplication.Run(() =>
    {
        using var h = new PdfReaderHarness(PdfFixtures.NumberedPages(3));
        Press(h, Descendants(h.Card()).OfType<Button>().Single(button => button.Name == "DocumentReadButton"));
        h.WaitUntil(() => h.Vm.ActiveReader?.IsReady == true);
        Assert.True(h.Vm.IsReaderPage);
        Assert.Empty(h.Documents.Opened);
    });

    [Fact]
    public void PressesOnTheReadersButtons_ReachThem() => WpfTestApplication.Run(() =>
    {
        using var h = new PdfReaderHarness(PdfFixtures.NumberedPages(3));
        var reader = h.Open();
        reader.ActualSize();
        h.Drain();
        Press(h, h.ReaderView.ReaderZoomInButton);
        Assert.Equal(1.1, reader.Zoom, 3);
        Press(h, h.ReaderView.ReaderSearchButton);
        Assert.True(reader.IsSearchOpen);
        Press(h, h.ReaderView.ReaderCloseSearchButton);
        Assert.False(reader.IsSearchOpen);
        Press(h, h.ReaderView.ReaderOpenExternallyButton);
        h.WaitUntil(() => h.Documents.Opened.Count == 1);
        Assert.Equal(h.AssetPath, h.Documents.Opened[0]); // the Notes-owned copy, as from the card
        Press(h, h.ReaderView.ReaderBackButton);
        h.WaitUntil(() => !h.Vm.IsReaderPage);
    });
}
