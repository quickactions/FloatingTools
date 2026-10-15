using FloatingTools.App.Notes.Formatting;

namespace FloatingTools.Tests;

/// <summary>Records the links the app asked to open, instead of opening the user's browser.</summary>
internal sealed class TestLinkLauncher : INoteLinkLauncher
{
    public static TestLinkLauncher Instance { get; } = new();

    private readonly List<string> _opened = [];

    public IReadOnlyList<string> Opened
    {
        get { lock (_opened) return [.. _opened]; }
    }

    public void Open(string url)
    {
        lock (_opened) _opened.Add(url);
    }

    public void Clear()
    {
        lock (_opened) _opened.Clear();
    }
}
