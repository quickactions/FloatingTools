using System.IO;

namespace FloatingTools.App.Services.Ai;

/// <summary>Where a provider's key came from.</summary>
public enum AiCredentialSource
{
    None,
    Stored,
    /// <summary>The OPENAI_API_KEY environment variable (development convenience, OpenAI only).</summary>
    Environment
}

/// <summary>A key's presence, for display: never the key itself beyond its last four characters.</summary>
public sealed record AiCredentialStatus(AiCredentialSource Source, string? MaskedKey)
{
    public bool IsAvailable => Source != AiCredentialSource.None;
}

/// <summary>One credential per provider. Keys are read only at the moment a request is sent.</summary>
public interface IAiCredentialVault
{
    AiCredentialStatus GetStatus(AiProviderId provider);

    /// <summary>The key for a request; null when none is available. Never logged, stored elsewhere or shown.</summary>
    string? GetKey(AiProviderId provider);

    void Save(AiProviderId provider, string apiKey);

    void Remove(AiProviderId provider);

    event EventHandler<AiProviderId>? Changed;
}

/// <summary>
/// The application's AI keys, each encrypted with Windows DPAPI for the current user in its own
/// file (openai-key.dat, anthropic-key.dat, gemini-key.dat). openai-key.dat is the file earlier
/// versions already used for the application key, so an upgraded installation keeps its key.
/// </summary>
public sealed class AiCredentialVault : IAiCredentialVault
{
    public const string OpenAiEnvironmentVariable = "OPENAI_API_KEY";

    /// <summary>Per-tool key files earlier versions wrote (Translation and Quick Chat custom keys).</summary>
    public const string LegacyTranslationFileName = "translation-openai-key.dat";
    public const string LegacyQuickChatFileName = "quick-chat-openai-key.dat";

    private readonly Func<AiProviderId, ISecureApiKeyStore> _storeFactory;
    private readonly Dictionary<AiProviderId, ISecureApiKeyStore> _stores = [];
    private readonly Func<string?> _openAiEnvironmentKey;
    private readonly Lock _gate = new();

    public AiCredentialVault(string credentialDirectory, Func<string?>? openAiEnvironmentKey = null)
        : this(
            provider => new CachingSecureApiKeyStore(new WindowsDpapiApiKeyStore(
                Path.Combine(credentialDirectory, AiProviderCatalog.Get(provider).CredentialFileName))),
            openAiEnvironmentKey ?? (() => Environment.GetEnvironmentVariable(OpenAiEnvironmentVariable)))
    {
    }

    /// <summary>Test seam: any store per provider (for example in memory).</summary>
    public AiCredentialVault(Func<AiProviderId, ISecureApiKeyStore> storeFactory, Func<string?>? openAiEnvironmentKey = null)
    {
        _storeFactory = storeFactory ?? throw new ArgumentNullException(nameof(storeFactory));
        _openAiEnvironmentKey = openAiEnvironmentKey ?? (() => null);
    }

    public event EventHandler<AiProviderId>? Changed;

    public AiCredentialStatus GetStatus(AiProviderId provider)
    {
        var stored = TryLoadStored(provider);
        if (!string.IsNullOrWhiteSpace(stored)) return new(AiCredentialSource.Stored, Mask(stored));
        var environment = EnvironmentKey(provider);
        return string.IsNullOrWhiteSpace(environment)
            ? new(AiCredentialSource.None, null)
            : new(AiCredentialSource.Environment, Mask(environment));
    }

    public string? GetKey(AiProviderId provider)
    {
        var stored = TryLoadStored(provider);
        var key = string.IsNullOrWhiteSpace(stored) ? EnvironmentKey(provider) : stored;
        return string.IsNullOrWhiteSpace(key) ? null : key.Trim();
    }

    public void Save(AiProviderId provider, string apiKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);
        Store(provider).Save(apiKey.Trim());
        Changed?.Invoke(this, provider);
    }

    public void Remove(AiProviderId provider)
    {
        Store(provider).Remove();
        Changed?.Invoke(this, provider);
    }

    /// <summary>
    /// One-time upgrade from per-tool keys: when the application has no OpenAI key yet but
    /// Translation or Quick Chat had their own, that key becomes the application's OpenAI key.
    /// The old files are left in place (an older build still reads them); nothing is deleted.
    /// </summary>
    /// <returns>True when a key was promoted.</returns>
    public bool PromoteLegacyOpenAiKey(params ISecureApiKeyStore[] legacyStores)
    {
        if (!string.IsNullOrWhiteSpace(TryLoadStored(AiProviderId.OpenAI))) return false;
        foreach (var legacy in legacyStores)
        {
            string? key;
            try
            {
                key = legacy.Load();
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                continue; // unreadable (another user, damaged): try the next one
            }

            if (string.IsNullOrWhiteSpace(key)) continue;
            Save(AiProviderId.OpenAI, key);
            return true;
        }

        return false;
    }

    /// <summary>"••••" and the last four characters; short keys show only the dots.</summary>
    public static string Mask(string key)
    {
        var trimmed = key.Trim();
        return trimmed.Length >= 12 ? "••••" + trimmed[^4..] : "••••";
    }

    private ISecureApiKeyStore Store(AiProviderId provider)
    {
        lock (_gate)
        {
            if (!_stores.TryGetValue(provider, out var store))
            {
                store = _storeFactory(provider);
                _stores[provider] = store;
            }

            return store;
        }
    }

    private string? TryLoadStored(AiProviderId provider)
    {
        try
        {
            return Store(provider).Load();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // An unreadable key file (copied from another user, damaged) counts as no key.
            return null;
        }
    }

    private string? EnvironmentKey(AiProviderId provider) =>
        provider == AiProviderId.OpenAI ? _openAiEnvironmentKey() : null;
}
