using System.Globalization;
using System.Net;
using System.Text;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Formatting;
using FloatingTools.App.Notes.MathInput;
using FloatingTools.App.Notes.Tables;
using FloatingTools.App.SharedUi.Direction;
using Markdig;
using Markdig.Extensions.Mathematics;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Extensions.Yaml;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace FloatingTools.App.Notes.Import;

/// <summary>What the converter needs from its caller.</summary>
/// <param name="DefaultPoints">The Notes default text size, for heading sizes (<see cref="NoteHeadingStyle"/>).</param>
/// <param name="IsFormula">Whether LaTeX is a formula Notes can draw (else it stays readable text).</param>
public sealed record MarkdownImportOptions(double DefaultPoints, Func<string, bool> IsFormula)
{
    /// <summary>
    /// No blank line between blocks (paragraphs, lists, quotes, a list item's paragraphs): a
    /// note's paragraphs already have their own spacing. Used for Quick Chat answers; a file
    /// import keeps the blank lines it always had.
    /// </summary>
    public bool Compact { get; init; }
}

/// <summary>The note content made from a Markdown file: ordinary Notes blocks, nothing else.</summary>
public sealed record MarkdownImportResult(IReadOnlyList<NoteBlock> Blocks)
{
    /// <summary>Nothing to show: the file was empty or only whitespace.</summary>
    public bool IsEmpty => Blocks.Count == 0;
}

/// <summary>
/// N8: Markdown → ordinary, editable Notes content (one-time import; the file is never kept
/// or linked). Markdig parses the Markdown; this maps what it found onto what Notes already
/// has — text, bold, italic, links, sizes, font families, paragraph alignment, inline
/// formulas and formula blocks — and keeps everything else readable as text:
///
/// - headings: bold, larger for levels 1–3 (<see cref="NoteHeadingStyle"/>);
/// - lists: "• item" / "1. item" lines, nested ones indented; task items "☐" / "☑";
/// - quotes: lines starting "│ "; horizontal rules: a centred "────────────";
/// - code: the text in a monospace family, line breaks kept;
/// - tables: Notes tables (header row, cells with their formatting and formulas, centred
///   columns centred; "\|" is a pipe in a cell). A table past the table limits stays text:
///   one line per row, cells separated by " | ", the header row bold;
/// - images: "[Image: alt]" (linked for http/https; a local file's name in brackets) —
///   nothing is read or downloaded;
/// - raw HTML: its text only (tags, scripts and styles dropped) — nothing is executed;
/// - links: http/https become Notes links (inert until Ctrl+Click); any other target is
///   kept as text after the label.
///
/// Consecutive Markdown blocks reading in the same direction share one Notes text block
/// (Notes gives each text block one direction, from its first strong letter); where the
/// direction changes — a Hebrew section after an English one — a new text block starts, so
/// each part reads as the normal direction resolver decides. A very long document is split
/// the same way into text blocks of moderate size (<see cref="BlockCharacters"/>). Formulas
/// (<c>$…$</c> anywhere, tables included, as inline formulas; <c>$$…$$</c> fenced or alone in
/// a paragraph as formula blocks) keep their LaTeX as written and are kept as formulas only
/// when Notes can draw them (<see cref="LatexCompatibility"/> included); anything else stays
/// text, with its dollars.
/// </summary>
public static class MarkdownNoteConverter
{
    /// <summary>Deeper nesting (quotes in lists in quotes …) is kept as plain text, never recursed into.</summary>
    public const int MaximumNesting = 32;

    /// <summary>
    /// The most one Notes text block takes from an import: a longer document becomes several
    /// text blocks, split where its Markdown blocks meet (between lines only when one Markdown
    /// block is itself that long). One editor holding a very tall document is where WPF's text
    /// layout stops keeping up — an 18,000-line block took minutes to open, its first 9,000
    /// lines under a second — while blocks of this size open in time linear in the document.
    /// </summary>
    public const int BlockCharacters = 30_000;

    /// <inheritdoc cref="BlockCharacters"/>
    public const int BlockLines = 1_000;

    public const string CodeFontFamily = "Consolas";
    public const string QuotePrefix = "│ ";
    public const string Rule = "────────────";
    public const string CellSeparator = " | ";
    internal const string Indent = "    ";
    internal static readonly string[] Bullets = ["•", "◦", "▪"];

    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePipeTables()
        .UseTaskLists()
        .UseMathematics()
        .UseAutoLinks()
        .UseYamlFrontMatter()
        .Build();

