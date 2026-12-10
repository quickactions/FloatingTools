using System.ComponentModel;
using System.Diagnostics;

namespace FloatingTools.App.Notes.Formatting;

/// <summary>
/// What the user typed into the link field, as a link URL. A supported http(s) URL stays as
/// it is; a bare web address ("example.com/page", "www.example.com") becomes its https link.
/// Anything else — another scheme (mailto:, javascript:, file:, ftp:), spaces, text that is
/// no address — is refused (null), never guessed into a link.
/// </summary>
public static class NoteLinkInput
{
    public static string? Normalize(string? input)
    {
        var trimmed = input?.Trim();
        if (string.IsNullOrEmpty(trimmed)) return null;
        if (NoteLinkPolicy.Normalize(trimmed) is { } url) return url;
        if (HasScheme(trimmed) || trimmed.StartsWith('/') || trimmed.StartsWith('\\')) return null;
        var guessed = NoteLinkPolicy.Normalize("https://" + trimmed);
        return guessed is not null && Uri.TryCreate(guessed, UriKind.Absolute, out var uri)
               && uri.Host.Contains('.') && !uri.Host.StartsWith('.') && !uri.Host.EndsWith('.')
            ? guessed
            : null;
    }

    // "name:" where name is a URI scheme (letters first, then letters, digits, '+' or '-'; no
    // dot, so "example.com:8080" is an address with a port, not a scheme).
    private static bool HasScheme(string text)
    {
        var colon = text.IndexOf(':');
        if (colon <= 0 || !char.IsAsciiLetter(text[0])) return false;
        for (var index = 1; index < colon; index++)
        {
            if (!(char.IsAsciiLetterOrDigit(text[index]) || text[index] is '+' or '-')) return false;
        }

        return true;
    }
}

/// <summary>Opens an inline link outside the app.</summary>
public interface INoteLinkLauncher
{
    void Open(string url);
}

/// <summary>
/// Opening inline links (Ctrl+Click): only supported http(s) URLs, in the user's own browser
/// through the shell. Tests replace <see cref="Launcher"/> so they never open one.
/// </summary>
public static class NoteLinks
{
    public static INoteLinkLauncher Launcher { get; set; } = new ShellNoteLinkLauncher();

    /// <summary>Opens <paramref name="url"/> when it is a supported link; false when it is not (or the shell refuses).</summary>
    public static bool TryOpen(string? url)
    {
        if (url is null || !NoteLinkPolicy.IsSupported(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        try
        {
            // The canonical form the URL parser accepted, so the shell sees the same http(s) link.
            Launcher.Open(uri.AbsoluteUri);
            return true;
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or PlatformNotSupportedException)
        {
            return false; // no browser registered, or the shell refused: nothing to do
        }
    }

    private sealed class ShellNoteLinkLauncher : INoteLinkLauncher
    {
        public void Open(string url) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
    }
}
