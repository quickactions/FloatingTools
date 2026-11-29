using System.Windows;
using Microsoft.Win32;

namespace FloatingTools.App.Services;

/// <summary>N8: the standard Windows Open dialog for Markdown files, and a short message when an import fails.</summary>
public sealed class WindowsNoteImportService : INoteImportService
{
    public Task<string?> PickMarkdownFileAsync(CancellationToken cancellationToken = default)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Import Markdown",
            Filter = "Markdown files (*.md;*.markdown)|*.md;*.markdown",
            CheckFileExists = true,
            Multiselect = false
        };
        var owner = Owner();
        var accepted = owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner);
        return Task.FromResult(accepted == true ? dialog.FileName : null);
    }

    public Task<string?> PickImportFileAsync(CancellationToken cancellationToken = default)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Import into Notes",
            Filter = "Markdown and HTML (*.md;*.markdown;*.html;*.htm)|*.md;*.markdown;*.html;*.htm"
                + "|Markdown files (*.md;*.markdown)|*.md;*.markdown|HTML files (*.html;*.htm)|*.html;*.htm",
            CheckFileExists = true,
            Multiselect = false
        };
        var owner = Owner();
        var accepted = owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner);
        return Task.FromResult(accepted == true ? dialog.FileName : null);
    }

    public void ShowImportFailed(string fileName, string reason) =>
        MessageBox.Show(
            $"Could not import “{fileName}”.\n\n{reason}",
            "FloatingTools",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);

    private static Window? Owner() =>
        Application.Current?.Windows.OfType<Window>().FirstOrDefault(window => window.IsActive)
        ?? Application.Current?.MainWindow;
}
