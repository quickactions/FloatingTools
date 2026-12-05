using FloatingTools.App.Controls.ChatMarkdown;
using FloatingTools.App.Models;
using FloatingTools.App.Notes;
using FloatingTools.App.Notes.Import;
using FloatingTools.App.ViewModels;
using FloatingTools.Tests.Notes.Import;

namespace FloatingTools.Tests.ViewModels;

/// <summary>
/// The Controller conversation as text, built from the messages FloatingTools shows: oldest first,
/// each with its speaker in the message's own direction, AI Menu's Markdown kept for Notes and
/// dropped for the clipboard, and everything else literal (never read as Markdown).
/// </summary>
public sealed class ControllerTranscriptFormatTests
{
    private static readonly string Nl = Environment.NewLine;

    [Fact]
    public void OneMessage_IsJustItsText_FormattedForNotes_AndAsReadForTheClipboard()
    {
        var transcript = ControllerTranscriptFormat.Build([new ControllerEntry(ControllerEntryKind.Answer, "**Beautiful** means *יפה*.")], hebrewUi: false)!;

        Assert.Equal(1, transcript.Messages);
        Assert.Equal("**Beautiful** means *יפה*.", transcript.Markdown);
        Assert.Equal("Beautiful means יפה.", transcript.PlainText);
    }

    [Fact]
    public void SeveralMessages_AreInOrder_WithAHeading_AndEachSpeakerInTheMessagesOwnDirection()
    {
        var transcript = ControllerTranscriptFormat.Build(
        [
            new ControllerEntry(ControllerEntryKind.Instruction, "תפתח לי את המחברת האחרונה"),
            new ControllerEntry(ControllerEntryKind.Receipt, "פתחתי את „יומן”."),
            new ControllerEntry(ControllerEntryKind.Instruction, "what theme is on?"),
            new ControllerEntry(ControllerEntryKind.Answer, "Dark."),
            new ControllerEntry(ControllerEntryKind.Notice, "AI Menu isn't running."),
        ], hebrewUi: true)!;

        Assert.Equal(5, transcript.Messages);
        Assert.Equal(
            "# שיחת Controller (העתק מדויק)\n\n**אני:** תפתח לי את המחברת האחרונה\n\n**תשובת AI Menu:** פתחתי את „יומן”\\.\n\n" +
            "**Me:** what theme is on?\n\n**AI Menu:** Dark.\n\n**FloatingTools:** AI Menu isn't running\\.",
            transcript.Markdown);
        Assert.Equal(
            $"אני: תפתח לי את המחברת האחרונה{Nl}{Nl}תשובת AI Menu: פתחתי את „יומן”.{Nl}{Nl}Me: what theme is on?{Nl}{Nl}AI Menu: Dark.{Nl}{Nl}FloatingTools: AI Menu isn't running.",
            transcript.PlainText);
    }

    [Fact]
    public void PlainText_IsNeverReadAsMarkdown()
    {
        const string typed = "**not bold** # 1. [link](x) $x$ <b> | a - b _c_";
        var transcript = ControllerTranscriptFormat.Build(
            [new ControllerEntry(ControllerEntryKind.Instruction, typed), new ControllerEntry(ControllerEntryKind.Answer, "ok")], hebrewUi: false)!;

        var paragraph = transcript.Markdown.Split("\n\n")[1];
        Assert.StartsWith("**Me:** ", paragraph, StringComparison.Ordinal);
        // Read back by a Markdown reader, the message is exactly what was typed.
        Assert.Equal("Me: " + typed, ChatMarkdownText.ToPlainText(paragraph));
        Assert.Contains("Me: " + typed, transcript.PlainText, StringComparison.Ordinal);
    }

