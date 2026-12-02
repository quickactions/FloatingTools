using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Notes.MathInput;
using WpfList = System.Windows.Documents.List;
using WpfTableCell = System.Windows.Documents.TableCell;
using WpfTableRow = System.Windows.Documents.TableRow;

namespace FloatingTools.App.Controls.ChatMarkdown;

/// <summary>
/// A display formula in an answer: its LaTeX source, drawn by the Notes renderer, or shown as
/// that source when it cannot be drawn.
/// </summary>
public sealed class ChatFormulaHost : Grid
{
    public ChatFormulaHost(string latex, FormulaView view)
    {
        Latex = latex;
        View = view;
    }

    /// <summary>The source as the answer wrote it (without its delimiters).</summary>
    public string Latex { get; }

    internal FormulaView View { get; }

    /// <summary>Drawn as a formula (false: shown as its source).</summary>
    public bool IsRendered => !View.HasRenderError;
}

/// <summary>
/// The text of a selection in an answer, in logical (reading) order: prose as it reads,
/// formulas as their LaTeX source — <c>$…$</c> inline and <c>$$…$$</c> on a line of their own for
/// display math — one line per paragraph, list items with their markers, table cells
/// separated by tabs. WPF's own plain text has nothing for an embedded element, so a formula
/// would otherwise copy as white space.
/// </summary>
public static class ChatSelectionText
{
    /// <summary>The selection between <paramref name="start"/> and <paramref name="end"/> as text and as Notes spans.</summary>
    public static ChatSelection Read(TextPointer start, TextPointer end)
    {
        var writer = new Writer();
        if (start.CompareTo(end) >= 0) return writer.Finish();
        var lists = new Stack<(WpfList List, int Index)>();
        for (var position = start; position is not null && position.CompareTo(end) < 0;
             position = position.GetNextContextPosition(LogicalDirection.Forward))
        {
            switch (position.GetPointerContext(LogicalDirection.Forward))
            {
                case TextPointerContext.Text:
                {
                    var text = position.GetTextInRun(LogicalDirection.Forward);
                    var remaining = position.GetOffsetToPosition(end);
                    writer.Text(remaining < text.Length ? text[..remaining] : text);
                    break;
                }
                case TextPointerContext.EmbeddedElement:
                    writer.Embedded(position.GetAdjacentElement(LogicalDirection.Forward));
                    break;
                case TextPointerContext.ElementStart:
                    switch (position.GetAdjacentElement(LogicalDirection.Forward))
                    {
                        case WpfList list:
                            lists.Push((list, 0));
                            break;
                        case ListItem when lists.Count > 0:
                        {
                            var (list, index) = lists.Pop();
                            lists.Push((list, index + 1));
                            writer.LineStart(new string(' ', 2 * (lists.Count - 1)) + Marker(list, index));
                            break;
                        }
                        case WpfTableRow:
                            writer.Break();
                            break;
                        case WpfTableCell cell when cell.Parent is WpfTableRow row && row.Cells.IndexOf(cell) > 0:
                            writer.Separator("\t");
                            break;
                        case Paragraph or BlockUIContainer:
                            writer.Break();
                            break;
                        case LineBreak:
                            writer.Break(force: true);
                            break;
                    }

                    break;
                case TextPointerContext.ElementEnd:
                    if (position.GetAdjacentElement(LogicalDirection.Forward) is WpfList && lists.Count > 0) lists.Pop();
                    break;
            }
        }

        return writer.Finish();
    }

    private static string Marker(WpfList list, int index) => list.MarkerStyle switch
    {
        TextMarkerStyle.Decimal => (list.StartIndex + index).ToString(CultureInfo.InvariantCulture) + ". ",
        _ => "- "
    };

    /// <summary>The source of a formula element, or null for anything else (a code header, a rule).</summary>
    internal static (string Latex, bool Display, bool Rendered)? Formula(object? element) => element switch
    {
        InlineFormulaElement inline => (inline.Latex, false, !inline.IsFallback),
        ChatFormulaHost host => (host.Latex, true, host.IsRendered),
        BlockUIContainer { Child: ChatFormulaHost host } => (host.Latex, true, host.IsRendered),
        InlineUIContainer { Child: InlineFormulaElement inline } => (inline.Latex, false, !inline.IsFallback),
        _ => null
    };

