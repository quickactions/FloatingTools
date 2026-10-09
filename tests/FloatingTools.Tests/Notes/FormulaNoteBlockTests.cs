using System.Collections.ObjectModel;
using System.IO;
using FloatingTools.App.Models;
using FloatingTools.App.Notes;
using FloatingTools.App.Services;
using FloatingTools.App.ViewModels;

namespace FloatingTools.Tests.Notes;

/// <summary>Formula blocks as persisted document content.</summary>
public sealed class FormulaNoteBlockTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(), "FloatingTools.Tests", Guid.NewGuid().ToString("N"));

    private string NotesPath => Path.Combine(_directory, "notes.json");

    [Fact]
    public async Task MixedDocument_RoundTripsFormulaSourceSyntaxIdAndOrder()
    {
        var first = new FormulaNoteBlock { Source = @"\frac{a}{b}" };
        var second = new FormulaNoteBlock { Source = "x^2", Syntax = "latex" };
        var links = new LinkListNoteBlock();
        links.Items.Add(new NoteLinkItem { Url = "https://example.com", DisplayName = "Example" });
        var note = Note(
            new TextNoteBlock { Text = "Before" },
            first,
            new ImageNoteBlock { AssetFileName = "a.png", NaturalWidth = 10, NaturalHeight = 10, DisplayWidth = 10 },
            links,
            second,
            new TextNoteBlock { Text = "After", PreserveBoundaryBefore = true });
        var store = new JsonNotesStore(NotesPath);

        await store.SaveAsync(new NotesStorageState { Notes = [note], LastOpenedNoteId = note.Id });
        var json = await File.ReadAllTextAsync(NotesPath);
        var restored = Assert.Single((await new JsonNotesStore(NotesPath).LoadAsync()).Notes);

        Assert.Equal(
            ["text", "formula", "image", "linkList", "formula", "text"],
            restored.Blocks.Select(block => block switch
            {
                TextNoteBlock => "text",
                FormulaNoteBlock => "formula",
                ImageNoteBlock => "image",
                LinkListNoteBlock => "linkList",
                _ => "?"
            }));
        var formulas = restored.Blocks.OfType<FormulaNoteBlock>().ToArray();
        Assert.Equal((first.Id, @"\frac{a}{b}", "latex"), (formulas[0].Id, formulas[0].Source, formulas[0].Syntax));
        Assert.Equal((second.Id, "x^2"), (formulas[1].Id, formulas[1].Source));
        Assert.Contains("\"$type\": \"formula\"", json);
        Assert.Contains("\"source\": \"\\\\frac{a}{b}\"", json);
        Assert.Contains("\"syntax\": \"latex\"", json);
    }

    [Fact]
    public async Task TransientFormulaState_IsNeverPersisted()
    {
        var formula = new FormulaNoteBlock
        {
            Source = "x", IsSelected = true, IsEditing = true, SourceDraft = "draft"
        };
        await new JsonNotesStore(NotesPath).SaveAsync(new NotesStorageState { Notes = [Note(formula)] });

        var json = await File.ReadAllTextAsync(NotesPath);

        Assert.DoesNotContain("draft", json);
        Assert.DoesNotContain("isEditing", json);
        Assert.DoesNotContain("isSelected", json);
        Assert.DoesNotContain("sourceDraft", json);
        Assert.DoesNotContain("isLatex", json);
    }

    [Theory]
    [InlineData("\"syntax\": \"asciimath\",", "asciimath")]
    [InlineData("\"syntax\": \"mathml-2030\",", "mathml-2030")]
    [InlineData("", "latex")]
    [InlineData("\"syntax\": null,", "latex")]
    public async Task UnknownOrMissingSyntax_LoadsAndKeepsTheSource(string syntaxProperty, string expected)
    {
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(NotesPath, $$"""
            { "notes": [ { "id": "6f1c2c8e-8c39-4d43-9a3e-1b1c2d3e4f50", "title": "T",
              "blocks": [ { "$type": "formula", "id": "1a2b3c4d-0000-4000-8000-000000000002",
                            {{syntaxProperty}} "source": "a ` b" } ] } ] }
            """);

        var formula = Assert.IsType<FormulaNoteBlock>(
            Assert.Single(Assert.Single((await new JsonNotesStore(NotesPath).LoadAsync()).Notes).Blocks));

        Assert.Equal(expected, formula.Syntax);
        Assert.Equal(expected == "latex", formula.IsLatex);
        Assert.Equal("a ` b", formula.Source);
    }

    [Fact]
    public void NullSource_BecomesEmptyText()
    {
        var formula = new FormulaNoteBlock { Source = null! };
        Assert.Equal(string.Empty, formula.Source);
    }

    [Fact]
    public void Clone_PreservesIdSourceAndSyntaxButNotEditingState()
    {
        var formula = new FormulaNoteBlock
        {
            Source = @"\sqrt{x}", Syntax = "asciimath", IsSelected = true, IsEditing = true, SourceDraft = "d"
        };

        var clone = Assert.IsType<FormulaNoteBlock>(new ActiveNoteEditor(TimeSpan.FromHours(1)).CloneBlock(formula));

        Assert.NotSame(formula, clone);
        Assert.Equal((formula.Id, @"\sqrt{x}", "asciimath"), (clone.Id, clone.Source, clone.Syntax));
        Assert.False(clone.IsSelected);
        Assert.False(clone.IsEditing);
        Assert.Equal(string.Empty, clone.SourceDraft);
    }

    [Fact]
    public async Task FormulaOnlyNote_IsMeaningfulAcrossLoadAndInitialize()
    {
        var formulaOnly = Note(new FormulaNoteBlock { Source = "E = mc^2" });
        var emptyFormula = Note(new FormulaNoteBlock());
        await new JsonNotesStore(NotesPath).SaveAsync(
            new NotesStorageState { Notes = [formulaOnly, emptyFormula], LastOpenedNoteId = formulaOnly.Id });

        var loaded = await new JsonNotesStore(NotesPath).LoadAsync();
        Assert.Equal([formulaOnly.Id], loaded.Notes.Select(note => note.Id));

        var vm = new NotesToolViewModel(new JsonNotesStore(NotesPath), TimeSpan.FromHours(1));
        await vm.InitializeAsync();
        Assert.Equal(formulaOnly.Id, vm.ActiveNote!.Id);
        Assert.Equal("E = mc^2", vm.ActiveBlocks.OfType<FormulaNoteBlock>().Single().Source);
        Assert.Contains("E = mc^2", await File.ReadAllTextAsync(NotesPath));
    }

    [Fact]
    public async Task Search_MatchesFormulaSourceAsPlainText()
    {
        var withFormula = Note(new TextNoteBlock { Text = "Notes" }, new FormulaNoteBlock { Source = @"\frac{a}{b}" });
        withFormula.Title = "Algebra";
        var other = Note(new TextNoteBlock { Text = "Shopping" }, new FormulaNoteBlock { Source = @"\sqrt{2}" });
        other.Title = "Other";
        await new JsonNotesStore(NotesPath).SaveAsync(new NotesStorageState { Notes = [withFormula, other] });
        var vm = new NotesToolViewModel(new JsonNotesStore(NotesPath), TimeSpan.FromHours(1));
        await vm.InitializeAsync();

        vm.SearchQuery = "frac";
        Assert.Equal([withFormula.Id], vm.FilteredNotes.Select(note => note.Id));
        vm.SearchQuery = "integral";
        Assert.Empty(vm.FilteredNotes);
    }

    private static NoteDocument Note(params NoteBlock[] blocks) => new()
    {
        Id = Guid.NewGuid(),
        Title = "Note",
        HasManualTitle = false,
        CreatedAt = DateTimeOffset.UtcNow,
        UpdatedAt = DateTimeOffset.UtcNow,
        Blocks = new ObservableCollection<NoteBlock>(blocks)
    };

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
