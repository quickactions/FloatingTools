using System.IO;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace FloatingTools.App.Services;

/// <summary>
/// Where FloatingTools keeps its data (settings, notes, chats, keys), and the name that
/// identifies this data to other processes (the single-instance lock, the Controller pipe).
///
/// Normally <c>%LOCALAPPDATA%\FloatingTools</c>. The <c>FLOATINGTOOLS_DATA_ROOT</c> environment
/// variable points a process at another folder: automated tests use it so a test copy of the
/// app never reads or writes the user's own data, and never answers on the user's own
/// Controller endpoint. A process with an override is a separate scope: its lock and its
/// pipe names differ from the user's instance.
/// </summary>
public static class AppDataLocation
{
    public const string RootOverrideVariable = "FLOATINGTOOLS_DATA_ROOT";

    private static readonly Lazy<(string Root, string? Scope)> Resolved = new(Resolve);

    /// <summary>The data folder.</summary>
    public static string Root => Resolved.Value.Root;

    /// <summary>The isolation scope (the normalized override folder), or null for the user's own data.</summary>
    public static string? IsolationScope => Resolved.Value.Scope;

    /// <summary>A file or folder in the data folder.</summary>
    public static string PathOf(string name) => Path.Combine(Root, name);

    /// <summary>
    /// The 16 hex characters that name this user's (and scope's) instance:
    /// SHA-256 over UTF-8 "SID" or "SID:scope". Documented in docs/controller-protocol.md.
    /// </summary>
    public static string InstanceHash(string? scope) => InstanceHash(CurrentUserSid(), scope);

    public static string InstanceHash(string userSid, string? scope)
    {
        var identity = scope is null ? userSid : userSid + ":" + scope;
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..16];
    }

    /// <summary>How an override folder is written into the scope (full path, no trailing separator, lower case).</summary>
    public static string NormalizeScope(string root) =>
        Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).ToLowerInvariant();

    public static string CurrentUserSid() =>
        WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName;

    private static (string Root, string? Scope) Resolve()
    {
        var overrideRoot = Environment.GetEnvironmentVariable(RootOverrideVariable);
        if (!string.IsNullOrWhiteSpace(overrideRoot))
        {
            var full = Path.GetFullPath(overrideRoot);
            return (full, NormalizeScope(full));
        }

        return (Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "FloatingTools"), null);
    }
}
