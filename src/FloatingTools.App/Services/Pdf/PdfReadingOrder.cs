using System.Text;
using System.Windows;

namespace FloatingTools.App.Services.Pdf;

/// <summary>A PDFium character with its box on the page (page fractions, top-left origin, as displayed).</summary>
public readonly record struct PdfPositionedChar(int Index, char Char, Rect Box);

/// <summary>
/// Rebuilds a page's reading order from where its characters are, for pages with right-to-left
/// text (N13). PDFium's own text order is heuristic: it suits PDFs whose glyphs are stored in
/// visual order (most writers), but splits right-to-left lines stored in logical order — as the
/// Notes exporter writes them — into reversed pieces, and scrambles digits next to Hebrew. Here
/// characters are grouped into lines by position (top to bottom), ordered left to right within a
/// line, and each line is turned from visual into logical order: a line whose strong letters are
/// mostly Hebrew/Arabic reads right to left with Latin words and numbers kept left to right; a
/// left-to-right line keeps Hebrew phrases right to left (numbers inside them left to right).
/// Spaces come from gaps between glyphs. Each output character knows its PDFium index, so
/// highlights still use PDFium's exact rectangles. Lines are joined with '\n'. This is a
/// practical inverse of the Unicode bidi algorithm for display text, not a full layout engine:
/// side-by-side columns with shared baselines read as one line.
/// </summary>
public static class PdfReadingOrder
{
    public static bool IsRightToLeftLetter(char c) =>
        c is >= '֐' and <= 'ࣿ' or >= 'יִ' and <= '﷿' or >= 'ﹰ' and <= '﻿'
        && char.IsLetter(c);

    private static bool IsLeftToRightLetter(char c) => char.IsLetter(c) && !IsRightToLeftLetter(c);

    private static bool IsNumberPart(char c) => char.IsDigit(c);

    /// <summary>Whether a page's text needs its reading order rebuilt (it has right-to-left letters).</summary>
    public static bool NeedsRebuild(string text)
    {
        foreach (var c in text)
            if (IsRightToLeftLetter(c)) return true;
        return false;
    }

    /// <summary>The page text in reading order, and for each output character its PDFium index (-1 for inserted spaces and line breaks).</summary>
    public static (string Text, int[] Map) Build(IReadOnlyList<PdfPositionedChar> characters)
    {
        var glyphs = characters.Where(c => !char.IsWhiteSpace(c.Char) && !char.IsControl(c.Char) && c.Box.Width > 0 && c.Box.Height > 0)
            .OrderBy(c => c.Box.Y + c.Box.Height / 2).ThenBy(c => c.Index).ToList();
        var lines = new List<List<PdfPositionedChar>>();
        var lineTop = 0d;
        var lineBottom = 0d;
        foreach (var glyph in glyphs)
        {
            var centre = glyph.Box.Y + glyph.Box.Height / 2;
            if (lines.Count > 0 && centre >= lineTop && centre <= lineBottom)
            {
                lines[^1].Add(glyph);
                lineTop = Math.Min(lineTop, glyph.Box.Y + glyph.Box.Height * 0.25);
                lineBottom = Math.Max(lineBottom, glyph.Box.Bottom - glyph.Box.Height * 0.25);
                continue;
            }

            lines.Add([glyph]);
            lineTop = glyph.Box.Y + glyph.Box.Height * 0.25;
            lineBottom = glyph.Box.Bottom - glyph.Box.Height * 0.25;
        }

        var text = new StringBuilder(glyphs.Count + lines.Count * 4);
        var map = new List<int>(glyphs.Count + lines.Count * 4);
        foreach (var line in lines)
        {
            if (text.Length > 0)
            {
                text.Append('\n');
                map.Add(-1);
            }

            var visual = VisualLine(line);
            foreach (var (c, index) in Logical(visual))
            {
                text.Append(c);
                map.Add(index);
            }
        }

        return (text.ToString(), [.. map]);
    }

    // Left to right, with a space wherever the gap between two glyphs looks like one.
    private static List<(char Char, int Index)> VisualLine(List<PdfPositionedChar> line)
    {
        line.Sort((a, b) =>
        {
            var byX = (a.Box.X + a.Box.Width / 2).CompareTo(b.Box.X + b.Box.Width / 2);
            return byX != 0 ? byX : a.Index.CompareTo(b.Index);
        });
        var height = line.Select(c => c.Box.Height).Order().ElementAt(line.Count / 2);
        var result = new List<(char, int)>(line.Count + 8);
        for (var i = 0; i < line.Count; i++)
        {
            if (i > 0 && line[i].Box.Left - line[i - 1].Box.Right > height * 0.12) result.Add((' ', -1));
            result.Add((line[i].Char, line[i].Index));
        }

        return result;
    }

    private static List<(char Char, int Index)> Logical(List<(char Char, int Index)> visual)
    {
        var rtl = 0;
        var ltr = 0;
        foreach (var (c, _) in visual)
        {
            if (IsRightToLeftLetter(c)) rtl++;
            else if (IsLeftToRightLetter(c)) ltr++;
        }

        if (rtl == 0) return visual;
        var items = new List<(char Char, int Index)>(visual);
        if (rtl > ltr)
        {
            // A right-to-left line: read it from the right; Latin words and numbers stay left to right.
            items.Reverse();
            ReverseRuns(items, start: c => IsLeftToRightLetter(c) || IsNumberPart(c), inside: c => !IsRightToLeftLetter(c));
        }
        else
        {
            // A left-to-right line: Hebrew phrases inside it read from their right; numbers inside them stay left to right.
            ReverseRuns(items, start: IsRightToLeftLetter, inside: c => !IsLeftToRightLetter(c), reversed: (from, to) =>
                ReverseRuns(items, start: IsNumberPart, inside: c => IsNumberPart(c) || c is '.' or ',' or ':' or '/' or '-', from: from, to: to));
        }

        return items;
    }

    /// <summary>
    /// Reverses each maximal run in [from, to] that starts and ends with a <paramref name="start"/>
    /// character and holds only <paramref name="inside"/> characters (neutrals at its edges stay
    /// where they are); <paramref name="reversed"/> then sees each reversed run.
    /// </summary>
    private static void ReverseRuns(List<(char Char, int Index)> items, Func<char, bool> start, Func<char, bool> inside,
        Action<int, int>? reversed = null, int from = 0, int to = int.MaxValue)
    {
        to = Math.Min(to, items.Count - 1);
        var i = from;
        while (i <= to)
        {
            if (!start(items[i].Char)) { i++; continue; }
            var end = i;
            var j = i + 1;
            while (j <= to && inside(items[j].Char))
            {
                if (start(items[j].Char)) end = j;
                j++;
            }

            if (end > i)
            {
                items.Reverse(i, end - i + 1);
                reversed?.Invoke(i, end);
            }

            i = end + 1;
        }
    }
}
