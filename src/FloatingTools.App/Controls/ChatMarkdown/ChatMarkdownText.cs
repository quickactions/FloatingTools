using System.Globalization;
using System.Text;
using Markdig;
using Markdig.Extensions.Mathematics;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using MarkdownTable = Markdig.Extensions.Tables.Table;
using MarkdownTableCell = Markdig.Extensions.Tables.TableCell;
using MarkdownTableRow = Markdig.Extensions.Tables.TableRow;

namespace FloatingTools.App.Controls.ChatMarkdown;

/// <summary>
/// Model answers write math as \( … \) and \[ … \] as often as $ … $ and $$ … $$. Markdown
/// reads "\(" as an escaped parenthesis, so before parsing these become dollar math. Code
/// (fenced blocks and `inline` spans) is left exactly as it is.
/// </summary>
public static class ChatMarkdownText
{
    public static string NormalizeMathDelimiters(string? markdown)
    {
        if (string.IsNullOrEmpty(markdown)) return string.Empty;
        if (!markdown.Contains("\\(", StringComparison.Ordinal) && !markdown.Contains("\\[", StringComparison.Ordinal))
        {
            return markdown;
        }

        // Lines are grouped into runs of prose and runs of fenced code; only prose is converted.
        var parts = new List<string>();
        var lines = markdown.Split('\n');
        string? fence = null;
        var prose = new List<string>();
        foreach (var line in lines)
        {
            var trimmed = line.TrimStart();
            if (fence is null && (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal)))
            {
                FlushProse();
                fence = trimmed[..3];
                parts.Add(line);
                continue;
            }

            if (fence is not null)
            {
                if (trimmed.StartsWith(fence, StringComparison.Ordinal)) fence = null;
                parts.Add(line);
                continue;
            }

            prose.Add(line);
        }

        FlushProse();
        return string.Join('\n', parts);

