using System.Windows;
using System.Windows.Input;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.PdfReader;
using FloatingTools.App.ViewModels;
using FloatingTools.Tests.Services.Pdf;
using FloatingTools.Tests.Services.Pdf.Reader;
using static FloatingTools.Tests.Views.PdfReader.PdfReaderHarness;

namespace FloatingTools.Tests.Views.PdfReader;

/// <summary>N13: search in the PDF's own text — English, Hebrew, numbers; next/previous; replacement; jumping and highlighting.</summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NotesPdfReaderSearchTests
{
    static NotesPdfReaderSearchTests() => NotePdfReaderViewModel.SearchDelay = TimeSpan.FromMilliseconds(20);

    private static IReadOnlyList<PdfSearchMatch> Search(PdfReaderHarness h, NotePdfReaderViewModel reader, string query)
    {
        reader.SearchQuery = query;
        h.WaitUntil(() => reader.SearchTask is { IsCompleted: true } && !reader.IsSearching && reader.SearchQuery == query);
        return reader.Matches;
    }

    /// <summary>A Notes PDF from the N8B exporter: Hebrew, English, numbers and mixed lines, over several pages.</summary>
    private static byte[] NotesPdf()
    {
        var blocks = new List<NoteBlock>();
        for (var index = 1; index <= 30; index++)
        {
            blocks.Add(PdfTestSupport.Text($"פסקה {index}: הסתברות בדידה ומשתנים מקריים."));
            blocks.Add(PdfTestSupport.Text($"Paragraph {index}: discrete probability and random variables, case 2026-{index:D2}."));
            blocks.Add(PdfTestSupport.Text(index % 10 == 0 ? $"Mixed line {index}: English and עברית together (in brackets)." : "Some more ordinary text to fill the page."));
        }

        return PdfTestSupport.Export(PdfTestSupport.Note("Search", [.. blocks])).Content;
    }

    [Fact]
    public void CtrlF_OpensSearch_AndTheBoxTakesTheKeyboard() => WpfTestApplication.Run(() =>
    {
        using var h = new PdfReaderHarness(PdfFixtures.NumberedPages(3));
        var reader = h.Open();
        Assert.True(h.Key(Key.F, ModifierKeys.Control));
        h.WaitUntil(() => h.ReaderView.ReaderSearchTextBox.IsKeyboardFocusWithin);
        Assert.True(reader.IsSearchOpen);
        Assert.True(h.ReaderView.ReaderSearchBar.IsVisible);

        Assert.True(h.Key(Key.Escape, target: h.ReaderView.ReaderSearchTextBox));
        Assert.False(reader.IsSearchOpen);
        h.WaitUntil(() => h.Pages.IsKeyboardFocused);
    });

    [Fact]
    public void TheNotesCtrlF_WhileReading_SearchesThePdf() => WpfTestApplication.Run(() =>
    {
        using var h = new PdfReaderHarness(PdfFixtures.NumberedPages(3));
        var reader = h.Open();
        h.View.FocusSearch(); // what the panel's Ctrl+F calls
        h.Drain();
        Assert.True(reader.IsSearchOpen);
        Assert.False(h.Vm.IsMenuOpen); // not the notes overview
    });

    [Fact]
    public void English_FindsEveryMatch_InOrder_AndNextPreviousWrap() => WpfTestApplication.Run(() =>
    {
        using var h = new PdfReaderHarness(PdfFixtures.NumberedPages(20, "needle", 2, 7, 15));
        var reader = h.Open();
        reader.OpenSearch();
        var matches = Search(h, reader, "Needle");
        Assert.Equal([2, 7, 15], matches.Select(match => match.PageIndex));
        Assert.Equal("1 of 3", h.ReaderView.ReaderSearchStatus.Text);
        Assert.Equal(2, reader.CurrentMatch!.PageIndex);

        reader.FindNext();
        Assert.Equal(7, reader.CurrentMatch!.PageIndex);
        Assert.Equal("2 of 3", reader.SearchStatus);
        reader.FindNext();
        reader.FindNext();
        Assert.Equal(2, reader.CurrentMatch!.PageIndex); // wraps
        reader.FindPrevious();
        Assert.Equal(15, reader.CurrentMatch!.PageIndex);
        Assert.Equal("3 of 3", reader.SearchStatus);
    });

    [Fact]
    public void EnterAndShiftEnter_InTheBox_GoToTheNextAndPreviousResult() => WpfTestApplication.Run(() =>
    {
        using var h = new PdfReaderHarness(PdfFixtures.NumberedPages(10, "needle", 1, 5));
        var reader = h.Open();
        reader.OpenSearch();
        Search(h, reader, "needle");
        Assert.True(h.Key(Key.Enter, target: h.ReaderView.ReaderSearchTextBox));
        Assert.Equal(5, reader.CurrentMatch!.PageIndex);
        Assert.True(h.Key(Key.Enter, ModifierKeys.Shift, h.ReaderView.ReaderSearchTextBox));
        Assert.Equal(1, reader.CurrentMatch!.PageIndex);
    });

    [Fact]
    public void AResult_ScrollsItsPageIntoView_AndIsHighlightedWhereTheTextIs() => WpfTestApplication.Run(() =>
    {
        using var h = new PdfReaderHarness(PdfFixtures.NumberedPages(30, "needle", 22));
        var reader = h.Open();
        reader.OpenSearch();
        Search(h, reader, "needle");
        h.WaitUntil(() => h.VisiblePages().Contains(22), describe: () => string.Join(",", h.VisiblePages()));
        var bounds = Wait(h.Pages.CurrentMatchColumnBoundsAsync());
        Assert.NotNull(bounds);
        var top = h.Scroller.VerticalOffset;
        Assert.True(bounds!.Value.Top >= top && bounds.Value.Bottom <= top + h.Scroller.ViewportHeight, $"{bounds} not in [{top}, {top + h.Scroller.ViewportHeight}]");
        var page = h.Pages.Layout!.PageRect(22);
        Assert.True(bounds.Value.Left > page.Left + page.Width * 0.1 && bounds.Value.Width < page.Width / 4, $"the word, not the line: {bounds} in {page}");
    });

    [Fact]
    public void NoResults_SaysSo() => WpfTestApplication.Run(() =>
    {
        using var h = new PdfReaderHarness(PdfFixtures.NumberedPages(5));
        var reader = h.Open();
        reader.OpenSearch();
        Assert.Empty(Search(h, reader, "zebra-crossing"));
        Assert.Equal("No results", reader.SearchStatus);
        Assert.Null(reader.CurrentMatch);
        Assert.False(h.ReaderView.ReaderNextMatchButton.IsEnabled);
    });

    [Fact]
    public void ANewQuery_ReplacesTheRunningSearch() => WpfTestApplication.Run(() =>
    {
        using var h = new PdfReaderHarness(PdfFixtures.NumberedPages(60, "needle", 40));
        var reader = h.Open();
        reader.OpenSearch();
        reader.SearchQuery = "the"; // matches every page…
        h.Drain();
        reader.SearchQuery = "the quick";
        reader.SearchQuery = "needle"; // …replaced before it finished
        var matches = Search(h, reader, "needle");
        Assert.Equal([40], matches.Select(match => match.PageIndex));
        Assert.Equal("1 of 1", reader.SearchStatus);
    });

    [Fact]
    public void TheIndex_IsBuiltOncePerDocument_NotPerKeystroke() => WpfTestApplication.Run(() =>
    {
        using var h = new PdfReaderHarness(PdfFixtures.NumberedPages(25, "needle", 3));
        var reader = h.Open();
        reader.OpenSearch();
        var search = typeof(NotePdfReaderViewModel).GetField("_search", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(reader) as PdfTextSearch;
        Search(h, reader, "n");
        Assert.Equal(25, search!.IndexedPageCount);
        foreach (var query in new[] { "ne", "nee", "need", "needl", "needle" }) Search(h, reader, query);
        Assert.Equal(25, search.IndexedPageCount);
        Assert.Single(reader.Matches);
    });

    [Fact]
    public void Hebrew_English_AndNumbers_InANotesPdf_AreFound() => WpfTestApplication.Run(() =>
    {
        using var h = new PdfReaderHarness(NotesPdf());
        var reader = h.Open();
        Assert.True(reader.PageCount >= 2, $"{reader.PageCount} pages");
        reader.OpenSearch();
        Assert.Equal(30, Search(h, reader, "הסתברות בדידה").Count);
        Assert.Equal(30, Search(h, reader, "discrete probability").Count);
        Assert.Single(Search(h, reader, "2026-17"));
        Assert.Equal(3, Search(h, reader, "English and עברית").Count);
        Assert.Equal(3, Search(h, reader, "עברית together").Count);
        Assert.Single(Search(h, reader, "פסקה 25:"));
        // Every Hebrew match is a real place on its page.
        Search(h, reader, "משתנים מקריים");
        reader.FindNext();
        var bounds = Wait(h.Pages.CurrentMatchColumnBoundsAsync());
        Assert.NotNull(bounds);
        Assert.True(bounds!.Value.Width > 10);
    });

    [Fact]
    public void Folding_IgnoresCaseNiqqudLigaturesAndLineBreaks()
    {
        Assert.Equal("שלום עולם", PdfTextSearch.Fold("שָׁלוֹם\r\nעוֹלָם").Text);
        Assert.Equal("first file", PdfTextSearch.Fold("ﬁrst  FILE").Text);
        var (text, map) = PdfTextSearch.Fold("A  b\r\nc");
        Assert.Equal("a b c", text);
        Assert.Equal([0, 1, 3, 4, 6], map);
    }

    // ------------------------------------------------------------------ selection and copy

    private static Point CentreOf(PdfReaderHarness h, int page, int start, int count)
    {
        var bounds = Wait(h.Reader!.Session!.GetTextBoundsAsync(page, start, count));
        var rect = PdfPagesSurfaceColumn(h, page, bounds[0]);
        return new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);
    }

    private static Rect PdfPagesSurfaceColumn(PdfReaderHarness h, int page, Rect fraction) =>
        App.Controls.PdfReader.PdfPagesSurface.ToColumn(h.Pages.Layout!.PageRect(page), fraction);

    private static string Select(PdfReaderHarness h, Point from, Point to)
    {
        h.Pages.Selection.BeginAt(from);
        h.Pages.Selection.ExtendTo(to);
        h.WaitUntil(() => h.Pages.Selection.Idle.IsCompleted);
        return Wait(h.Pages.Selection.GetTextAsync());
    }

    [Fact]
    public void DraggingOverEnglishText_SelectsIt_AndCtrlC_CopiesPlainText() => WpfTestApplication.Run(() =>
    {
        using var h = new PdfReaderHarness(PdfFixtures.Pages(new FixturePage(Lines: ["The quick brown fox jumps", "over the lazy dog."])));
        h.Open();
        var text = Wait(h.Reader!.Session!.GetPageTextAsync(0)).Text;
        var quick = text.IndexOf("quick", StringComparison.Ordinal);
        var fox = text.IndexOf("fox", StringComparison.Ordinal);
        var selected = Select(h, CentreOf(h, 0, quick, 1), CentreOf(h, 0, fox + 2, 1));
        Assert.Equal("quick brown fox", selected);
        Assert.NotEmpty(h.Pages.Selection.BoundsOn(0));

        Assert.True(h.Key(Key.C, ModifierKeys.Control));
        h.WaitUntil(() => h.Clipboard.Texts.Count == 1);
        Assert.Equal("quick brown fox", h.Clipboard.Texts[0]);

        Assert.True(h.Key(Key.Escape));
        Assert.False(h.Pages.Selection.HasSelection);
        Assert.Empty(h.Pages.Selection.BoundsOn(0));
    });

    [Fact]
    public void ASelectionAcrossLinesAndPages_CopiesInReadingOrder() => WpfTestApplication.Run(() =>
    {
        using var h = new PdfReaderHarness(PdfFixtures.Pages(new FixturePage(Lines: ["First page line one", "line two"]), new FixturePage(Lines: ["Second page start", "end"])));
        h.Open();
        var first = Wait(h.Reader!.Session!.GetPageTextAsync(0)).Text;
        var second = Wait(h.Reader!.Session!.GetPageTextAsync(1)).Text;
        var from = CentreOf(h, 0, first.IndexOf("one", StringComparison.Ordinal), 1);
        var to = CentreOf(h, 1, second.IndexOf("start", StringComparison.Ordinal) + 4, 1);
        var selected = Select(h, from, to);
        Assert.Equal("one\r\nline two\r\nSecond page start", selected);
        Assert.NotEmpty(h.Pages.Selection.BoundsOn(0));
        Assert.NotEmpty(h.Pages.Selection.BoundsOn(1));
    });

    [Fact]
    public void SelectingHebrew_CopiesItInLogicalOrder() => WpfTestApplication.Run(() =>
    {
        var note = PdfTestSupport.Note("Hebrew", PdfTestSupport.Text("שלום עולם ומה שלומך"), PdfTestSupport.Text("Second line"));
        using var h = new PdfReaderHarness(PdfTestSupport.Export(note).Content);
        h.Open();
        // This Notes PDF stores Hebrew in logical order; PDFium's own order splits such lines, so the
        // page carries a reading order rebuilt from positions — which is what selection follows.
        var page = Wait(h.Reader!.Session!.GetPageTextAsync(0));
        Assert.True(page.HasReadingOrder);
        var reading = page.ReadingText!;
        var start = reading.IndexOf("עולם", StringComparison.Ordinal);
        var end = reading.IndexOf("ומה", StringComparison.Ordinal) + 2;
        Assert.True(start >= 0 && end > start, reading);
        // Drag from the first letter of עולם to the last of ומה (visually right to left).
        var selected = Select(h, CentreOf(h, 0, page.ReadingMap![start], 1), CentreOf(h, 0, page.ReadingMap[end], 1));
        Assert.Equal("עולם ומה", selected);
        Assert.True(h.Key(Key.C, ModifierKeys.Control));
        h.WaitUntil(() => h.Clipboard.Texts.Count == 1);
        Assert.Equal("עולם ומה", h.Clipboard.Texts[0]);
    });

    [Fact]
    public void ADoubleClick_SelectsAWord() => WpfTestApplication.Run(() =>
    {
        using var h = new PdfReaderHarness(PdfFixtures.Pages(new FixturePage(Lines: ["Alpha Bravo Charlie"])));
        h.Open();
        var text = Wait(h.Reader!.Session!.GetPageTextAsync(0)).Text;
        h.Pages.Selection.SelectWordAt(CentreOf(h, 0, text.IndexOf("Bravo", StringComparison.Ordinal) + 2, 1));
        h.WaitUntil(() => h.Pages.Selection.Idle.IsCompleted && h.Pages.Selection.HasSelection);
        Assert.Equal("Bravo", Wait(h.Pages.Selection.GetTextAsync()));
    });

    [Fact]
    public void APressOnABlankArea_SelectsNothing_AndCtrlC_LeavesTheClipboard() => WpfTestApplication.Run(() =>
    {
        using var h = new PdfReaderHarness(PdfFixtures.Pages(new FixturePage(Lines: ["Text"])));
        h.Open();
        var blank = h.Pages.Layout!.ToColumn(0, new Point(0.5, 0.9));
        Assert.Equal(string.Empty, Select(h, blank, new Point(blank.X + 30, blank.Y + 5)));
        Assert.False(h.Pages.Selection.HasSelection);
        h.Key(Key.C, ModifierKeys.Control);
        Assert.Empty(h.Clipboard.Texts);
    });
}
