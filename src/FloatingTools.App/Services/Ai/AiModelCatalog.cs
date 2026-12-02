using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Text.Json;

namespace FloatingTools.App.Services.Ai;

/// <summary>
/// The models offered for selection: a short list of known models per provider (identifiers
/// from the providers' documentation, with what each is known to support), plus any list the
/// user explicitly refreshed from a provider. Nothing here claims availability or price: a key
/// may not have access to a listed model, and the request then fails with a clear message.
/// </summary>
public sealed class AiModelCatalog
{
    /// <summary>A refreshed list keeps at most this many models per provider.</summary>
    public const int MaximumListedModels = 200;

    private static readonly AiModelCapabilities OpenAiGeneral = new(
        SupportsImages: true, SupportsStructuredOutput: true, SupportsReasoningControl: true);

    private static readonly AiModelCapabilities ClaudeGeneral = new(
        SupportsImages: true, SupportsStructuredOutput: true, ContextTokens: 1_000_000,
        MaxOutputTokens: 128_000, SupportsReasoningControl: true);

    private static readonly AiModelCapabilities GeminiGeneral = new(
        SupportsImages: true, SupportsStructuredOutput: true, SupportsReasoningControl: true);

    private static readonly IReadOnlyList<AiModelInfo> KnownModels =
    [
        new(AiProviderId.OpenAI, "gpt-5.6-sol", "GPT-5.6 Sol", OpenAiGeneral),
        new(AiProviderId.OpenAI, "gpt-5.6-terra", "GPT-5.6 Terra", OpenAiGeneral),
        new(AiProviderId.OpenAI, "gpt-5.6-luna", "GPT-5.6 Luna", OpenAiGeneral),
        new(AiProviderId.OpenAI, "gpt-5.4-nano", "GPT-5.4 Nano (legacy)", OpenAiGeneral, IsLegacy: true),
        new(AiProviderId.Anthropic, "claude-opus-5-5", "Claude Opus 5.5", ClaudeGeneral),
        new(AiProviderId.Anthropic, "claude-sonnet-5-5", "Claude Sonnet 5.5", ClaudeGeneral),
        new(AiProviderId.Anthropic, "claude-haiku-5-5", "Claude Haiku 5.5", ClaudeGeneral),
        new(AiProviderId.Gemini, "gemini-3.8-flash", "Gemini 3.8 Flash", GeminiGeneral),
        new(AiProviderId.Gemini, "gemini-3.6-flash", "Gemini 3.6 Flash", GeminiGeneral),
        new(AiProviderId.Gemini, "gemini-3.5-flash-lite", "Gemini 3.5 Flash-Lite", GeminiGeneral),
        new(AiProviderId.Gemini, "gemini-3.1-pro-preview", "Gemini 3.1 Pro Preview", GeminiGeneral)
    ];

    private readonly ConcurrentDictionary<AiProviderId, IReadOnlyList<AiModelInfo>> _listed = new();
    private readonly string? _cachePath;

    public AiModelCatalog(string? cachePath = null)
    {
        _cachePath = cachePath;
        LoadCache();
    }

    public event EventHandler? Changed;

    /// <summary>When a provider's list was last refreshed, if ever.</summary>
    public DateTimeOffset? ListedAt(AiProviderId provider) =>
        _listedAt.TryGetValue(provider, out var at) ? at : null;

    private readonly ConcurrentDictionary<AiProviderId, DateTimeOffset> _listedAt = new();

    /// <summary>Selectable models for a provider: known ones first, then refreshed ones not already known.</summary>
    public IReadOnlyList<AiModelInfo> ModelsFor(AiProviderId provider)
    {
        var known = KnownModels.Where(model => model.Provider == provider && !model.IsLegacy).ToList();
        if (_listed.TryGetValue(provider, out var listed))
        {
            known.AddRange(listed.Where(model => known.All(existing => !string.Equals(existing.Id, model.Id, StringComparison.Ordinal))));
        }

        return known;
    }

    /// <summary>A model's details: known, refreshed, or (for a typed identifier) unknown capabilities.</summary>
    public AiModelInfo Describe(AiProviderId provider, string model)
    {
        var known = KnownModels.FirstOrDefault(candidate =>
            candidate.Provider == provider && string.Equals(candidate.Id, model, StringComparison.Ordinal));
        if (known is not null) return known;
        if (_listed.TryGetValue(provider, out var listed)
            && listed.FirstOrDefault(candidate => string.Equals(candidate.Id, model, StringComparison.Ordinal)) is { } found)
        {
            return found;
        }

        return new AiModelInfo(provider, model, model, AiModelCapabilities.Unknown);
    }