    private sealed class Writer
    {
        private readonly StringBuilder _text = new();
        private readonly List<InlineMathSpan> _spans = [];
        private readonly StringBuilder _prose = new();
        private bool _pendingBreak;
        private bool _hasFormulas;

        public void Text(string text)
        {
            if (text.Length == 0) return;
            Flush();
            _text.Append(text);
            _prose.Append(text);
        }

        /// <summary>A new line before the next content (never at the start, never twice).</summary>
        public void Break(bool force = false)
        {
            if (force)
            {
                Flush();
                Append("\n");
                return;
            }

            if (_text.Length > 0) _pendingBreak = true;
        }

        /// <summary>A list item's marker at the start of its line.</summary>
        public void LineStart(string marker)
        {
            Break();
            Flush();
            Append(marker);
            _markerOpen = true;
        }

        /// <summary>Between table cells: the next cell continues the row's line.</summary>
        public void Separator(string separator)
        {
            _pendingBreak = false;
            Append(separator);
            _markerOpen = true;
        }

        // Directly after a list marker, the item's first paragraph starts on the marker's line.
        private bool _markerOpen;

        public void Embedded(DependencyObject? element)
        {
            if (Formula(element) is not { } formula) return;
            _hasFormulas = true;
            if (formula.Display) Break();
            Flush();
            var delimiter = formula.Display ? "$$" : "$";
            _text.Append(delimiter).Append(formula.Latex).Append(delimiter);
            if (formula.Rendered)
            {
                if (_prose.Length > 0) _spans.Add(new InlineTextSpan(_prose.ToString()));
                _prose.Clear();
                _spans.Add(new InlineFormulaSpan(formula.Latex));
            }
            else
            {
                // Not a formula Notes can draw either: its source, readably, as text.
                _prose.Append(delimiter).Append(formula.Latex).Append(delimiter);
            }

            if (formula.Display) Break();
        }

        private void Flush()
        {
            if (_pendingBreak && !_markerOpen && _text.Length > 0 && _text[^1] != '\n') Append("\n");
            _pendingBreak = false;
            _markerOpen = false;
        }

        private void Append(string text)
        {
            _text.Append(text);
            _prose.Append(text);
        }

        public ChatSelection Finish()
        {
            if (_prose.Length > 0) _spans.Add(new InlineTextSpan(_prose.ToString()));
            return new ChatSelection(_text.ToString().Trim(), Trim(_spans), _hasFormulas);
        }

        private static List<InlineMathSpan> Trim(List<InlineMathSpan> spans)
        {
            if (spans.Count > 0 && spans[0] is InlineTextSpan first)
            {
                var trimmed = first.Text.TrimStart();
                if (trimmed.Length == 0) spans.RemoveAt(0);
                else spans[0] = new InlineTextSpan(trimmed);
            }

            if (spans.Count > 0 && spans[^1] is InlineTextSpan last)
            {
                var trimmed = last.Text.TrimEnd();
                if (trimmed.Length == 0) spans.RemoveAt(spans.Count - 1);
                else spans[^1] = new InlineTextSpan(trimmed);
            }

            return spans;
        }
    }
}

/// <summary>A selection's text (formulas as their source) and the same content as Notes spans.</summary>
/// <param name="Text">Plain text, lines separated by "\n".</param>
/// <param name="Spans">Prose and the formulas Notes can draw (the others are their source text).</param>
/// <param name="HasFormulas">The selection holds at least one formula.</param>
public sealed record ChatSelection(string Text, IReadOnlyList<InlineMathSpan> Spans, bool HasFormulas)
{
    /// <summary>Text for the clipboard: Windows line breaks.</summary>
    public string ClipboardText => Text.Replace("\n", "\r\n", StringComparison.Ordinal);
}
