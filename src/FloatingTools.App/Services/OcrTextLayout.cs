namespace FloatingTools.App.Services;

/// <summary>A line box as the recognizer returned it, before cleaning and ordering.</summary>
internal readonly record struct OcrRawLine(string Text, double Confidence, OcrBounds Bounds);

/// <summary>
/// Puts recognized line boxes into reading order and composes the final text. Boxes on the
/// same visual row are ordered left to right; when several rows are consistently split by
/// the same wide gap, the region is read as columns (each column top to bottom, left
/// column first). A vertical gap clearly larger than a line becomes a paragraph break, and
/// the indentation of code lines is kept. The bundled models recognize Latin script only,
/// so the order is left to right.
/// </summary>
internal static class OcrTextLayout
{
    internal static (string Text, IReadOnlyList<OcrTextLine> Lines) Compose(IEnumerable<OcrRawLine> rawLines)
    {
        var lines = rawLines
            .Select(raw => new OcrTextLine(OcrTextNormalizer.CleanLine(raw.Text), raw.Confidence, raw.Bounds))
            .Where(line => line.Text.Length > 0)
            .ToList();
        if (lines.Count == 0)
        {
            return (string.Empty, []);
        }

        var lineHeight = Median(lines.Select(line => line.Bounds.Height).Where(height => height > 0)) ?? 0;
        var rows = GroupRows(lines);
        var ordered = new List<OcrTextLine>(lines.Count);
        var composed = new List<OcrComposedLine>(lines.Count);
        var columns = FindColumnSplits(rows, lineHeight);
        if (columns.Count > 0)
        {
            for (var column = 0; column <= columns.Count; column++)
            {
                var columnLines = rows
                    .SelectMany(row => row)
                    .Where(line => ColumnOf(line, columns) == column)
                    .OrderBy(line => line.Bounds.Top)
                    .Select(line => new[] { line })
                    .ToList();
                AppendSequence(columnLines, lineHeight, ordered, composed, startsParagraph: column > 0);
            }
        }
        else
        {
            AppendSequence(rows, lineHeight, ordered, composed, startsParagraph: false);
        }

        return (OcrTextNormalizer.Compose(composed), ordered);
    }

    private static void AppendSequence(
        IReadOnlyList<IReadOnlyList<OcrTextLine>> rows,
        double lineHeight,
        List<OcrTextLine> ordered,
        List<OcrComposedLine> composed,
        bool startsParagraph)
    {
        if (rows.Count == 0) return;
        var left = rows.Min(row => row[0].Bounds.Left);
        var characterWidth = Median(rows
            .SelectMany(row => row)
            .Where(line => line.Text.Length >= 4 && line.Bounds.Width > 0)
            .Select(line => line.Bounds.Width / line.Text.Length)) ?? 0;
        double? previousBottom = null;
        foreach (var row in rows)
        {
            var top = row.Min(line => line.Bounds.Top);
            var bottom = row.Max(line => line.Bounds.Bottom);
            var paragraphBreak = previousBottom is { } priorBottom
                ? lineHeight > 0 && top - priorBottom > lineHeight * 0.75
                : startsParagraph && composed.Count > 0;
            var indent = characterWidth > 0
                ? (int)Math.Round((row[0].Bounds.Left - left) / characterWidth)
                : 0;
            composed.Add(new OcrComposedLine(
                string.Join(' ', row.Select(line => line.Text)),
                indent >= 2 ? Math.Min(indent, 40) : 0,
                paragraphBreak));
            ordered.AddRange(row);
            previousBottom = bottom;
        }
    }

    /// <summary>Rows of boxes that share a visual line (vertical overlap of at least half a box), top to bottom.</summary>
    private static List<IReadOnlyList<OcrTextLine>> GroupRows(List<OcrTextLine> lines)
    {
        var rows = new List<List<OcrTextLine>>();
        foreach (var line in lines.OrderBy(line => line.Bounds.CenterY).ThenBy(line => line.Bounds.Left))
        {
            var row = rows.LastOrDefault();
            if (row is not null && SharesRow(row, line))
            {
                row.Add(line);
            }
            else
            {
                rows.Add([line]);
            }
        }

        return rows
            .Select(row => (IReadOnlyList<OcrTextLine>)row.OrderBy(line => line.Bounds.Left).ToList())
            .ToList();
    }

    private static bool SharesRow(List<OcrTextLine> row, OcrTextLine line)
    {
        var top = row.Max(item => item.Bounds.Top);
        var bottom = row.Min(item => item.Bounds.Bottom);
        var overlap = Math.Min(bottom, line.Bounds.Bottom) - Math.Max(top, line.Bounds.Top);
        var smaller = Math.Min(row.Min(item => item.Bounds.Height), line.Bounds.Height);
        return smaller > 0 && overlap >= smaller * 0.5;
    }

    /// <summary>
    /// X positions that split at least three rows (and most rows with several boxes) with a
    /// gap wider than two line heights: the region holds side-by-side columns.
    /// </summary>
    private static List<double> FindColumnSplits(List<IReadOnlyList<OcrTextLine>> rows, double lineHeight)
    {
        if (lineHeight <= 0) return [];
        var multiBoxRows = rows.Where(row => row.Count > 1).ToList();
        if (multiBoxRows.Count < 3) return [];

        var candidates = new List<double>();
        foreach (var row in multiBoxRows)
        {
            for (var index = 1; index < row.Count; index++)
            {
                var gapStart = row[index - 1].Bounds.Right;
                var gapEnd = row[index].Bounds.Left;
                if (gapEnd - gapStart > lineHeight * 2) candidates.Add(gapEnd);
            }
        }

        var splits = new List<double>();
        foreach (var candidate in candidates.OrderBy(x => x))
        {
            if (splits.Count > 0 && Math.Abs(candidate - splits[^1]) <= lineHeight * 2) continue;
            var support = candidates.Count(x => Math.Abs(x - candidate) <= lineHeight * 2);
            if (support >= 3 && support * 2 >= multiBoxRows.Count) splits.Add(candidate - lineHeight);
        }

        // Every box must lie on one side of each split; a box spanning a split means a
        // full-width line (a heading), which is not a column layout.
        return splits.Any(split => rows.SelectMany(row => row)
            .Any(line => line.Bounds.Left < split && line.Bounds.Right > split + lineHeight))
            ? []
            : splits;
    }

    private static int ColumnOf(OcrTextLine line, List<double> splits)
    {
        var column = 0;
        while (column < splits.Count && line.Bounds.Left >= splits[column]) column++;
        return column;
    }

    private static double? Median(IEnumerable<double> values)
    {
        var sorted = values.OrderBy(value => value).ToArray();
        return sorted.Length == 0 ? null : sorted[sorted.Length / 2];
    }
}
