using System.Text;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.MathInput;
using FloatingTools.App.SharedUi.Direction;

namespace FloatingTools.App.Notes.Tables;

/// <summary>
/// Table structure as values: every operation returns a new <see cref="TableNoteBlock"/> (same
/// id) built from copies of the cells, so the editor can replace the block as one undoable
/// step and the old one stays intact in undo history. Nothing here touches a note.
/// </summary>
public static class NoteTables
{
    /// <summary>Most rows a table may have (larger imported tables stay text).</summary>
    public const int MaximumRows = 60;

    /// <summary>Most columns a table may have (larger imported tables stay text).</summary>
    public const int MaximumColumns = 10;

    /// <summary>Most cells in one table: every cell is an editor on screen.</summary>
    public const int MaximumCells = 360;

    /// <summary>Most characters in one imported cell (a longer cell keeps its table as text).</summary>
    public const int MaximumCellCharacters = 4000;

    public const int DefaultRows = 3;
    public const int DefaultColumns = 3;

    public static bool FitsLimits(int rows, int columns) =>
        rows is >= 1 and <= MaximumRows
        && columns is >= 1 and <= MaximumColumns
        && rows * columns <= MaximumCells;

    /// <summary>An empty table; its first row a header when <paramref name="headerRow"/>.</summary>
    public static TableNoteBlock Create(int rows = DefaultRows, int columns = DefaultColumns, bool headerRow = true)
    {
        if (!FitsLimits(rows, columns)) throw new ArgumentOutOfRangeException(nameof(rows), "The table is larger than Notes allows.");
        var table = new TableNoteBlock { HasHeaderRow = headerRow };
        for (var row = 0; row < rows; row++) table.Rows.Add(EmptyRow(columns));
        return table;
    }

    /// <summary>A table of the given cells (rows may differ in length: short rows are padded).</summary>
    public static TableNoteBlock FromCells(IEnumerable<IEnumerable<TextNoteBlock>> rows, bool headerRow)
    {
        var table = new TableNoteBlock { HasHeaderRow = headerRow };
        foreach (var cells in rows) table.Rows.Add(new NoteTableRow { Cells = cells.ToList() });
        table.Normalize();
        return table;
    }

    /// <summary>A deep copy: same ids, every cell copied with everything it carries.</summary>
    public static TableNoteBlock Copy(TableNoteBlock table) => new()
    {
        Id = table.Id,
        HasHeaderRow = table.HasHeaderRow,
        Rows = table.Rows.Select(CopyRow).ToList(),
        ExtensionData = Persistence.NotesCompatibility.Copy(table.ExtensionData)
    };

    public static TableNoteBlock InsertRow(TableNoteBlock table, int index)
    {
        if (!FitsLimits(table.Rows.Count + 1, table.ColumnCount)) return table;
        var copy = Copy(table);
        copy.Rows.Insert(Math.Clamp(index, 0, copy.Rows.Count), EmptyRow(copy.ColumnCount));
        return copy;
    }

    public static TableNoteBlock InsertColumn(TableNoteBlock table, int index)
    {
        if (!FitsLimits(table.Rows.Count, table.ColumnCount + 1)) return table;
        var copy = Copy(table);
        foreach (var row in copy.Rows) row.Cells.Insert(Math.Clamp(index, 0, row.Cells.Count), new TextNoteBlock());
        return copy;
    }

    /// <summary>Without that row; the last row is never removed (delete the table instead).</summary>
    public static TableNoteBlock RemoveRow(TableNoteBlock table, int index)
    {
        if (table.Rows.Count <= 1 || index < 0 || index >= table.Rows.Count) return table;
        var copy = Copy(table);
        copy.Rows.RemoveAt(index);
        if (index == 0) copy.HasHeaderRow = false; // the header itself was removed
        return copy;
    }

    /// <summary>Without that column; the last column is never removed (delete the table instead).</summary>
    public static TableNoteBlock RemoveColumn(TableNoteBlock table, int index)
    {
        if (table.ColumnCount <= 1 || index < 0 || index >= table.ColumnCount) return table;
        var copy = Copy(table);
        foreach (var row in copy.Rows)
            if (index < row.Cells.Count) row.Cells.RemoveAt(index);
        return copy;
    }

    public static TableNoteBlock WithHeaderRow(TableNoteBlock table, bool headerRow)
    {
        if (table.HasHeaderRow == headerRow) return table;
        var copy = Copy(table);
        copy.HasHeaderRow = headerRow;
        return copy;
    }

    /// <summary>The (row, column) of a cell, or null when it is not in the table.</summary>
    public static (int Row, int Column)? Locate(TableNoteBlock table, TextNoteBlock cell)
    {
        for (var row = 0; row < table.Rows.Count; row++)
        {
            var column = table.Rows[row].Cells.IndexOf(cell);
            if (column >= 0) return (row, column);
        }

        return null;
    }

    /// <summary>The cell at (row, column) of a table, or null.</summary>
    public static TextNoteBlock? CellAt(TableNoteBlock table, int row, int column) =>
        row >= 0 && row < table.Rows.Count && column >= 0 && column < table.Rows[row].Cells.Count
            ? table.Rows[row].Cells[column]
            : null;

    /// <summary>
    /// The table reads right to left (its first column on the right) when its text, taken
    /// together, does: the rule every Notes text block uses for its direction.
    /// </summary>
    public static bool IsRightToLeft(TableNoteBlock table) =>
        TextDirectionResolver.Resolve(string.Join('\n', table.Cells.Select(CellPlainText))).Direction == TextDirection.RightToLeft;

    /// <summary>True when no cell has any content.</summary>
    public static bool IsEmpty(TableNoteBlock table) => table.Cells.All(cell => cell.Text.Length == 0);

    /// <summary>
    /// The table as text other applications read as a table: one line per row, cells separated
    /// by tabs, formulas as $latex$ (a cell's own line breaks and tabs become spaces).
    /// </summary>
    public static string TabSeparatedText(TableNoteBlock table)
    {
        var text = new StringBuilder();
        foreach (var row in table.Rows)
        {
            if (text.Length > 0) text.Append("\r\n");
            text.Append(string.Join('\t', row.Cells.Select(CellPlainText)));
        }

        return text.ToString();
    }

    /// <summary>A cell's content on one line: prose with formulas as $latex$.</summary>
    public static string CellPlainText(TextNoteBlock cell)
    {
        var spans = InlineMathText.Parse(cell.Text, cell.MathInputs, cell.MathEscapes);
        var text = new StringBuilder();
        foreach (var span in spans)
        {
            text.Append(span switch
            {
                InlineFormulaSpan formula => "$" + formula.Latex + "$",
                InlineTextSpan prose => prose.Text,
                _ => string.Empty
            });
        }

        return string.Join(' ', text.ToString().Split(['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries));
    }

    private static NoteTableRow EmptyRow(int columns)
    {
        var row = new NoteTableRow();
        for (var column = 0; column < Math.Max(1, columns); column++) row.Cells.Add(new TextNoteBlock());
        return row;
    }

    private static NoteTableRow CopyRow(NoteTableRow row) => new()
    {
        Id = row.Id,
        Cells = row.Cells.Select(ActiveNoteEditor.CopyText).ToList(),
        ExtensionData = Persistence.NotesCompatibility.Copy(row.ExtensionData)
    };
}
