using System.Globalization;
using System.Net;
using System.Text;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Formatting;
using FloatingTools.App.Notes.Tables;
using static FloatingTools.App.Notes.Import.MarkdownNoteConverter;

namespace FloatingTools.App.Notes.Import;

/// <summary>The note content made from an HTML file, its title, and the bytes of its embedded pictures.</summary>
public sealed record HtmlImportResult(IReadOnlyList<NoteBlock> Blocks, string? Title, IReadOnlyDictionary<ImageNoteBlock, byte[]> Images)
{
    public bool IsEmpty => Blocks.Count == 0;
}

/// <summary>
/// N14: HTML → ordinary, editable Notes content (one-time import; the file is never kept or
/// linked), mapped onto what Notes already has exactly as Markdown import maps it (the same
/// lines, lists, quotes, tables and block splitting — <see cref="MarkdownNoteConverter"/>):
///
/// - p, div and the other blocks: paragraphs; h1–h6: headings (bold, larger for 1–3);
/// - b/strong, i/em, inline font-weight/font-style: bold and italic; code/kbd: monospace;
///   font-size: a size; font-family: the family when it is installed;
/// - text-align / align: the paragraph's alignment; br: a line break;
/// - ul/ol/li: "• item" / "1. item" lines, nested ones indented; checkboxes "☐"/"☑";
/// - blockquote: "│ " lines; pre: monospace lines as written; hr: a centred rule;
/// - tables: Notes tables (the header row from thead or a row of th cells; other th cells bold;
///   colspan as empty cells). A table past the table limits, or inside another table, stays text:
///   one line per row, cells separated by " | ", header cells bold;
/// - links: http/https become Notes links (inert until Ctrl+Click); other targets stay text;
/// - images: a picture embedded in the file (data: PNG, JPEG, GIF or BMP) alone in its
///   paragraph becomes a Notes image; any other is "[Image: alt]" — nothing is downloaded or
///   read from disk;
/// - math: LaTeX from KaTeX/MathJax annotations, &lt;script type="math/tex"&gt;, pandoc's
///   "math" spans and \( \) / \[ \] in text, when Notes can draw it; MathML otherwise is its text.
///
/// Never kept: scripts, styles, forms, frames, objects, hidden elements, comments; nothing is
/// executed or fetched. Underline, strike-through and colours have no Notes formatting, so the
/// text is kept without them. The reader is tolerant (unclosed and misnested tags are fine).
/// </summary>
public static class HtmlNoteConverter
{
    /// <summary>The deepest element nesting kept as structure; deeper content is still read as text.</summary>
    public const int MaximumDepth = 64;

    /// <summary>The largest embedded picture taken (decoded bytes), and all of them together.</summary>
    public const int MaximumImageBytes = 10 * 1024 * 1024;
    public const int MaximumTotalImageBytes = 40 * 1024 * 1024;

    public static HtmlImportResult Convert(string html, MarkdownImportOptions options)
    {
        ArgumentNullException.ThrowIfNull(html);
        ArgumentNullException.ThrowIfNull(options);
        var document = HtmlReader.Parse(html);
        var writer = new Writer(options);
        writer.Document(document);
        return new HtmlImportResult(Assemble(writer.Segments), writer.Title, writer.Images);
    }

    // ------------------------------------------------------------------ the tolerant reader

    internal abstract class Node
    {
        public Element? Parent { get; set; }
    }

    internal sealed class TextNode(string text) : Node
    {
        public string Text { get; } = text;
    }

    internal sealed class Element(string name, Dictionary<string, string> attributes) : Node
    {
        public string Name { get; } = name;
        public Dictionary<string, string> Attributes { get; } = attributes;
        public List<Node> Children { get; } = [];

        public string? Attribute(string name) => Attributes.TryGetValue(name, out var value) ? value : null;

        public void Add(Node node)
        {
            node.Parent = this;
            Children.Add(node);
        }
    }

