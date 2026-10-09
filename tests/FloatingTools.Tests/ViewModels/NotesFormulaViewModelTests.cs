using System.Collections.ObjectModel;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.ViewModels;

namespace FloatingTools.Tests.ViewModels;

/// <summary>Formula insertion, draft editing, structural history, and block actions.</summary>
public sealed class NotesFormulaViewModelTests
{
    [Fact]
    public async Task InsertionZones_PlaceAnEditingFormulaAtTheBoundary()
    {
        var first = new TextNoteBlock { Text = "first" };
        var image = new ImageNoteBlock { AssetFileName = "a.png" };
        var last = new TextNoteBlock { Text = "last", PreserveBoundaryBefore = true };
        var (vm, _) = await CreateAsync(first, image, last);

        var middle = await vm.InsertFormulaBeforeAsync(image);
        Assert.Equal([first, middle!, image, last], vm.ActiveBlocks);
        Assert.True(middle!.IsEditing);
        Assert.True(vm.IsNewFormula(middle));
        await vm.CommitFormulaEditAsync(Type(middle, "a"));

        var beginning = await vm.InsertFormulaBeforeAsync(first);
        await vm.CommitFormulaEditAsync(Type(beginning!, "b"));
        var end = await vm.InsertFormulaBeforeAsync(null);
        await vm.CommitFormulaEditAsync(Type(end!, "c"));

        Assert.Equal(0, vm.ActiveBlocks.IndexOf(beginning!));
        Assert.Equal(vm.ActiveBlocks.Count - 1, vm.ActiveBlocks.IndexOf(end!));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(5, 0)]
    [InlineData(6, 0)]
    [InlineData(11, 0)]
    [InlineData(2, 3)]
    [InlineData(0, 11)]
    public async Task TextCaretInsertion_UsesExactlyTheImageSplit(int start, int length)
    {
        var formulaText = new TextNoteBlock { Text = "hello\nworld" };
        var imageText = new TextNoteBlock { Text = "hello\nworld" };
        var (formulas, _) = await CreateAsync(formulaText);
        var (images, _) = await CreateAsync(imageText);

        await formulas.InsertFormulaIntoTextAsync(formulaText, start, length);
        await images.InsertClipboardImageAsync(imageText, start, length, [1], 400);

        Assert.Equal(Shape(images.ActiveBlocks), Shape(formulas.ActiveBlocks));
    }

    [Fact]
    public async Task NewFormula_IsOneUndoStepThatRestoresTheSplitAndRedoesIdentically()
    {
        var text = new TextNoteBlock { Text = "hello world" };
        var (vm, _) = await CreateAsync(text);

        var formula = await vm.InsertFormulaIntoTextAsync(text, 6, 0);
        Assert.True(await vm.CommitFormulaEditAsync(Type(formula!, @"\frac{a}{b}")));
        Assert.Equal(["hello ", "formula", "world"], Shape(vm.ActiveBlocks).Select(Simple));

        await vm.UndoDocumentOperationAsync();
        Assert.Equal(["hello world"], Shape(vm.ActiveBlocks).Select(Simple));
        Assert.False(vm.CanUndoDocumentOperation);

        await vm.RedoDocumentOperationAsync();
        var restored = vm.ActiveBlocks.OfType<FormulaNoteBlock>().Single();
        Assert.Equal((formula!.Id, @"\frac{a}{b}", "latex"), (restored.Id, restored.Source, restored.Syntax));
        Assert.Equal(1, vm.ActiveBlocks.IndexOf(restored));
        Assert.Equal(["hello ", "formula", "world"], Shape(vm.ActiveBlocks).Select(Simple));
    }

