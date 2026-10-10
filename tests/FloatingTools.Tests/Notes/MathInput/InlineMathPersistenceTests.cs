using System.IO;
using System.Text.Json.Nodes;
using FloatingTools.App.Models;
using FloatingTools.App.Notes;
using FloatingTools.App.Notes.MathInput;
using FloatingTools.App.Services;

namespace FloatingTools.Tests.Notes.MathInput;

/// <summary>TextNoteBlock.MathInputs through notes.json, older builds and block operations.</summary>
public sealed class InlineMathPersistenceTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "FloatingTools.Tests", Guid.NewGuid().ToString("N"));
    private string NotesPath => Path.Combine(_directory, "notes.json");

    private const string Text = @"נחשב $\binom{4}{2}$ ואז $x^{2}$ ושוב $7x$";
    private static List<InlineMathInput> Inputs() => [new(@"\binom{4}{2}", "4בחירה2"), new("x^{2}", "xבריבוע"), new("7x", "7איקס")];

    private static NotesStorageState State(TextNoteBlock block)
    {
        var note = new NoteDocument { Id = Guid.NewGuid(), Title = "Math", Blocks = [block] };
        return new NotesStorageState { Notes = [note], LastOpenedNoteId = note.Id };
    }

    [Fact]
    public async Task TextWithoutMathInputs_IsSavedExactlyAsBefore()
    {
        await new JsonNotesStore(NotesPath).SaveAsync(State(new TextNoteBlock { Text = "plain $20" }));
        var json = await File.ReadAllTextAsync(NotesPath);
        Assert.DoesNotContain("mathInputs", json);
    }

    [Fact]
    public async Task MathInputs_RoundTripThroughNotesJson()
    {
        await new JsonNotesStore(NotesPath).SaveAsync(State(new TextNoteBlock { Text = Text, MathInputs = Inputs() }));
        var json = await File.ReadAllTextAsync(NotesPath);
        Assert.Contains("\"mathInputs\"", json);
        Assert.Contains("\"kind\": \"shorthand\"", json);

        var block = (TextNoteBlock)(await new JsonNotesStore(NotesPath).LoadAsync()).Notes.Single().Blocks.Single();
        Assert.Equal(Text, block.Text);
        Assert.Equal(Inputs(), block.MathInputs);
        Assert.Equal(["4בחירה2", "xבריבוע", "7איקס"],
            InlineMathText.Parse(block.Text, block.MathInputs).OfType<InlineFormulaSpan>().Select(formula => formula.EditableSource));
    }

    [Fact]
    public async Task OlderBuildDroppingMathInputs_LosesOnlyTheFriendlyOriginals()
    {
        // 1. This build writes Text + MathInputs.
        await new JsonNotesStore(NotesPath).SaveAsync(State(new TextNoteBlock { Text = Text, MathInputs = Inputs() }));

        // 2. An older build loads and saves: it keeps Text and drops the property it does not know.
        var document = JsonNode.Parse(await File.ReadAllTextAsync(NotesPath))!;
        var removed = 0;
        foreach (var block in document["notes"]!.AsArray().SelectMany(note => note!["blocks"]!.AsArray()))
            if (block!.AsObject().Remove("mathInputs")) removed++;
        Assert.Equal(1, removed);
        await File.WriteAllTextAsync(NotesPath, document.ToJsonString());

        // 3. This build loads again: every formula is still there, editable as its LaTeX.
        var reloaded = (TextNoteBlock)(await new JsonNotesStore(NotesPath).LoadAsync()).Notes.Single().Blocks.Single();
        Assert.Equal(Text, reloaded.Text);
        Assert.Null(reloaded.MathInputs);
        var formulas = InlineMathText.Parse(reloaded.Text, reloaded.MathInputs).OfType<InlineFormulaSpan>().ToList();
        Assert.Equal([@"\binom{4}{2}", "x^{2}", "7x"], formulas.Select(formula => formula.EditableSource));
        Assert.All(formulas, formula => Assert.Equal(MathInputKind.Latex, formula.Kind));
    }

    [Fact]
    public async Task UnknownInputKindFromANewerBuild_LoadsAndSavesUnchanged()
    {
        await new JsonNotesStore(NotesPath).SaveAsync(State(new TextNoteBlock
        {
            Text = "$x$",
            MathInputs = [new("x", "the letter x", "ai")]
        }));
        var store = new JsonNotesStore(NotesPath);
        var state = await store.LoadAsync();
        await store.SaveAsync(state);
        var block = (TextNoteBlock)(await new JsonNotesStore(NotesPath).LoadAsync()).Notes.Single().Blocks.Single();
        Assert.Equal([new InlineMathInput("x", "the letter x", "ai")], block.MathInputs);
    }

    // ------------------------------------------------------------------ block operations

    [Fact]
    public void SplittingABlock_GivesEachPartTheInputsOfItsFormulas()
    {
        var editor = new ActiveNoteEditor();
        var target = new TextNoteBlock { Text = Text, MathInputs = Inputs() };
        var note = new NoteDocument { Id = Guid.NewGuid(), Blocks = [target] };
        editor.Subscribe(note);
        var split = Text.IndexOf(" ואז", StringComparison.Ordinal);

        var result = editor.InsertFormulaIntoText(note, target, split, 0, 50)!;

        var texts = note.Blocks.OfType<TextNoteBlock>().ToList();
        Assert.Equal(2, texts.Count);
        Assert.Equal(@"נחשב $\binom{4}{2}$", texts[0].Text);
        Assert.Equal([new InlineMathInput(@"\binom{4}{2}", "4בחירה2")], texts[0].MathInputs);
        Assert.Equal([new InlineMathInput("x^{2}", "xבריבוע"), new InlineMathInput("7x", "7איקס")], texts[1].MathInputs);

        // Undo restores the original block with all its inputs.
        Assert.True(editor.TryPopUndoSnapshot(note, out var snapshot));
        editor.RestoreBlocks(note, snapshot.Blocks, _ => { });
        var restored = note.Blocks.OfType<TextNoteBlock>().Single();
        Assert.Equal(Text, restored.Text);
        Assert.Equal(Inputs(), restored.MathInputs);
        Assert.NotNull(result);
    }

    [Fact]
    public void JoiningBlocks_KeepsBothInputListsInOrder()
    {
        var editor = new ActiveNoteEditor();
        var first = new TextNoteBlock { Text = "$a$ ", MathInputs = [new("a", "A")] };
        var second = new TextNoteBlock { Text = "$b$", MathInputs = [new("b", "B")] };
        var note = new NoteDocument { Id = Guid.NewGuid(), Blocks = [first, second] };
        editor.Subscribe(note);

        editor.NormalizeTextBlocks(note);

        var joined = note.Blocks.OfType<TextNoteBlock>().Single();
        Assert.Equal("$a$ $b$", joined.Text);
        Assert.Equal([new InlineMathInput("a", "A"), new InlineMathInput("b", "B")], joined.MathInputs);
    }

    [Fact]
    public void CloningForUndo_CopiesTheInputs()
    {
        var editor = new ActiveNoteEditor();
        var block = new TextNoteBlock { Text = Text, MathInputs = Inputs() };
        var clone = (TextNoteBlock)editor.CloneBlock(block);
        Assert.Equal(block.MathInputs, clone.MathInputs);
        Assert.NotSame(block.MathInputs, clone.MathInputs);
        Assert.Null(((TextNoteBlock)editor.CloneBlock(new TextNoteBlock { Text = "x" })).MathInputs);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
