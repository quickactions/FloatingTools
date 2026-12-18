using FloatingTools.App.Models;
using FloatingTools.App.Services.Languages;

namespace FloatingTools.App.Services.Operations;

/// <summary>Where text to translate came from: each origin has its own size limit.</summary>
public enum TranslationInputOrigin
{
    /// <summary>Typed or pasted into the Translation composer.</summary>
    Typed,
    /// <summary>Recognized from the screen: paragraphs, not phrases.</summary>
    Captured
}

/// <summary>A finished translation and the route it took.</summary>
public sealed record TextTranslation(string SourceText, TranslationRoute Route, TranslationResult Result)
{
    /// <summary>The language the provider says the source is in (or the route's guess).</summary>
    public string? SourceLanguage => Result.DetectedLanguage ?? Route.SourceLanguage;

    public string TargetLanguage => Result.TargetLanguage ?? Route.TargetLanguage;
}

/// <summary>
/// Translation as application operations, independent of any button: validated input, the
/// user's language routing, one provider call, a structured result. The Translation tool,
/// captured-text translation and word lookups go through here; a controller would too.
/// </summary>
public sealed class TranslationOperations
{
    /// <summary>Words a captured region may hold (a few paragraphs): the same limit as typed text.</summary>
    public const int CapturedTextMaximumWordCount = TranslationInputLimits.MaximumWordCount;

    /// <summary>Characters a captured region may hold (long words, code).</summary>
    public const int CapturedTextMaximumLength = TranslationInputLimits.MaximumLength;

    public const string CapturedTextTooLongMessage =
        "The captured text is too long to translate at once (400 words). Select a smaller area.";

    public const string EmptyTextMessage = "There is no text to translate.";

    private readonly ITranslationService _service;
    private readonly LanguagePreferencesService _languages;

    public TranslationOperations(ITranslationService service, LanguagePreferencesService languages)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _languages = languages ?? throw new ArgumentNullException(nameof(languages));
    }

    public LanguagePreferences Languages => _languages.Current;

    /// <summary>Why <paramref name="text"/> cannot be sent from <paramref name="origin"/>, or null when it can.</summary>
    public static string? Validate(string? text, TranslationInputOrigin origin)
    {
        if (string.IsNullOrWhiteSpace(text)) return EmptyTextMessage;
        return origin switch
        {
            TranslationInputOrigin.Captured
                when TranslationInputLimits.CountWords(text) > CapturedTextMaximumWordCount
                    || text.Length > CapturedTextMaximumLength => CapturedTextTooLongMessage,
            TranslationInputOrigin.Typed when !TranslationInputLimits.IsWithinWordLimit(text) =>
                TranslationInputLimits.MaximumWordCountMessage,
            _ => null
        };
    }

    /// <summary>The route <paramref name="text"/> would take now (for display and for controllers).</summary>
    public TranslationRoute Route(string text, string? targetLanguage = null)
    {
        var languages = _languages.Current;
        if (SupportedLanguages.Normalize(targetLanguage) is { } explicitTarget)
            languages = languages with { TranslationTarget = explicitTarget };
        return languages.ResolveTranslation(text);
    }

    public async Task<OperationResult<TextTranslation>> TranslateTextAsync(
        string text,
        TranslationInputOrigin origin = TranslationInputOrigin.Typed,
        string? targetLanguage = null,
        CancellationToken cancellationToken = default)
    {
        if (Validate(text, origin) is { } refusal)
            return OperationResult<TextTranslation>.Failure(OperationStatus.InvalidInput, refusal);
        if (targetLanguage is not null && SupportedLanguages.Normalize(targetLanguage) is null)
            return OperationResult<TextTranslation>.Failure(OperationStatus.InvalidInput, "That language is not supported.");

        var route = Route(text, targetLanguage);
        return await RunAsync(
            text,
            route,
            token => _service.TranslateAsync(
                new TranslationRequest(text, route.SourceLanguage, route.TargetLanguage, route.FallbackTargetLanguage),
                token),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>One word, read in the sentence it came from, into my language (or my second language when it already is).</summary>
    public async Task<OperationResult<TextTranslation>> TranslateWordAsync(
        string word,
        string context,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(word) || string.IsNullOrWhiteSpace(context))
            return OperationResult<TextTranslation>.Failure(OperationStatus.InvalidInput, EmptyTextMessage);
        var route = _languages.Current.ResolveWord(word);
        return await RunAsync(
            word,
            route,
            token => _service.TranslateAsync(
                new TranslationRequest(word, route.SourceLanguage, route.TargetLanguage, route.FallbackTargetLanguage, context),
                token),
            cancellationToken).ConfigureAwait(false);
    }

    internal static async Task<OperationResult<TextTranslation>> RunAsync(
        string text,
        TranslationRoute route,
        Func<CancellationToken, Task<TranslationResult>> translate,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await translate(cancellationToken).ConfigureAwait(false);
            return OperationResult<TextTranslation>.Success(new TextTranslation(text, route, result));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return OperationResult<TextTranslation>.Cancelled();
        }
        catch (TranslationProviderNotConfiguredException exception)
        {
            return OperationResult<TextTranslation>.Failure(OperationStatus.NotConfigured, exception.Message, "not_configured") with { Cause = exception };
        }
        catch (TranslationServiceException exception)
        {
            return OperationResult<TextTranslation>.Failure(
                OperationStatus.Failed,
                exception.Message,
                exception.FailureKind.ToString()) with { Cause = exception };
        }
        catch (Exception)
        {
            return OperationResult<TextTranslation>.Failure(OperationStatus.Failed, "Translation failed. Please try again.");
        }
    }
}