    [Theory]
    [InlineData("cancel")]
    [InlineData("commit-empty")]
    [InlineData("commit-blank")]
    public async Task NewFormulaLeftEmpty_DisappearsWithoutHistory(string ending)
    {
        var text = new TextNoteBlock { Text = "hello world" };
        var (vm, store) = await CreateAsync(text);
        var saves = store.SaveCount;

        var formula = await vm.InsertFormulaIntoTextAsync(text, 6, 0);
        if (ending == "cancel") await vm.CancelFormulaEditAsync(Type(formula!, "x^2"));
        else await vm.CommitFormulaEditAsync(Type(formula!, ending == "commit-blank" ? "  \n " : ""));

        Assert.Empty(vm.ActiveBlocks.OfType<FormulaNoteBlock>());
        Assert.Equal(["hello world"], Shape(vm.ActiveBlocks).Select(Simple));
        Assert.False(vm.CanUndoDocumentOperation);
        Assert.False(vm.CanRedoDocumentOperation);
        Assert.False(vm.IsNewFormula(formula!));
        Assert.True(store.SaveCount > saves);
    }

    [Fact]
    public async Task EditingAnExistingFormula_IsOneStructuralStep()
    {
        var formula = new FormulaNoteBlock { Source = "x^2" };
        var (vm, _) = await CreateAsync(new TextNoteBlock { Text = "t" }, formula);

        vm.BeginFormulaEdit(formula);
        Assert.Equal("x^2", formula.SourceDraft);
        formula.SourceDraft = "x^";
        formula.SourceDraft = "x^3";
        Assert.Equal("x^2", formula.Source); // drafts never touch the document
        Assert.False(vm.CanUndoDocumentOperation);
        Assert.True(await vm.CommitFormulaEditAsync(formula));
        Assert.Equal("x^3", formula.Source);

        await vm.UndoDocumentOperationAsync();
        var undone = vm.ActiveBlocks.OfType<FormulaNoteBlock>().Single();
        Assert.Equal((formula.Id, "x^2"), (undone.Id, undone.Source));
        Assert.False(vm.CanUndoDocumentOperation);
        await vm.RedoDocumentOperationAsync();
        Assert.Equal("x^3", vm.ActiveBlocks.OfType<FormulaNoteBlock>().Single().Source);
    }

    [Fact]
    public async Task UnchangedCommitAndCancel_RecordNothing()
    {
        var formula = new FormulaNoteBlock { Source = @"\alpha" };
        var (vm, _) = await CreateAsync(formula);

        vm.BeginFormulaEdit(formula);
        Assert.False(await vm.CommitFormulaEditAsync(formula));
        vm.BeginFormulaEdit(formula);
        formula.SourceDraft = @"\alpha + \beta";
        await vm.CancelFormulaEditAsync(formula);

        Assert.Equal(@"\alpha", formula.Source);
        Assert.Equal(@"\alpha", formula.SourceDraft);
        Assert.False(formula.IsEditing);
        Assert.False(vm.CanUndoDocumentOperation);
        Assert.Same(formula, vm.ActiveBlocks.OfType<FormulaNoteBlock>().Single());
    }

    [Fact]
    public async Task InvalidSource_IsCommittedExactlyAsTyped()
    {
        var formula = new FormulaNoteBlock { Source = "x" };
        var (vm, _) = await CreateAsync(formula);

        vm.BeginFormulaEdit(formula);
        await vm.CommitFormulaEditAsync(Type(formula, @"\frac{a}{  \unknowncommand"));

        Assert.Equal(@"\frac{a}{  \unknowncommand", formula.Source);
    }

