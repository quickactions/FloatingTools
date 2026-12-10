using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace FloatingTools.App.Services;

/// <summary>
/// N9: the standard Windows Open dialog for PDFs, the default app for opening a stored
/// document (the shell's "open" verb on the file itself — no command line, no arguments),
/// and a short message box when something did not work.
/// </summary>
public sealed class WindowsNoteDocumentService : INoteDocumentService
{
    // Win32 errors when no app is associated with the file type.
    private const int ErrorNoAssociation = 1155;
    private const int ErrorClassNotRegistered = 0x483;

    public Task<string?> PickPdfAsync(CancellationToken cancellationToken = default)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Add PDF",
            Filter = "PDF files (*.pdf)|*.pdf",
            CheckFileExists = true,
            Multiselect = false
        };
        var owner = Owner();
        var accepted = owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner);
        return Task.FromResult(accepted == true ? dialog.FileName : null);
    }

    public async Task<NoteDocumentLaunchResult> OpenAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!Path.IsPathFullyQualified(path) || !File.Exists(path)) return NoteDocumentLaunchResult.Failed;
        // The shell runs whatever the file type says: only a real PDF is handed over, so a tampered
        // notes.json naming another file in the store (a program, a shortcut, a script) opens nothing.
        if (!IsPdf(path)) return NoteDocumentLaunchResult.Failed;
        try
        {
            await Task.Run(() =>
            {
                using var process = Process.Start(new ProcessStartInfo(path)
                {
                    UseShellExecute = true,
                    Verb = "open",
                    WorkingDirectory = Path.GetDirectoryName(path)!
                });
            }, cancellationToken);
            return NoteDocumentLaunchResult.Opened;
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode is ErrorNoAssociation or ErrorClassNotRegistered)
        {
            return NoteDocumentLaunchResult.NoHandler;
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or IOException)
        {
            return NoteDocumentLaunchResult.Failed;
        }
    }

    /// <summary>A ".pdf" name and a file that starts with the PDF signature ("%PDF-").</summary>
    public static bool IsPdf(string path)
    {
        if (!string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Span<byte> header = stackalloc byte[5];
            return stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) == header.Length && header.SequenceEqual("%PDF-"u8);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public void ShowProblem(string message)
    {
        if (Owner() is { } owner) MessageBox.Show(owner, message, "FloatingTools", MessageBoxButton.OK, MessageBoxImage.Warning);
        else MessageBox.Show(message, "FloatingTools", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private static Window? Owner() =>
        Application.Current?.Windows.OfType<Window>().FirstOrDefault(window => window.IsActive)
        ?? Application.Current?.MainWindow;
}
