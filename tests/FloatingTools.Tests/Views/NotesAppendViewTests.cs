using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Threading;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Operations;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;

namespace FloatingTools.Tests.Views;

/// <summary>
/// Content added to the open note while the Notes view shows it: the new blocks appear (formulas
/// as formulas), the existing text is untouched, and one document Undo — after the editors have
/// loaded the new blocks — takes the whole addition back; Redo brings it again.
/// </summary>
[Collection(FloatingTools.Tests.WpfResourceCollection.Name)]
public sealed class NotesAppendViewTests
{
    [Fact]
    public void AppendingToTheShownNote_IsOneUndoStep_AfterTheEditorsLoadIt() => WpfTestApplication.Run(() =>
    {
        var existing = new TextNoteBlock { Text = "Milk\r\nBread" };
        var note = new NoteDocument { Id = Guid.NewGuid(), Title = "Shopping", HasManualTitle = true, Blocks = new ObservableCollection<NoteBlock>([existing]) };
        var vm = new NotesToolViewModel(new MemoryStore(new NotesStorageState { Notes = [note], LastOpenedNoteId = note.Id }), TimeSpan.FromHours(1));
        NotesMarkdownImportTests.Wait(vm.InitializeAsync());
        var view = new NotesToolView { DataContext = vm };
        var window = new Window { Content = view, Width = 420, Height = 600, Left = -10_000, Top = -10_000, ShowInTaskbar = false, ShowActivated = false, WindowStyle = WindowStyle.None };
        try
        {
            window.Show();
            Drain();

            var result = vm.AddToNotesAsync("**Added** answer with $x^2$.\n\n$$\\frac{1}{x}$$\n\nשורה בעברית.", NotesContentKind.Markdown, note.Id);
            NotesMarkdownImportTests.Wait(result);
            Assert.True(result.Result.Succeeded, result.Result.Message);
            window.UpdateLayout();
            Drain();

            Assert.Equal("Milk\r\nBread", existing.Text);
            Assert.Same(existing, note.Blocks[0]);
            Assert.Equal(4, note.Blocks.Count); // the existing text, the English text, the formula, the Hebrew text
            var editors = NotesOverviewTests.Descendants(view).OfType<NoteRichTextEditor>().ToList();
            Assert.Equal(3, editors.Count);
            Assert.Contains(editors, editor => editor.FormulaElements.Any(formula => formula.Latex == "x^2"));

            Assert.True(vm.CanUndoDocumentOperation, "the editors' loading must not invalidate the addition's undo step");
            NotesMarkdownImportTests.Wait(vm.UndoDocumentOperationAsync());
            Drain();
            Assert.Equal("Milk\r\nBread", Assert.IsType<TextNoteBlock>(Assert.Single(note.Blocks)).Text);

            Assert.True(vm.CanRedoDocumentOperation);
            NotesMarkdownImportTests.Wait(vm.RedoDocumentOperationAsync());
            Drain();
            Assert.Equal(4, note.Blocks.Count);
        }
        finally
        {
            window.Close();
        }
    });

    private static void Drain() =>
        Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => { }));

    private sealed class MemoryStore(NotesStorageState state) : INotesStore
    {
        public Task<NotesStorageState> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(state);

        public Task SaveAsync(NotesStorageState saved, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
