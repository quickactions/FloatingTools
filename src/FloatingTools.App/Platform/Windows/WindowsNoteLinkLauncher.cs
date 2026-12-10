using System.Diagnostics;
using FloatingTools.App.Services;

namespace FloatingTools.App.Platform.Windows;

public sealed class WindowsNoteLinkLauncher : INoteLinkLauncher
{
    public async Task<bool> TryOpenAsync(string url, CancellationToken cancellationToken = default)
    {
        if (!LinkUrlValidator.TryValidate(url, out var validated)) return false;
        // The canonical form the URL parser accepted, so the shell sees the same http(s) link.
        var safeUrl = new Uri(validated, UriKind.Absolute).AbsoluteUri;
        try
        {
            await Task.Run(
                () => Process.Start(new ProcessStartInfo(safeUrl) { UseShellExecute = true }),
                cancellationToken);
            return true;
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}
