namespace FloatingTools.App.Services;

/// <summary>What happened when a document was handed to Windows.</summary>
public enum NoteDocumentLaunchResult
{
    Opened,

    /// <summary>No app is registered to open the file's type.</summary>
    NoHandler,

    Failed
}

/// <summary>
/// N9: the boundary between Notes and Windows for documents — choosing a PDF, opening a
/// stored document in the user's default app, and telling the user when something did not
/// work. Tests replace it, so no real dialog or PDF viewer is ever shown by them.
/// </summary>
public interface INoteDocumentService
{
    /// <summary>The PDF the user chose, or null when they cancelled.</summary>
    Task<string?> PickPdfAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Opens <paramref name="path"/> — always a resolved file inside the Notes asset store —
    /// with the app Windows has for its type. Called only for an explicit user action.
    /// </summary>
    Task<NoteDocumentLaunchResult> OpenAsync(string path, CancellationToken cancellationToken = default);

    /// <summary>Tells the user briefly why a document action did not happen.</summary>
    void ShowProblem(string message);
}

/// <summary>No picker and no launcher (tests and views without the app).</summary>
public sealed class NullNoteDocumentService : INoteDocumentService
{
    public Task<string?> PickPdfAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);

    public Task<NoteDocumentLaunchResult> OpenAsync(string path, CancellationToken cancellationToken = default) =>
        Task.FromResult(NoteDocumentLaunchResult.Failed);

    public void ShowProblem(string message)
    {
    }
}
