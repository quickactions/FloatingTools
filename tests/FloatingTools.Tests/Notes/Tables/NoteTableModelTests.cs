using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using FloatingTools.App.Models;
using FloatingTools.App.Notes;
using FloatingTools.App.Notes.Formatting;
using FloatingTools.App.Notes.Tables;
using FloatingTools.App.Services;

namespace FloatingTools.Tests.Notes.Tables;

/// <summary>
/// Native Notes tables: the structure operations (values, never mutating the table they read),
/// saving and reopening through the real store (cells keep formulas and formatting, rows of
/// different lengths are padded, unknown properties survive), the editor's undo steps, and the
/// guard that keeps table cells out of operations meant for a note's own text blocks.
/// </summary>
public sealed class NoteTableModelTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "FloatingTools.Tests", "tables-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    private static TableNoteBlock Table(params string[][] rows) =>
        NoteTables.FromCells(rows.Select(row => row.Select(text => new TextNoteBlock { Text = text })), headerRow: true);

    private static string[][] Texts(TableNoteBlock table) =>
        table.Rows.Select(row => row.Cells.Select(cell => cell.Text).ToArray()).ToArray();

    // ------------------------------------------------------------------ structure

    [Fact]
    public void ANewTable_HasAHeaderRowAndThreeByThreeEmptyCells()
    {
        var table = NoteTables.Create();

        Assert.True(table.HasHeaderRow);
        Assert.Equal(3, table.Rows.Count);
        Assert.Equal(3, table.ColumnCount);
        Assert.True(NoteTables.IsEmpty(table));
        Assert.Equal(9, table.Cells.Select(cell => cell.Id).Distinct().Count());
    }

    [Fact]
    public void RowsAndColumns_AreAddedAndRemovedWhereAsked_TheOriginalIsUntouched()
    {
        var table = Table(["A", "B"], ["1", "2"]);

        var withRow = NoteTables.InsertRow(table, 1);
        Assert.Equal([["A", "B"], ["", ""], ["1", "2"]], Texts(withRow));
        Assert.Equal([["A", "B"], ["1", "2"]], Texts(table)); // a value: the table it read is unchanged
        Assert.Equal(table.Id, withRow.Id);

        var withColumn = NoteTables.InsertColumn(withRow, 0);
        Assert.Equal([["", "A", "B"], ["", "", ""], ["", "1", "2"]], Texts(withColumn));

        var lessColumn = NoteTables.RemoveColumn(withColumn, 2);
        Assert.Equal([["", "A"], ["", ""], ["", "1"]], Texts(lessColumn));

        var lessRow = NoteTables.RemoveRow(lessColumn, 1);
        Assert.Equal([["", "A"], ["", "1"]], Texts(lessRow));
        Assert.True(lessRow.HasHeaderRow);

        // Removing the header row itself leaves a table without one.
        Assert.False(NoteTables.RemoveRow(lessRow, 0).HasHeaderRow);
    }

    [Fact]
    public void TheLastRowOrColumn_IsNeverRemoved_AndLimitsAreKept()
    {
        var single = Table(["only"]);
        Assert.Same(single, NoteTables.RemoveRow(single, 0));
        Assert.Same(single, NoteTables.RemoveColumn(single, 0));

        var wide = NoteTables.Create(2, NoteTables.MaximumColumns);
        Assert.Same(wide, NoteTables.InsertColumn(wide, 0));
        var tall = NoteTables.Create(NoteTables.MaximumRows, 2);
        Assert.Same(tall, NoteTables.InsertRow(tall, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => NoteTables.Create(NoteTables.MaximumRows + 1, 1));
        Assert.False(NoteTables.FitsLimits(NoteTables.MaximumRows, NoteTables.MaximumColumns)); // more cells than allowed
    }

    [Fact]
    public void TheHeaderRow_CanBeTurnedOnAndOff()
    {
        var table = Table(["A"], ["1"]);
        var plain = NoteTables.WithHeaderRow(table, false);
        Assert.False(plain.HasHeaderRow);
        Assert.Same(plain, NoteTables.WithHeaderRow(plain, false));
        Assert.True(NoteTables.WithHeaderRow(plain, true).HasHeaderRow);
    }

    [Fact]
    public void ACopy_IsDeep_AndCarriesFormulasFormattingAndNewerData()
    {
        var cell = BoldCell("bold $x^2$");
        cell.ExtensionData = new Dictionary<string, JsonElement> { ["future"] = JsonSerializer.SerializeToElement(1) };
        var table = NoteTables.FromCells([[cell]], headerRow: false);
        table.Rows[0].ExtensionData = new Dictionary<string, JsonElement> { ["height"] = JsonSerializer.SerializeToElement(40) };

        var copy = NoteTables.Copy(table);
        var copied = copy.Rows[0].Cells[0];

        Assert.NotSame(cell, copied);
        Assert.Equal(cell.Id, copied.Id);
        Assert.Equal(cell.Text, copied.Text);
        Assert.Same(cell.Formatting, copied.Formatting);
        Assert.True(copied.ExtensionData!.ContainsKey("future"));
        Assert.True(copy.Rows[0].ExtensionData!.ContainsKey("height"));
        copied.Text = "changed";
        Assert.Equal("bold $x^2$", cell.Text);
    }

    [Fact]
    public void TabSeparatedText_IsOneLinePerRow_FormulasAsLatex()
    {
        var table = Table(["Name", "Value"], ["Area", "$\\pi r^2$"], ["two\nlines", "a\tb"]);

        Assert.Equal("Name\tValue\r\nArea\t$\\pi r^2$\r\ntwo lines\ta b", NoteTables.TabSeparatedText(table));
    }

    [Fact]
    public void AHebrewTable_ReadsRightToLeft_AnEnglishOneLeftToRight()
    {
        Assert.True(NoteTables.IsRightToLeft(Table(["שם", "ערך"], ["שטח", "גדול"])));
        Assert.False(NoteTables.IsRightToLeft(Table(["Name", "Value"], ["שטח", "big area"])));
    }

    // ------------------------------------------------------------------ saving and reopening

    [Fact]
    public async Task ATable_IsSavedAndReopened_WithItsCellsFormulasFormattingAndHeader()
    {
        var table = Table(["Name", "Formula"], ["Area", "$\\pi r^2$"]);
        table.Rows[1].Cells[0] = BoldCell("bold");
        var note = Note(new TextNoteBlock { Text = "Before" }, table, new TextNoteBlock { Text = "After" });
        var path = Path.Combine(_directory, "notes.json");
        await new JsonNotesStore(path).SaveAsync(new NotesStorageState { Notes = [note] });

        var json = await File.ReadAllTextAsync(path);
        Assert.Contains("\"$type\": \"table\"", json);
        var reopened = Assert.Single((await new JsonNotesStore(path).LoadAsync()).Notes);

        Assert.Equal(3, reopened.Blocks.Count);
        var loaded = Assert.IsType<TableNoteBlock>(reopened.Blocks[1]);
        Assert.Equal(table.Id, loaded.Id);
        Assert.True(loaded.HasHeaderRow);
        Assert.Equal([["Name", "Formula"], ["bold", "$\\pi r^2$"]], Texts(loaded));
        Assert.NotNull(loaded.Rows[1].Cells[0].Formatting);
        Assert.True(TextBlockFormatting.Resolve(loaded.Rows[1].Cells[0], out _).Marks.Any(mark => mark.Type == NoteMarkKind.Bold));
        Assert.Equal("After", Assert.IsType<TextNoteBlock>(reopened.Blocks[2]).Text);
    }

    [Fact]
    public async Task ASavedNoteWithATable_OpensInNotes_WithTheTable()
    {
        var note = Note(new TextNoteBlock { Text = "Above" }, Table(["A", "B"], ["1", "2"]));
        var path = Path.Combine(_directory, "notes.json");
        var store = new JsonNotesStore(path);
        await store.SaveAsync(new NotesStorageState { Notes = [note], LastOpenedNoteId = note.Id });

        var notes = new FloatingTools.App.ViewModels.NotesToolViewModel(store, TimeSpan.Zero);
        await notes.InitializeAsync();

        Assert.Equal(note.Id, notes.ActiveNote?.Id);
        var table = Assert.Single(notes.ActiveBlocks.OfType<TableNoteBlock>());
        Assert.Equal([["A", "B"], ["1", "2"]], Texts(table));
    }

    [Fact]
    public async Task RowsOfDifferentLengths_ArePadded_UnknownPropertiesAreKept_NothingIsCut()
    {
        var path = Path.Combine(_directory, "notes.json");
        Directory.CreateDirectory(_directory);
        var id = Guid.NewGuid();
        await File.WriteAllTextAsync(path, $$"""
            {
              "formatVersion": "1.2",
              "notes": [
                {
                  "id": "{{id}}",
                  "title": "Ragged",
                  "hasManualTitle": true,
                  "blocks": [
                    {
                      "$type": "table",
                      "id": "{{Guid.NewGuid()}}",
                      "rows": [
                        { "id": "{{Guid.NewGuid()}}", "cells": [ { "text": "a" }, { "text": "b" }, { "text": "c" } ], "futureRow": true },
                        { "id": "{{Guid.NewGuid()}}", "cells": [ { "text": "only" } ] },
                        { "id": "{{Guid.NewGuid()}}" }
                      ],
                      "futureTable": { "widths": [1, 2, 3] }
                    }
                  ]
                }
              ]
            }
            """);

        var note = Assert.Single((await new JsonNotesStore(path).LoadAsync()).Notes);
        var table = Assert.IsType<TableNoteBlock>(note.Blocks[0]);

        Assert.Equal([["a", "b", "c"], ["only", "", ""], ["", "", ""]], Texts(table));
        Assert.False(table.HasHeaderRow);
        Assert.True(table.ExtensionData!.ContainsKey("futureTable"));
        Assert.True(table.Rows[0].ExtensionData!.ContainsKey("futureRow"));

        await new JsonNotesStore(path).SaveAsync(new NotesStorageState { Notes = [note] });
        var json = await File.ReadAllTextAsync(path);
        Assert.Contains("futureTable", json);
        Assert.Contains("futureRow", json);
    }

    [Fact]
    public void ANoteWithOnlyATable_IsWorthSaving()
    {
        var note = Note(NoteTables.Create());
        Assert.True(FloatingTools.App.ViewModels.NotesToolViewModel.ShouldPersist(note));
    }

    [Fact]
    public void ANoteStartingWithATable_TakesItsTitleFromTheFirstCellWithText()
    {
        var note = Note(Table(["", "Prices"], ["Apple", "3"]));
        note.HasManualTitle = false;
        Assert.Equal("Prices", NoteTitlePolicy.AutomaticTitle(note));
    }

    [Fact]
    public void FindInNote_SearchesCellsInReadingOrder()
    {
        var table = Table(["alpha", "beta"], ["gamma", "alpha"]);
        var blocks = new NoteBlock[] { new TextNoteBlock { Text = "alpha first" }, table };

        var matches = NoteTextSearch.Find(blocks, "alpha");

        Assert.Equal(3, matches.Count);
        Assert.Same(blocks[0], matches[0].Block);
        Assert.Same(table.Rows[0].Cells[0], matches[1].Block);
        Assert.Same(table.Rows[1].Cells[1], matches[2].Block);
    }

    // ------------------------------------------------------------------ editing and undo

    [Fact]
    public void AStructuralEdit_IsOneUndoStep_AndRedoBringsItBack()
    {
        var editor = new ActiveNoteEditor();
        var table = Table(["A", "B"], ["1", "2"]);
        var note = Note(new TextNoteBlock { Text = "x" }, table);
        editor.Subscribe(note);

        var wider = NoteTables.InsertColumn(table, 2);
        Assert.NotNull(editor.ReplaceTable(note, table, wider, 30));
        Assert.Same(wider, note.Blocks[1]);
        Assert.True(editor.CanUndoDocumentOperation(note));

        Assert.True(editor.TryUndoDocumentOperation(note, _ => { }));
        var restored = Assert.IsType<TableNoteBlock>(note.Blocks[1]);
        Assert.Equal([["A", "B"], ["1", "2"]], Texts(restored));

        Assert.True(editor.TryRedoDocumentOperation(note, _ => { }));
        Assert.Equal(3, Assert.IsType<TableNoteBlock>(note.Blocks[1]).ColumnCount);
    }

    [Fact]
    public void DeletingATable_CanBeUndone_WithEveryCell()
    {
        var editor = new ActiveNoteEditor();
        var table = Table(["A", "B"], ["$x$", "2"]);
        var note = Note(table);
        editor.Subscribe(note);

        Assert.NotNull(editor.DeleteTable(note, table, 30));
        Assert.DoesNotContain(note.Blocks, block => block is TableNoteBlock);
        Assert.Contains(note.Blocks, block => block is TextNoteBlock); // the note stays editable

        Assert.True(editor.TryUndoDocumentOperation(note, _ => { }));
        Assert.Equal([["A", "B"], ["$x$", "2"]], Texts(Assert.IsType<TableNoteBlock>(note.Blocks.Single(block => block is TableNoteBlock))));
    }

    [Fact]
    public void TypingInACell_IsAnEditOfTheNote_AndMakesAnEarlierStructuralStepStale()
    {
        var editor = new ActiveNoteEditor();
        var table = Table(["A"], ["1"]);
        var note = Note(table);
        editor.Subscribe(note);
        var mutated = 0;
        editor.NoteMutated += _ => mutated++;

        var taller = NoteTables.InsertRow(table, 2);
        editor.ReplaceTable(note, table, taller, 30);
        Assert.True(editor.CanUndoDocumentOperation(note));

        taller.Rows[2].Cells[0].Text = "typed"; // what a cell editor does
        Assert.Equal(1, mutated);
        Assert.False(editor.CanUndoDocumentOperation(note)); // the cell's own text history owns undo now
    }

    [Fact]
    public void ACell_IsNeverTakenForOneOfTheNotesOwnTextBlocks()
    {
        var editor = new ActiveNoteEditor();
        var table = Table(["A"], ["1"]);
        var note = Note(new TextNoteBlock { Text = "para" }, table);
        editor.Subscribe(note);
        var cell = table.Rows[0].Cells[0];

        Assert.False(editor.TryGetOwner(cell, out _));
        Assert.Null(editor.InsertTableIntoText(note, cell, 0, 0, NoteTables.Create(), 30));
        Assert.Null(editor.InsertDocumentIntoText(note, cell, 0, 0, new DocumentNoteBlock(), 30));
        Assert.Equal(2, note.Blocks.Count);
    }

    [Fact]
    public void ATableInsertedIntoText_SplitsTheTextAroundIt()
    {
        var editor = new ActiveNoteEditor();
        var text = new TextNoteBlock { Text = "before\nafter" };
        var note = Note(text);
        editor.Subscribe(note);

        var result = editor.InsertTableIntoText(note, text, "before\n".Length, 0, NoteTables.Create(), 30);

        Assert.NotNull(result);
        Assert.Equal(3, note.Blocks.Count);
        Assert.Equal("before", Assert.IsType<TextNoteBlock>(note.Blocks[0]).Text);
        Assert.Same(result!.Table, note.Blocks[1]);
        Assert.Equal("after", Assert.IsType<TextNoteBlock>(note.Blocks[2]).Text);
        Assert.True(editor.TryUndoDocumentOperation(note, _ => { }));
        Assert.Equal("before\nafter", Assert.IsType<TextNoteBlock>(Assert.Single(note.Blocks)).Text);
    }

    [Fact]
    public void UndoingManyTimes_DoesNotKeepTheReplacedBlocksTracked()
    {
        var editor = new ActiveNoteEditor();
        var (note, replaced) = ReplaceAndUndo(editor, steps: 5);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        // The undo history holds copies; the blocks (and cells) the note showed before each undo are released.
        var alive = replaced.Select((reference, index) => (reference, index)).Where(pair => pair.reference.IsAlive).Select(pair => $"#{pair.index} {pair.reference.Target}").ToList();
        Assert.True(alive.Count == 0, $"still alive of {replaced.Count}: " + string.Join(", ", alive));
        GC.KeepAlive(editor);
        GC.KeepAlive(note);
    }

    // A separate frame: Debug code keeps locals and temporaries alive to the end of their method.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static (NoteDocument Note, List<WeakReference> Replaced) ReplaceAndUndo(ActiveNoteEditor editor, int steps)
    {
        var note = Note(Table(["A"], ["1"]));
        editor.Subscribe(note);
        var replaced = new List<WeakReference>();
        for (var step = 0; step < steps; step++)
        {
            var current = (TableNoteBlock)note.Blocks[0];
            var replacement = NoteTables.InsertRow(current, 0);
            editor.ReplaceTable(note, current, replacement, 30);
            editor.TryUndoDocumentOperation(note, _ => { });
            replaced.Add(new WeakReference(current));
            replaced.Add(new WeakReference(replacement));
            replaced.AddRange(replacement.Cells.Select(cell => new WeakReference(cell)));
        }

        return (note, replaced);
    }

    internal static TextNoteBlock BoldCell(string text)
    {
        var cell = new TextNoteBlock { Text = text };
        cell.Formatting = NoteTextFormatting.From(
            TextFormatting.Create([new NoteTextMark { Kind = "bold", Start = 0, Length = 4 }], [], TextUnits.FromBlock(cell)),
            cell.Text, false);
        return cell;
    }

    internal static NoteDocument Note(params NoteBlock[] blocks) => new()
    {
        Id = Guid.NewGuid(),
        Title = "Table note",
        HasManualTitle = true,
        Blocks = new ObservableCollection<NoteBlock>(blocks)
    };
}