    public static MarkdownImportResult Convert(string markdown, MarkdownImportOptions options)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        ArgumentNullException.ThrowIfNull(options);
        var writer = new Writer(options);
        MarkdownDocument document;
        try
        {
            document = Markdown.Parse(markdown, Pipeline);
        }
        catch (ArgumentException)
        {
            // Markdig declines input nested past its own safety limit (thousands of brackets
            // or emphasis markers): nothing like a real document, but still text — kept as
            // plain lines rather than refused.
            writer.PlainText(markdown);
            return new MarkdownImportResult(writer.Finish());
        }

        foreach (var block in document) writer.TopLevel(block);
        return new MarkdownImportResult(writer.Finish());
    }

    // ------------------------------------------------------------------ the intermediate model

    internal readonly record struct Style(bool Bold, bool Italic, string? Link, double? Points, string? Family);

    internal abstract record Piece(Style Style);

    internal sealed record TextPiece(string Text, Style Style) : Piece(Style);

    internal sealed record FormulaPiece(string Latex, Style Style) : Piece(Style);

    internal sealed class Line
    {
        public List<Piece> Pieces { get; } = [];
        public NoteParagraphAlignment Alignment { get; set; }

        public void Prepend(string text) => Pieces.Insert(0, new TextPiece(text, default));
    }

    /// <summary>One top-level Markdown block's lines, or a formula block.</summary>
    internal abstract record Segment;

    internal sealed record LinesSegment(List<Line> Lines) : Segment;

    internal sealed record FormulaSegment(string Latex) : Segment;

    /// <summary>An image block of the source (HTML import's embedded pictures).</summary>
    internal sealed record ImageSegment(ImageNoteBlock Image) : Segment;

    /// <summary>A table: rows of cells, each cell its lines (see <see cref="NoteTables"/> for the limits).</summary>
    internal sealed record TableSegment(List<List<List<Line>>> Rows, bool HeaderRow) : Segment;

    // ------------------------------------------------------------------ Markdown → lines

    private sealed class Writer(MarkdownImportOptions options)
    {
        private readonly List<Segment> _segments = [];

        public void TopLevel(Block block)
        {
            // A table becomes a Notes table when it fits the table limits; a larger one stays
            // readable text (one line per row, cells separated by " | "), never cut.
            if (block is Table pipeTable && TableOf(pipeTable) is { } table)
            {
                _segments.Add(table);
                return;
            }

            if (block is MathBlock math && Formula(Lines(math)) is { } latex)
            {
                _segments.Add(new FormulaSegment(latex));
                return;
            }

            // N8A: "$$…$$" on a line of its own is display math too (Markdig reads it as math
            // inside a paragraph): a paragraph of nothing but such formulas is formula blocks.
            if (block is ParagraphBlock paragraph && DisplayFormulas(paragraph) is { } formulas)
            {
                foreach (var formula in formulas) _segments.Add(new FormulaSegment(formula));
                return;
            }

            var lines = new List<Line>();
            Block(block, lines, depth: 0, listLevel: 0);
            // A block with nothing to read (only a comment, a script, an empty element) leaves no gap.
            if (lines.Any(line => line.Pieces.Count > 0)) _segments.Add(new LinesSegment(lines));
        }

        private TableSegment? TableOf(Table table)
        {
            var rows = table.OfType<TableRow>().ToList();
            var columns = rows.Count == 0 ? 0 : rows.Max(row => row.OfType<TableCell>().Count());
            if (!NoteTables.FitsLimits(rows.Count, columns)) return null;
            var result = new List<List<List<Line>>>();
            foreach (var row in rows)
            {
                var cells = new List<List<Line>>();
                var column = 0;
                foreach (var cell in row.OfType<TableCell>())
                {
                    var lines = new List<Line>();
                    _inTableCell = true;
                    try
                    {
                        foreach (var cellBlock in cell)
                            if (cellBlock is LeafBlock { Inline: { } inline }) lines.AddRange(InlineLines(inline, default));
                    }
                    finally
                    {
                        _inTableCell = false;
                    }

                    if (lines.Sum(Length) > NoteTables.MaximumCellCharacters) return null;
                    var centered = column < table.ColumnDefinitions.Count
                        && table.ColumnDefinitions[column].Alignment == TableColumnAlign.Center;
                    foreach (var line in lines)
                        if (centered) line.Alignment = NoteParagraphAlignment.Center;
                    cells.Add(lines);
                    column++;
                }

                result.Add(cells);
            }

            return new TableSegment(result, rows.Count > 0 && rows[0].IsHeader);
        }

        /// <summary>The source as it is, line by line, without Markdown's meaning.</summary>
        public void PlainText(string markdown)
        {
            var lines = markdown.Split('\n').Select(line => PlainLine(line.TrimEnd('\r'), default)).ToList();
            if (lines.Count > 0) _segments.Add(new LinesSegment(lines));
        }

        private void Block(Block block, List<Line> lines, int depth, int listLevel)
        {
            if (depth > MaximumNesting)
            {
                Flatten(block, lines);
                return;
            }

            switch (block)
            {
                case HeadingBlock heading:
                {
                    var style = new Style(NoteHeadingStyle.IsBold, false, null, NoteHeadingStyle.PointsFor(heading.Level, options.DefaultPoints), null);
                    lines.AddRange(InlineLines(heading.Inline, style));
                    break;
                }
                case ParagraphBlock paragraph:
                    lines.AddRange(InlineLines(paragraph.Inline, default));
                    break;
                case ThematicBreakBlock:
                {
                    var rule = new Line { Alignment = NoteParagraphAlignment.Center };
                    rule.Pieces.Add(new TextPiece(Rule, default));
                    lines.Add(rule);
                    break;
                }
                case QuoteBlock quote:
                {
                    var inner = new List<Line>();
                    var first = true;
                    foreach (var child in quote)
                    {
                        if (child is BlankLineBlock) continue;
                        if (!first && !options.Compact) inner.Add(new Line());
                        Block(child, inner, depth + 1, listLevel);
                        first = false;
                    }

                    foreach (var line in inner) line.Prepend(QuotePrefix);
                    lines.AddRange(inner);
                    break;
                }
                case ListBlock list:
                    List(list, lines, depth, listLevel);
                    break;
                case MathBlock math: // not at the top level, or not a formula Notes can draw: its source, readably
                    lines.Add(PlainLine("$$", default));
                    lines.AddRange(Lines(math).Select(text => PlainLine(text, default)));
                    lines.Add(PlainLine("$$", default));
                    break;
                case YamlFrontMatterBlock front:
                    lines.AddRange(Lines(front).Select(text => PlainLine(text, Code)));
                    break;
                case CodeBlock code: // fenced and indented
                    lines.AddRange(Lines(code).Select(text => PlainLine(text, Code)));
                    break;
                case HtmlBlock html:
                    foreach (var text in HtmlText.ToLines(string.Join('\n', Lines(html))))
                        lines.Add(PlainLine(text, default));
                    break;
                case Table table:
                    foreach (var row in table.OfType<TableRow>())
                    {
                        var line = new Line();
                        var style = new Style(row.IsHeader, false, null, null, null);
                        var firstCell = true;
                        foreach (var cell in row.OfType<TableCell>())
                        {
                            if (!firstCell) line.Pieces.Add(new TextPiece(CellSeparator, default));
                            firstCell = false;
                            foreach (var cellBlock in cell)
                            {
                                if (cellBlock is LeafBlock { Inline: { } inline })
                                    foreach (var cellLine in InlineLines(inline, style)) line.Pieces.AddRange(cellLine.Pieces);
                            }
                        }

                        lines.Add(line);
                    }

                    break;
                case LinkReferenceDefinitionGroup:
                case LinkReferenceDefinition:
                case BlankLineBlock:
                    break; // definitions are what reference links point to; the links carry them
                case LeafBlock { Inline: { } inline }:
                    lines.AddRange(InlineLines(inline, default));
                    break;
                case LeafBlock leaf:
                    lines.AddRange(Lines(leaf).Select(text => PlainLine(text, default)));
                    break;
                case ContainerBlock container:
                    foreach (var child in container) Block(child, lines, depth + 1, listLevel);
                    break;
            }
        }

        private void List(ListBlock list, List<Line> lines, int depth, int listLevel)
        {
            var number = list.IsOrdered && int.TryParse(list.OrderedStart, NumberStyles.Integer, CultureInfo.InvariantCulture, out var start) ? start : 1;
            var delimiter = list.OrderedDelimiter is '.' or ')' ? list.OrderedDelimiter : '.';
            foreach (var item in list.OfType<ListItemBlock>())
            {
                var inner = new List<Line>();
                foreach (var child in item)
                {
                    if (child is BlankLineBlock) continue;
                    if (inner.Count > 0 && child is not ListBlock && !options.Compact) inner.Add(new Line()); // a second paragraph in the item
                    Block(child, inner, depth + 1, child is ListBlock ? listLevel + 1 : listLevel);
                }

                // A task item shows its box instead of a bullet ("☐ item"); a numbered one keeps its number.
                var task = item.FirstOrDefault() is ParagraphBlock { Inline.FirstChild: TaskList };
                var marker = list.IsOrdered
                    ? $"{number}{delimiter} "
                    : task ? string.Empty : Bullets[listLevel % Bullets.Length] + " ";
                if (inner.Count == 0) inner.Add(new Line());
                inner[0].Prepend(marker);
                for (var index = 1; index < inner.Count; index++)
                    if (inner[index].Pieces.Count > 0) inner[index].Prepend(Indent);
                lines.AddRange(inner);
                number++;
            }
        }

        // ------------------------------------------------------------------ inlines

        // Inside an inline <script>, <style> … element: its content is not text, so it is skipped.
        private int _hiddenHtml;

        // Inside a pipe table cell "\|" is a pipe, in code and math too (GFM): Markdig leaves
        // the backslash in their raw content.
        private bool _inTableCell;

        private string CellRaw(string raw) => _inTableCell ? raw.Replace("\\|", "|", StringComparison.Ordinal) : raw;

        private List<Line> InlineLines(ContainerInline? container, Style style)
        {
            var lines = new List<Line> { new() };
            _hiddenHtml = 0;
            if (container is not null) Inlines(container, style, lines, depth: 0);
            _hiddenHtml = 0;
            if (lines.Count > 1 && lines[^1].Pieces.Count == 0) lines.RemoveAt(lines.Count - 1); // a trailing hard break
            return lines;
        }

        private void Inlines(ContainerInline container, Style style, List<Line> lines, int depth)
        {
            if (depth > MaximumNesting)
            {
                Text(lines, FlatText(container), style);
                return;
            }

            for (var inline = container.FirstChild; inline is not null; inline = inline.NextSibling)
            {
                if (_hiddenHtml > 0 && inline is not HtmlInline) continue;
                switch (inline)
                {
                    case LiteralInline literal:
                        Text(lines, literal.Content.ToString(), style);
                        break;
                    case EmphasisInline emphasis:
                        Inlines(emphasis, emphasis.DelimiterCount >= 2 ? style with { Bold = true } : style with { Italic = true }, lines, depth + 1);
                        break;
                    case MathInline math when Formula(math) is { } latex:
                        lines[^1].Pieces.Add(new FormulaPiece(latex, style));
                        break;
                    case MathInline math: // not a formula Notes can draw: its dollars and source, as text
                    {
                        var dollars = new string('$', Math.Max(1, math.DelimiterCount));
                        Text(lines, dollars + CellRaw(math.Content.ToString()) + dollars, style);
                        break;
                    }
                    case CodeInline code:
                        Text(lines, CellRaw(code.Content), style with { Family = CodeFontFamily });
                        break;
                    case LinkInline { IsImage: true } image:
                        Image(image, style, lines);
                        break;
                    case LinkInline link:
                    {
                        var url = NoteLinkPolicy.Normalize(link.Url);
                        Inlines(link, url is null ? style : style with { Link = url }, lines, depth + 1);
                        if (url is null && !string.IsNullOrWhiteSpace(link.Url) && !link.Url.StartsWith('#') && FlatText(link) != link.Url)
                            Text(lines, $" ({link.Url})", style);
                        break;
                    }
                    case AutolinkInline autolink:
                        Text(lines, autolink.Url, !autolink.IsEmail && NoteLinkPolicy.Normalize(autolink.Url) is { } target ? style with { Link = target } : style);
                        break;
                    case LineBreakInline lineBreak:
                        if (lineBreak.IsHard) lines.Add(new Line());
                        else Text(lines, " ", style); // a soft break joins the paragraph's lines, as Markdown shows them
                        break;
                    case HtmlInline html:
                        _hiddenHtml = Math.Max(0, _hiddenHtml + HtmlText.HiddenDepthChange(html.Tag));
                        if (_hiddenHtml == 0 && HtmlText.IsLineBreak(html.Tag)) lines.Add(new Line());
                        break; // other tags: only the text between them is kept
                    case HtmlEntityInline entity:
                        Text(lines, entity.Transcoded.ToString(), style);
                        break;
                    case TaskList task:
                        Text(lines, task.Checked ? "☑" : "☐", style); // the item's text follows after its own space
                        break;
                    case ContainerInline other:
                        Inlines(other, style, lines, depth + 1);
                        break;
                    default:
                        Text(lines, inline.ToString() ?? string.Empty, style);
                        break;
                }
            }
        }

        private void Image(LinkInline image, Style style, List<Line> lines)
        {
            var alt = FlatText(image).Trim();
            var source = image.Url?.Trim() ?? string.Empty;
            var name = alt.Length > 0 ? alt : SourceName(source);
            var label = name.Length > 0 ? $"[Image: {name}]" : "[Image]";
            if (NoteLinkPolicy.Normalize(source) is { } url)
            {
                Text(lines, label, style with { Link = url });
                return;
            }

            Text(lines, label, style);
            // Where a local image was, as written; an embedded one (data:…) is only bytes, not worth showing.
            if (source.Length > 0 && !source.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && SourceName(source) != name)
                Text(lines, $" ({source})", style);
        }

        private static string SourceName(string source)
        {
            if (source.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return string.Empty;
            var path = source.Split('?', '#')[0].TrimEnd('/');
            var slash = Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\'));
            return slash >= 0 ? path[(slash + 1)..] : path;
        }

        // Markdown math is a formula here only when Notes can draw it; the dollars of a price
        // ("$20") never reach this. Inline math stays on one line; display math ($$) may span
        // lines, which LaTeX reads as spaces.
        private string? Formula(MathInline math)
        {
            var latex = CellRaw(math.Content.ToString());
            if (math.DelimiterCount >= 2) latex = latex.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ');
            return Formula(latex);
        }

        private string? Formula(string? latex)
        {
            if (string.IsNullOrWhiteSpace(latex)) return null;
            var trimmed = latex.Trim();
            if (trimmed.Contains('\n') || trimmed.Contains('\r')) return null;
            return options.IsFormula(trimmed) ? trimmed : null;
        }

        // The formulas of a paragraph that is only display math ("$$…$$", white space between),
        // when Notes can draw every one of them; otherwise null (the paragraph is read as usual).
        private List<string>? DisplayFormulas(ParagraphBlock paragraph)
        {
            var formulas = new List<string>();
            for (var inline = paragraph.Inline?.FirstChild; inline is not null; inline = inline.NextSibling)
            {
                switch (inline)
                {
                    case MathInline { DelimiterCount: >= 2 } math when Formula(math) is { } latex:
                        formulas.Add(latex);
                        break;
                    case LiteralInline literal when string.IsNullOrWhiteSpace(literal.Content.ToString()):
                    case LineBreakInline:
                        break;
                    default:
                        return null;
                }
            }

            return formulas.Count > 0 ? formulas : null;
        }

        private string? Formula(IReadOnlyList<string> lines)
        {
            var latex = string.Join(" ", lines.Select(line => line.Trim()).Where(line => line.Length > 0));
            return latex.Length > 0 && options.IsFormula(latex) ? latex : null;
        }

        // ------------------------------------------------------------------ helpers

        private static readonly Style Code = new(false, false, null, null, CodeFontFamily);

        private static void Text(List<Line> lines, string text, Style style)
        {
            var clean = Clean(text);
            if (clean.Length > 0) lines[^1].Pieces.Add(new TextPiece(clean, style));
        }

        private static Line PlainLine(string text, Style style)
        {
            var line = new Line();
            var clean = Clean(text);
            if (clean.Length > 0) line.Pieces.Add(new TextPiece(clean, style));
            return line;
        }

        // No control characters in note text (tabs stay); a line break never hides inside a piece.
        private static string Clean(string text)
        {
            if (text.Length == 0) return text;
            StringBuilder? result = null;
            for (var index = 0; index < text.Length; index++)
            {
                var character = text[index];
                var replacement = character is '\r' or '\n' ? ' ' : char.IsControl(character) && character != '\t' ? '\0' : character;
                if (replacement == character && result is null) continue;
                result ??= new StringBuilder(text, 0, index, text.Length);
                if (replacement != '\0') result.Append(replacement);
            }

            return result?.ToString() ?? text;
        }

        private static IReadOnlyList<string> Lines(LeafBlock block)
        {
            var lines = block.Lines;
            var result = new List<string>(lines.Count);
            for (var index = 0; index < lines.Count; index++) result.Add(lines.Lines[index].Slice.ToString());
            return result;
        }

        private static string FlatText(MarkdownObject root)
        {
            var text = new StringBuilder();
            foreach (var node in root.Descendants())
            {
                switch (node)
                {
                    case LiteralInline literal: text.Append(literal.Content.ToString()); break;
                    case CodeInline code: text.Append(code.Content); break;
                    case HtmlEntityInline entity: text.Append(entity.Transcoded.ToString()); break;
                    case LineBreakInline: text.Append(' '); break;
                }
            }

            return text.ToString();
        }

        // Too deep to walk structurally: all of its text, one paragraph per leaf block.
        private static void Flatten(Block block, List<Line> lines)
        {
            if (block is LeafBlock { Inline: { } inline }) lines.Add(PlainLine(FlatText(inline), default));
            else if (block is LeafBlock leaf) lines.AddRange(Lines(leaf).Select(text => PlainLine(text, default)));
            foreach (var leafBlock in block.Descendants<LeafBlock>())
            {
                if (leafBlock.Inline is { } leafInline) lines.Add(PlainLine(FlatText(leafInline), default));
                else lines.AddRange(Lines(leafBlock).Select(text => PlainLine(text, default)));
            }
        }

        // ------------------------------------------------------------------ lines → Notes blocks

        public IReadOnlyList<NoteBlock> Finish() => Assemble(_segments, options.Compact);
    }

    /// <summary>
    /// Segments (a source document's top-level blocks as lines, and its formula blocks) as Notes
    /// blocks: consecutive segments of one reading direction share a text block, a change of
    /// direction or a long document starts a new one (<see cref="BlockCharacters"/>). Shared by
    /// the Markdown and HTML imports.
    /// </summary>
    internal static IReadOnlyList<NoteBlock> Assemble(IReadOnlyList<Segment> segments, bool compact = false)
    {
        var blocks = new List<NoteBlock>();
        var group = new List<Line>();
        var characters = 0;
        var direction = TextDirection.Neutral;

        void Flush()
        {
            if (group.Count == 0) return;
            var text = BuildTextBlock(group);
            text.PreserveBoundaryBefore = blocks.Count > 0; // its own direction or size: never joined with the one before
            blocks.Add(text);
            group = [];
            characters = 0;
            direction = TextDirection.Neutral;
        }

        void Add(Line line)
        {
            group.Add(line);
            characters += Length(line) + 1;
        }

        foreach (var segment in segments)
        {
            if (segment is FormulaSegment formula)
            {
                Flush();
                blocks.Add(new FormulaNoteBlock { Source = formula.Latex });
                continue;
            }

            if (segment is ImageSegment image)
            {
                Flush();
                blocks.Add(image.Image);
                continue;
            }

            if (segment is TableSegment table)
            {
                Flush();
                blocks.Add(NoteTables.FromCells(
                    table.Rows.Select(row => row.Select(BuildTextBlock)),
                    table.HeaderRow));
                continue;
            }

            var lines = ((LinesSegment)segment).Lines;
            var segmentDirection = TextDirectionResolver.Resolve(Prose(lines)).Direction;
            if (segmentDirection != TextDirection.Neutral && direction != TextDirection.Neutral && segmentDirection != direction) Flush();
            if (group.Count + 1 + lines.Count > BlockLines || characters + lines.Sum(Length) + lines.Count > BlockCharacters) Flush();
            if (group.Count > 0 && !compact) Add(new Line()); // a blank line between Markdown blocks
            foreach (var line in lines)
            {
                if (group.Count >= BlockLines || characters >= BlockCharacters) Flush(); // one Markdown block longer than a text block
                Add(line);
            }

            if (direction == TextDirection.Neutral) direction = segmentDirection;
        }

        Flush();
        return TrimEmpty(blocks);
    }

    private static IReadOnlyList<NoteBlock> TrimEmpty(List<NoteBlock> blocks) =>
        blocks.Where(block => block is not TextNoteBlock text || !string.IsNullOrWhiteSpace(text.Text)).ToList();

    private static int Length(Line line) =>
        line.Pieces.Sum(piece => piece is TextPiece text ? text.Text.Length : 1);

    private static string Prose(List<Line> lines)
    {
        var text = new StringBuilder();
        foreach (var line in lines)
        {
            foreach (var piece in line.Pieces)
                if (piece is TextPiece textPiece) text.Append(textPiece.Text);
            text.Append('\n');
        }

        return text.ToString();
    }

    /// <summary>
    /// One Notes text block: its spans (prose and formulas), its marks counted in content
    /// units (a formula is one unit), its paragraph alignments by line — then the saved
    /// form, written as every Notes writer writes it (metadata before the text).
    /// </summary>
    private static TextNoteBlock BuildTextBlock(List<Line> lines)
    {
        var spans = new List<InlineMathSpan>();
        var prose = new StringBuilder();
        var marks = new MarkBuilder();
        var paragraphs = new List<NoteParagraphFormat>();
        var unit = 0;
        for (var index = 0; index < lines.Count; index++)
        {
            if (index > 0)
            {
                prose.Append('\n');
                unit++;
            }

            var line = lines[index];
            if (line.Alignment != NoteParagraphAlignment.Auto)
                paragraphs.Add(new NoteParagraphFormat { Index = index, Align = NoteParagraphFormat.Format(line.Alignment) });
            foreach (var piece in line.Pieces)
            {
                if (piece is FormulaPiece formula)
                {
                    if (prose.Length > 0)
                    {
                        spans.Add(new InlineTextSpan(prose.ToString()));
                        prose.Clear();
                    }

                    spans.Add(new InlineFormulaSpan(formula.Latex));
                    marks.Add(unit, 1, formula.Style);
                    unit++;
                    continue;
                }

                var text = ((TextPiece)piece).Text;
                prose.Append(text);
                marks.Add(unit, text.Length, piece.Style);
                unit += text.Length;
            }
        }

        if (prose.Length > 0) spans.Add(new InlineTextSpan(prose.ToString()));
        var content = InlineMathText.Serialize(spans);
        var formatting = TextFormatting.Create(marks.Build(), paragraphs, TextUnits.From(spans));
        return new TextNoteBlock
        {
            MathEscapes = content.Escapes,
            MathInputs = content.Inputs.Count > 0 ? content.Inputs.ToList() : null,
            Formatting = NoteTextFormatting.From(formatting, content.Text, content.Escapes),
            Text = content.Text
        };
    }

    /// <summary>Marks for styled runs, one mark per kind and value over each contiguous run.</summary>
    private sealed class MarkBuilder
    {
        private readonly List<NoteTextMark> _marks = [];
        private (int Start, int End)? _bold;
        private (int Start, int End)? _italic;
        private (int Start, int End, string? Url)? _link;
        private (int Start, int End, double? Points)? _size;
        private (int Start, int End, string? Family)? _family;

        public void Add(int start, int length, Style style)
        {
            if (length <= 0) return;
            var end = start + length;
            _bold = Extend(_bold, style.Bold, start, end, (s, e) => _marks.Add(NoteTextMark.Bold(s, e - s)));
            _italic = Extend(_italic, style.Italic, start, end, (s, e) => _marks.Add(NoteTextMark.Italic(s, e - s)));
            _link = ExtendValued(_link, style.Link, start, end, (s, e, url) => _marks.Add(NoteTextMark.Link(s, e - s, url!)));
            _size = ExtendValued(_size, style.Points, start, end, (s, e, points) => _marks.Add(NoteTextMark.FontSize(s, e - s, points!.Value)));
            _family = ExtendValued(_family, style.Family, start, end, (s, e, family) => _marks.Add(NoteTextMark.FontFamily(s, e - s, family!)));
        }

        public IReadOnlyList<NoteTextMark> Build()
        {
            if (_bold is { } bold) _marks.Add(NoteTextMark.Bold(bold.Start, bold.End - bold.Start));
            if (_italic is { } italic) _marks.Add(NoteTextMark.Italic(italic.Start, italic.End - italic.Start));
            if (_link is { } link) _marks.Add(NoteTextMark.Link(link.Start, link.End - link.Start, link.Url!));
            if (_size is { } size) _marks.Add(NoteTextMark.FontSize(size.Start, size.End - size.Start, size.Points!.Value));
            if (_family is { } family) _marks.Add(NoteTextMark.FontFamily(family.Start, family.End - family.Start, family.Family!));
            _bold = _italic = null;
            _link = null;
            _size = null;
            _family = null;
            return _marks;
        }

        private static (int Start, int End)? Extend((int Start, int End)? open, bool on, int start, int end, Action<int, int> close)
        {
            if (open is { } run && (!on || run.End != start))
            {
                close(run.Start, run.End);
                open = null;
            }

            if (!on) return null;
            return open is { } current ? (current.Start, end) : (start, end);
        }

        private static (int Start, int End, T Value)? ExtendValued<T>((int Start, int End, T Value)? open, T value, int start, int end, Action<int, int, T> close)
        {
            if (open is { } run && (value is null || run.End != start || !EqualityComparer<T>.Default.Equals(run.Value, value)))
            {
                close(run.Start, run.End, run.Value);
                open = null;
            }

            if (value is null) return null;
            return open is { } current ? (current.Start, end, current.Value) : (start, end, value);
        }
    }

    /// <summary>
    /// Raw HTML, never executed: only its text survives (tags dropped, entities decoded,
    /// scripts, styles and comments removed, block-level tags and &lt;br&gt; become line breaks).
    /// </summary>
    internal static class HtmlText
    {
        private static readonly HashSet<string> BlockTags = new(StringComparer.OrdinalIgnoreCase)
        {
            "p", "div", "br", "li", "ul", "ol", "tr", "table", "h1", "h2", "h3", "h4", "h5", "h6",
            "blockquote", "pre", "section", "article", "header", "footer", "hr", "dl", "dt", "dd"
        };

        private static readonly HashSet<string> HiddenTags = new(StringComparer.OrdinalIgnoreCase)
        {
            "script", "style", "template", "noscript", "iframe", "object", "embed", "svg", "head"
        };

        public static bool IsLineBreak(string? tag) =>
            tag is not null && TagName(tag) is { } name && name.Equals("br", StringComparison.OrdinalIgnoreCase);

        /// <summary>+1 for a tag opening content that is not text (a script, a style …), −1 for its end tag.</summary>
        public static int HiddenDepthChange(string? tag)
        {
            if (tag is null || TagName(tag) is not { } name || !HiddenTags.Contains(name) || tag.EndsWith("/>", StringComparison.Ordinal)) return 0;
            return tag.StartsWith("</", StringComparison.Ordinal) ? -1 : 1;
        }

        public static IReadOnlyList<string> ToLines(string html)
        {
            var text = new StringBuilder(html.Length);
            var hidden = 0;
            var index = 0;
            while (index < html.Length)
            {
                if (html[index] != '<')
                {
                    if (hidden == 0) text.Append(html[index]);
                    index++;
                    continue;
                }

                if (string.CompareOrdinal(html, index, "<!--", 0, 4) == 0)
                {
                    var close = html.IndexOf("-->", index + 4, StringComparison.Ordinal);
                    index = close < 0 ? html.Length : close + 3;
                    continue;
                }

                var end = html.IndexOf('>', index + 1);
                if (end < 0)
                {
                    if (hidden == 0) text.Append(html, index, html.Length - index); // not a tag: keep it as text
                    break;
                }

                var tag = html.Substring(index, end - index + 1);
                if (TagName(tag) is { } name)
                {
                    var closing = tag.StartsWith("</", StringComparison.Ordinal);
                    if (HiddenTags.Contains(name) && !tag.EndsWith("/>", StringComparison.Ordinal))
                        hidden = Math.Max(0, hidden + (closing ? -1 : 1));
                    else if (hidden == 0 && BlockTags.Contains(name)) text.Append('\n');
                }

                index = end + 1;
            }

            return WebUtility.HtmlDecode(text.ToString())
                .Split('\n')
                .Select(line => line.Trim())
                .Where(line => line.Length > 0)
                .ToList();
        }

        private static string? TagName(string tag)
        {
            var start = tag.StartsWith("</", StringComparison.Ordinal) ? 2 : 1;
            var end = start;
            while (end < tag.Length && (char.IsLetterOrDigit(tag[end]) || tag[end] == '-')) end++;
            return end > start ? tag[start..end] : null;
        }
    }
}
