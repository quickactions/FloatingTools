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

    public void ShowProblem(string message)
    {
        if (Owner() is { } owner) MessageBox.Show(owner, message, "FloatingTools", MessageBoxButton.OK, MessageBoxImage.Warning);
        else MessageBox.Show(message, "FloatingTools", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private static Window? Owner() =>
        Application.Current?.Windows.OfType<Window>().FirstOrDefault(window => window.IsActive)
        ?? Application.Current?.MainWindow;
}
