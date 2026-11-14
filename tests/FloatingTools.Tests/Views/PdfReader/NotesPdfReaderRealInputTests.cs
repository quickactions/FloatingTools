using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FloatingTools.App.Notes.PdfReader;
using FloatingTools.App.ViewModels;
using FloatingTools.Tests.Controls.NoteRichText;
using FloatingTools.Tests.Services.Pdf.Reader;
using Xunit.Abstractions;
using Key = FloatingTools.Tests.Controls.NoteRichText.NoteRichTextRealInputTests.Key;

namespace FloatingTools.Tests.Views.PdfReader;

/// <summary>
/// N11–N13 with real OS input (SendInput) in the product Notes view: a real click on Read, wheel
/// scrolling, Ctrl+wheel zoom at the pointer (a touchpad pinch sends exactly this: Ctrl +
/// WM_MOUSEWHEEL ±120), Ctrl+F and typing a search, Esc, a real drag selecting text and Ctrl+C,
/// the zoom button, Back. Opt-in like the other real-input harnesses: FLOATINGTOOLS_REAL_INPUT=1;
/// input is only sent while the test window is in the foreground and under the pointer.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NotesPdfReaderRealInputTests(ITestOutputHelper output)
{
    [Fact]
    public void RealMouseAndKeyboard_ReadScrollZoomSearchSelectAndGoBack()
    {
        if (Environment.GetEnvironmentVariable("FLOATINGTOOLS_REAL_INPUT") != "1")
        {
            output.WriteLine("Skipped: set FLOATINGTOOLS_REAL_INPUT=1 to drive real OS input.");
            return;
        }

        NotePdfReaderViewModel.SearchDelay = TimeSpan.FromMilliseconds(60);
        WpfTestApplication.Run(() =>
        {
            using var h = new PdfReaderHarness(PdfFixtures.NumberedPages(12, "needle", 6), width: 460, height: 620);
            h.ReaderView.ModifierKeysProvider = () => Keyboard.Modifiers; // the real keyboard, not the test's
            h.ReaderView.PointerPositionProvider = null;
            h.Window.Left = 140;
            h.Window.Top = 100;
            h.Window.Topmost = true;
            var run = new NoteRichTextRealInputTests.Run(h.Window, output);
            run.Pump(400);
            Assert.True(run.EnsureForeground(), "the test window could not take the foreground");

            // Read, from the card.
            var read = PdfReaderHarness.Descendants(h.Card()).OfType<Button>().Single(button => button.Name == "DocumentReadButton");
            run.ClickElement(read);
            run.Pump(800);
            var reader = h.Vm.ActiveReader;
            run.Check("a real click on Read opens the reader", h.Vm.IsReaderPage && reader?.IsReady == true, h.Vm.CurrentPage);
            if (reader is null) { Finish(run); return; }
            run.Check("the pages have the keyboard", h.Pages.IsKeyboardFocused, Keyboard.FocusedElement);

            // A wheel notch scrolls; it does not zoom.
            var zoom = reader.Zoom;
            var offset = h.Scroller.VerticalOffset;
            run.Wheel(h.Scroller, -120);
            run.Pump(300);
            run.Check("the wheel scrolls", h.Scroller.VerticalOffset > offset + 20, $"{offset} → {h.Scroller.VerticalOffset}");
            run.Check("…without zooming", Math.Abs(reader.Zoom - zoom) < 0.0001, reader.Zoom);
            run.Chord(Key.PageDown); // well into the document, so "not back to the top" means something
            run.Pump(300);

            // Ctrl+wheel (= pinch) zooms at the pointer, keeping the content under it.
            var at = new Point(h.Scroller.ViewportWidth * 0.3, h.Scroller.ViewportHeight * 0.4);
            var column = new Point(h.Scroller.HorizontalOffset + at.X, h.Scroller.VerticalOffset + at.Y);
            var (page, fraction) = h.Pages.Layout!.ToPage(column);
            run.CtrlWheelAt(h.Scroller, at, +120);
            run.Check("Ctrl+wheel up zooms in one step", Math.Abs(reader.Zoom - PdfReaderZoom.StepIn(zoom)) < 0.001, reader.Zoom);
            var moved = h.Pages.Layout!.ToColumn(page, fraction) - new Point(h.Scroller.HorizontalOffset + at.X, h.Scroller.VerticalOffset + at.Y);
            run.Check("the content under the pointer stays put", Math.Abs(moved.Y) < 3 && (h.Scroller.ScrollableWidth == 0 || Math.Abs(moved.X) < 3), moved);
            run.CtrlWheelAt(h.Scroller, at, -120);
            run.CtrlWheelAt(h.Scroller, at, -120);
            run.Check("Ctrl+wheel down zooms out", reader.Zoom < zoom, reader.Zoom);
            run.Check("Ctrl+wheel never scrolls the reader to the top", h.Scroller.VerticalOffset > 0, h.Scroller.VerticalOffset);

            // The + button.
            var before = reader.Zoom;
            run.ClickElement(h.ReaderView.ReaderZoomInButton);
            run.Check("a real click on + zooms in", reader.Zoom > before, reader.Zoom);

            // Ctrl+F, typing, Enter, Esc.
            run.Chord(Key.Control, Key.F);
            run.Pump(300);
            run.Check("Ctrl+F puts the keyboard in the search box", h.ReaderView.ReaderSearchTextBox.IsKeyboardFocusWithin, Keyboard.FocusedElement);
            run.Type("needle");
            run.Pump(800);
            run.Check("typing searches", reader.Matches.Count == 1 && reader.CurrentMatch?.PageIndex == 6, reader.SearchStatus);
            run.Pump(400);
            run.Check("the result's page is on screen", h.VisiblePages().Contains(6), string.Join(",", h.VisiblePages()));
            run.Chord(Key.Escape);
            run.Pump(300);
            run.Check("Esc closes search and gives the pages the keyboard", !reader.IsSearchOpen && h.Pages.IsKeyboardFocused, Keyboard.FocusedElement);

            // A real drag over a word selects it; Ctrl+C copies it.
            reader.FitWidth();
            run.Pump(200);
            h.ScrollToPage(0);
            run.Pump(500);
            var text = PdfReaderHarness.Wait(reader.Session!.GetPageTextAsync(0)).Text;
            var quick = text.IndexOf("quick", StringComparison.Ordinal);
            var first = PdfReaderHarness.Wait(reader.Session.GetTextBoundsAsync(0, quick, 1))[0];
            var last = PdfReaderHarness.Wait(reader.Session.GetTextBoundsAsync(0, quick + 4, 1))[0];
            var pageRect = h.Pages.Layout!.PageRect(0);
            Point InPages(Rect fraction, double x) => new(pageRect.X + (fraction.X + fraction.Width * x) * pageRect.Width - h.Scroller.HorizontalOffset,
                pageRect.Y + (fraction.Y + fraction.Height / 2) * pageRect.Height - h.Scroller.VerticalOffset);
            run.DragAt(h.Scroller, InPages(first, 0.2), InPages(last, 0.8));
            h.WaitUntil(() => h.Pages.Selection.Idle.IsCompleted, TimeSpan.FromSeconds(5));
            var selected = PdfReaderHarness.Wait(h.Pages.Selection.GetTextAsync());
            run.Check("a real drag selects the word", selected == "quick", selected);
            run.Chord(Key.Control, Key.C);
            run.Pump(300);
            run.Check("Ctrl+C copies it as plain text", h.Clipboard.Texts.LastOrDefault() == "quick", string.Join("|", h.Clipboard.Texts));

            // Page Down, then Back.
            var top = h.Scroller.VerticalOffset;
            run.Chord(Key.PageDown);
            run.Pump(300);
            run.Check("Page Down scrolls by a screen", h.Scroller.VerticalOffset > top + h.Scroller.ViewportHeight / 2, h.Scroller.VerticalOffset);
            run.ClickElement(h.ReaderView.ReaderBackButton);
            run.Pump(500);
            run.Check("a real click on Back returns to the note", !h.Vm.IsReaderPage && h.Card().IsKeyboardFocused, Keyboard.FocusedElement);
            run.Check("nothing opened another app", h.Documents.Opened.Count == 0, h.Documents.Opened.Count);
            Finish(run);
        }, TimeSpan.FromSeconds(120));
    }

    private void Finish(NoteRichTextRealInputTests.Run run)
    {
        output.WriteLine(string.Join(Environment.NewLine, run.Results));
        Assert.False(run.Aborted, "real input stopped: " + string.Join("; ", run.Results.Where(line => line.StartsWith("ABORTED", StringComparison.Ordinal))));
        Assert.DoesNotContain(run.Results, line => line.StartsWith("FAIL", StringComparison.Ordinal));
    }
}
