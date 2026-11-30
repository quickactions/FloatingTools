using FloatingTools.App.Services.Operations;

namespace FloatingTools.App.Services;

/// <summary>What the hover popup shows for one word: its meaning, or why there is none.</summary>
public sealed record WordHoverTranslation(string Word, string? Meaning, string? Message, string? TargetLanguage)
{
    public bool HasMeaning => !string.IsNullOrWhiteSpace(Meaning);
}

/// <summary>
/// Word meanings for the hover popup. The view asks only after the pointer has rested on one
/// word (never per pointer movement); here each word-in-context is asked for once: answers
/// are kept in a bounded cache, a second request for a word still being translated joins the
/// first, and a request nobody waits for any more is cancelled.
/// </summary>
public sealed class WordHoverTranslationService
{
    public const int CacheCapacity = 200;

    /// <summary>Characters of context sent with a word: the sentence around it, not the whole entry.</summary>
    public const int ContextRadius = 160;

    private readonly TranslationOperations _operations;
    private readonly BoundedLruCache<HoverKey, WordHoverTranslation> _cache = new(CacheCapacity);
    private readonly InFlightRequests<HoverKey, WordHoverTranslation> _inFlight = new();
    private int _providerRequests;

    public WordHoverTranslationService(TranslationOperations operations)
    {
        _operations = operations ?? throw new ArgumentNullException(nameof(operations));
    }

    /// <summary>Requests that reached the translation operation (cache hits and joins do not count).</summary>
    public int ProviderRequestCount => Volatile.Read(ref _providerRequests);

    public int CachedCount => _cache.Count;

    /// <summary>The cached meaning, without asking anyone (the popup shows it at once).</summary>
    public WordHoverTranslation? TryGetCached(string word, string text, int wordStart) =>
        _cache.TryGetValue(Key(word, ContextAround(text, wordStart, word.Length)), out var cached) ? cached : null;

    public async Task<WordHoverTranslation> TranslateAsync(
        string word,
        string text,
        int wordStart,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(word);
        ArgumentNullException.ThrowIfNull(text);
        var context = ContextAround(text, wordStart, word.Length);
        var key = Key(word, context);
        if (_cache.TryGetValue(key, out var cached)) return cached;

        var result = await _inFlight.RunAsync(
            key,
            async token =>
            {
                Interlocked.Increment(ref _providerRequests);
                var operation = await _operations.TranslateWordAsync(word, context, token).ConfigureAwait(false);
                return operation switch
                {
                    { Status: OperationStatus.Cancelled } => throw new OperationCanceledException(token),
                    { Succeeded: true, Value: { } value } when !string.IsNullOrWhiteSpace(value.Result.MainTranslation) =>
                        new WordHoverTranslation(word, value.Result.MainTranslation.Trim(), null, value.TargetLanguage),
                    { Succeeded: true } => new WordHoverTranslation(word, null, "No meaning found.", null),
                    _ => new WordHoverTranslation(word, null, operation.Message, null)
                };
            },
            cancellationToken).ConfigureAwait(false);
        // Only meanings are kept: a failure (offline, no key) is asked again next time.
        if (result.HasMeaning) _cache.Set(key, result);
        return result;
    }

    /// <summary>The sentence (or up to <see cref="ContextRadius"/> characters each side) around the word.</summary>
    internal static string ContextAround(string text, int wordStart, int wordLength)
    {
        if (text.Length <= ContextRadius * 2) return text;
        wordStart = Math.Clamp(wordStart, 0, text.Length);
        var start = Math.Max(0, wordStart - ContextRadius);
        var end = Math.Min(text.Length, wordStart + wordLength + ContextRadius);
        var sentenceStart = text.LastIndexOfAny(['.', '!', '?', '\n'], Math.Max(0, wordStart - 1));
        if (sentenceStart >= start) start = sentenceStart + 1;
        var sentenceEnd = text.IndexOfAny(['.', '!', '?', '\n'], Math.Min(text.Length - 1, wordStart + wordLength));
        if (sentenceEnd >= 0 && sentenceEnd < end) end = sentenceEnd + 1;
        return text[start..end].Trim();
    }

    private HoverKey Key(string word, string context)
    {
        var languages = _operations.Languages;
        return new HoverKey(word.Trim().ToLowerInvariant(), context, languages.Primary, languages.Secondary);
    }

    private sealed record HoverKey(string Word, string Context, string Primary, string Secondary);
}