    public AiModelCapabilities CapabilitiesOf(AiProviderId provider, string model) =>
        Describe(provider, model).Capabilities;

    /// <summary>Replaces a provider's refreshed list (bounded) and keeps it for the next start.</summary>
    public void SetListed(AiProviderId provider, IEnumerable<AiModelInfo> models, DateTimeOffset at)
    {
        var bounded = models
            .Where(model => model.Provider == provider && IsValidModelId(model.Id))
            .GroupBy(model => model.Id, StringComparer.Ordinal)
            .Select(group => group.First())
            .Take(MaximumListedModels)
            .ToArray();
        _listed[provider] = bounded;
        _listedAt[provider] = at;
        SaveCache();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// A model identifier as sent to a provider: letters, digits and . _ - : / only, so it can
    /// never change the request path or query. Gemini's "models/" prefix is accepted and removed.
    /// </summary>
    public static bool IsValidModelId(string? model)
    {
        if (string.IsNullOrWhiteSpace(model) || model.Length > 128) return false;
        if (model.Contains("..", StringComparison.Ordinal) || model.StartsWith('/') || model.EndsWith('/')) return false;
        return model.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-' or ':' or '/');
    }

    public static string NormalizeModelId(AiProviderId provider, string model)
    {
        var trimmed = model.Trim();
        return provider == AiProviderId.Gemini && trimmed.StartsWith("models/", StringComparison.Ordinal)
            ? trimmed["models/".Length..]
            : trimmed;
    }

    private void LoadCache()
    {
        if (_cachePath is null) return;
        try
        {
            if (!File.Exists(_cachePath)) return;
            var cache = JsonSerializer.Deserialize<CacheFile>(File.ReadAllText(_cachePath, Encoding.UTF8), CacheOptions);
            foreach (var entry in cache?.Providers ?? [])
            {
                if (!AiProviderCatalog.TryParse(entry.Provider, out var provider)) continue;
                _listed[provider] = (entry.Models ?? [])
                    .Where(model => IsValidModelId(model.Id))
                    .Take(MaximumListedModels)
                    .Select(model => new AiModelInfo(
                        provider,
                        model.Id!,
                        string.IsNullOrWhiteSpace(model.DisplayName) ? model.Id! : model.DisplayName!,
                        new AiModelCapabilities(
                            model.Images == true,
                            model.StructuredOutput != false,
                            ContextTokens: model.ContextTokens,
                            MaxOutputTokens: model.MaxOutputTokens)))
                    .ToArray();
                if (entry.ListedAt is { } at) _listedAt[provider] = at;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            // A missing or damaged cache is only a convenience lost: the known models remain.
        }
    }

    private void SaveCache()
    {
        if (_cachePath is null) return;
        var cache = new CacheFile(AiProviderCatalog.All
            .Where(provider => _listed.ContainsKey(provider.Id))
            .Select(provider => new CacheProvider(
                provider.SettingsId,
                _listedAt.TryGetValue(provider.Id, out var at) ? at : null,
                _listed[provider.Id].Select(model => new CacheModel(
                    model.Id,
                    model.DisplayName,
                    model.Capabilities.SupportsImages,
                    model.Capabilities.SupportsStructuredOutput,
                    model.Capabilities.ContextTokens,
                    model.Capabilities.MaxOutputTokens)).ToList()))
            .ToList());
        var temporary = _cachePath + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_cachePath)!);
            File.WriteAllText(temporary, JsonSerializer.Serialize(cache, CacheOptions), new UTF8Encoding(false));
            File.Move(temporary, _cachePath, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(temporary); } catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
        }
    }

    private static readonly JsonSerializerOptions CacheOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private sealed record CacheFile(List<CacheProvider>? Providers);

    private sealed record CacheProvider(string? Provider, DateTimeOffset? ListedAt, List<CacheModel>? Models);

    private sealed record CacheModel(
        string? Id,
        string? DisplayName,
        bool? Images,
        bool? StructuredOutput,
        long? ContextTokens,
        long? MaxOutputTokens);
}
