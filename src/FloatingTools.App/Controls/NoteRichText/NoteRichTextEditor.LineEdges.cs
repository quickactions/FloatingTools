using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;

namespace FloatingTools.App.Controls.NoteRichText;

/// <summary>
/// Presses beside a line: past its end, or before its start, in the paragraph's direction.
///
/// WPF hit-tests such a press to the nearest glyph edge, which is the logical end of the line
/// only when the line's last run reads in the paragraph's direction. A Hebrew line that ends
/// with a number or an English word ("שלום עולם 123") has the number's FIRST character at its
/// visual end, so a click there put the caret before "123" and typing went into the middle of
/// the sentence (the mirror case: an English line ending in Hebrew). Here a press beside the
/// text means that edge of the line in reading order, so typing continues the sentence; runs
/// keep their own order (nothing is reversed), and presses on the text itself are untouched.
/// Editor coordinates follow the editor's FlowDirection (mirrored when right-to-left), so
/// "past the end" is the larger x in both directions.
/// </summary>
public sealed partial class NoteRichTextEditor
{
    // A press this close to the outermost glyph edge counts as beside the line.
    private const double LineEdgeTolerance = 1;

    /// <summary>
    /// The logical start or end of the line beside which <paramref name="point"/> lies, or null
    /// when the point is over the line's text (or WPF's own hit-test is already that edge).
    /// </summary>
    /// <summary>The saved-text offset of a position in this editor.</summary>
    internal int OffsetOf(TextPointer position) => Map.OffsetOf(position);

    internal TextPointer? LineEdgeAt(Point point)
    {
        if (GetPositionFromPoint(point, snapToText: true) is not { } hit
            || hit.GetLineStartPosition(0) is not { } lineStart
            || lineStart.Paragraph is not { } paragraph) return null;
        var nextLine = hit.GetLineStartPosition(1);
        if (nextLine is not null && nextLine.Paragraph != paragraph) nextLine = null; // the paragraph's last line

        double first = double.PositiveInfinity, last = double.NegativeInfinity;
        void Include(Rect rect)
        {
            if (rect.IsEmpty || !double.IsFinite(rect.X)) return;
            first = Math.Min(first, rect.X);
            last = Math.Max(last, rect.X);
        }

        var start = lineStart.GetInsertionPosition(LogicalDirection.Forward);
        TextPointer end = start;
        Include(start.GetCharacterRect(LogicalDirection.Forward));
        for (var position = start.GetNextInsertionPosition(LogicalDirection.Forward);
             position is not null && position.Paragraph == paragraph;
             position = position.GetNextInsertionPosition(LogicalDirection.Forward))
        {
            var compared = nextLine is null ? -1 : position.CompareTo(nextLine);
            if (compared > 0) break;
            end = position;
            // The edge where a wrapped line ends is the next line's start: only its backward side is on this line.
            Include(position.GetCharacterRect(LogicalDirection.Backward));
            if (compared == 0) break;
            Include(position.GetCharacterRect(LogicalDirection.Forward));
        }

        if (!double.IsFinite(first) || last - first < LineEdgeTolerance) return null; // an empty line
        TextPointer? edge = point.X >= last - LineEdgeTolerance ? end.GetPositionAtOffset(0, LogicalDirection.Backward)
            : point.X <= first + LineEdgeTolerance ? start.GetPositionAtOffset(0, LogicalDirection.Forward)
            : null;
        return edge is not null && edge.CompareTo(hit) != 0 ? edge : null;
    }

    /// <summary>A plain or Shift press beside a line puts the caret at that edge of it (and a drag selects from there).</summary>
    internal bool HandleLineEdgePress(Point point, int clickCount, ModifierKeys modifiers)
    {
        if (clickCount != 1 || modifiers is not (ModifierKeys.None or ModifierKeys.Shift) || LineEdgeAt(point) is not { } edge) return false;
        Focus();
        if (modifiers == ModifierKeys.Shift)
        {
            var anchor = Selection.IsEmpty ? CaretPosition
                : CaretPosition.CompareTo(Selection.End) == 0 ? Selection.Start : Selection.End;
            Selection.Select(anchor, edge);
            return true;
        }

        Selection.Select(edge, edge);
        CaretPosition = edge;
        _formulaDragAnchor = edge; // the press's drag selects from this edge, as a drag from a formula does
        _formulaPressPoint = point;
        CaptureMouse();
        return true;
    }

    /// <summary>Where a pointer drag reaches: the line's edge beside the text, else the text under it.</summary>
    private TextPointer? DragPositionAt(Point point) => LineEdgeAt(point) ?? GetPositionFromPoint(point, true);
}
