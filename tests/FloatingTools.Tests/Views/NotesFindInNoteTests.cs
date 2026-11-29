using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Models;
using FloatingTools.App.Notes;
using FloatingTools.Tests.Controls.NoteRichText;
using FloatingTools.Tests.Services.Pdf.Reader;
using FloatingTools.Tests.Views.PdfReader;

namespace FloatingTools.Tests.Views;

/// <summary>
/// N17 Find in note: Ctrl+F on the note page finds in the current note (Hebrew, English and
/// mixed text, as the PDF reader's search matches), shows "n of m", Enter/Shift+Enter (F3)
/// move between matches, Esc returns to the text at the match. Nothing in the note changes.
/// The PDF reader keeps its own Ctrl+F, and the overview's notes search is still there.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NotesFindInNoteTests
{
    // ------------------------------------------------------------------ matching

    [Fact]
    public void Matching_IsCaseAndNiqqudInsensitive_InDocumentOrder_AndSkipsFormulas()
    {
        var first = new TextNoteBlock { Text = "Hello world, HELLO again" };
        var second = new TextNoteBlock { Text = "שָׁלוֹם and שלום, then $hello$ is a formula" };
        var matches = NoteTextSearch.Find([first, new FormulaNoteBlock { Source = "hello" }, second], "hello");
        Assert.Equal([(first, 0, 5), (first, 13, 5)], matches.Select(match => (match.Block, match.Start, match.Length)));

        var hebrew = NoteTextSearch.Find([second], "שלום");
        Assert.Equal(2, hebrew.Count); // with and without niqqud
        Assert.Equal("שָׁלוֹם", second.Text.Substring(hebrew[0].Start, hebrew[0].Length));
        Assert.Equal("שלום", second.Text.Substring(hebrew[1].Start, hebrew[1].Length));
        Assert.Empty(NoteTextSearch.Find([second], "$hello$"));
    }

    [Fact]
    public void Matching_MixedTextAndSpaces_AndEscapedText_UseSavedOffsets()
    {
        var mixed = new TextNoteBlock { Text = "המחיר הוא 30 dollars   per unit" };
        var match = Assert.Single(NoteTextSearch.Find([mixed], "30 dollars per"));
        Assert.Equal("30 dollars   per", mixed.Text.Substring(match.Start, match.Length)); // whitespace runs fold to one space
        Assert.Empty(NoteTextSearch.Find([mixed], "   "));
        Assert.Empty(NoteTextSearch.Find([mixed], null));
    }

    // ------------------------------------------------------------------ the view

    private const string Text = "First line about apples.\nA second line with apples and pears.\nשורה בעברית עם תפוחים ו-apples בסוף";

    private static NotesRichEditorViewTests.Fixture Open(string text = Text, double width = 420) =>
        new([new TextNoteBlock { Text = text }], rich: null, width);

    private static void Type(NotesRichEditorViewTests.Fixture f, TextBox box, string text)
    {
        box.Text = text;
        f.Drain();
    }

    [Fact]
    public void CtrlFOnTheNotePage_OpensFindInNote_WithCountsNextPreviousAndWrap() => WpfTestApplication.Run(() =>
    {
        using var f = Open();
        var editor = f.Editor(f.First);
        f.FocusEditor(editor);
        f.View.FocusSearch();
        f.Drain();
        Assert.True(f.View.IsFindOpen);
        Assert.False(f.Vm.IsMenuOpen); // not the notes search
        var box = (TextBox)f.View.FindName("NoteFindTextBox");
        Assert.True(box.IsKeyboardFocused);

        Type(f, box, "APPLES");
        Assert.Equal(3, f.View.FindMatches.Count);
        Assert.Equal("1 of 3", f.View.FindStatus);
        Assert.Equal(3, editor.SearchMatches.Count);
        Assert.Equal(0, editor.ActiveSearchMatch);

        Press(f, box, Key.Enter);
        Assert.Equal("2 of 3", f.View.FindStatus);
        Press(f, box, Key.Enter);
        Press(f, box, Key.Enter); // wraps
        Assert.Equal("1 of 3", f.View.FindStatus);
        Press(f, box, Key.Enter, ModifierKeys.Shift);
        Assert.Equal("3 of 3", f.View.FindStatus);
        Assert.Equal(2, editor.ActiveSearchMatch);

        Type(f, box, "kiwi");
        Assert.Equal("No matches", f.View.FindStatus);
        Assert.Empty(editor.SearchMatches);
        Assert.False(((Button)f.View.FindName("NoteFindNextButton")).IsEnabled);
    });

    [Fact]
    public void Esc_ClosesTheBar_ClearsTheHighlights_AndPutsTheCaretAtTheMatch_WithoutChangingTheNote() => WpfTestApplication.Run(() =>
    {
        using var f = Open();
        var editor = f.Editor(f.First);
        f.FocusEditor(editor);
        var updated = f.Vm.ActiveNote!.UpdatedAt;
        f.View.FocusSearch();
        f.Drain();
        var box = (TextBox)f.View.FindName("NoteFindTextBox");
        Type(f, box, "pears");
        Press(f, box, Key.Escape);
        Assert.False(f.View.IsFindOpen);
        Assert.Empty(editor.SearchMatches);
        Assert.True(editor.IsKeyboardFocusWithin);
        var pears = Text.IndexOf("pears", StringComparison.Ordinal);
        Assert.Equal((pears + 5, 0), (editor.SelectionStart, editor.SelectionLength));
        Assert.Equal(Text, f.First.Text); // searching edits nothing
        Assert.Equal(updated, f.Vm.ActiveNote!.UpdatedAt);
    });

    [Fact]
    public void ASelectedWord_IsTheQuery() => WpfTestApplication.Run(() =>
    {
        using var f = Open();
        var editor = f.Editor(f.First);
        f.FocusEditor(editor);
        editor.Select(Text.IndexOf("pears", StringComparison.Ordinal), 5);
        f.View.FocusSearch();
        f.Drain();
        Assert.Equal("pears", ((TextBox)f.View.FindName("NoteFindTextBox")).Text);
        Assert.Equal("1 of 1", f.View.FindStatus);
    });

    [Fact]
    public void TypingInTheNoteWhileFinding_FindsAnew() => WpfTestApplication.Run(() =>
    {
        using var f = Open();
        var editor = f.Editor(f.First);
        f.View.FocusSearch();
        f.Drain();
        Type(f, (TextBox)f.View.FindName("NoteFindTextBox"), "apples");
        Assert.Equal(3, f.View.FindMatches.Count);
        f.First.Text = Text + "\nmore apples";
        f.Drain();
        f.View.FlushFindRefresh();
        f.Drain();
        Assert.Equal(4, f.View.FindMatches.Count);
        Assert.Equal(4, editor.SearchMatches.Count);
    });

    [Fact]
    public void ADistantMatch_IsBroughtIntoView() => WpfTestApplication.Run(() =>
    {
        var lines = string.Join("\n", Enumerable.Range(0, 120).Select(index => index == 100 ? "the needle is here" : $"line {index} of filler text"));
        using var f = Open(lines);
        Assert.Equal(0, f.Scroll.VerticalOffset);
        f.View.FocusSearch();
        f.Drain();
        Type(f, (TextBox)f.View.FindName("NoteFindTextBox"), "needle");
        f.Drain();
        Assert.True(f.Scroll.VerticalOffset > 200, $"{f.Scroll.VerticalOffset}");
        var rect = f.Editor(f.First).RangeRects(f.View.FindMatches[0].Start, 6).Single();
        var onPage = f.Editor(f.First).TransformToAncestor(f.Scroll).TransformBounds(rect);
        Assert.True(onPage.Top >= 0 && onPage.Bottom <= f.Scroll.ViewportHeight, $"{onPage} in {f.Scroll.ViewportHeight}");
    });

    [Fact]
    public void HebrewMatches_AreDrawnOverTheirOwnCharacters() => WpfTestApplication.Run(() =>
    {
        const string hebrew = "שורה בעברית עם תפוחים ו-apples בסוף";
        using var f = Open(hebrew);
        var editor = f.Editor(f.First);
        Assert.Equal(FlowDirection.RightToLeft, editor.FlowDirection);
        f.View.FocusSearch();
        f.Drain();
        Type(f, (TextBox)f.View.FindName("NoteFindTextBox"), "תפוחים");
        var match = Assert.Single(f.View.FindMatches);
        var rect = Assert.Single(editor.RangeRects(match.Start, match.Length));
        // The same span the characters themselves cover.
        var edges = Enumerable.Range(match.Start, match.Length + 1).Select(index => editor.GetRectFromCharacterIndex(index, false).X).ToList();
        Assert.Equal(edges.Min(), rect.Left, 1);
        Assert.Equal(edges.Max(), rect.Right, 1);
    });

    [Fact]
    public void AllNotes_HandsTheQueryToTheNotesSearch() => WpfTestApplication.Run(() =>
    {
        using var f = Open();
        f.View.FocusSearch();
        f.Drain();
        Type(f, (TextBox)f.View.FindName("NoteFindTextBox"), "apples");
        f.View.SearchAllNotes();
        f.Drain();
        Assert.False(f.View.IsFindOpen);
        Assert.True(f.Vm.IsMenuOpen);
        Assert.Equal("apples", f.Vm.SearchQuery);

        // With the overview open, Ctrl+F is the notes search, as before.
        f.View.FocusSearch();
        f.Drain();
        Assert.False(f.View.IsFindOpen);
    });

    [Fact]
    public void InThePdfReader_CtrlFIsTheReadersSearch() => WpfTestApplication.Run(() =>
    {
        using var h = new PdfReaderHarness(PdfFixtures.NumberedPages(3));
        var reader = h.Open();
        h.View.FocusSearch();
        h.Drain();
        Assert.True(reader.IsSearchOpen);
        Assert.False(h.View.IsFindOpen);
    });

    [Fact]
    public void SwitchingNotes_FindsTheSameWordsInTheNextNote() => WpfTestApplication.Run(() =>
    {
        using var f = Open();
        var other = new NoteDocument { Id = Guid.NewGuid(), Title = "Other", Blocks = new ObservableCollection<NoteBlock>([new TextNoteBlock { Text = "apples, apples" }]) };
        f.Vm.Notes.Add(other);
        f.View.FocusSearch();
        f.Drain();
        Type(f, (TextBox)f.View.FindName("NoteFindTextBox"), "apples");
        var select = f.Vm.SelectNoteCommand.ExecuteAsync(other);
        while (!select.IsCompleted) f.Drain();
        f.Drain();
        f.View.FlushFindRefresh();
        f.Drain();
        Assert.True(f.View.IsFindOpen);
        Assert.Equal(2, f.View.FindMatches.Count);
        Assert.All(f.View.FindMatches, match => Assert.Same(other.Blocks[0], match.Block));
        Assert.Equal("1 of 2", f.View.FindStatus);
    });

    [Fact]
    public void ReadOnlyNotes_CanBeSearched() => WpfTestApplication.Run(() =>
    {
        using var f = new NotesRichEditorViewTests.Fixture([new TextNoteBlock { Text = Text }], rich: null, 420, readOnlyFutureFormat: true);
        f.View.FocusSearch();
        f.Drain();
        Type(f, (TextBox)f.View.FindName("NoteFindTextBox"), "apples");
        Assert.Equal("1 of 3", f.View.FindStatus);
        Assert.Equal(Text, f.First.Text);
    });

    private static void Press(NotesRichEditorViewTests.Fixture f, IInputElement target, Key key, ModifierKeys modifiers = ModifierKeys.None)
    {
        var modifiersBefore = FloatingTools.App.Views.NotesToolView.FindModifiers;
        FloatingTools.App.Views.NotesToolView.FindModifiers = () => modifiers;
        try
        {
            var source = PresentationSource.FromVisual((System.Windows.Media.Visual)target)!;
            target.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            f.Drain();
        }
        finally
        {
            FloatingTools.App.Views.NotesToolView.FindModifiers = modifiersBefore;
        }
    }
}
