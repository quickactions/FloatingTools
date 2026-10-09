namespace FloatingTools.App.Services;

/// <summary>
/// The notes file exists but cannot be read (malformed JSON, an unknown block type
/// from a newer build, or an IO failure). The original file is left untouched; a copy
/// is kept beside it when possible.
/// </summary>
public sealed class NotesLoadException(string message, string? preservedCopyPath, Exception innerException)
    : Exception(message, innerException)
{
    public string? PreservedCopyPath { get; } = preservedCopyPath;
}
