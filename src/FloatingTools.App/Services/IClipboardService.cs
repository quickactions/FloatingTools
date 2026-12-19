namespace FloatingTools.App.Services;

public interface IClipboardService
{
    void SetText(string text);

    /// <summary>A Markdown answer: its source as text, and marked so Notes can read its structure.</summary>
    void SetMarkdown(string markdown) => SetText(markdown);
}

public sealed class NullClipboardService : IClipboardService
{
    public void SetText(string text)
    {
    }
}