    internal static class HtmlReader
    {
        private static readonly HashSet<string> Void = new(StringComparer.OrdinalIgnoreCase)
            { "area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "param", "source", "track", "wbr", "keygen" };

        // Their content is not markup: read to the matching end tag as raw text.
        private static readonly HashSet<string> RawText = new(StringComparer.OrdinalIgnoreCase)
            { "script", "style", "textarea", "title", "xmp", "iframe", "noembed", "noframes", "noscript", "plaintext", "template" };

        private static readonly HashSet<string> ClosesParagraph = new(StringComparer.OrdinalIgnoreCase)
        {
            "address", "article", "aside", "blockquote", "details", "div", "dl", "fieldset", "figcaption", "figure", "footer",
            "form", "h1", "h2", "h3", "h4", "h5", "h6", "header", "hr", "main", "nav", "ol", "p", "pre", "section", "table", "ul", "li",
        };

        public static Element Parse(string html)
        {
            var root = new Element("#document", []);
            var stack = new List<Element> { root };
            Element Current() => stack[^1];

            void Close(string name)
            {
                for (var index = stack.Count - 1; index > 0; index--)
                {
                    if (!stack[index].Name.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
                    stack.RemoveRange(index, stack.Count - index);
                    return;
                }
            }

            // Closes an open element of one of these names down to (not past) a boundary element.
            void CloseOpen(string[] names, string[] boundaries)
            {
                for (var index = stack.Count - 1; index > 0; index--)
                {
                    var open = stack[index].Name;
                    if (boundaries.Contains(open, StringComparer.OrdinalIgnoreCase)) return;
                    if (!names.Contains(open, StringComparer.OrdinalIgnoreCase)) continue;
                    stack.RemoveRange(index, stack.Count - index);
                    return;
                }
            }

            void Open(string name, Dictionary<string, string> attributes, bool selfClosing)
            {
                if (ClosesParagraph.Contains(name)) CloseOpen(["p"], ["table", "td", "th", "li", "blockquote", "div", "body"]);
                switch (name)
                {
                    case "li": CloseOpen(["li"], ["ul", "ol", "menu", "table"]); break;
                    case "dt" or "dd": CloseOpen(["dt", "dd"], ["dl", "table"]); break;
                    case "tr": CloseOpen(["tr"], ["table", "thead", "tbody", "tfoot"]); break;
                    case "td" or "th": CloseOpen(["td", "th"], ["tr", "table"]); break;
                    case "thead" or "tbody" or "tfoot": CloseOpen(["thead", "tbody", "tfoot"], ["table"]); break;
                    case "option": CloseOpen(["option"], ["select"]); break;
                }

                var element = new Element(name, attributes);
                Current().Add(element);
                if (!selfClosing && !Void.Contains(name) && stack.Count < MaximumDepth) stack.Add(element);
            }

            var text = new StringBuilder();
            void FlushText()
            {
                if (text.Length == 0) return;
                Current().Add(new TextNode(WebUtility.HtmlDecode(text.ToString())));
                text.Clear();
            }

            var index = 0;
            while (index < html.Length)
            {
                var character = html[index];
                if (character != '<' || index + 1 >= html.Length)
                {
                    text.Append(character);
                    index++;
                    continue;
                }

                var next = html[index + 1];
                if (string.CompareOrdinal(html, index, "<!--", 0, 4) == 0)
                {
                    FlushText();
                    var close = html.IndexOf("-->", index + 4, StringComparison.Ordinal);
                    index = close < 0 ? html.Length : close + 3;
                    continue;
                }

                if (next is '!' or '?')
                {
                    FlushText();
                    var close = html.IndexOf('>', index + 2);
                    index = close < 0 ? html.Length : close + 1;
                    continue;
                }

                if (next == '/' && index + 2 < html.Length && char.IsAsciiLetter(html[index + 2]))
                {
                    FlushText();
                    var (name, end) = ReadName(html, index + 2);
                    var close = html.IndexOf('>', end);
                    index = close < 0 ? html.Length : close + 1;
                    if (name.Equals("br", StringComparison.OrdinalIgnoreCase)) Open("br", [], selfClosing: true); // </br> is a <br>
                    else Close(name);
                    continue;
                }

                if (!char.IsAsciiLetter(next))
                {
                    text.Append(character); // "a < b": text
                    index++;
                    continue;
                }

                FlushText();
                var (tag, afterName) = ReadName(html, index + 1);
                var (attributes, selfClosing, afterTag) = ReadAttributes(html, afterName);
                index = afterTag;
                tag = tag.ToLowerInvariant();
                if (RawText.Contains(tag) && !selfClosing)
                {
                    var closing = IndexOfEndTag(html, tag, index);
                    var content = html[index..(closing < 0 ? html.Length : closing)];
                    var element = new Element(tag, attributes);
                    if (tag is "title" or "script" or "textarea") element.Add(new TextNode(tag == "script" ? content : WebUtility.HtmlDecode(content)));
                    Current().Add(element);
                    var gt = closing < 0 ? -1 : html.IndexOf('>', closing);
                    index = gt < 0 ? html.Length : gt + 1;
                    continue;
                }

                Open(tag, attributes, selfClosing);
            }

            FlushText();
            return root;
        }

        private static (string Name, int End) ReadName(string html, int start)
        {
            var end = start;
            while (end < html.Length && !char.IsWhiteSpace(html[end]) && html[end] is not ('>' or '/')) end++;
            return (html[start..end], end);
        }

        private static (Dictionary<string, string> Attributes, bool SelfClosing, int End) ReadAttributes(string html, int index)
        {
            var attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var selfClosing = false;
            while (index < html.Length)
            {
                while (index < html.Length && char.IsWhiteSpace(html[index])) index++;
                if (index >= html.Length) break;
                if (html[index] == '>') return (attributes, selfClosing, index + 1);
                if (html[index] == '/')
                {
                    selfClosing = index + 1 < html.Length && html[index + 1] == '>';
                    index++;
                    continue;
                }

                var nameStart = index;
                while (index < html.Length && !char.IsWhiteSpace(html[index]) && html[index] is not ('=' or '>' or '/')) index++;
                var name = html[nameStart..index];
                while (index < html.Length && char.IsWhiteSpace(html[index])) index++;
                var value = string.Empty;
                if (index < html.Length && html[index] == '=')
                {
                    index++;
                    while (index < html.Length && char.IsWhiteSpace(html[index])) index++;
                    if (index < html.Length && html[index] is '"' or '\'')
                    {
                        var quote = html[index++];
                        var close = html.IndexOf(quote, index);
                        value = html[index..(close < 0 ? html.Length : close)];
                        index = close < 0 ? html.Length : close + 1;
                    }
                    else
                    {
                        var valueStart = index;
                        while (index < html.Length && !char.IsWhiteSpace(html[index]) && html[index] != '>') index++;
                        value = html[valueStart..index];
                    }
                }

                if (name.Length > 0) attributes.TryAdd(name, WebUtility.HtmlDecode(value));
                selfClosing = false;
            }

            return (attributes, selfClosing, html.Length);
        }

        private static int IndexOfEndTag(string html, string name, int from)
        {
            for (var index = html.IndexOf("</", from, StringComparison.Ordinal); index >= 0; index = html.IndexOf("</", index + 2, StringComparison.Ordinal))
            {
                if (index + 2 + name.Length <= html.Length && string.Compare(html, index + 2, name, 0, name.Length, StringComparison.OrdinalIgnoreCase) == 0
                    && (index + 2 + name.Length == html.Length || !char.IsAsciiLetterOrDigit(html[index + 2 + name.Length])))
                    return index;
            }

            return -1;
        }
    }

    // ------------------------------------------------------------------ HTML → lines

    private sealed class Writer(MarkdownImportOptions options)
    {
        private static readonly HashSet<string> Hidden = new(StringComparer.OrdinalIgnoreCase)
        {
            "head", "script", "style", "template", "noscript", "iframe", "object", "embed", "svg", "canvas", "audio", "video",
            "map", "frameset", "frame", "select", "button", "textarea", "meta", "link", "base", "noembed", "noframes",
        };

        // Blocks whose children are blocks of their own (each its own paragraph at the top level).
        private static readonly HashSet<string> Containers = new(StringComparer.OrdinalIgnoreCase)
        {
            "#document", "html", "body", "div", "section", "article", "main", "header", "footer", "nav", "aside", "figure", "center",
            "form", "fieldset", "details", "hgroup", "search",
        };

        private static readonly HashSet<string> Paragraphs = new(StringComparer.OrdinalIgnoreCase)
            { "p", "address", "figcaption", "summary", "caption", "legend", "dt", "dd" };

        private static readonly HashSet<string> Blocks = new(StringComparer.OrdinalIgnoreCase)
        {
            "p", "address", "figcaption", "summary", "caption", "legend", "dt", "dd", "h1", "h2", "h3", "h4", "h5", "h6",
            "ul", "ol", "menu", "dir", "li", "dl", "blockquote", "pre", "listing", "hr", "table", "div", "section", "article", "main",
            "header", "footer", "nav", "aside", "figure", "center", "form", "fieldset", "details", "hgroup", "search", "body", "html",
        };

        private static readonly Style Code = new(false, false, null, null, CodeFontFamily);
        private int _imageBytes;

        public List<Segment> Segments { get; } = [];
        public Dictionary<ImageNoteBlock, byte[]> Images { get; } = [];
        public string? Title { get; private set; }

        public void Document(Element root)
        {
            var title = Find(root, "title");
            if (title is not null)
            {
                var text = Collapse(string.Concat(title.Children.OfType<TextNode>().Select(node => node.Text))).Trim();
                if (text.Length > 0) Title = text[..Math.Min(text.Length, Services.NoteTitleGenerator.MaximumManualTitleLength)];
            }

            TopLevel(Find(root, "body") ?? root, NoteParagraphAlignment.Auto);
        }

        private static Element? Find(Element root, string name)
        {
            foreach (var child in root.Children.OfType<Element>())
            {
                if (child.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return child;
                if (Find(child, name) is { } found) return found;
            }

            return null;
        }

        // Children of a container: each block its own segment; loose inline content one paragraph.
        private void TopLevel(Element container, NoteParagraphAlignment alignment)
        {
            var pending = new List<Line> { new() { Alignment = alignment } };
            void Flush()
            {
                Finish(pending);
                if (pending.Any(line => line.Pieces.Count > 0)) Segments.Add(new LinesSegment(pending));
                pending = [new Line { Alignment = alignment }];
            }

            foreach (var child in container.Children)
            {
                if (child is Element element)
                {
                    if (IsHidden(element)) continue;
                    var own = AlignmentOf(element) ?? alignment;
                    if (Containers.Contains(element.Name))
                    {
                        Flush();
                        TopLevel(element, own);
                        continue;
                    }

                    if (DisplayFormula(element) is { } formula)
                    {
                        Flush();
                        Segments.Add(new FormulaSegment(formula));
                        continue;
                    }

                    if (StandaloneImage(element) is { } image)
                    {
                        Flush();
                        Segments.Add(new ImageSegment(image));
                        continue;
                    }

                    if (element.Name.Equals("table", StringComparison.OrdinalIgnoreCase) && TableOf(element, own) is { } table)
                    {
                        Flush();
                        Segments.Add(table);
                        continue;
                    }

                    if (Blocks.Contains(element.Name))
                    {
                        Flush();
                        var lines = new List<Line>();
                        Block(element, lines, own, listLevel: 0, depth: 0);
                        Finish(lines);
                        if (lines.Any(line => line.Pieces.Count > 0)) Segments.Add(new LinesSegment(lines));
                        continue;
                    }
                }

                Inline(child, default, pending, alignment, pre: false);
            }

            Flush();
        }

        private void Block(Element element, List<Line> lines, NoteParagraphAlignment alignment, int listLevel, int depth)
        {
            if (depth > MaximumNesting)
            {
                lines.Add(new Line { Alignment = alignment });
                Inline(element, default, lines, alignment, pre: false);
                return;
            }

            var name = element.Name.ToLowerInvariant();
            switch (name)
            {
                case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                {
                    var level = name[1] - '0';
                    lines.Add(new Line { Alignment = alignment });
                    Children(element, new Style(NoteHeadingStyle.IsBold, false, null, NoteHeadingStyle.PointsFor(level, options.DefaultPoints), null), lines, alignment, listLevel, depth);
                    break;
                }
                case "dt":
                    lines.Add(new Line { Alignment = alignment });
                    Children(element, new Style(true, false, null, null, null), lines, alignment, listLevel, depth);
                    break;
                case "dd":
                {
                    var inner = new List<Line> { new() { Alignment = alignment } };
                    Children(element, StyleOf(element, default), inner, alignment, listLevel, depth);
                    foreach (var line in inner.Where(line => line.Pieces.Count > 0)) line.Prepend(Indent);
                    lines.AddRange(inner);
                    break;
                }
                case "ul" or "ol" or "menu" or "dir":
                    List(element, lines, alignment, listLevel, depth);
                    break;
                case "li":
                    ListItem(element, lines, alignment, listLevel, depth, Bullets[listLevel % Bullets.Length] + " ");
                    break;
                case "blockquote":
                {
                    var inner = new List<Line>();
                    Children(element, default, inner, alignment, listLevel, depth, startLine: true);
                    Finish(inner);
                    foreach (var line in inner) line.Prepend(QuotePrefix);
                    lines.AddRange(inner);
                    break;
                }
                case "pre" or "listing":
                {
                    var text = new StringBuilder();
                    RawText(element, text);
                    var source = text.ToString().Replace("\r\n", "\n").Replace('\r', '\n');
                    if (source.StartsWith('\n')) source = source[1..]; // the newline right after <pre> is not content
                    foreach (var code in source.TrimEnd('\n').Split('\n'))
                    {
                        var line = new Line { Alignment = alignment };
                        var clean = Clean(code);
                        if (clean.Length > 0) line.Pieces.Add(new TextPiece(clean, Code));
                        lines.Add(line);
                    }

                    break;
                }
                case "hr":
                {
                    var rule = new Line { Alignment = NoteParagraphAlignment.Center };
                    rule.Pieces.Add(new TextPiece(Rule, default));
                    lines.Add(rule);
                    break;
                }
                case "table":
                    Table(element, lines, alignment);
                    break;
                case "dl":
                    foreach (var child in element.Children.OfType<Element>().Where(child => !IsHidden(child)))
                        Block(child, lines, AlignmentOf(child) ?? alignment, listLevel, depth + 1);
                    break;
                default:
                    if (Paragraphs.Contains(name))
                    {
                        lines.Add(new Line { Alignment = alignment });
                        Children(element, StyleOf(element, default), lines, alignment, listLevel, depth);
                    }
                    else
                    {
                        // A container inside a block (a div in a list item): its blocks, in order.
                        Children(element, StyleOf(element, default), lines, alignment, listLevel, depth, startLine: true);
                    }

                    break;
            }
        }

        // Mixed content: inline nodes join the current line; block children add their own lines.
        private void Children(Element element, Style style, List<Line> lines, NoteParagraphAlignment alignment, int listLevel, int depth, bool startLine = false)
        {
            if (startLine || lines.Count == 0) lines.Add(new Line { Alignment = alignment });
            foreach (var child in element.Children)
            {
                if (child is Element block && Blocks.Contains(block.Name) && !IsHidden(block))
                {
                    if (lines.Count > 0 && lines[^1].Pieces.Count == 0) lines.RemoveAt(lines.Count - 1);
                    if (DisplayFormula(block) is { } formula)
                    {
                        var line = new Line { Alignment = alignment };
                        line.Pieces.Add(new FormulaPiece(formula, style));
                        lines.Add(line);
                    }
                    else
                    {
                        Block(block, lines, AlignmentOf(block) ?? alignment, listLevel, depth + 1);
                    }

                    lines.Add(new Line { Alignment = alignment });
                    continue;
                }

                Inline(child, style, lines, alignment, pre: false);
            }

            if (lines.Count > 1 && lines[^1].Pieces.Count == 0) lines.RemoveAt(lines.Count - 1);
        }

        private void List(Element list, List<Line> lines, NoteParagraphAlignment alignment, int listLevel, int depth)
        {
            var ordered = list.Name.Equals("ol", StringComparison.OrdinalIgnoreCase);
            var number = ordered && int.TryParse(list.Attribute("start"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var start) ? start : 1;
            foreach (var item in list.Children.OfType<Element>().Where(child => !IsHidden(child)))
            {
                if (item.Name.Equals("li", StringComparison.OrdinalIgnoreCase))
                {
                    if (int.TryParse(item.Attribute("value"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)) number = value;
                    ListItem(item, lines, alignment, listLevel, depth, ordered ? $"{number++}. " : Bullets[listLevel % Bullets.Length] + " ");
                }
                else if (item.Name is "ul" or "ol")
                {
                    List(item, lines, alignment, listLevel + 1, depth + 1); // a list directly in a list: one level in
                }
            }
        }

        private void ListItem(Element item, List<Line> lines, NoteParagraphAlignment alignment, int listLevel, int depth, string marker)
        {
            var inner = new List<Line> { new() { Alignment = AlignmentOf(item) ?? alignment } };
            foreach (var child in item.Children)
            {
                if (child is Element nested && nested.Name is "ul" or "ol" or "menu" && !IsHidden(nested))
                {
                    if (inner[^1].Pieces.Count == 0 && inner.Count > 1) inner.RemoveAt(inner.Count - 1);
                    List(nested, inner, alignment, listLevel + 1, depth + 1);
                    inner.Add(new Line { Alignment = alignment });
                    continue;
                }

                if (child is Element block && Blocks.Contains(block.Name) && !IsHidden(block))
                {
                    if (inner[^1].Pieces.Count > 0) inner.Add(new Line { Alignment = alignment });
                    Block(block, inner, AlignmentOf(block) ?? alignment, listLevel, depth + 1);
                    inner.Add(new Line { Alignment = alignment });
                    continue;
                }

                Inline(child, default, inner, alignment, pre: false);
            }

            Finish(inner);
            while (inner.Count > 1 && inner[^1].Pieces.Count == 0) inner.RemoveAt(inner.Count - 1);
            // A task item (a checkbox first) shows its box instead of a bullet.
            var task = inner[0].Pieces.FirstOrDefault() is TextPiece { Text: ['☐' or '☑', ..] };
            inner[0].Prepend(task && !char.IsAsciiDigit(marker[0]) ? string.Empty : marker);
            for (var index = 1; index < inner.Count; index++)
                if (inner[index].Pieces.Count > 0) inner[index].Prepend(Indent); // continuation and nested lists, one level in
            lines.AddRange(inner);
        }

        // A table of the page as a Notes table, when it fits the table limits (otherwise null: it
        // stays text). A cell spanning columns keeps its place, followed by empty cells.
        private TableSegment? TableOf(Element table, NoteParagraphAlignment alignment)
        {
            var rows = new List<List<List<Line>>>();
            var headerRow = false;
            foreach (var (row, header) in Rows(table, header: false))
            {
                var cells = new List<List<Line>>();
                var cellElements = row.Children.OfType<Element>().Where(cell => cell.Name is "td" or "th" && !IsHidden(cell)).ToList();
                if (cellElements.Count == 0) continue;
                var isHeader = rows.Count == 0 && (header || cellElements.All(cell => cell.Name == "th"));
                foreach (var cell in cellElements)
                {
                    var cellLines = new List<Line> { new() };
                    var style = !isHeader && cell.Name == "th" ? new Style(true, false, null, null, null) : default;
                    foreach (var child in cell.Children) Inline(child, style, cellLines, alignment, pre: false, flatten: true);
                    Finish(cellLines);
                    if (cellLines.Sum(line => line.Pieces.Sum(piece => piece is TextPiece text ? text.Text.Length : 1)) > NoteTables.MaximumCellCharacters) return null;
                    cells.Add(cellLines);
                    var span = int.TryParse(cell.Attribute("colspan"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var colspan) ? colspan : 1;
                    for (var extra = 1; extra < Math.Min(span, NoteTables.MaximumColumns + 1); extra++) cells.Add([]);
                }

                if (rows.Count == 0) headerRow = isHeader;
                rows.Add(cells);
            }

            var columns = rows.Count == 0 ? 0 : rows.Max(row => row.Count);
            return NoteTables.FitsLimits(rows.Count, columns) ? new TableSegment(rows, headerRow) : null;
        }

        private void Table(Element table, List<Line> lines, NoteParagraphAlignment alignment)
        {
            foreach (var (row, header) in Rows(table, header: false))
            {
                var line = new Line { Alignment = alignment };
                var first = true;
                foreach (var cell in row.Children.OfType<Element>().Where(cell => cell.Name is "td" or "th" && !IsHidden(cell)))
                {
                    if (!first) line.Pieces.Add(new TextPiece(CellSeparator, default));
                    first = false;
                    var cellLines = new List<Line> { new() };
                    var style = header || cell.Name == "th" ? new Style(true, false, null, null, null) : default;
                    foreach (var child in cell.Children) Inline(child, style, cellLines, alignment, pre: false, flatten: true);
                    Finish(cellLines);
                    foreach (var cellLine in cellLines) line.Pieces.AddRange(cellLine.Pieces);
                }

                if (line.Pieces.Count > 0) lines.Add(line);
            }
        }

        private static IEnumerable<(Element Row, bool Header)> Rows(Element element, bool header)
        {
            foreach (var child in element.Children.OfType<Element>())
            {
                if (child.Name == "tr") yield return (child, header);
                else if (child.Name is "thead" or "tbody" or "tfoot")
                    foreach (var row in Rows(child, child.Name == "thead")) yield return row;
            }
        }

        // ------------------------------------------------------------------ inline content

        private void Inline(Node node, Style style, List<Line> lines, NoteParagraphAlignment alignment, bool pre, bool flatten = false)
        {
            if (node is TextNode text)
            {
                Text(lines, text.Text, style, pre);
                return;
            }

            var element = (Element)node;
            if (IsHidden(element)) return;
            var name = element.Name.ToLowerInvariant();
            switch (name)
            {
                case "br":
                    if (flatten) Text(lines, " ", style, pre);
                    else lines.Add(new Line { Alignment = lines.Count > 0 ? lines[^1].Alignment : alignment });
                    return;
                case "img":
                    Image(element, style, lines);
                    return;
                case "input":
                    if ((element.Attribute("type") ?? string.Empty).Equals("checkbox", StringComparison.OrdinalIgnoreCase))
                        Text(lines, element.Attributes.ContainsKey("checked") ? "☑ " : "☐ ", style, pre: true);
                    return;
                case "math":
                    if (Annotation(element) is { } latex && Formula(latex) is { } mathFormula) lines[^1].Pieces.Add(new FormulaPiece(mathFormula, style));
                    else foreach (var child in element.Children) Inline(child, style, lines, alignment, pre, flatten);
                    return;
                case "script":
                    if (ScriptMath(element) is { } script) lines[^1].Pieces.Add(new FormulaPiece(script, style));
                    return;
                case "q":
                    Text(lines, "“", style, pre);
                    foreach (var child in element.Children) Inline(child, style, lines, alignment, pre, flatten);
                    Text(lines, "”", style, pre);
                    return;
            }

            if (MathSpan(element) is { } spanFormula)
            {
                lines[^1].Pieces.Add(new FormulaPiece(spanFormula, style));
                return;
            }

            var inner = StyleOf(element, style);
            if (name is "a" && element.Attribute("href") is { } href)
            {
                var url = NoteLinkPolicy.Normalize(href.Trim());
                foreach (var child in element.Children) Inline(child, url is null ? inner : inner with { Link = url }, lines, alignment, pre, flatten);
                return;
            }

            var childPre = pre || name is "pre" or "listing";
            if (Blocks.Contains(name) && !flatten && lines[^1].Pieces.Count > 0) lines.Add(new Line { Alignment = AlignmentOf(element) ?? alignment });
            foreach (var child in element.Children) Inline(child, inner, lines, alignment, childPre, flatten);
            if (Blocks.Contains(name) && !flatten) lines.Add(new Line { Alignment = alignment });
        }

        private void Text(List<Line> lines, string text, Style style, bool pre)
        {
            if (lines.Count == 0) lines.Add(new Line());
            if (pre)
            {
                var parts = text.Replace("\r\n", "\n").Split('\n');
                for (var index = 0; index < parts.Length; index++)
                {
                    if (index > 0) lines.Add(new Line { Alignment = lines[^1].Alignment });
                    var clean = Clean(parts[index]);
                    if (clean.Length > 0) lines[^1].Pieces.Add(new TextPiece(clean, style));
                }

                return;
            }

            var collapsed = Collapse(text);
            // One space between words, none at the start of a line.
            if (collapsed.StartsWith(' ') && EndsWithSpaceOrEmpty(lines[^1])) collapsed = collapsed[1..];
            if (collapsed.Length == 0) return;
            foreach (var piece in WithFormulas(Clean(collapsed), style)) lines[^1].Pieces.Add(piece);
        }

        // \( … \) and \[ … \] in text (MathJax source): formulas when Notes can draw them.
        private IEnumerable<Piece> WithFormulas(string text, Style style)
        {
            var start = 0;
            for (var index = text.IndexOf('\\'); index >= 0 && index + 1 < text.Length; index = text.IndexOf('\\', index + 1))
            {
                if (text[index + 1] is not ('(' or '[')) continue;
                var close = text.IndexOf(text[index + 1] == '(' ? "\\)" : "\\]", index + 2, StringComparison.Ordinal);
                if (close < 0) break;
                if (Formula(text[(index + 2)..close]) is not { } latex) continue;
                if (index > start) yield return new TextPiece(text[start..index], style);
                yield return new FormulaPiece(latex, style);
                start = close + 2;
                index = start - 1;
            }

            if (start < text.Length) yield return new TextPiece(text[start..], style);
        }

        private void Image(Element image, Style style, List<Line> lines)
        {
            var alt = Collapse(image.Attribute("alt") ?? image.Attribute("title") ?? string.Empty).Trim();
            var source = (image.Attribute("src") ?? string.Empty).Trim();
            var name = alt.Length > 0 ? alt : SourceName(source);
            var label = name.Length > 0 ? $"[Image: {name}]" : "[Image]";
            if (lines.Count == 0) lines.Add(new Line());
            lines[^1].Pieces.Add(new TextPiece(label, NoteLinkPolicy.Normalize(source) is { } url ? style with { Link = url } : style));
        }

        // A paragraph (or a bare img) holding only an embedded picture: a Notes image.
        private ImageNoteBlock? StandaloneImage(Element element)
        {
            var image = element.Name == "img" ? element
                : element.Name is "p" or "figure" && element.Children.Where(child => child is not TextNode { Text: var text } || !string.IsNullOrWhiteSpace(text)).ToList() is [Element { Name: "img" } only] ? only
                : null;
            if (image?.Attribute("src") is not { } source || Embedded(source) is not { } bytes) return null;
            if (bytes.Length > MaximumImageBytes || _imageBytes + bytes.Length > MaximumTotalImageBytes) return null;
            _imageBytes += bytes.Length;
            var alt = Collapse(image.Attribute("alt") ?? string.Empty).Trim();
            var block = new ImageNoteBlock { Title = alt.Length > 0 ? alt[..Math.Min(alt.Length, 120)] : null };
            Images[block] = bytes;
            return block;
        }

        // data:image/png;base64,… (PNG, JPEG, GIF, BMP only, recognised by their bytes, not the label).
        private static byte[]? Embedded(string source)
        {
            if (!source.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)) return null;
            var comma = source.IndexOf(',');
            if (comma < 0 || !source[..comma].EndsWith(";base64", StringComparison.OrdinalIgnoreCase)) return null;
            if ((source.Length - comma) / 4 * 3 > MaximumImageBytes) return null;
            byte[] bytes;
            try
            {
                bytes = System.Convert.FromBase64String(source[(comma + 1)..].Trim());
            }
            catch (FormatException)
            {
                return null;
            }

            static bool Starts(byte[] data, params byte[] prefix) => data.Length >= prefix.Length && data.AsSpan(0, prefix.Length).SequenceEqual(prefix);
            return Starts(bytes, 0x89, 0x50, 0x4E, 0x47) || Starts(bytes, 0xFF, 0xD8, 0xFF) || Starts(bytes, 0x47, 0x49, 0x46, 0x38) || Starts(bytes, 0x42, 0x4D)
                ? bytes
                : null;
        }

        private static string SourceName(string source)
        {
            if (source.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return string.Empty;
            var path = source.Split('?', '#')[0].TrimEnd('/');
            var slash = Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\'));
            return Uri.UnescapeDataString(slash >= 0 ? path[(slash + 1)..] : path);
        }

        // ------------------------------------------------------------------ math

        private string? DisplayFormula(Element element)
        {
            if (element.Name == "math" && (element.Attribute("display") ?? string.Empty).Equals("block", StringComparison.OrdinalIgnoreCase))
                return Annotation(element) is { } latex ? Formula(latex) : null;
            if (element.Name == "script" && ScriptMath(element) is { } script && (element.Attribute("type") ?? string.Empty).Contains("display", StringComparison.OrdinalIgnoreCase))
                return script;
            if (HasClass(element, "math") && HasClass(element, "display") && MathSpan(element) is { } span) return span;
            if (element.Name is "p" or "div" && element.Children.Where(child => child is not TextNode { Text: var text } || !string.IsNullOrWhiteSpace(text)).ToList() is [Element only])
                return DisplayFormula(only);
            return null;
        }

        // KaTeX and MathJax keep the source next to the MathML: <annotation encoding="application/x-tex">.
        private static string? Annotation(Element math)
        {
            foreach (var child in math.Children.OfType<Element>())
            {
                if (child.Name == "annotation" && (child.Attribute("encoding") ?? string.Empty).Contains("tex", StringComparison.OrdinalIgnoreCase))
                    return string.Concat(child.Children.OfType<TextNode>().Select(node => node.Text));
                if (Annotation(child) is { } nested) return nested;
            }

            return null;
        }

        private string? ScriptMath(Element script) =>
            (script.Attribute("type") ?? string.Empty).StartsWith("math/tex", StringComparison.OrdinalIgnoreCase)
                ? Formula(string.Concat(script.Children.OfType<TextNode>().Select(node => node.Text)))
                : null;

        // pandoc: <span class="math inline">\(x^2\)</span>; KaTeX: <span class="katex">…</span>.
        private string? MathSpan(Element element)
        {
            if (HasClass(element, "katex") || HasClass(element, "katex-display"))
                return Annotation(element) is { } latex ? Formula(latex) : null;
            if (!HasClass(element, "math")) return null;
            var text = string.Concat(Texts(element)).Trim();
            if (text.StartsWith("\\(", StringComparison.Ordinal) && text.EndsWith("\\)", StringComparison.Ordinal)
                || text.StartsWith("\\[", StringComparison.Ordinal) && text.EndsWith("\\]", StringComparison.Ordinal)) text = text[2..^2];
            else if (text.StartsWith("$$", StringComparison.Ordinal) && text.EndsWith("$$", StringComparison.Ordinal) && text.Length > 4) text = text[2..^2];
            else if (text.StartsWith('$') && text.EndsWith('$') && text.Length > 2) text = text[1..^1];
            return Formula(text);
        }

        private string? Formula(string? latex)
        {
            if (string.IsNullOrWhiteSpace(latex)) return null;
            var trimmed = Collapse(latex).Trim();
            return trimmed.Length > 0 && trimmed.Length <= 4000 && options.IsFormula(trimmed) ? trimmed : null;
        }

        // ------------------------------------------------------------------ attributes and styles

        private static bool IsHidden(Element element)
        {
            if (Hidden.Contains(element.Name) && !(element.Name == "script" && (element.Attribute("type") ?? string.Empty).StartsWith("math/tex", StringComparison.OrdinalIgnoreCase)))
                return true;
            if (element.Attributes.ContainsKey("hidden")) return true;
            if ((element.Attribute("aria-hidden") ?? string.Empty).Equals("true", StringComparison.OrdinalIgnoreCase)) return true; // KaTeX's drawn copy
            var style = Css(element);
            return style.TryGetValue("display", out var display) && display.Equals("none", StringComparison.OrdinalIgnoreCase)
                || style.TryGetValue("visibility", out var visibility) && visibility.Equals("hidden", StringComparison.OrdinalIgnoreCase);
        }

        private static bool HasClass(Element element, string name) =>
            (element.Attribute("class") ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(name, StringComparer.OrdinalIgnoreCase);

        private static NoteParagraphAlignment? AlignmentOf(Element element)
        {
            var value = Css(element).TryGetValue("text-align", out var align) ? align : element.Attribute("align");
            if (element.Name == "center") value = "center";
            return value?.Trim().ToLowerInvariant() switch
            {
                "left" or "start" => NoteParagraphAlignment.Left,
                "right" or "end" => NoteParagraphAlignment.Right,
                "center" or "middle" => NoteParagraphAlignment.Center,
                _ => null,
            };
        }

        private Style StyleOf(Element element, Style style)
        {
            var name = element.Name;
            if (name is "b" or "strong" or "th") style = style with { Bold = true };
            if (name is "i" or "em" or "cite" or "dfn" or "var") style = style with { Italic = true };
            if (name is "code" or "kbd" or "samp" or "tt") style = style with { Family = CodeFontFamily };
            if (name == "font" && Size(element.Attribute("size"), legacy: true) is { } legacySize) style = style with { Points = legacySize };
            if (name == "font" && Family(element.Attribute("face")) is { } face) style = style with { Family = face };
            var css = Css(element);
            if (css.TryGetValue("font-weight", out var weight) && weight is not ("inherit" or "initial" or "unset"))
                style = style with { Bold = weight is "bold" or "bolder" || int.TryParse(weight, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) && number >= 600 };

            if (css.TryGetValue("font-style", out var fontStyle)) style = style with { Italic = fontStyle is "italic" or "oblique" };
            if (css.TryGetValue("font-size", out var size) && Size(size, legacy: false) is { } points) style = style with { Points = points };
            if (css.TryGetValue("font-family", out var family) && Family(family) is { } chosen) style = style with { Family = chosen };
            return style;
        }

        private static Dictionary<string, string> Css(Element element)
        {
            var css = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (element.Attribute("style") is not { Length: > 0 } style) return css;
            foreach (var declaration in style.Split(';'))
            {
                var colon = declaration.IndexOf(':');
                if (colon <= 0) continue;
                var value = declaration[(colon + 1)..].Replace("!important", string.Empty, StringComparison.OrdinalIgnoreCase).Trim().ToLowerInvariant();
                css[declaration[..colon].Trim()] = value;
            }

            return css;
        }

        // A size Notes can hold, or null when it is the default (or unreadable).
        private double? Size(string? value, bool legacy)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            value = value.Trim();
            double? points = null;
            if (legacy)
            {
                points = value switch { "1" => 7.5, "2" => 10, "3" => null, "4" => 13.5, "5" => 18, "6" => 24, "7" => 36, _ => null };
            }
            else if (value is "xx-small" or "x-small") points = 7.5;
            else if (value == "small") points = 10;
            else if (value == "large") points = 13.5;
            else if (value == "x-large") points = 18;
            else if (value is "xx-large" or "xxx-large") points = 24;
            else
            {
                var unit = value.TrimStart("0123456789.".ToCharArray());
                if (!double.TryParse(value[..^unit.Length], NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || number <= 0) return null;
                points = unit switch
                {
                    "pt" => number,
                    "px" => number * 0.75,
                    "em" or "rem" => number * options.DefaultPoints,
                    "%" => number / 100 * options.DefaultPoints,
                    _ => null,
                };
            }

            if (points is not { } value2 || Math.Abs(value2 - options.DefaultPoints) < 0.5) return null;
            return NoteFontSizes.Normalize(Math.Clamp(value2, 6, 72));
        }

        // The first installed family of a CSS list; "monospace" is the code family.
        private static string? Family(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            foreach (var candidate in value.Split(','))
            {
                var family = candidate.Trim().Trim('"', '\'').Trim();
                if (family.Equals("monospace", StringComparison.OrdinalIgnoreCase)) return CodeFontFamily;
                var installed = NoteFontCatalog.InstalledFamilies.FirstOrDefault(name => name.Equals(family, StringComparison.OrdinalIgnoreCase));
                if (installed is not null) return installed;
            }

            return null;
        }

        // ------------------------------------------------------------------ text

        private static IEnumerable<string> Texts(Element element)
        {
            foreach (var child in element.Children)
            {
                if (child is TextNode text) yield return text.Text;
                else if (child is Element nested && !IsHidden(nested))
                    foreach (var inner in Texts(nested)) yield return inner;
            }
        }

        private static void RawText(Element element, StringBuilder text)
        {
            foreach (var child in element.Children)
            {
                if (child is TextNode node) text.Append(node.Text);
                else if (child is Element { Name: "br" }) text.Append('\n');
                else if (child is Element nested && !IsHidden(nested)) RawText(nested, text);
            }
        }

        private static string Collapse(string text)
        {
            var builder = new StringBuilder(text.Length);
            var space = false;
            foreach (var character in text)
            {
                if (character is ' ' or '\t' or '\n' or '\r' or '\f' || character == '​')
                {
                    if (!space && character != '​') builder.Append(' ');
                    space = character != '​' || space;
                    continue;
                }

                builder.Append(character == ' ' ? ' ' : character);
                space = false;
            }

            return builder.ToString();
        }

        // No control characters in note text (tabs stay).
        private static string Clean(string text)
        {
            if (text.All(character => !char.IsControl(character) || character == '\t')) return text;
            return new string(text.Where(character => !char.IsControl(character) || character == '\t').ToArray());
        }

        private static bool EndsWithSpaceOrEmpty(Line line) =>
            line.Pieces.Count == 0 || line.Pieces[^1] is TextPiece { Text: var text } && (text.Length == 0 || text[^1] == ' ');

        // Lines as they read: no space at the end of a line (text never starts one: see Text;
        // what does start a line is a deliberate prefix, an indent or a list marker).
        private static void Finish(List<Line> lines)
        {
            foreach (var line in lines)
            {
                while (line.Pieces.Count > 0 && line.Pieces[^1] is TextPiece last && last.Text.TrimEnd(' ').Length == 0) line.Pieces.RemoveAt(line.Pieces.Count - 1);
                if (line.Pieces.Count > 0 && line.Pieces[^1] is TextPiece tail) line.Pieces[^1] = tail with { Text = tail.Text.TrimEnd(' ') };
            }

            // Not more than one empty line in a row.
            for (var index = lines.Count - 1; index > 0; index--)
                if (lines[index].Pieces.Count == 0 && lines[index - 1].Pieces.Count == 0) lines.RemoveAt(index);
        }
    }
}
