using System.Windows;

namespace FloatingTools.App.Controls;

/// <summary>
/// What Notes needs from a text block editor, in offsets of TextNoteBlock.Text. The
/// TextBox editor and the rich text editor both provide it, so image insertion, capture,
/// splitting, focus and reading-position code work with either.
/// </summary>
public interface INoteTextEditor
{
    /// <summary>The block's saved text (for the rich editor, including $latex$ spans).</summary>
    string Text { get; }

    int CaretIndex { get; set; }
    int SelectionStart { get; }
    int SelectionLength { get; }
    void Select(int start, int length);

    /// <summary>The saved-text offset under <paramref name="point"/>, or -1.</summary>
    int GetCharacterIndexFromPoint(Point point, bool snapToText);

    /// <summary>The caret rectangle at a saved-text offset, relative to the editor.</summary>
    Rect GetRectFromCharacterIndex(int charIndex, bool trailingEdge);

    /// <summary>The saved-text offset where the visual line holding <paramref name="charIndex"/> starts.</summary>
    int GetLineStartIndex(int charIndex);

    void CloseHistoryGroup();
    void ResetHistory();
}
