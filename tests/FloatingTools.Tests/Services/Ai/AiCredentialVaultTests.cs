using FloatingTools.App.Services.Ai;

namespace FloatingTools.Tests.Services.Ai;

/// <summary>One encrypted key per provider; the upgrade keeps an existing OpenAI key.</summary>
public sealed class AiCredentialVaultTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "FloatingTools.Tests",
        Guid.NewGuid().ToString("N"));

    [Fact]
    public void EachProvider_HasItsOwnFile_AndOpenAiKeepsTheFileEarlierVersionsUsed()
    {
        Assert.Equal("openai-key.dat", AiProviderCatalog.Get(AiProviderId.OpenAI).CredentialFileName);
        Assert.Equal("anthropic-key.dat", AiProviderCatalog.Get(AiProviderId.Anthropic).CredentialFileName);
        Assert.Equal("gemini-key.dat", AiProviderCatalog.Get(AiProviderId.Gemini).CredentialFileName);
    }

    [Fact]
    public void ReadingStatus_CreatesNoCredentialFiles()
    {
        var vault = new AiCredentialVault(_directory, () => null);

        foreach (var provider in AiProviderCatalog.All)
        {
            Assert.Equal(AiCredentialSource.None, vault.GetStatus(provider.Id).Source);
            Assert.Null(vault.GetKey(provider.Id));
        }

        Assert.False(Directory.Exists(_directory));
    }

    [Fact]
    public void ASavedKey_IsEncryptedOnDisk_AndReadBackByANewVault()
    {
        const string key = "sk-ant-test-0123456789";
        new AiCredentialVault(_directory, () => null).Save(AiProviderId.Anthropic, $"  {key}  ");

        var path = Path.Combine(_directory, "anthropic-key.dat");
        Assert.True(File.Exists(path));
        Assert.DoesNotContain(key, File.ReadAllText(path), StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(_directory, "openai-key.dat")));

        var reopened = new AiCredentialVault(_directory, () => null);
        Assert.Equal(key, reopened.GetKey(AiProviderId.Anthropic));
        Assert.Null(reopened.GetKey(AiProviderId.OpenAI));
        Assert.Null(reopened.GetKey(AiProviderId.Gemini));
    }

    [Fact]
    public void SavingOrRemovingOneProvider_LeavesTheOthersAlone()
    {
        var vault = InMemory(out _);
        vault.Save(AiProviderId.OpenAI, "openai-key-0000");
        vault.Save(AiProviderId.Gemini, "gemini-key-1111");

        vault.Remove(AiProviderId.OpenAI);

        Assert.Null(vault.GetKey(AiProviderId.OpenAI));
        Assert.Equal("gemini-key-1111", vault.GetKey(AiProviderId.Gemini));
    }

    [Fact]
    public void Status_ShowsOnlyAMask_NeverTheKey()
    {
        var vault = InMemory(out _);
        vault.Save(AiProviderId.OpenAI, "sk-proj-abcdefghijklWXYZ");

        var status = vault.GetStatus(AiProviderId.OpenAI);

        Assert.Equal(AiCredentialSource.Stored, status.Source);
        Assert.Equal("••••WXYZ", status.MaskedKey);
        Assert.DoesNotContain("abcdefghijkl", status.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("short", "••••")]
    [InlineData("exactly12chr", "••••2chr")]
    [InlineData("  sk-long-key-value-9876  ", "••••9876")]
    public void Mask_HidesShortKeysCompletely(string key, string expected) =>
        Assert.Equal(expected, AiCredentialVault.Mask(key));

    [Fact]
    public void TheEnvironmentKey_IsAnOpenAiFallbackOnly()
    {
        var vault = new AiCredentialVault(provider => new InMemorySecureApiKeyStore(), () => "env-openai-key-1234");

        Assert.Equal(AiCredentialSource.Environment, vault.GetStatus(AiProviderId.OpenAI).Source);
        Assert.Equal("env-openai-key-1234", vault.GetKey(AiProviderId.OpenAI));
        Assert.Null(vault.GetKey(AiProviderId.Anthropic));
        Assert.Null(vault.GetKey(AiProviderId.Gemini));

        vault.Save(AiProviderId.OpenAI, "stored-openai-key-5678");
        Assert.Equal(AiCredentialSource.Stored, vault.GetStatus(AiProviderId.OpenAI).Source);
        Assert.Equal("stored-openai-key-5678", vault.GetKey(AiProviderId.OpenAI));
    }

    [Fact]
    public void AnUnreadableKeyFile_CountsAsNoKey()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllBytes(Path.Combine(_directory, "gemini-key.dat"), [1, 2, 3, 4]);

        var vault = new AiCredentialVault(_directory, () => null);

        Assert.Equal(AiCredentialSource.None, vault.GetStatus(AiProviderId.Gemini).Source);
        Assert.Null(vault.GetKey(AiProviderId.Gemini));
    }

    [Fact]
    public void Changes_AreAnnouncedWithTheProvider()
    {
        var vault = InMemory(out _);
        var changed = new List<AiProviderId>();
        vault.Changed += (_, provider) => changed.Add(provider);

        vault.Save(AiProviderId.Gemini, "gemini-key-0000");
        vault.Remove(AiProviderId.Anthropic);

        Assert.Equal([AiProviderId.Gemini, AiProviderId.Anthropic], changed);
    }

    [Fact]
    public void AStoredKey_IsDecryptedOnce_ThenServedFromMemory()
    {
        var loads = 0;
        var vault = new AiCredentialVault(_ => new CachingSecureApiKeyStore(new CountingStore("key-0123456789", () => loads++)));

        for (var index = 0; index < 5; index++)
        {
            vault.GetKey(AiProviderId.OpenAI);
            vault.GetStatus(AiProviderId.OpenAI);
        }

        Assert.Equal(1, loads);
    }

    [Fact]
    public void Upgrade_PromotesAPerToolKey_WhenTheApplicationHasNone()
    {
        var vault = InMemory(out var stores);
        var translation = new InMemorySecureApiKeyStore("translation-key-0000");
        var quickChat = new InMemorySecureApiKeyStore("quick-chat-key-1111");

        Assert.True(vault.PromoteLegacyOpenAiKey(translation, quickChat));

        Assert.Equal("translation-key-0000", vault.GetKey(AiProviderId.OpenAI));
        // The old files stay where they were; nothing is deleted.
        Assert.Equal("translation-key-0000", translation.Load());
        Assert.Equal("quick-chat-key-1111", quickChat.Load());
        Assert.Null(stores[AiProviderId.Anthropic].Load());
    }

    [Fact]
    public void Upgrade_NeverReplacesAnExistingApplicationKey()
    {
        var vault = InMemory(out _);
        vault.Save(AiProviderId.OpenAI, "application-key-0000");

        Assert.False(vault.PromoteLegacyOpenAiKey(new InMemorySecureApiKeyStore("translation-key-1111")));

        Assert.Equal("application-key-0000", vault.GetKey(AiProviderId.OpenAI));
    }

    [Fact]
    public void Upgrade_SkipsUnreadableAndEmptyLegacyKeys()
    {
        var vault = InMemory(out _);

        Assert.True(vault.PromoteLegacyOpenAiKey(
            new ThrowingStore(),
            new InMemorySecureApiKeyStore("   "),
            new InMemorySecureApiKeyStore("quick-chat-key-2222")));

        Assert.Equal("quick-chat-key-2222", vault.GetKey(AiProviderId.OpenAI));
    }

    [Fact]
    public void Upgrade_FromRealLegacyFiles_KeepsTheKeyWorking()
    {
        var legacy = new WindowsDpapiApiKeyStore(Path.Combine(_directory, AiCredentialVault.LegacyQuickChatFileName));
        legacy.Save("legacy-quick-chat-key-3333");
        var vault = new AiCredentialVault(_directory, () => null);

        Assert.True(vault.PromoteLegacyOpenAiKey(
            new WindowsDpapiApiKeyStore(Path.Combine(_directory, AiCredentialVault.LegacyTranslationFileName)),
            legacy));

        Assert.Equal("legacy-quick-chat-key-3333", new AiCredentialVault(_directory, () => null).GetKey(AiProviderId.OpenAI));
        Assert.True(File.Exists(Path.Combine(_directory, AiCredentialVault.LegacyQuickChatFileName)));
        Assert.False(File.Exists(Path.Combine(_directory, AiCredentialVault.LegacyTranslationFileName)));
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    private static AiCredentialVault InMemory(out Dictionary<AiProviderId, InMemorySecureApiKeyStore> stores)
    {
        var created = AiProviderCatalog.All.ToDictionary(provider => provider.Id, _ => new InMemorySecureApiKeyStore());
        stores = created;
        return new AiCredentialVault(provider => created[provider], () => null);
    }

    private sealed class CountingStore(string key, Action onLoad) : ISecureApiKeyStore
    {
        public bool HasKey => true;

        public string? Load()
        {
            onLoad();
            return key;
        }

        public void Save(string apiKey) => throw new NotSupportedException();

        public void Remove() => throw new NotSupportedException();
    }

    private sealed class ThrowingStore : ISecureApiKeyStore
    {
        public bool HasKey => true;

        public string? Load() => throw new System.Security.Cryptography.CryptographicException("another user");

        public void Save(string apiKey) => throw new NotSupportedException();

        public void Remove() => throw new NotSupportedException();
    }
}
