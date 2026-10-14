using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using FloatingTools.App.Controls;
using FloatingTools.App.Models;

namespace FloatingTools.Tests.Views;

/// <summary>
/// N4: a Notes text block editor, whichever one the view hosts — the rich text editor (the product
/// default) or the TextBox editor (the explicit legacy fallback). Notes behaviour tests use this
/// instead of looking for a TextBox, so they run on the default path. Everything goes through
/// INoteTextEditor (saved-text offsets); the TextBox-only line queries are derived from
/// GetLineStartIndex, and delegate to the TextBox itself under the fallback.
/// </summary>
internal sealed class NoteTextEditorHandle
{
    private NoteTextEditorHandle(TextBoxBase control)
    {
        Control = control;
        Editor = (INoteTextEditor)control;
    }

    public TextBoxBase Control { get; }
    public INoteTextEditor Editor { get; }

    public static implicit operator TextBoxBase(NoteTextEditorHandle handle) => handle.Control;

    public static NoteTextEditorHandle For(DependencyObject root, TextNoteBlock block) =>
        All(root).First(editor => ReferenceEquals(editor.Control.DataContext, block));

    public static IEnumerable<NoteTextEditorHandle> All(DependencyObject root) =>
        Descendants(root).OfType<TextBoxBase>()
            .Where(control => control.Name == "TextBlockEditor" && control is INoteTextEditor)
            .Select(control => new NoteTextEditorHandle(control));

    public string Text => Editor.Text;
    public int CaretIndex { get => Editor.CaretIndex; set => Editor.CaretIndex = value; }
    public int SelectionStart => Editor.SelectionStart;
    public int SelectionLength => Editor.SelectionLength;
    public object DataContext => Control.DataContext;
    public bool IsKeyboardFocused => Control.IsKeyboardFocused;
    public bool IsKeyboardFocusWithin => Control.IsKeyboardFocusWithin;
    public double ActualWidth => Control.ActualWidth;
    public double ActualHeight => Control.ActualHeight;
    public FlowDirection FlowDirection => Control.FlowDirection;

    public bool Focus() => Control.Focus();
    public void Select(int start, int length) => Editor.Select(start, length);
    public int GetCharacterIndexFromPoint(Point point, bool snapToText) => Editor.GetCharacterIndexFromPoint(point, snapToText);
    public Rect GetRectFromCharacterIndex(int charIndex, bool trailingEdge = false) => Editor.GetRectFromCharacterIndex(charIndex, trailingEdge);
    public Point TranslatePoint(Point point, UIElement relativeTo) => Control.TranslatePoint(point, relativeTo);
    public GeneralTransform TransformToAncestor(Visual ancestor) => Control.TransformToAncestor(ancestor);
    public void BringIntoView() => Control.BringIntoView();
    public bool CaptureMouse() => Control.CaptureMouse();
    public void ReleaseMouseCapture() => Control.ReleaseMouseCapture();
    public void SelectAll() => Control.SelectAll();

    /// <summary>The selected saved text (the TextBox's SelectedText; for the rich editor, the selection's offsets).</summary>
    public string SelectedText => Control is TextBox box ? box.SelectedText : Text.Substring(SelectionStart, SelectionLength);

    /// <summary>Replaces the selection as the editor itself would (TextBox.SelectedText / RichTextBox.Selection.Text).</summary>
    public void ReplaceSelection(string text)
    {
        if (Control is TextBox box) box.SelectedText = text;
        else ((RichTextBox)Control).Selection.Text = text;
    }

    public int LineCount => Control is TextBox box ? box.LineCount : LineStarts().Count;

    public int GetLineIndexFromCharacterIndex(int charIndex) =>
        Control is TextBox box ? box.GetLineIndexFromCharacterIndex(charIndex) : LineStarts().IndexOf(Editor.GetLineStartIndex(charIndex));

    public int GetCharacterIndexFromLineIndex(int lineIndex) =>
        Control is TextBox box ? box.GetCharacterIndexFromLineIndex(lineIndex) : LineStarts()[lineIndex];

    /// <summary>The saved-text offset at which each visual line starts, top to bottom.</summary>
    public List<int> LineStarts()
    {
        var starts = new List<int>();
        for (var index = 0; index <= Text.Length; index++)
        {
            var start = Editor.GetLineStartIndex(index);
            if (starts.Count == 0 || start > starts[^1]) starts.Add(start);
        }
        return starts;
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
}
