using CommunityToolkit.Mvvm.Input;
using FloatingTools.App.Services.Languages;
using FloatingTools.App.Services.Operations;

namespace FloatingTools.App.ViewModels;

/// <summary>Composer text taken to another tool without translating it (nothing is sent to a provider).</summary>
public partial class TranslationToolViewModel
{
    /// <summary>The empty composer's hint, naming the user's two languages.</summary>
    public string ComposerPlaceholder =>
        $"Type in {SupportedLanguages.EnglishName(Languages.Current.Primary)} or {SupportedLanguages.EnglishName(Languages.Current.Secondary)}";

    /// <summary>The composer holds text and Notes and Quick Chat exist in this window.</summary>
    public bool CanHandOffComposer => _toolHandoff is not UnavailableToolHandoff && !string.IsNullOrWhiteSpace(InputText);

    /// <summary>"Add to Notes" for the composer text (typed or recognized): kept as plain text, "$" stays text.</summary>
    public INotesDestinationSource ComposerNotesDestination => field ??= new NotesDestinationSource(
        _toolHandoff, () => InputText, NotesContentKind.PlainText,
        result => ErrorMessage = result.Succeeded ? null : result.Message);

    [RelayCommand(AllowConcurrentExecutions = false)]
    private async Task AddComposerTextToNotesAsync()
    {
        var result = await _toolHandoff.AddToNotesAsync(InputText);
        ErrorMessage = result.Succeeded ? null : result.Message;
    }

    [RelayCommand(AllowConcurrentExecutions = false)]
    private async Task AskComposerTextInQuickChatAsync()
    {
        var result = await _toolHandoff.PrepareQuickChatDraftAsync(InputText);
        ErrorMessage = result.Succeeded ? null : result.Message;
    }

    /// <summary>Text from another tool, waiting in the composer to be translated (nothing is sent).</summary>
    public OperationResult<bool> ReceiveText(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return OperationResult<bool>.Failure(OperationStatus.InvalidInput, TranslationOperations.EmptyTextMessage);
        UndoableComposerChangeRequested?.Invoke(this, EventArgs.Empty);
        InputText = text;
        // Text from another tool may be long like captured text.
        _composerOrigin = TranslationInputOrigin.Captured;
        RefreshComposerValidation();
        ComposerFocusRequested?.Invoke(this, EventArgs.Empty);
        return OperationResult<bool>.Success(true);
    }
}
