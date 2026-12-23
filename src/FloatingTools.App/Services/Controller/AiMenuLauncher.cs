using System.ComponentModel;
using System.Diagnostics;
using System.IO;

namespace FloatingTools.App.Services.Controller;

/// <summary>How an owner's "Open AI Menu" went, up to the point Windows accepted (or did not accept) the start.</summary>
public enum AiMenuLaunchStatus
{
    Started,

    /// <summary>The paired program already runs in this Windows session; nothing was started.</summary>
    AlreadyRunning,

    /// <summary>No usable AI Menu program is recorded (nothing paired, or not a local .exe path).</summary>
    NoPath,

    /// <summary>The recorded program is no longer there.</summary>
    Missing,

    Failed,
}

public sealed record AiMenuLaunch(AiMenuLaunchStatus Status, string? Path = null, string? Error = null);

/// <summary>Starts AI Menu for the owner's explicit click. Never called for anything else.</summary>
public interface IAiMenuLauncher
{
    AiMenuLaunch Open();
}

/// <summary>
/// Starts only the AI Menu program the owner paired (Settings → AI Menu control): a fully qualified
/// local .exe, with no arguments. There is no other source for the path, and no search for one.
/// Starting it grants nothing: the pairing, access and version checks still decide what happens next.
/// </summary>
public sealed class PairedAiMenuLauncher(Func<string?> pairedPath) : IAiMenuLauncher
{
    public Func<string, bool> FileExists { get; init; } = File.Exists;

    public Func<string, bool> IsRunning { get; init; } = IsRunningInThisSession;

    public Action<string> Start { get; init; } = StartProgram;

    public AiMenuLaunch Open()
    {
        if (PairedAiMenuServer.Normalize(pairedPath()) is not { } path
            || path.StartsWith(@"\\", StringComparison.Ordinal)
            || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return new(AiMenuLaunchStatus.NoPath);
        if (!FileExists(path)) return new(AiMenuLaunchStatus.Missing, path);
        try
        {
            if (IsRunning(path)) return new(AiMenuLaunchStatus.AlreadyRunning, path);
            Start(path);
            return new(AiMenuLaunchStatus.Started, path);
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return new(AiMenuLaunchStatus.Failed, path, exception.Message);
        }
    }

    /// <summary>A same-named process whose image path cannot be read counts as running: no second copy is started.</summary>
    internal static bool IsRunningInThisSession(string path)
    {
        var running = false;
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(path)))
        {
            using (process)
            {
                if (running || !ProcessSessions.IsSameSession(process.Id)) continue;
                try
                {
                    running = string.Equals(process.MainModule?.FileName, path, StringComparison.OrdinalIgnoreCase);
                }
                catch (Win32Exception) { running = true; }
                catch (InvalidOperationException) { }      // it exited meanwhile
            }
        }

        return running;
    }

    private static void StartProgram(string path) => Process.Start(new ProcessStartInfo(path)
    {
        // As a double-click would, so Windows' own checks apply; an error comes back here, without a Windows dialog.
        UseShellExecute = true,
        ErrorDialog = false,
        WorkingDirectory = Path.GetDirectoryName(path),
    })?.Dispose();
}
