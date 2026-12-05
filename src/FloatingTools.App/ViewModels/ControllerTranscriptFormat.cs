using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using FloatingTools.App.Controls.ChatMarkdown;
using FloatingTools.App.Services.Controller;

namespace FloatingTools.App.ViewModels;

/// <summary>
/// The Controller conversation as text, from the messages FloatingTools shows (the authoritative
/// list, never the model's memory of it): oldest first, each message with its speaker. AI Menu's
/// answers are Markdown (rendered in the tool, imported as formatting by Notes, and copied as the
/// text a reader sees); everything else is plain text and is never read as Markdown.
///
/// One message is just its text. Several get a heading and a speaker label each. A label is in the
/// message's own direction (Hebrew words for a right-to-left message), so a note paragraph that
/// starts with it keeps the message's direction.
/// </summary>
public static partial class ControllerTranscriptFormat
{
    public static ControllerTranscript? Build(IReadOnlyList<ControllerEntry> entries, bool hebrewUi)
    {
        if (entries.Count == 0) return null;
        var single = entries.Count == 1;
        var plain = new List<string>();
        var markdown = new List<string>();
        if (!single) markdown.Add("# " + (hebrewUi ? "שיחת Controller (העתק מדויק)" : "Controller conversation (exact copy)"));
        foreach (var entry in entries)
        {
            var label = single ? null : Label(entry);
            plain.Add((label is null ? string.Empty : label + ": ") + PlainBody(entry));
            markdown.Add(MarkdownBody(entry, label));
        }

        return new ControllerTranscript(entries.Count, string.Join("\n\n", plain).Replace("\n", Environment.NewLine, StringComparison.Ordinal),
            string.Join("\n\n", markdown));
    }

    /// <summary>Who said it, in the message's own direction.</summary>
    public static string Label(ControllerEntry entry)
    {
        var rtl = entry.TextFlowDirection == FlowDirection.RightToLeft;
        return (entry.Kind, rtl) switch
        {
            (ControllerEntryKind.Instruction, false) => "Me",
            (ControllerEntryKind.Instruction, true) => "אני",
            (ControllerEntryKind.Question, true) => "שאלת AI Menu",
            (ControllerEntryKind.Answer or ControllerEntryKind.Receipt, true) => "תשובת AI Menu",
            (ControllerEntryKind.Answer or ControllerEntryKind.Receipt or ControllerEntryKind.Question, false) => "AI Menu",
            (_, true) => "הודעת FloatingTools",
            _ => "FloatingTools",
        };
    }

    /// <summary>The message as a reader sees it: an answer's Markdown markers dropped; an approval with its outcome.</summary>
    public static string PlainBody(ControllerEntry entry)
    {
        var text = entry.Kind == ControllerEntryKind.Answer ? ChatMarkdownText.ToPlainText(entry.Text) : Lines(entry.Text);
        return entry.ApprovalOutcome is { } outcome ? text + "\n" + outcome.Trim() : text;
    }

    private static string MarkdownBody(ControllerEntry entry, string? label)
    {
        var prefix = label is null ? string.Empty : "**" + Escape(label) + ":** ";
        if (entry.Kind == ControllerEntryKind.Answer)
        {
            // As Quick Chat hands an answer to Notes: \( \) and \[ \] math as dollar math first.
            var answer = ChatMarkdownText.NormalizeMathDelimiters(entry.Text.Replace("\r\n", "\n", StringComparison.Ordinal)).Trim();
            // A label joins the first paragraph; before a list, heading, quote, table or code it stands alone.
            return label is null ? answer
                : BlockStart().IsMatch(answer) ? prefix.TrimEnd() + "\n\n" + answer
                : prefix + answer;
        }

        // Plain text: each line its own paragraph (as Notes keeps plain text), every Markdown
        // character escaped, blank lines dropped (a note's paragraphs have their own spacing).
        var paragraphs = Lines(entry.Text).Split('\n').Select(Escape).ToList();
        if (entry.ApprovalOutcome is { } outcome) paragraphs.Add(Escape(outcome.Trim()));
        if (paragraphs.Count == 0) paragraphs.Add(string.Empty);
        paragraphs[0] = prefix + paragraphs[0];
        return string.Join("\n\n", paragraphs);
    }

    /// <summary>Lines without blank ones or leading white space (which Markdown would read as code).</summary>
    private static string Lines(string text) =>
        string.Join("\n", text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n')
            .Select(line => line.Trim()).Where(line => line.Length > 0));

    /// <summary>
    /// Every character Markdown could read as syntax, escaped: plain text stays exactly as written.
    /// Brackets become entities, not "\[" and "\]", which FloatingTools reads as LaTeX display math
    /// (as "\(" … "\)" is inline math), so parentheses are left as they are, except a ")" that
    /// would make leading digits a numbered list.
    /// </summary>
    public static string Escape(string text)
    {
        var builder = new StringBuilder(text.Length + 8);
        var leadingDigits = true;
        foreach (var character in text)
        {
            switch (character)
            {
                case '[': builder.Append("&#91;"); break;
                case ']': builder.Append("&#93;"); break;
                case ')' when leadingDigits && builder.Length > 0: builder.Append("&#41;"); break;
                case '\\' or '`' or '*' or '_' or '{' or '}' or '<' or '>' or '#' or '+' or '-' or '.' or '!' or '|' or '$' or '~'
                    or '=' or '&' or '^' or ':':
                    builder.Append('\\').Append(character);
                    break;
                default: builder.Append(character); break;
            }

            leadingDigits &= char.IsAsciiDigit(character);
        }

        return builder.ToString();
    }

    [GeneratedRegex(@"^\s*(#|>|\||```|~~~|\$\$|[-*+]\s|\d+[.)]\s)")]
    private static partial Regex BlockStart();
}
