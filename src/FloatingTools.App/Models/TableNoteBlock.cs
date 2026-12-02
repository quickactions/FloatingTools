using System.Text.Json;
using System.Text.Json.Serialization;

namespace FloatingTools.App.Models;

/// <summary>
/// A table: rows of cells, the first row optionally a header. Each cell is an ordinary Notes
/// text block (<see cref="TextNoteBlock"/>), so a cell holds what a paragraph holds — text,
/// inline formulas, bold/italic/links/size/family and alignment — and is edited, saved, copied
/// and exported by the same code. The structure is replaced as a whole on a structural edit
/// (a row or column added or removed, the header changed: see <c>NoteTables</c>), so an undo
/// snapshot is simply a copy of the block; cell text is edited in place like any text block.
///
/// Additive to the format (no version change): a build without tables keeps the block as an
/// unknown block and writes it back unchanged. Rows of different lengths (a hand-edited or
/// newer file) are padded with empty cells when read, never cut.
/// </summary>
public sealed class TableNoteBlock : NoteBlock, IJsonOnDeserialized
{
    /// <summary>The first row is the table's header (drawn as one, exported as one).</summary>
    [JsonPropertyName("headerRow")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool HasHeaderRow { get; set; }

    [JsonPropertyName("rows")]
    public List<NoteTableRow> Rows { get; set; } = [];

    [JsonIgnore]
    public int ColumnCount => Rows.Count == 0 ? 0 : Rows.Max(row => row.Cells.Count);

    /// <summary>Every cell, row by row.</summary>
    [JsonIgnore]
    public IEnumerable<TextNoteBlock> Cells => Rows.SelectMany(row => row.Cells);

    void IJsonOnDeserialized.OnDeserialized() => Normalize();

    /// <summary>Missing lists become empty and short rows get empty cells, so every row has <see cref="ColumnCount"/> cells.</summary>
    public void Normalize()
    {
        Rows ??= [];
        Rows.RemoveAll(row => row is null);
        foreach (var row in Rows)
        {
            row.Cells ??= [];
            row.Cells.RemoveAll(cell => cell is null);
        }

        var columns = Math.Max(1, ColumnCount);
        foreach (var row in Rows)
            while (row.Cells.Count < columns) row.Cells.Add(new TextNoteBlock());
    }
}

/// <summary>One row of a <see cref="TableNoteBlock"/>.</summary>
public sealed class NoteTableRow
{
    public Guid Id { get; set; } = Guid.NewGuid();

    [JsonPropertyName("cells")]
    public List<TextNoteBlock> Cells { get; set; } = [];

    /// <summary>Properties written by a newer build: kept and written back unchanged.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}
