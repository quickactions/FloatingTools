using System.IO;
using System.Runtime.InteropServices;
using FloatingTools.App.Models;

namespace FloatingTools.App.Services.Controller;

/// <summary>Decides, before anything is sent, whether the process answering on AI Menu's pipe may receive it.</summary>
public interface IAiMenuServerTrust
{
    /// <summary>Null: send. Otherwise the refusal code (nothing is sent).</summary>
    string? Check(ControllerPeer server);
}

/// <summary>Decides, before a Controller request runs, whether the connected client is the AI Menu the owner paired.</summary>
public interface IAiMenuClientTrust
{
    /// <summary>Null: serve. Otherwise the refusal code (nothing runs and nothing about FloatingTools is answered).</summary>
    string? CheckClient(ControllerPeer client);
}

/// <summary>
/// FloatingTools' pairing with one AI Menu program, approved by the owner. Both pipes use it:
/// the Controller tool sends instructions only to that program (assistant pipe, FloatingTools
/// is the client) and the Controller endpoint serves only that program (FloatingTools is the
/// server).
/// <para>
/// Nothing pairs by itself. Any program running as the same user can create a pipe with AI
/// Menu's name, or connect to FloatingTools', so the first program to answer or connect is only a
/// <em>candidate</em>: it is refused (nothing is sent or served) and its full path, as Windows
/// reports it, is shown in Settings → AI Menu control with Pair and Ignore. Only the owner's
/// Pair saves it. Afterwards a peer at any other path, or in another Windows session, is refused.
/// </para>
/// <para>
/// Path matching is not proof of identity: same-user malware can replace or inject into the paired
/// AI Menu, and the executables are not code-signed (SECURITY.md).
/// </para>
/// </summary>
public sealed class PairedAiMenuServer(AppSettings settings, IAppSettingsStore store) : IAiMenuServerTrust, IAiMenuClientTrust
{
    /// <summary>A paired AI Menu exists and this program is not it.</summary>
    public const string UntrustedServerCode = "untrusted_server";

    /// <summary>No AI Menu is paired yet: the program that answered is offered for pairing in Settings.</summary>
    public const string NotPairedCode = "aimenu_not_paired";

    /// <summary>The connecting client is not the paired AI Menu.</summary>
    public const string UntrustedClientCode = "untrusted_client";

    private readonly Lock _gate = new();
    private string? _pending;

    /// <summary>The session check (tests replace it).</summary>
    public Func<int, bool> SameSession { get; init; } = ProcessSessions.IsSameSession;

    /// <summary>After a candidate appears, a Pair, an Ignore or a Forget (possibly on a worker thread).</summary>
    public event EventHandler? Changed;

    public string? PairedPath
    {
        get
        {
            lock (_gate) return settings.Controller.PairedAiMenuPath;
        }
    }

    /// <summary>The program that last answered or connected while nothing was paired (memory only).</summary>
    public string? PendingPath
    {
        get
        {
            lock (_gate) return _pending;
        }
    }

    public string? Check(ControllerPeer server) => Decide(server, UntrustedServerCode);

    public string? CheckClient(ControllerPeer client) => Decide(client, UntrustedClientCode);

    private string? Decide(ControllerPeer peer, string untrusted)
    {
        ArgumentNullException.ThrowIfNull(peer);
        if (peer.ProcessId <= 0 || Normalize(peer.ImagePath) is not { } path || !SameSession(peer.ProcessId)) return untrusted;
        bool offered;
        lock (_gate)
        {
            var paired = settings.Controller.PairedAiMenuPath;
            if (paired is not null) return string.Equals(paired, path, StringComparison.OrdinalIgnoreCase) ? null : untrusted;
            offered = !string.Equals(_pending, path, StringComparison.OrdinalIgnoreCase);
            _pending = path;
        }

        if (offered) Changed?.Invoke(this, EventArgs.Empty);
        return NotPairedCode;
    }

    /// <summary>
    /// The owner's Pair in Settings, for the path Settings shows. False (nothing saved) when that is
    /// no longer the candidate, something is already paired, or the settings cannot be saved.
    /// </summary>
    public bool Pair(string shownPath)
    {
        lock (_gate)
        {
            if (settings.Controller.PairedAiMenuPath is not null || _pending is null
                || !string.Equals(_pending, Normalize(shownPath), StringComparison.OrdinalIgnoreCase)) return false;
            settings.Controller.PairedAiMenuPath = _pending;
            if (!store.Save(settings))
            {
                settings.Controller.PairedAiMenuPath = null;
                return false;
            }

            _pending = null;
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>The owner's Ignore: the candidate is dropped (it is offered again if it answers again).</summary>
    public void Ignore()
    {
        lock (_gate)
        {
            if (_pending is null) return;
            _pending = null;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The owner's Forget: nothing is paired until the owner pairs again.</summary>
    public bool Forget()
    {
        lock (_gate)
        {
            var previous = settings.Controller.PairedAiMenuPath;
            if (previous is null) return true;
            settings.Controller.PairedAiMenuPath = null;
            if (!store.Save(settings))
            {
                settings.Controller.PairedAiMenuPath = previous;
                return false;
            }
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>A fully qualified local path (no UNC share) in canonical form, or null.</summary>
    public static string? Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 1024 || !Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal))
            return null;
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }
}

/// <summary>Whether a process runs in this process's Windows logon session.</summary>
public static class ProcessSessions
{
    public static bool IsSameSession(int processId) =>
        processId > 0 && ProcessIdToSessionId((uint)processId, out var other)
        && ProcessIdToSessionId((uint)Environment.ProcessId, out var own) && other == own;

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ProcessIdToSessionId(uint processId, out uint sessionId);
}
