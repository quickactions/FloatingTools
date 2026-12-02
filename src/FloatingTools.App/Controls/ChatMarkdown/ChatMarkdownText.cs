using System.Text;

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
}
