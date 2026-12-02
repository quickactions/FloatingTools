using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Ai;
using FloatingTools.App.ViewModels;

namespace FloatingTools.Tests.ViewModels;

/// <summary>
/// Quick Chat's settings page chooses its model (or the application default); keys live only
/// in Settings → AI. The selector is the same one Settings → AI shows for Quick Chat.
/// </summary>
public sealed class QuickChatSettingsViewModelTests
{
    [Fact]
    public void Options_StartWithTheAppDefault_ThenEveryProvidersModels()
    {
        using var ai = TestAi.NoNetwork();
        var viewModel = Create(ai, out _);

        var options = viewModel.Route.Options;
        Assert.True(options[0].IsInherit);
        Assert.StartsWith("App default (OpenAI · ", options[0].DisplayName, StringComparison.Ordinal);
        Assert.Contains(options, option => option.Provider == AiProviderId.OpenAI && option.Model == OpenAiModelOptions.SolModel);
        Assert.Contains(options, option => option.Provider == AiProviderId.Anthropic);
        Assert.Contains(options, option => option.Provider == AiProviderId.Gemini);
        Assert.Same(options[0], viewModel.Route.Selected);
    }

    [Fact]
    public void ChoosingAModel_PersistsQuickChatOnly_AndTheDefaultClearsIt()
    {
        using var ai = TestAi.NoNetwork();
        var viewModel = Create(ai, out var store);
        ai.Settings.Ai.Translation.Provider = "OpenAI";
        ai.Settings.Ai.Translation.Model = OpenAiModelOptions.SolModel;

        var claude = viewModel.Route.Options.First(option => option.Provider == AiProviderId.Anthropic);
        viewModel.Route.Selected = claude;

        Assert.Equal("Anthropic", ai.Settings.Ai.QuickChat.Provider);
        Assert.Equal(claude.Model, ai.Settings.Ai.QuickChat.Model);
        Assert.Equal(OpenAiModelOptions.SolModel, ai.Settings.Ai.Translation.Model);
        Assert.Equal(AiProviderId.Anthropic, ai.Client.Resolve(AiPurpose.QuickChat).Provider);
        Assert.Equal(AiProviderId.OpenAI, ai.Client.Resolve(AiPurpose.NotesEditing).Provider);

        viewModel.Route.Selected = viewModel.Route.Options[0];
        Assert.True(ai.Settings.Ai.QuickChat.IsInherited);
        Assert.Equal(AiProviderId.OpenAI, ai.Client.Resolve(AiPurpose.QuickChat).Provider);
        Assert.Equal(2, store.SaveCount);
    }

    [Fact]
    public void AProviderWithoutAKey_IsReportedNextToTheChoice()
    {
        using var ai = TestAi.NoNetwork();
        var viewModel = Create(ai, out _);

        viewModel.Route.Selected = viewModel.Route.Options.First(option => option.Provider == AiProviderId.Gemini);

        Assert.True(viewModel.Route.HasReadinessProblem);
        Assert.Contains("Google Gemini", viewModel.Route.ReadinessText, StringComparison.Ordinal);
        Assert.Contains("Settings", viewModel.Route.ReadinessText, StringComparison.Ordinal);
    }

    [Fact]
    public void AFailedSave_KeepsTheEarlierChoice()
    {
        using var ai = TestAi.NoNetwork();
        var store = new RecordingSettingsStore { Succeeds = false };
        var route = new AiRouteChoiceViewModel(AiPurpose.QuickChat, ai.Settings, store, ai.Routing, ai.Client);

        route.Selected = route.Options.First(option => option.Provider == AiProviderId.Anthropic);

        Assert.True(ai.Settings.Ai.QuickChat.IsInherited);
        Assert.Equal("Could not save settings.", route.ErrorMessage);
        Assert.True(route.Selected!.IsInherit);
    }

    [Fact]
    public void TheQuickChatPageAndSettingsAi_ShareOneSelector()
    {
        using var ai = TestAi.NoNetwork();
        var aiSettings = new AiSettingsViewModel(ai.Settings, new RecordingSettingsStore(), ai.Routing, ai.Client, new ImmediateDispatcher());
        var page = new QuickChatSettingsViewModel(aiSettings.RouteFor(AiPurpose.QuickChat));

        Assert.Same(aiSettings.ToolRoutes.Single(row => row.Choice.Purpose == AiPurpose.QuickChat).Choice, page.Route);
        Assert.Equal("API keys for every provider are in Settings → AI.", page.KeysNote);
    }

    private static QuickChatSettingsViewModel Create(TestAi ai, out RecordingSettingsStore store)
    {
        store = new RecordingSettingsStore();
        return new QuickChatSettingsViewModel(
            new AiRouteChoiceViewModel(AiPurpose.QuickChat, ai.Settings, store, ai.Routing, ai.Client));
    }

    internal sealed class RecordingSettingsStore : IAppSettingsStore
    {
        public int SaveCount { get; private set; }

        public bool Succeeds { get; init; } = true;

        public AppSettings Load() => new();

        public bool Save(AppSettings settings)
        {
            if (!Succeeds) return false;
            SaveCount++;
            return true;
        }
    }

    internal sealed class ImmediateDispatcher : IUiDispatcher
    {
        public bool CheckAccess() => true;

        public void Invoke(Action action) => action();
    }
}
