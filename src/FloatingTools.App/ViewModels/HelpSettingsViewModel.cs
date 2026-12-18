using System.Diagnostics;
using System.IO;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace FloatingTools.App.ViewModels;

/// <summary>The documents Help &amp; about can open: files shipped beside the app, nothing from the web.</summary>
public enum HelpDocument
{
    License,
    ThirdPartyNotices,
    LicensesFolder,
    Security
}

/// <summary>
/// Settings → Help &amp; about: the version, and the license, notices and security policy shipped
/// beside the executable. A document opens read-only in Notepad (a folder in Explorer).
/// </summary>
public sealed partial class HelpSettingsViewModel : ObservableObject, ISettingsText
{
    private readonly string _baseDirectory;
    private readonly Func<string, bool, bool> _open;

    [ObservableProperty]
    private string? _errorMessage;

    /// <param name="baseDirectory">Where the documents are (the app's folder by default).</param>
    /// <param name="open">Opens a path (true: a folder); returns whether it started.</param>
    public HelpSettingsViewModel(string? baseDirectory = null, Func<string, bool, bool>? open = null)
    {
        _baseDirectory = baseDirectory ?? AppContext.BaseDirectory;
        _open = open ?? OpenWithShell;
        Version = ReadVersion();
    }

    /// <summary>The app's version, without build metadata (for example "1.0.0").</summary>
    public string Version { get; }

    private SettingsStrings _text = SettingsStrings.English;
    private Func<SettingsStrings, string>? _error;

    public string VersionText => _text.VersionText(Version);

    public void UseText(SettingsStrings text)
    {
        _text = text ?? SettingsStrings.English;
        ErrorMessage = _error?.Invoke(_text);
        OnPropertyChanged(nameof(VersionText));
    }

    public static string FileName(HelpDocument document) => document switch
    {
        HelpDocument.License => "LICENSE.txt",
        HelpDocument.ThirdPartyNotices => "THIRD-PARTY-NOTICES.md",
        HelpDocument.LicensesFolder => "licenses",
        _ => "SECURITY.md",
    };

    [RelayCommand]
    private void Open(HelpDocument document)
    {
        var name = FileName(document);
        var path = Path.Combine(_baseDirectory, name);
        var folder = document == HelpDocument.LicensesFolder;
        if (folder ? !Directory.Exists(path) : !File.Exists(path))
        {
            _error = text => text.FileMissing(name);
            ErrorMessage = _error(_text);
            return;
        }

        _error = _open(path, folder) ? null : text => text.FileNotOpened(name);
        ErrorMessage = _error?.Invoke(_text);
    }

    private static string ReadVersion()
    {
        var assembly = typeof(HelpSettingsViewModel).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        var version = string.IsNullOrWhiteSpace(informational)
            ? assembly.GetName().Version?.ToString(3) ?? "0"
            : informational;
        var metadata = version.IndexOf('+');
        return metadata > 0 ? version[..metadata] : version;
    }

    private static bool OpenWithShell(string path, bool folder)
    {
        try
        {
            // Fixed files of the app's own folder; never a path from settings or content.
            var start = folder
                ? new ProcessStartInfo("explorer.exe") { ArgumentList = { path }, UseShellExecute = false }
                : new ProcessStartInfo("notepad.exe") { ArgumentList = { path }, UseShellExecute = false };
            using var process = Process.Start(start);
            return process is not null;
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return false;
        }
    }
}
