using System.Windows.Documents;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.MathInput;
using FloatingTools.App.SharedUi.Text;

namespace FloatingTools.App.Controls.NoteRichText;

/// <summary>
/// The editor's side of Notes AI: applying a result where the selection was. Each apply is one
/// self-contained undo step made of the editor's own operations (the same insertion a paste
/// uses), so formatting follows it and Ctrl+Z gives the original text back exactly.
/// </summary>
public sealed partial class NoteRichTextEditor
{
    /// <summary>The text block this editor shows (the identity an asynchronous result is checked against).</summary>
    internal TextNoteBlock? AttachedBlock => _block;

    /// <summary>
    /// Replaces the saved range [start, start + length) with <paramref name="spans"/>: one undo
    /// step, the caret after the new content.
    /// </summary>
    internal bool ReplaceRange(int start, int length, IReadOnlyList<InlineMathSpan> spans)
    {
        if (IsReadOnly || spans.Count == 0 || start < 0 || length < 0 || start + length > Text.Length) return false;
        Select(start, length);
        InsertAsOneStep(spans);
        return true;
    }

    /// <summary>
    /// Keeps the range and adds <paramref name="spans"/> as a new line right below the line the
    /// range ends on: one undo step, the caret after the new content.
    /// </summary>
    internal bool InsertBelow(int start, int length, IReadOnlyList<InlineMathSpan> spans)
    {
        if (IsReadOnly || spans.Count == 0 || start < 0 || length < 0 || start + length > Text.Length) return false;
        var end = Map.PointerAt(start + length, Document);
        var paragraph = end.Paragraph;
        // A range that ends with its line break ends at the next line's start: its own last line is the one before.
        if (length > 0 && paragraph is not null && end.CompareTo(paragraph.ContentStart) <= 0
            && paragraph.PreviousBlock is Paragraph previous)
            paragraph = previous;
        var at = paragraph is null ? Text.Length : Map.OffsetOf(paragraph.ContentEnd);
        Select(at, 0);
        var content = new List<InlineMathSpan>(spans.Count + 1);
        if (spans[0] is InlineTextSpan first) content.Add(new InlineTextSpan(_lineBreak + first.Text));
        else
        {
            content.Add(new InlineTextSpan(_lineBreak));
            content.Add(spans[0]);
        }

        content.AddRange(spans.Skip(1));
        InsertAsOneStep(content);
        return true;
    }

    private void InsertAsOneStep(IReadOnlyList<InlineMathSpan> spans)
    {
        _history.CloseGroup();
        _history.PrepareEdit(GroupedTextEditKind.Paste);
        InsertSpans(spans);
        _history.CloseGroup();
    }
}
