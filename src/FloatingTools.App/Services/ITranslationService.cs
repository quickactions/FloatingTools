using FloatingTools.App.Models;

namespace FloatingTools.App.Services;

/// <summary>
/// One translation request. <paramref name="SourceLanguage"/> null: the provider detects it.
/// <paramref name="FallbackTargetLanguage"/>: used instead of the target when the text is
/// already in the target language. <paramref name="Context"/>: set for one word looked up in
/// the sentence it came from (only the word is translated).
/// </summary>
public sealed record TranslationRequest(
    string Text,
    string? SourceLanguage,
    string TargetLanguage,
    string? FallbackTargetLanguage = null,
    string? Context = null);

public interface ITranslationService
{
    Task<TranslationResult> TranslateAsync(
        string text,
        string? sourceLanguage,
        string targetLanguage,
        CancellationToken cancellationToken);

    /// <summary>The general request; providers without fallback or context support translate the text plainly.</summary>
    Task<TranslationResult> TranslateAsync(
        TranslationRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Context is { } context
            && string.Equals(request.TargetLanguage, "he", StringComparison.OrdinalIgnoreCase)
            && (request.SourceLanguage is null || string.Equals(request.SourceLanguage, "en", StringComparison.OrdinalIgnoreCase)))
        {
            return TranslateEnglishWordInContextAsync(request.Text, context, cancellationToken);
        }

        return TranslateAsync(request.Text, request.SourceLanguage, request.TargetLanguage, cancellationToken);
    }

    Task<TranslationResult> TranslateEnglishWordInContextAsync(
        string word,
        string context,
        CancellationToken cancellationToken) =>
        TranslateAsync(word, "en", "he", cancellationToken);

    Task<string?> TranslateAlternativeAsync(
        string sourceText,
        string sourceLanguage,
        string targetLanguage,
        string primaryTranslation,
        IReadOnlyList<string> existingAlternatives,
        CancellationToken cancellationToken);
}