    [Fact]
    public async Task CopyCutDelete_UseSourceTextAndStructuralHistory()
    {
        var before = new TextNoteBlock { Text = "before" };
        var formula = new FormulaNoteBlock { Source = @"\sqrt{x}" };
        var after = new TextNoteBlock { Text = "after", PreserveBoundaryBefore = true };
        var (vm, _) = await CreateAsync(before, formula, after);
        var clipboard = (RecordingClipboard)vm.GetType().GetField("_clipboardService",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(vm)!;

        vm.SelectFormula(formula);
        Assert.True(formula.IsSelected);
        vm.CopyFormula(formula);
        Assert.Equal(@"\sqrt{x}", clipboard.Text);
        Assert.Same(formula, vm.ActiveBlocks[1]);

        await vm.CutFormulaAsync(formula);
        Assert.Empty(vm.ActiveBlocks.OfType<FormulaNoteBlock>());
        Assert.Null(vm.SelectedFormulaBlock);
        await vm.UndoDocumentOperationAsync();
        var restored = vm.ActiveBlocks.OfType<FormulaNoteBlock>().Single();
        Assert.Equal((formula.Id, @"\sqrt{x}"), (restored.Id, restored.Source));
        Assert.Equal(1, vm.ActiveBlocks.IndexOf(restored));

        await vm.DeleteFormulaAsync(restored);
        Assert.Empty(vm.ActiveBlocks.OfType<FormulaNoteBlock>());
        await vm.UndoDocumentOperationAsync();
        await vm.RedoDocumentOperationAsync();
        Assert.Empty(vm.ActiveBlocks.OfType<FormulaNoteBlock>());
    }

    [Fact]
    public async Task FormulaAndImageSelection_AreExclusive()
    {
        var image = new ImageNoteBlock { AssetFileName = "a.png" };
        var formula = new FormulaNoteBlock { Source = "x" };
        var (vm, _) = await CreateAsync(image, formula);

        vm.SelectImage(image);
        vm.SelectFormula(formula);
        Assert.Null(vm.SelectedImageBlock);
        Assert.False(image.IsSelected);
        Assert.Same(formula, vm.SelectedFormulaBlock);

        vm.SelectImage(image);
        Assert.Null(vm.SelectedFormulaBlock);
        Assert.False(formula.IsSelected);
        vm.SelectFormula(formula);
        vm.SelectImage(null);
        Assert.Null(vm.SelectedFormulaBlock);
    }

    private static FormulaNoteBlock Type(FormulaNoteBlock formula, string draft)
    {
        formula.SourceDraft = draft;
        return formula;
    }

    private static IEnumerable<string> Shape(IEnumerable<NoteBlock> blocks) => blocks.Select(block => block switch
    {
        TextNoteBlock text => $"text:{text.Text}:{text.PreserveBoundaryBefore}",
        _ => "block"
    }).ToArray();

    private static string Simple(string shape) =>
        shape == "block" ? "formula" : shape.Split(':')[1];

    private static async Task<(NotesToolViewModel Vm, CountingStore Store)> CreateAsync(params NoteBlock[] blocks)
    {
        var note = new NoteDocument
        {
            Id = Guid.NewGuid(),
            Title = "Formula note",
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow,
            Blocks = new ObservableCollection<NoteBlock>(blocks)
        };
        var store = new CountingStore(new NotesStorageState { Notes = [note], LastOpenedNoteId = note.Id });
        var vm = new NotesToolViewModel(store, TimeSpan.FromHours(1),
            imageStore: new Images(), clipboardService: new RecordingClipboard());
        await vm.InitializeAsync();
        return (vm, store);
    }

    private sealed class RecordingClipboard : IClipboardService
    {
        public string? Text { get; private set; }
        public void SetText(string text) => Text = text;
    }

    private sealed class Images : INotesImageStore
    {
        private int _next;
        public Task<ManagedNoteImage> ImportPngAsync(byte[] pngBytes, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ManagedNoteImage($"i{++_next}.png", $"C:\\i{_next}.png", 10, 10));
        public Task<ManagedNoteImage> ImportFileAsync(string sourcePath, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public string GetAbsolutePath(string assetFileName) => assetFileName;
        public Task DeleteAsync(string assetFileName, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class CountingStore(NotesStorageState state) : INotesStore
    {
        public int SaveCount { get; private set; }
        public Task<NotesStorageState> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(state);
        public Task SaveAsync(NotesStorageState snapshot, CancellationToken cancellationToken = default)
        {
            SaveCount++;
            return Task.CompletedTask;
        }
    }
}
