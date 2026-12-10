using System.Net;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Ai;
using FloatingTools.App.Services.Ai.Spending;
using FloatingTools.App.ViewModels;

namespace FloatingTools.Tests.ViewModels;

/// <summary>
/// Settings → AI: a key per provider, the default provider and model, and the explicit
/// connection test. Nothing is sent unless a test or a list refresh is pressed.
/// </summary>
public sealed class AiSettingsViewModelTests
{
    [Fact]
    public void TheDefault_IsOpenAiLuna_AndOffersTheConcreteSupportedModels()
    {
        using var ai = TestAi.NoNetwork();
        var viewModel = Create(ai);

        Assert.Equal(AiProviderId.OpenAI, viewModel.SelectedDefaultProvider);
        Assert.Equal(OpenAiModelOptions.LunaModel, viewModel.DefaultModelText);
        Assert.Equal(OpenAiModelOptions.Supported.Order(), viewModel.DefaultModelOptions.Select(option => option.Model!).Order());
        Assert.All(viewModel.DefaultModelOptions, option => Assert.True(option.IsSelectable));
        Assert.DoesNotContain(viewModel.DefaultModelOptions, option => option.Model is null);
    }

    [Theory]
    [InlineData(OpenAiModelOptions.SolModel)]
    [InlineData(OpenAiModelOptions.TerraModel)]
    [InlineData(OpenAiModelOptions.LunaModel)]
    public void TheDefaultModel_PersistsWithoutChangingToolOverrides(string model)
    {
        using var ai = TestAi.NoNetwork();
        ai.Settings.Ai.Translation.Provider = "OpenAI";
        ai.Settings.Ai.Translation.Model = OpenAiModelOptions.TerraModel;
        ai.Settings.Ai.QuickChat.Provider = "OpenAI";
        ai.Settings.Ai.QuickChat.Model = OpenAiModelOptions.SolModel;
        var store = new CountingStore();
        var viewModel = Create(ai, store);

        viewModel.DefaultModelText = model;

        Assert.Equal(model, ai.Settings.Ai.DefaultModel);
        Assert.Equal(OpenAiModelOptions.TerraModel, ai.Settings.Ai.Translation.Model);
        Assert.Equal(OpenAiModelOptions.SolModel, ai.Settings.Ai.QuickChat.Model);
        Assert.Equal(model == OpenAiModelOptions.LunaModel ? 0 : 1, store.Saves);
    }

    [Fact]
    public void ARetiredDefaultModel_StaysVisibleOnlyAsADisabledCurrentValue()
    {
        using var ai = TestAi.NoNetwork();
        ai.Settings.Ai.DefaultModel = OpenAiModelOptions.LegacyNanoModel;
        var viewModel = Create(ai);

        var legacy = Assert.Single(viewModel.DefaultModelOptions, option => option.Model == OpenAiModelOptions.LegacyNanoModel);
        Assert.Equal(OpenAiModelOptions.LegacyNanoModel, viewModel.DefaultModelText);
        Assert.False(legacy.IsSelectable);
        Assert.Equal("GPT-5.4 Nano (legacy)", legacy.DisplayName);
    }

    [Fact]
    public void ChangingTheDefaultProvider_TakesItsRecommendedModel_NeverCarriesTheOldOne()
    {
        using var ai = TestAi.NoNetwork();
        var viewModel = Create(ai);

        viewModel.SelectedDefaultProvider = AiProviderId.Anthropic;

        Assert.Equal(("Anthropic", "claude-opus-5-5"), (ai.Settings.Ai.DefaultProvider, ai.Settings.Ai.DefaultModel));
        Assert.Equal("claude-opus-5-5", viewModel.DefaultModelText);
        Assert.All(viewModel.DefaultModelOptions, option => Assert.StartsWith("claude-", option.Model, StringComparison.Ordinal));
        Assert.Equal("Anthropic API key is missing. Add it in Settings.", viewModel.DefaultReadinessText);
    }

    [Theory]
    [InlineData("../models")]
    [InlineData("gpt 5")]
    [InlineData("model?x=1")]
    public void AnUnsafeTypedModel_IsRefused(string typed)
    {
        using var ai = TestAi.NoNetwork();
        var viewModel = Create(ai);

        viewModel.DefaultModelText = typed;

        Assert.Equal(OpenAiModelOptions.LunaModel, ai.Settings.Ai.DefaultModel);
        Assert.NotNull(viewModel.ErrorMessage);
    }

