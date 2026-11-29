using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using FloatingTools.App.Models;
using FloatingTools.App.Notes;
using FloatingTools.App.Services;
using FloatingTools.App.ViewModels;

namespace FloatingTools.Tests.ViewModels;

/// <summary>
/// Previous/Next note follow the notes list (search applied, most recently modified first) as
/// the user saw it, save pending changes first, and stop at the ends. A note's dates: the
/// creation date with the last modification in the details, never a made-up date, and reading,
/// searching or opening a note never counts as modifying it.
/// </summary>
public sealed class NotesNavigationAndDatesTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 16, 9, 30, 0, TimeSpan.Zero);

    private sealed class RecordingStore(NotesStorageState state) : INotesStore
    {
        public int Saves { get; private set; }
        public string? LastSaved { get; private set; }

        public Task<NotesStorageState> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(state);

        public Task SaveAsync(NotesStorageState saved, CancellationToken cancellationToken = default)
        {
            Saves++;
            LastSaved = JsonSerializer.Serialize(saved.Notes.Select(note => new { note.Title, Text = string.Join("|", note.Blocks.OfType<TextNoteBlock>().Select(block => block.Text)), note.UpdatedAt }));
            return Task.CompletedTask;
        }
    }

    private static NoteDocument Note(string title, int hoursAgo, string text = "text", bool manualTitle = true) => new()
    {
        Id = Guid.NewGuid(), Title = title, HasManualTitle = manualTitle,
        CreatedAt = Start.AddDays(-10).AddHours(-hoursAgo), UpdatedAt = Start.AddHours(-hoursAgo),
        Blocks = new ObservableCollection<NoteBlock>([new TextNoteBlock { Text = text }]),
    };

    private static (NotesToolViewModel Vm, RecordingStore Store, NoteDocument A, NoteDocument B, NoteDocument C) Three(
        Func<DateTimeOffset>? now = null, bool readOnly = false)
    {
        var (a, b, c) = (Note("A", 1, "apple"), Note("B", 2, "banana"), Note("C", 3, "apricot"));
        var store = new RecordingStore(new NotesStorageState { Notes = [c, a, b], LastOpenedNoteId = b.Id, IsReadOnlyFutureFormat = readOnly });
        var vm = new NotesToolViewModel(store, TimeSpan.FromHours(1), now ?? (() => Start));
        vm.InitializeAsync().GetAwaiter().GetResult();
        return (vm, store, a, b, c);
    }

    [Fact]
    public async Task PreviousAndNext_FollowTheListOrder_AndStopAtTheEnds()
    {
        var (vm, _, a, b, c) = Three();
        Assert.Same(b, vm.ActiveNote);
        Assert.Equal([a, b, c], vm.FilteredNotes); // most recently modified first
        Assert.True(vm.CanGoToPreviousNote);
        Assert.True(vm.CanGoToNextNote);

        await vm.GoToNextNoteAsync();
        Assert.Same(c, vm.ActiveNote);
        Assert.False(vm.CanGoToNextNote);
        await vm.GoToNextNoteAsync(); // at the end: nothing happens
        Assert.Same(c, vm.ActiveNote);

        await vm.GoToPreviousNoteAsync();
        await vm.GoToPreviousNoteAsync();
        Assert.Same(a, vm.ActiveNote);
        Assert.False(vm.CanGoToPreviousNote);
        Assert.True(vm.CanGoToNextNote);
    }

    [Fact]
    public async Task EditingANote_KeepsTheWalkThroughTheList()
    {
        var now = Start;
        var (vm, store, a, b, c) = Three(() => now);
        now = Start.AddMinutes(5);
        b.Blocks.OfType<TextNoteBlock>().Single().Text = "banana bread";
        Assert.Equal([b, a, c], vm.FilteredNotes); // the list itself moves the edited note up

        Assert.True(vm.CanGoToPreviousNote); // but the walk the user is on keeps its order
        await vm.GoToNextNoteAsync();
        Assert.Same(c, vm.ActiveNote);
        Assert.Contains("banana bread", store.LastSaved); // the edit was saved before the switch

        vm.IsMenuOpen = true; // the overview shows the list again: its current order from now on
        vm.IsMenuOpen = false;
        await vm.SelectNoteCommand.ExecuteAsync(b);
        Assert.False(vm.CanGoToPreviousNote); // b is first now
        await vm.GoToNextNoteAsync();
        Assert.Same(a, vm.ActiveNote);
    }

    [Fact]
    public async Task ASearch_IsWalkedThroughAsFiltered()
    {
        var (vm, _, a, _, c) = Three();
        vm.SearchQuery = "ap"; // apple, apricot
        await vm.SelectNoteCommand.ExecuteAsync(a);
        Assert.False(vm.CanGoToPreviousNote);
        await vm.GoToNextNoteAsync();
        Assert.Same(c, vm.ActiveNote); // banana is skipped
        Assert.False(vm.CanGoToNextNote);
    }

    [Fact]
    public async Task ADeletedNote_IsSkipped_AndATemporaryNoteHasNoNeighbours()
    {
        var (vm, _, a, b, c) = Three();
        await vm.SelectNoteCommand.ExecuteAsync(a);
        await vm.DeleteNoteCommand.ExecuteAsync(b);
        Assert.Same(a, vm.ActiveNote);
        await vm.GoToNextNoteAsync();
        Assert.Same(c, vm.ActiveNote);

        await vm.NewTemporaryNoteCommand.ExecuteAsync(null);
        Assert.True(vm.IsTemporary);
        Assert.False(vm.CanGoToPreviousNote);
        Assert.False(vm.CanGoToNextNote);
    }

    [Fact]
    public async Task ASingleNote_HasNowhereToGo()
    {
        var only = Note("Only", 1);
        var vm = new NotesToolViewModel(new RecordingStore(new NotesStorageState { Notes = [only], LastOpenedNoteId = only.Id }), TimeSpan.FromHours(1), () => Start);
        await vm.InitializeAsync();
        Assert.False(vm.CanGoToPreviousNote);
        Assert.False(vm.CanGoToNextNote);
        await vm.GoToNextNoteAsync();
        Assert.Same(only, vm.ActiveNote);
    }

    [Fact]
    public async Task ReadOnlyNotes_CanBeWalkedThrough_WithoutChangingAnything()
    {
        var (vm, store, a, b, c) = Three(readOnly: true);
        var dates = new[] { a, b, c }.Select(note => note.UpdatedAt).ToList();
        await vm.GoToNextNoteAsync();
        await vm.GoToPreviousNoteAsync();
        await vm.GoToPreviousNoteAsync();
        Assert.Same(a, vm.ActiveNote);
        Assert.Equal(dates, new[] { a, b, c }.Select(note => note.UpdatedAt));
        Assert.Equal(0, store.Saves);
    }

    [Fact]
    public async Task ReadingSearchingAndSwitching_NeverModifyANote()
    {
        var later = Start.AddHours(5);
        var (vm, _, a, b, c) = Three(() => later);
        var dates = new[] { a, b, c }.Select(note => note.UpdatedAt).ToList();
        vm.SearchQuery = "an";
        vm.SearchQuery = string.Empty;
        await vm.SelectNoteCommand.ExecuteAsync(c);
        await vm.GoToPreviousNoteAsync();
        await vm.SelectNoteCommand.ExecuteAsync(a);
        vm.IsMenuOpen = true;
        vm.IsMenuOpen = false;
        Assert.Equal(dates, new[] { a, b, c }.Select(note => note.UpdatedAt));
        Assert.Equal(vm.ActiveDateDetails, NoteDates.Details(a, vm.UiCulture, CultureInfo.CurrentCulture));
    }

    [Fact]
    public void TheDateLine_ShowsCreation_AndTheDetailsBothDates()
    {
        var (vm, _, _, b, _) = Three();
        Assert.Equal("Created " + b.CreatedAt.ToLocalTime().ToString("MMM d, yyyy", CultureInfo.GetCultureInfo("en-US")), vm.ActiveDateText);
        Assert.StartsWith("Created: ", vm.ActiveDateDetails);
        Assert.Contains("\nLast modified: ", vm.ActiveDateDetails);
        Assert.True(vm.ShowsActiveDate);
    }

    [Fact]
    public void AnEditUpdatesTheModifiedDate_NotTheCreationDate()
    {
        var now = Start;
        var (vm, _, _, b, _) = Three(() => now);
        var created = b.CreatedAt;
        var line = vm.ActiveDateText;
        var changes = new List<string?>();
        vm.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        now = Start.AddDays(2);
        b.Blocks.OfType<TextNoteBlock>().Single().Text = "changed";
        Assert.Equal(created, b.CreatedAt);
        Assert.Equal(now, b.UpdatedAt);
        Assert.Equal(line, vm.ActiveDateText);
        Assert.Contains(nameof(NotesToolViewModel.ActiveDateDetails), changes);
        Assert.Contains(now.ToLocalTime().ToString("MMMM", CultureInfo.GetCultureInfo("en-US")), vm.ActiveDateDetails);
    }

    [Fact]
    public void AnOlderNoteWithoutACreationDate_SaysSo_InsteadOfInventingOne()
    {
        var old = Note("Old", 1);
        old.CreatedAt = default;
        var en = CultureInfo.GetCultureInfo("en-US");
        Assert.StartsWith("Modified ", NoteDates.Line(old, en));
        Assert.StartsWith("Creation date not recorded\nLast modified: ", NoteDates.Details(old, en, en));
        var neither = Note("Neither", 1);
        neither.CreatedAt = default;
        neither.UpdatedAt = default;
        Assert.Equal(string.Empty, NoteDates.Line(neither, en));
    }

    [Fact]
    public void Dates_AreLocalized()
    {
        var note = Note("A", 1);
        var he = CultureInfo.GetCultureInfo("he-IL");
        var line = NoteDates.Line(note, he);
        Assert.StartsWith("נוצר ", line);
        Assert.Contains(note.CreatedAt.ToLocalTime().ToString("yyyy", he), line);
        Assert.DoesNotContain("Nov", line);
        Assert.StartsWith("תאריך יצירה: ", NoteDates.Details(note, he, he));
        Assert.Contains("עדכון אחרון: ", NoteDates.Details(note, he, he));
    }

    [Fact]
    public async Task TheDate_GivesWayToTheTemporaryAndReadOnlyNotices()
    {
        var (vm, _, _, _, _) = Three();
        Assert.True(vm.ShowsActiveDate);
        await vm.NewTemporaryNoteCommand.ExecuteAsync(null);
        Assert.False(vm.ShowsActiveDate);
        var (readOnly, _, _, _, _) = Three(readOnly: true);
        Assert.False(readOnly.ShowsActiveDate);
    }
}
