namespace FloatingTools.App.Services;

/// <summary>
/// N8: where an import's file comes from and where its failure is told — the boundary the
/// Notes view model calls, so tests (and real-input checks) never depend on the Windows
/// file dialog.
/// </summary>
public interface INoteImportService
{
    /// <summary>The Markdown file the user chose, or null when they cancelled.</summary>
    Task<string?> PickMarkdownFileAsync(CancellationToken cancellationToken = default);

    /// <summary>N14: the Markdown or HTML file the user chose to import, or null (an older picker offers Markdown only).</summary>
    Task<string?> PickImportFileAsync(CancellationToken cancellationToken = default) => PickMarkdownFileAsync(cancellationToken);

    /// <summary>Tells the user an import did not happen, and why (one short sentence).</summary>
    void ShowImportFailed(string fileName, string reason);
}

/// <summary>No picker (tests and views without the app): every import is cancelled.</summary>
public sealed class NullNoteImportService : INoteImportService
{
    public Task<string?> PickMarkdownFileAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);

    public void ShowImportFailed(string fileName, string reason)
    {
    }
}
