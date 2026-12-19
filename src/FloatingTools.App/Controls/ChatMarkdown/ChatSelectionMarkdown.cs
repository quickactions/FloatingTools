using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Documents;
using WpfList = System.Windows.Documents.List;
using WpfTable = System.Windows.Documents.Table;
using WpfTableCell = System.Windows.Documents.TableCell;
using WpfTableRow = System.Windows.Documents.TableRow;

namespace FloatingTools.App.Controls.ChatMarkdown;

/// <summary>
/// A selection that takes in table cells, as Markdown that reads back as the same lines and
/// tables: what Notes receives (from the clipboard or "Add selection to Notes"). Every literal
/// character is escaped, so selected text never turns into formatting. The first selected row
/// of a table becomes its header row, as Markdown tables always have one.
/// </summary>
public static class ChatSelectionMarkdown
{
    private sealed class Line
    {
        public StringBuilder Text { get; } = new();
    }

    private sealed class Cells(WpfTable table)
    {
        public WpfTable Table { get; } = table;
        public List<(WpfTableRow Row, int Column, StringBuilder Text)> Items { get; } = [];
    }

    /// <summary>Null unless the selection spans at least two cells of a table.</summary>
    public static string? WithTables(TextPointer start, TextPointer end)
    {
        if (start.CompareTo(end) >= 0) return null;
        var parts = new List<object>();
        var cells = new Dictionary<WpfTableCell, StringBuilder>();
        Line? line = null;

        // Between two cells of one table WPF highlights a block of columns, not a run of text.
        var from = Enclosing(start);
        var last = end; // such a block ends at its row's end, after the last highlighted cell
        while (last.Parent is WpfTableRow && last.GetNextContextPosition(LogicalDirection.Backward) is { } previous)
            last = previous;
        var to = Enclosing(last);
        (WpfTable Table, int Left, int Right)? block = from is not null && to is not null && TableOf(from) == TableOf(to)
            ? (TableOf(from), Math.Min(Column(from), Column(to)), Math.Max(Column(from), Column(to)))
            : null;

        bool Outside(WpfTableCell cell) => block is { } highlighted && TableOf(cell) == highlighted.Table
            && (Column(cell) < highlighted.Left || Column(cell) > highlighted.Right);

        StringBuilder CellText(WpfTableCell cell)
        {
            if (cells.TryGetValue(cell, out var existing)) return existing;
            if (Outside(cell)) return new StringBuilder();
            var row = (WpfTableRow)cell.Parent;
            var table = TableOf(cell);
            if (parts.LastOrDefault() is not Cells current || current.Table != table)
                parts.Add(current = new Cells(table));
            var text = new StringBuilder();
            current.Items.Add((row, Column(cell), text));
            line = null;
            return cells[cell] = text;
        }

        StringBuilder Target(TextPointer at)
        {
            if (Enclosing(at) is { } cell) return CellText(cell);
            if (line is null) parts.Add(line = new Line());
            return line.Text;
        }

        // A selection that begins inside a cell never passes that cell's start.
        if (Enclosing(start) is { } first) CellText(first);

        for (var position = start; position is not null && position.CompareTo(end) < 0;
             position = position.GetNextContextPosition(LogicalDirection.Forward))
        {
            switch (position.GetPointerContext(LogicalDirection.Forward))
            {
                case TextPointerContext.Text:
                {
                    var run = position.GetTextInRun(LogicalDirection.Forward);
                    var remaining = position.GetOffsetToPosition(end);
                    Target(position).Append(Escape(remaining < run.Length ? run[..remaining] : run));
                    break;
                }
                case TextPointerContext.EmbeddedElement:
                    if (ChatSelectionText.Formula(position.GetAdjacentElement(LogicalDirection.Forward)) is { } formula)
                    {
                        var source = "$" + formula.Latex.ReplaceLineEndings(" ") + "$";
                        Target(position).Append(formula.Rendered ? EscapeBarePipes(source) : Escape(source));
                    }

                    break;
                case TextPointerContext.ElementStart:
                    switch (position.GetAdjacentElement(LogicalDirection.Forward))
                    {
                        // Empty cells count: they keep the columns in place.
                        case WpfTableCell cell when cell.ContentStart.CompareTo(end) < 0:
                            CellText(cell);
                            break;
                        case Paragraph or BlockUIContainer or LineBreak:
                            var inside = Enclosing(position.GetPositionAtOffset(1, LogicalDirection.Forward) ?? position);
                            if (inside is null) line = null;
                            else if (cells.TryGetValue(inside, out var text) && text.Length > 0) text.Append(' ');
                            break;
                        case ListItem item when item.Parent is WpfList list:
                            parts.Add(line = new Line());
                            line.Text.Append(Escape(list.MarkerStyle == TextMarkerStyle.Decimal
                                ? (list.StartIndex + list.ListItems.TakeWhile(other => other != item).Count())
                                    .ToString(CultureInfo.InvariantCulture) + ". "
                                : "- "));
                            position = item.Blocks.FirstBlock?.ContentStart ?? position;
                            break;
                    }

                    break;
            }
        }

        if (cells.Count < 2) return null;
        return string.Join("\n\n", parts.Select(part => part is Cells table
                ? Markdown(table)
                : ((Line)part).Text.ToString().Trim())
            .Where(text => text.Length > 0));
    }

    private static string Markdown(Cells cells)
    {
        var left = cells.Items.Min(item => item.Column);
        var columns = cells.Items.Max(item => item.Column) - left + 1;
        var rows = cells.Items.GroupBy(item => item.Row).Select(row =>
        {
            var texts = Enumerable.Repeat(string.Empty, columns).ToArray();
            foreach (var item in row) texts[item.Column - left] = item.Text.ToString().Trim();
            return "| " + string.Join(" | ", texts) + " |";
        }).ToList();
        rows.Insert(1, "|" + string.Concat(Enumerable.Repeat(" --- |", columns)));
        return string.Join("\n", rows);
    }

    private static WpfTable TableOf(WpfTableCell cell) => (WpfTable)((TableRowGroup)((WpfTableRow)cell.Parent).Parent).Parent;

    private static int Column(WpfTableCell cell) => ((WpfTableRow)cell.Parent).Cells.IndexOf(cell);

    private static WpfTableCell? Enclosing(TextPointer position)
    {
        for (DependencyObject? at = position.Parent; at is TextElement element; at = element.Parent)
            if (element is WpfTableCell cell) return cell;
        return null;
    }

    private static string Escape(string text)
    {
        var result = new StringBuilder(text.Length);
        foreach (var character in text)
        {
            switch (character)
            {
                // Never "\(" or "\[": before parsing those are read as math delimiters.
                case '\\': result.Append("&#92;"); break;
                case '[': result.Append("&#91;"); break;
                case ']': result.Append("&#93;"); break;
                case '(' or ')': result.Append(character); break;
                case '<': result.Append("&lt;"); break;
                case '&': result.Append("&amp;"); break;
                default:
                    if (char.IsAscii(character) && (char.IsPunctuation(character) || char.IsSymbol(character))) result.Append('\\');
                    result.Append(character);
                    break;
            }
        }

        return result.ToString();
    }

    // "|A|" inside a formula would end the table cell.
    private static string EscapeBarePipes(string source)
    {
        var result = new StringBuilder(source.Length);
        for (var index = 0; index < source.Length; index++)
        {
            if (source[index] == '|' && (index == 0 || source[index - 1] != '\\')) result.Append('\\');
            result.Append(source[index]);
        }

        return result.ToString();
    }
}