    [Fact]
    public void BlankLines_AreDropped_AndEachLineIsItsOwnParagraph()
    {
        var transcript = ControllerTranscriptFormat.Build(
            [new ControllerEntry(ControllerEntryKind.Instruction, "  first\r\n\r\n\r\n   second  \n"), new ControllerEntry(ControllerEntryKind.Answer, "ok")],
            hebrewUi: false)!;

        Assert.Contains("**Me:** first\n\nsecond\n\n**AI Menu:** ok", transcript.Markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("\n\n\n", transcript.Markdown, StringComparison.Ordinal);
        Assert.Contains($"Me: first{Nl}second{Nl}{Nl}AI Menu: ok", transcript.PlainText, StringComparison.Ordinal);
    }

    [Fact]
    public void AnAnswerThatStartsWithABlock_KeepsItsBlock_UnderTheLabel()
    {
        var transcript = ControllerTranscriptFormat.Build(
            [new ControllerEntry(ControllerEntryKind.Instruction, "list"), new ControllerEntry(ControllerEntryKind.Answer, "- one\n- **two**")],
            hebrewUi: false)!;

        Assert.EndsWith("**AI Menu:**\n\n- one\n- **two**", transcript.Markdown, StringComparison.Ordinal);
        Assert.EndsWith($"AI Menu: • one{Nl}• two", transcript.PlainText, StringComparison.Ordinal);
    }

    [Fact]
    public void AnApproval_CarriesItsOutcome()
    {
        var approval = new ControllerEntry(ControllerEntryKind.Approval, "AI Menu wants to add text to “Journal”.") { ApprovalOutcome = "Allowed once." };

        var transcript = ControllerTranscriptFormat.Build([approval], hebrewUi: false)!;

        Assert.Equal($"AI Menu wants to add text to “Journal”.{Nl}Allowed once.", transcript.PlainText);
        Assert.Equal("AI Menu wants to add text to “Journal”\\.\n\nAllowed once\\.", transcript.Markdown);
    }

    [Fact]
    public void NoMessages_NoTranscript() => Assert.Null(ControllerTranscriptFormat.Build([], hebrewUi: false));

    [Fact]
    public void InANote_TheTranscriptIsLiteral_FormattedOnlyWhereAiMenuFormatted_WithoutEmptyParagraphs()
    {
        var transcript = ControllerTranscriptFormat.Build(
        [
            new ControllerEntry(ControllerEntryKind.Instruction, "מה זה **Beautiful**? [x](y) (a) and 1) \\(b\\)\n\n\nsecond line"),
            new ControllerEntry(ControllerEntryKind.Answer, "**Beautiful** הוא *יפה*.\n\n\n- ראשון\n- second"),
        ], hebrewUi: true)!;

        var blocks = MarkdownNoteConverter.Convert(transcript.Markdown, MarkdownNoteConverterTests.Options with { Compact = true }).Blocks;
        var text = string.Join("\n", blocks.OfType<TextNoteBlock>().Select(MarkdownNoteConverterTests.Visible));

        Assert.Equal(
            "שיחת Controller (העתק מדויק)\nאני: מה זה **Beautiful**? [x](y) (a) and 1) \\(b\\)\nsecond line\nתשובת AI Menu: Beautiful הוא יפה.\n• ראשון\n• second",
            text);
        Assert.DoesNotContain(blocks.OfType<TextNoteBlock>(), block => MarkdownNoteConverterTests.Visible(block).Length == 0);
        var answer = blocks.OfType<TextNoteBlock>().Single(block => MarkdownNoteConverterTests.Visible(block).StartsWith("תשובת", StringComparison.Ordinal));
        Assert.True(MarkdownNoteConverterTests.StyleOf(answer, "Beautiful").Bold);
        Assert.True(MarkdownNoteConverterTests.StyleOf(answer, "תשובת AI Menu:").Bold);
        var instruction = blocks.OfType<TextNoteBlock>().Single(block => MarkdownNoteConverterTests.Visible(block).Contains("אני:", StringComparison.Ordinal));
        Assert.False(MarkdownNoteConverterTests.StyleOf(instruction, "**Beautiful**").Bold);
        Assert.Empty(MarkdownNoteConverterTests.Formulas(instruction));
    }
}
