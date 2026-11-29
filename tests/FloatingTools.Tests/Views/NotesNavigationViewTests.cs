using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Ai;
using FloatingTools.App.Notes.MathInput;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Pdf.Pdfium;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;
using FloatingTools.Tests.Notes.Ai;
using FloatingTools.Tests.Services.Pdf.Reader;
using FloatingTools.Tests.Views.PdfReader;

namespace FloatingTools.Tests.Views;

/// <summary>
/// Previous/Next note in the real Notes view: two quiet chevrons in the header (its height kept),
/// disabled at the ends, hidden with the overview and Settings, mirrored with the interface; a
/// switch closes an open PDF reader (keeping its position) and drops an AI request in flight.
/// The footer shows the note's creation date. Reading a document never modifies its note.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NotesNavigationViewTests
{
    private sealed class Host : IDisposable
    {
        public Host(FlowDirection direction = FlowDirection.LeftToRight)
        {
            Directory.CreateDirectory(Assets);
            var pdf = $"{Guid.NewGuid():N}.pdf";
            File.WriteAllBytes(Path.Combine(Assets, pdf), PdfFixtures.NumberedPages(6));
            Document = new DocumentNoteBlock { AssetFileName = pdf, FileName = "Lecture.pdf", Size = 100 };
            var start = new DateTimeOffset(2026, 11, 16, 9, 0, 0, TimeSpan.Zero);
            NoteDocument Note(string title, int hoursAgo, params NoteBlock[] blocks) => new()
            {
                Id = Guid.NewGuid(), Title = title, HasManualTitle = true, CreatedAt = start.AddDays(-3), UpdatedAt = start.AddHours(-hoursAgo),
                Blocks = new ObservableCollection<NoteBlock>(blocks),
            };
            A = Note("First", 1, new TextNoteBlock { Text = "This sentense has a mistake in it" });
            B = Note("Second", 2, new TextNoteBlock { Text = "Reading" }, Document, new TextNoteBlock { Text = "After" });
            C = Note("Third", 3, new TextNoteBlock { Text = "Last" });
            Service = new FakeNoteAiService();
            var store = new NotesAssetStore(Assets);
            Vm = new NotesToolViewModel(new MemoryNotesStore(new NotesStorageState { Notes = [A, B, C], LastOpenedNoteId = A.Id }),
                TimeSpan.FromHours(1), () => start, imageStore: new LocalNotesImageStore(store), documentStore: new LocalNotesDocumentStore(store),
                pdfEngine: Engine, readerState: new JsonNotesReaderStateStore(Path.Combine(Root, "reader.json")),
                ai: new NoteAiAssistant(Service, language: ApplicationDisplayLanguage.English, localInterpreter: () => ShorthandMathInterpreter.Default));
            Vm.InitializeAsync().GetAwaiter().GetResult();
            Vm.UiFlowDirection = direction;
            View = new NotesToolView { DataContext = Vm, FlowDirection = direction };
            Window = new Window { Content = View, Width = 420, Height = 560, Left = -10000, Top = -10000,
                WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false };
            Window.Show();
            Drain();
        }

        public string Root { get; } = Path.Combine(Path.GetTempPath(), $"ft-nav-{Guid.NewGuid():N}");
        public string Assets => Path.Combine(Root, "notes-assets");
        public PdfiumEngine Engine { get; } = new();
        public DocumentNoteBlock Document { get; }
        public NoteDocument A { get; }
        public NoteDocument B { get; }
        public NoteDocument C { get; }
        public FakeNoteAiService Service { get; }
        public NotesToolViewModel Vm { get; }
        public NotesToolView View { get; }
        public Window Window { get; }
        public Button Previous => (Button)View.FindName("PreviousNoteButton");
        public Button Next => (Button)View.FindName("NextNoteButton");
        public FrameworkElement Navigation => (FrameworkElement)View.FindName("NoteNavigation");
        public TextBlock Date => (TextBlock)View.FindName("NoteDateText");

        public void Drain()
        {
            Window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });
            Window.UpdateLayout();
        }

        public void Wait(Task task)
        {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (!task.IsCompleted && DateTime.UtcNow < deadline) PdfReaderHarness.Pump(10);
            Assert.True(task.IsCompleted, "timed out");
            task.GetAwaiter().GetResult();
            Drain();
        }

        public void Dispose()
        {
            Window.Close();
            Engine.Dispose();
            try { Directory.Delete(Root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void TheChevrons_SitInTheHeader_AndAreDisabledAtTheEnds() => WpfTestApplication.Run(() =>
    {
        using var h = new Host();
        var header = h.View.FindName("NoteNavigation") as FrameworkElement;
        Assert.NotNull(header);
        Assert.True(h.Previous.IsVisible && h.Next.IsVisible);
        Assert.Equal(34, ((FrameworkElement)VisualTreeHelper.GetParent(h.Navigation)).RowDefinitionsHeight());
        var bounds = h.Navigation.TransformToAncestor(h.View).TransformBounds(new Rect(h.Navigation.RenderSize));
        Assert.True(bounds.Bottom <= 34 && bounds.Top >= 0, $"{bounds}"); // inside the header row
        Assert.True(bounds.Right < h.View.ActualWidth - 20, $"{bounds}"); // before the header's own chevron
        Assert.Equal("Previous note", h.Previous.ToolTip);
        Assert.Equal("Next note", h.Next.ToolTip);
        Assert.Same(h.A, h.Vm.ActiveNote);
        Assert.False(h.Previous.IsEnabled);
        Assert.True(h.Next.IsEnabled);

        h.Wait(h.View.GoToNeighbourNoteAsync(previous: false));
        h.Wait(h.View.GoToNeighbourNoteAsync(previous: false));
        Assert.Same(h.C, h.Vm.ActiveNote);
        Assert.False(h.Next.IsEnabled);
        Assert.True(h.Previous.IsEnabled);
    });

    [Fact]
    public void TheChevrons_HideWithTheOverviewAndSettings() => WpfTestApplication.Run(() =>
    {
        using var h = new Host();
        h.Vm.IsMenuOpen = true;
        h.Drain();
        Assert.False(h.Navigation.IsVisible);
        h.Vm.IsMenuOpen = false;
        h.Vm.OpenSettingsCommand.Execute(null);
        h.Drain();
        Assert.False(h.Navigation.IsVisible);
        h.Vm.BackToNoteCommand.Execute(null);
        h.Drain();
        Assert.True(h.Navigation.IsVisible);
    });

    [Fact]
    public void InAHebrewInterface_TheChevronsMirror() => WpfTestApplication.Run(() =>
    {
        using var h = new Host(FlowDirection.RightToLeft);
        Assert.Equal(FlowDirection.RightToLeft, h.Previous.FlowDirection);
        var previous = h.Previous.TransformToAncestor(h.Window).Transform(new Point(h.Previous.ActualWidth / 2, 0));
        var next = h.Next.TransformToAncestor(h.Window).Transform(new Point(h.Next.ActualWidth / 2, 0));
        Assert.True(previous.X > next.X, $"previous {previous.X}, next {next.X}"); // previous at the reading start (right)
    });

    [Fact]
    public void NavigatingFromTheReader_ClosesIt_AndKeepsTheNoteUnmodified() => WpfTestApplication.Run(() =>
    {
        using var h = new Host();
        h.Wait(h.Vm.SelectNoteCommand.ExecuteAsync(h.B));
        var modified = h.B.UpdatedAt;
        var reader = h.View.ReadDocumentAsync(h.Document);
        h.Wait(reader);
        Assert.True(h.Vm.IsReaderPage);
        Assert.True(h.Navigation.IsVisible); // the header still belongs to the note
        h.View.NotesPdfReader.Scroller.ScrollToVerticalOffset(300);
        PdfReaderHarness.Pump(200);

        h.Wait(h.View.GoToNeighbourNoteAsync(previous: false));
        Assert.Same(h.C, h.Vm.ActiveNote);
        Assert.False(h.Vm.IsReaderPage);
        Assert.Null(h.Vm.ActiveReader);
        Assert.Equal(modified, h.B.UpdatedAt); // reading is not modifying
    });

    [Fact]
    public void AnAiRequestInFlight_IsDroppedByASwitch() => WpfTestApplication.Run(() =>
    {
        using var h = new Host();
        var editor = Descendants(h.View).OfType<NoteRichTextEditor>().First();
        editor.Focus();
        editor.Select(5, 8);
        h.Drain();
        var toolbar = editor.FormattingToolbar;
        Assert.True(toolbar.IsShown);
        var pending = h.Service.Holds();
        toolbar.EnterAi();
        toolbar.RunAiAction(NoteAiAction.Correct);
        h.Drain();
        Assert.Equal(NoteFormattingToolbar.ToolbarMode.AiBusy, toolbar.Mode);

        h.Wait(h.View.GoToNeighbourNoteAsync(previous: false));
        Assert.Same(h.B, h.Vm.ActiveNote);
        Assert.True(h.Service.Tokens.Single().IsCancellationRequested);
        pending.TrySetResult(new NoteAiResponse(NoteAiResponseKind.Replacement, "sentence", []));
        h.Drain();
        Assert.Equal("This sentense has a mistake in it", h.A.Blocks.OfType<TextNoteBlock>().Single().Text); // nothing applied anywhere
    });

    [Fact]
    public void TheFooter_ShowsTheCreationDate_WithBothDatesInItsTooltip() => WpfTestApplication.Run(() =>
    {
        using var h = new Host();
        Assert.True(h.Date.IsVisible);
        Assert.StartsWith("Created ", h.Date.Text);
        Assert.Contains("Last modified", (string)h.Date.ToolTip);
        h.Wait(h.Vm.NewTemporaryNoteCommand.ExecuteAsync(null));
        Assert.False(h.Date.IsVisible); // "Temporary note" says more
    });

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
}

internal static class GridRowExtensions
{
    public static double RowDefinitionsHeight(this FrameworkElement grid) =>
        grid is Grid { RowDefinitions.Count: > 0 } g ? g.RowDefinitions[0].ActualHeight : double.NaN;
}
