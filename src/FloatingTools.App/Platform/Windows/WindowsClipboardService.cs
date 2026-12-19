using System.Windows;
using FloatingTools.App.Controls.ChatMarkdown;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Services;

namespace FloatingTools.App.Platform.Windows;

public sealed class WindowsClipboardService : IClipboardService
{
    public void SetText(string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        Clipboard.SetText(text);
    }

    public void SetMarkdown(string markdown)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(markdown);
        var data = new DataObject();
        data.SetText(markdown);
        data.SetData(NoteRichTextEditor.MarkdownClipboardFormat, ChatMarkdownText.NormalizeMathDelimiters(markdown));
        NoteRichTextEditor.ClipboardRetry(() => Clipboard.SetDataObject(data, true));
    }
}