        void FlushProse()
        {
            if (prose.Count == 0) return;
            parts.Add(ConvertProse(string.Join('\n', prose)));
            prose.Clear();
        }
    }

    /// <summary>Prose (no fences): \( \) and \[ \] outside `code` become $ and $$.</summary>
    private static string ConvertProse(string text)
    {
        var result = new StringBuilder(text.Length);
        var index = 0;
        while (index < text.Length)
        {
            var character = text[index];
            if (character == '`')
            {
                // A code span: copied as it is up to the same run of backticks.
                var run = 1;
                while (index + run < text.Length && text[index + run] == '`') run++;
                var marker = new string('`', run);
                var close = text.IndexOf(marker, index + run, StringComparison.Ordinal);
                var end = close < 0 ? index + run : close + run;
                result.Append(text, index, end - index);
                index = end;
                continue;
            }

            if (character == '\\' && index + 1 < text.Length && text[index + 1] is '(' or '[')
            {
                var display = text[index + 1] == '[';
                var closing = display ? "\\]" : "\\)";
                var close = text.IndexOf(closing, index + 2, StringComparison.Ordinal);
                // Inline math stays within its paragraph; display math may span lines.
                var content = close < 0 ? null : text[(index + 2)..close];
                if (content is not null && content.Trim().Length > 0 && (display || !content.Contains("\n\n", StringComparison.Ordinal)))
                {
                    var latex = content.Trim();
                    if (display)
                    {
                        // On lines of its own, as Markdown display math.
                        if (result.Length > 0 && result[^1] != '\n') result.Append('\n');
                        result.Append("$$\n").Append(latex).Append("\n$$");
                        index = close + 2;
                        if (index < text.Length && text[index] != '\n') result.Append('\n');
                    }
                    else
                    {
                        result.Append('$').Append(latex.Replace("\n", " ", StringComparison.Ordinal)).Append('$');
                        index = close + 2;
                    }

                    continue;
                }
            }

            if (character == '\\' && index + 1 < text.Length)
            {
                // Any other escape stays a pair (so "\\(" is not read as a delimiter).
                result.Append(text, index, 2);
                index += 2;
                continue;
            }

            result.Append(character);
            index++;
        }

        return result.ToString();
    }

    /// <summary>Whether the Markdown holds a table (not one quoted inside code).</summary>
    public static bool HasTable(string markdown) =>
        Markdown.Parse(NormalizeMathDelimiters(markdown.Replace("\r\n", "\n", StringComparison.Ordinal)), PlainPipeline)
            .Descendants<MarkdownTable>().Any();

    private static readonly MarkdownPipeline PlainPipeline = new MarkdownPipelineBuilder()
        .UsePipeTables()
        .UseTaskLists()
        .UseMathematics()
        .UseAutoLinks()
        .UseEmphasisExtras()
        .DisableHtml()
        .Build();

    /// <summary>
    /// An answer's Markdown as the text a reader sees: emphasis and code markers dropped, headings
    /// and paragraphs as lines, list items with "•" or their number, table cells separated by tabs,
    /// math as its <c>$…$</c> source and a link as its text (with the address when it differs).
    /// For copying and previews; nothing is lost but the markers.
    /// </summary>
    public static string ToPlainText(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown)) return string.Empty;
        var document = Markdown.Parse(NormalizeMathDelimiters(markdown.Replace("\r\n", "\n", StringComparison.Ordinal)), PlainPipeline);
        var lines = new List<string>();
        foreach (var block in document) AppendBlock(block, lines);
        return string.Join("\n", lines).Trim();
    }

    private static void AppendBlock(Block block, List<string> lines)
    {
        switch (block)
        {
            case ListBlock list:
            {
                var number = list.IsOrdered && int.TryParse(list.OrderedStart, NumberStyles.Integer, CultureInfo.InvariantCulture, out var start) ? start : 1;
                foreach (var item in list.OfType<ListItemBlock>())
                {
                    var marker = list.IsOrdered ? $"{number++}. " : "• ";
                    var inner = new List<string>();
                    foreach (var child in item) AppendBlock(child, inner);
                    for (var index = 0; index < inner.Count; index++)
                        lines.Add((index == 0 ? marker : new string(' ', marker.Length)) + inner[index]);
                }

                break;
            }
            case MarkdownTable table:
                foreach (var row in table.OfType<MarkdownTableRow>())
                    lines.Add(string.Join("\t", row.OfType<MarkdownTableCell>().Select(cell =>
                        string.Join(" ", cell.OfType<LeafBlock>().Select(leaf => leaf.Inline is { } inline ? InlineText(inline) : string.Empty)))));
                break;
            case MathBlock math:
                lines.Add("$$" + string.Join("\n", math.Lines.Lines.Take(math.Lines.Count).Select(line => line.ToString())).Trim() + "$$");
                break;
            case CodeBlock code:
                lines.AddRange(code.Lines.Lines.Take(code.Lines.Count).Select(line => line.ToString()));
                break;
            case ThematicBreakBlock:
                break;
            case LeafBlock { Inline: { } inline }:
                lines.AddRange(InlineText(inline).Split('\n'));
                break;
            case ContainerBlock container:
                foreach (var child in container) AppendBlock(child, lines);
                break;
        }
    }

    private static string InlineText(ContainerInline container)
    {
        var builder = new StringBuilder();
        foreach (var inline in container)
        {
            switch (inline)
            {
                case LiteralInline literal: builder.Append(literal.Content.ToString()); break;
                case CodeInline code: builder.Append(code.Content); break;
                case MathInline math: builder.Append('$').Append(math.Content.ToString()).Append('$'); break;
                case AutolinkInline autolink: builder.Append(autolink.Url); break;
                case HtmlEntityInline entity: builder.Append(entity.Transcoded.ToString()); break;
                case LineBreakInline: builder.Append('\n'); break;
                case LinkInline { IsImage: true } image: builder.Append(InlineText(image)); break;
                case LinkInline link:
                {
                    var text = InlineText(link);
                    builder.Append(text);
                    if (!string.IsNullOrWhiteSpace(link.Url) && !string.Equals(link.Url, text, StringComparison.Ordinal))
                        builder.Append(" (").Append(link.Url).Append(')');
                    break;
                }
                case ContainerInline other: builder.Append(InlineText(other)); break;
            }
        }

        return builder.ToString();
    }
}