    [Fact]
    public void ATypedModel_IsKeptWithItsProvider()
    {
        using var ai = TestAi.NoNetwork();
        var viewModel = Create(ai);
        viewModel.SelectedDefaultProvider = AiProviderId.Gemini;

        viewModel.DefaultModelText = "  models/gemini-future-pro  ";

        Assert.Equal(("Gemini", "gemini-future-pro"), (ai.Settings.Ai.DefaultProvider, ai.Settings.Ai.DefaultModel));
        Assert.Contains("Capabilities unknown", viewModel.DefaultCapabilitiesText, StringComparison.Ordinal);
    }

    [Fact]
    public void AFailedSave_KeepsTheEarlierDefault()
    {
        using var ai = TestAi.NoNetwork();
        var viewModel = Create(ai, new CountingStore { Succeeds = false });

        viewModel.SelectedDefaultProvider = AiProviderId.Gemini;

        Assert.Equal(("OpenAI", OpenAiModelOptions.LunaModel), (ai.Settings.Ai.DefaultProvider, ai.Settings.Ai.DefaultModel));
        Assert.Equal(AiProviderId.OpenAI, viewModel.SelectedDefaultProvider);
        Assert.Equal("Could not save settings.", viewModel.ErrorMessage);
    }

    [Fact]
    public void EveryProvider_HasItsOwnKeyRow()
    {
        using var ai = TestAi.NoNetwork();
        var viewModel = Create(ai);

        Assert.Equal(["OpenAI", "Anthropic", "Google Gemini"], viewModel.Providers.Select(row => row.DisplayName));
        Assert.Equal(["Quick Chat", "Translation", "Word hover", "Notes editing", "Notes formula", "Notes Other"],
            viewModel.ToolRoutes.Select(row => row.Label));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheKeyBox_IsHiddenUntilAddOrReplaceStarts(bool configured)
    {
        using var ai = TestAi.NoNetwork(key: configured ? "existing-key-0000" : null);
        var row = Create(ai).Providers[0];

        Assert.False(row.IsEditing);
        Assert.True(row.IsDisplayMode);
        Assert.Equal(configured ? "Replace" : "Add key", row.SaveActionLabel);

        row.BeginEditCommand.Execute(null);

        Assert.True(row.IsEditing);
        Assert.False(row.IsDisplayMode);
    }

    [Fact]
    public void OnlyOneKeyBox_IsOpenAtATime()
    {
        using var ai = TestAi.NoNetwork();
        var viewModel = Create(ai);

        viewModel.Providers[0].BeginEditCommand.Execute(null);
        viewModel.Providers[2].BeginEditCommand.Execute(null);

        Assert.False(viewModel.Providers[0].IsEditing);
        Assert.True(viewModel.Providers[2].IsEditing);
    }

    [Fact]
    public void SavingAKey_ClosesTheBox_AndShowsOnlyAMask()
    {
        using var ai = TestAi.NoNetwork(key: null);
        var row = Create(ai).Providers.Single(provider => provider.Provider.Id == AiProviderId.Anthropic);
        row.BeginEditCommand.Execute(null);

        Assert.True(row.SaveKey("  sk-ant-private-key-WXYZ  "));

        Assert.Equal("sk-ant-private-key-WXYZ", ai.Stores[AiProviderId.Anthropic].Load());
        Assert.Equal("••••WXYZ", row.KeyStatus);
        Assert.DoesNotContain("private", row.KeyStatus, StringComparison.Ordinal);
        Assert.False(row.IsEditing);
        Assert.True(row.HasStoredKey);
        Assert.Null(ai.Stores[AiProviderId.OpenAI].Load());
    }

    [Fact]
    public void AnEmptyKey_IsNotSaved()
    {
        using var ai = TestAi.NoNetwork(key: null);
        var row = Create(ai).Providers[0];
        row.BeginEditCommand.Execute(null);

        Assert.False(row.SaveKey("   "));

        Assert.True(row.IsEditing);
        Assert.Equal("Enter an API key.", row.StatusMessage);
        Assert.Null(ai.Stores[AiProviderId.OpenAI].Load());
    }

    [Fact]
    public void CancellingAnEdit_KeepsTheStoredKey()
    {
        using var ai = TestAi.NoNetwork(key: "original-secret-1234");
        var viewModel = Create(ai);
        var row = viewModel.Providers[0];
        row.BeginEditCommand.Execute(null);

        viewModel.CancelEdits();

        Assert.False(row.IsEditing);
        Assert.Equal("original-secret-1234", ai.Stores[AiProviderId.OpenAI].Load());
        Assert.Equal("••••1234", row.KeyStatus);
    }

    [Fact]
    public void RemovingOneProvidersKey_LeavesTheOthers()
    {
        using var ai = TestAi.NoNetwork(key: "openai-secret-0000");
        ai.Stores[AiProviderId.Gemini].Save("gemini-secret-1111");
        var viewModel = Create(ai);
        var gemini = viewModel.Providers.Single(row => row.Provider.Id == AiProviderId.Gemini);

        gemini.RemoveKeyCommand.Execute(null);

        Assert.Null(ai.Stores[AiProviderId.Gemini].Load());
        Assert.Equal("openai-secret-0000", ai.Stores[AiProviderId.OpenAI].Load());
        Assert.Equal("No key", gemini.KeyStatus);
        Assert.False(gemini.RemoveKeyCommand.CanExecute(null));
    }

    [Fact]
    public void AnEnvironmentKey_IsShownMasked_AndCannotBeRemovedHere()
    {
        using var ai = TestAi.For(AiProviderId.OpenAI, (_, _) => throw new InvalidOperationException(), key: null, environmentKey: "env-key-abcdefgh9876");
        var row = Create(ai).Providers[0];

        Assert.Equal("From OPENAI_API_KEY ••••9876", row.KeyStatus);
        Assert.False(row.RemoveKeyCommand.CanExecute(null));
        Assert.True(row.TestCommand.CanExecute(null));
    }

    [Fact]
    public void KeysGoOnlyToTheirProvidersFile_NeverSettingsJson()
    {
        var directory = Path.Combine(Path.GetTempPath(), "FloatingTools.Tests", Guid.NewGuid().ToString("N"));
        try
        {
            var settings = new AppSettings();
            var settingsPath = Path.Combine(directory, "settings.json");
            var settingsService = new SettingsService(settingsPath);
            Assert.True(settingsService.Save(settings));
            var vault = new AiCredentialVault(directory, () => null);
            var routing = new AiRouting(settings);
            using var client = AiClient.Create(routing, vault, new AiModelCatalog(), AiSpendingLedger.InMemory(), new AiProviderPrivacy(settings.Ai));
            var viewModel = new AiSettingsViewModel(settings, settingsService, routing, client, new ImmediateDispatcher());

            Assert.True(viewModel.Providers[0].SaveKey("application-secret-0000"));
            viewModel.DefaultModelText = OpenAiModelOptions.SolModel;

            Assert.True(File.Exists(Path.Combine(directory, "openai-key.dat")));
            Assert.False(File.Exists(Path.Combine(directory, "anthropic-key.dat")));
            Assert.False(File.Exists(Path.Combine(directory, "gemini-key.dat")));
            Assert.False(File.Exists(Path.Combine(directory, AiCredentialVault.LegacyTranslationFileName)));
            var json = File.ReadAllText(settingsPath);
            Assert.DoesNotContain("application-secret", json, StringComparison.Ordinal);
            Assert.Contains(OpenAiModelOptions.SolModel, json, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void OpeningSettings_CreatesNoCredentialFile_AndSendsNothing()
    {
        var directory = Path.Combine(Path.GetTempPath(), "FloatingTools.Tests", Guid.NewGuid().ToString("N"));
        var settings = new AppSettings();
        var routing = new AiRouting(settings);
        using var client = AiClient.Create(routing, new AiCredentialVault(directory, () => null), new AiModelCatalog(), AiSpendingLedger.InMemory(), new AiProviderPrivacy(settings.Ai));

        var viewModel = new AiSettingsViewModel(settings, new InMemoryAppSettingsStore(settings), routing, client, new ImmediateDispatcher());
        foreach (var row in viewModel.Providers) _ = row.KeyStatus;
        _ = viewModel.DefaultReadinessText;

        Assert.False(Directory.Exists(directory));
        Assert.Empty(client.Usage.Recent());
    }

    [Fact]
    public async Task TheConnectionTest_RunsOnlyWhenPressed_AndChecksTheModelInUse()
    {
        using var ai = TestAi.OpenAi((_, _) => Task.FromResult(TestAi.Json(HttpStatusCode.OK, "{}")));
        ai.Stores[AiProviderId.Anthropic].Save("anthropic-key-0000");
        ai.Settings.Ai.NotesFormula.Provider = "Anthropic";
        ai.Settings.Ai.NotesFormula.Model = "claude-sonnet-5-5";
        var viewModel = Create(ai);
        Assert.Empty(ai.Requests);

        await viewModel.Providers[0].TestCommand.ExecuteAsync(null);
        await viewModel.Providers[1].TestCommand.ExecuteAsync(null);

        Assert.Equal(
            ["https://api.openai.com/v1/models/gpt-5.6-luna", "https://api.anthropic.com/v1/models/claude-sonnet-5-5"],
            ai.Requests.Select(request => request.Uri.ToString()));
        Assert.Equal("Connected to OpenAI. The key can use gpt-5.6-luna.", viewModel.Providers[0].StatusMessage);
        Assert.True(viewModel.Providers[0].StatusSucceeded);
        Assert.False(viewModel.Providers[1].IsTesting);
    }

    [Fact]
    public async Task AFailedConnectionTest_SaysWhy_WithoutTheKey()
    {
        using var ai = TestAi.OpenAi((_, _) => Task.FromResult(TestAi.Json(HttpStatusCode.Unauthorized, """{"error":{"code":"invalid_api_key"}}""")), key: "sk-wrong-key-0000");
        var row = Create(ai).Providers[0];

        await row.TestCommand.ExecuteAsync(null);

        Assert.False(row.StatusSucceeded);
        Assert.Equal("The OpenAI API key is invalid or is not authorized.", row.StatusMessage);
        Assert.DoesNotContain("sk-wrong", row.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void WithoutAKey_TestIsUnavailable()
    {
        using var ai = TestAi.NoNetwork(key: null);
        var viewModel = Create(ai);

        Assert.All(viewModel.Providers, row => Assert.False(row.TestCommand.CanExecute(null)));
    }

    [Fact]
    public async Task RefreshingTheModelList_AddsListedModels()
    {
        using var ai = TestAi.OpenAi((_, _) => Task.FromResult(TestAi.Json(HttpStatusCode.OK, """{"data":[{"id":"gpt-5.7-preview"},{"id":"gpt-5.6-luna"}]}""")));
        var viewModel = Create(ai);

        await viewModel.RefreshModelsCommand.ExecuteAsync(null);

        Assert.Contains(viewModel.DefaultModelOptions, option => option.Model == "gpt-5.7-preview");
        Assert.Equal(1, viewModel.DefaultModelOptions.Count(option => option.Model == "gpt-5.6-luna"));
        Assert.StartsWith("4 OpenAI models", viewModel.ModelListStatus, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Usage_ShowsTokenCountsWithoutCosts()
    {
        using var ai = TestAi.OpenAi((_, _) => Task.FromResult(TestAi.Json(HttpStatusCode.OK, TestAi.OpenAiText("ok"))));
        var viewModel = Create(ai);
        viewModel.ToggleUsageCommand.Execute(null);
        Assert.Equal(["No AI requests yet in this session."], viewModel.UsageLines);

        await ai.Client.CompleteAsync(ai.Client.Resolve(AiPurpose.Translation), new AiRequest { Prompt = "Hi" }, CancellationToken.None);
        viewModel.RefreshUsageCommand.Execute(null);

        Assert.Equal("OpenAI gpt-5.6-luna: 1 request · 10 in · 5 out", viewModel.UsageLines[0]);
        Assert.StartsWith("Last: Translation · OpenAI gpt-5.6-luna", viewModel.UsageLines[1], StringComparison.Ordinal);
        Assert.DoesNotContain(viewModel.UsageLines, line => line.Contains('$') || line.Contains("cost", StringComparison.OrdinalIgnoreCase));

        viewModel.ClearUsageCommand.Execute(null);
        Assert.Equal(["No AI requests yet in this session."], viewModel.UsageLines);
    }

    private static AiSettingsViewModel Create(TestAi ai, IAppSettingsStore? store = null) =>
        new(ai.Settings, store ?? new CountingStore(), ai.Routing, ai.Client, new ImmediateDispatcher());

    private sealed class CountingStore : IAppSettingsStore
    {
        public int Saves { get; private set; }

        public bool Succeeds { get; init; } = true;

        public AppSettings Load() => new();

        public bool Save(AppSettings settings)
        {
            if (!Succeeds) return false;
            Saves++;
            return true;
        }
    }

    private sealed class ImmediateDispatcher : IUiDispatcher
    {
        public bool CheckAccess() => true;

        public void Invoke(Action action) => action();
    }
}
