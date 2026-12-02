using CommunityToolkit.Mvvm.Input;
using FloatingTools.App.Services.Operations;

namespace FloatingTools.App.ViewModels;

/// <summary>An entry's text taken elsewhere: the original to the clipboard, the pair to Notes or Quick Chat.</summary>
public partial class TranslationEntryViewModel
{
    /// <summary>
    /// What Quick Chat receives: the original, a blank line, then the translation (a plain
    /// text draft, where a blank line is the usual separator).
    /// </summary>
    public string TransferText => HasTranslation
        ? $"{SourceText.Trim()}\n\n{MainTranslation.Trim()}"
        : SourceText.Trim();

    /// <summary>
    /// What Notes receives: the translation as the paragraph right after the original. In a
    /// note every line break is a paragraph boundary (with its own direction and the normal
    /// paragraph spacing), so a blank line here would be an extra empty paragraph. Paragraph
    /// breaks inside the original or the translation are kept as they are.
    /// </summary>
    public string NotesTransferText => HasTranslation
        ? $"{SourceText.Trim()}\n{MainTranslation.Trim()}"
        : SourceText.Trim();

    [RelayCommand]
    private void CopySource()
    {
        try
        {
            _clipboardService.SetText(SourceText);
            _setErrorMessage(null);
        }
        catch (Exception)
        {
            _setErrorMessage("Could not copy the original text.");
        }
    }

    /// <summary>"Add to Notes": the note opened last or a new note, holding <see cref="NotesTransferText"/> as plain text.</summary>
    public INotesDestinationSource NotesDestination => field ??= new NotesDestinationSource(
        _toolHandoff, () => NotesTransferText, NotesContentKind.PlainText,
        result => _setErrorMessage(result.Succeeded ? null : result.Message));

    [RelayCommand(AllowConcurrentExecutions = false)]
    private async Task AddToNotesAsync()
    {
        var result = await _toolHandoff.AddToNotesAsync(NotesTransferText);
        _setErrorMessage(result.Succeeded ? null : result.Message);
    }

    [RelayCommand(AllowConcurrentExecutions = false)]
    private async Task AskInQuickChatAsync()
    {
        var result = await _toolHandoff.PrepareQuickChatDraftAsync(TransferText);
        _setErrorMessage(result.Succeeded ? null : result.Message);
    }

    /// <summary>Notes and Quick Chat exist in this window (false in isolated views and tests).</summary>
    public bool CanHandOff => _toolHandoff is not UnavailableToolHandoff;
}
