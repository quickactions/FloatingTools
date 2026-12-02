using FloatingTools.App.Models;
using FloatingTools.App.Services.Ai;

namespace FloatingTools.Tests.Services.Ai;

/// <summary>Which provider and model each purpose uses, and the upgrade from per-tool OpenAI settings.</summary>
public sealed class AiRoutingTests
{
    [Fact]
    public void EveryPurpose_InheritsTheApplicationDefault()
    {
        var settings = Current();
        settings.Ai.DefaultProvider = "Anthropic";
        settings.Ai.DefaultModel = "claude-opus-5-5";
        var routing = new AiRouting(settings);

        foreach (var purpose in AiRouting.Purposes)
        {
            var route = routing.Resolve(purpose);
            Assert.Equal(new AiRoute(purpose, AiProviderId.Anthropic, "claude-opus-5-5"), route);
        }
    }

    [Fact]
    public void AnOverride_AppliesToItsPurposeOnly()
    {
        var settings = Current();
        settings.Ai.Translation.Provider = "Gemini";
        settings.Ai.Translation.Model = "gemini-3.8-flash";
        var routing = new AiRouting(settings);

        Assert.Equal(new AiRoute(AiPurpose.Translation, AiProviderId.Gemini, "gemini-3.8-flash", IsOverride: true),
            routing.Resolve(AiPurpose.Translation));
        Assert.Equal(AiProviderId.OpenAI, routing.Resolve(AiPurpose.QuickChat).Provider);
        Assert.Equal(AiProviderId.OpenAI, routing.Resolve(AiPurpose.Hover).Provider);
    }

    [Fact]
    public void ChangingTheDefault_MovesOnlyThePurposesThatInheritIt()
    {
        var settings = Current();
        settings.Ai.QuickChat.Provider = "OpenAI";
        settings.Ai.QuickChat.Model = OpenAiModelOptions.SolModel;
        var routing = new AiRouting(settings);

        settings.Ai.DefaultProvider = "Gemini";
        settings.Ai.DefaultModel = "gemini-3.8-flash";

        Assert.Equal((AiProviderId.OpenAI, OpenAiModelOptions.SolModel),
            (routing.Resolve(AiPurpose.QuickChat).Provider, routing.Resolve(AiPurpose.QuickChat).Model));
        Assert.Equal((AiProviderId.Gemini, "gemini-3.8-flash"),
            (routing.Resolve(AiPurpose.Translation).Provider, routing.Resolve(AiPurpose.Translation).Model));
    }

    [Fact]
    public void AProviderWithoutAModel_UsesThatProvidersRecommendedModel_NeverTheDefaultsModel()
    {
        var settings = Current();
        settings.Ai.NotesFormula.Provider = "Anthropic";

        var route = new AiRouting(settings).Resolve(AiPurpose.NotesFormula);

        Assert.Equal(AiProviderId.Anthropic, route.Provider);
        Assert.Equal(AiProviderCatalog.Get(AiProviderId.Anthropic).RecommendedModel, route.Model);
    }

    [Fact]
    public void AnUnknownDefaultProvider_FallsBackToOpenAI_WithItsRecommendedModel()
    {
        var settings = Current();
        settings.Ai.DefaultProvider = "SomeLocalServer";
        settings.Ai.DefaultModel = "   ";

        var route = new AiRouting(settings).Resolve(AiPurpose.QuickChat);

        Assert.Equal(AiProviderId.OpenAI, route.Provider);
        Assert.Equal(AiProviderCatalog.Get(AiProviderId.OpenAI).RecommendedModel, route.Model);
    }

    [Fact]
    public void Migration_KeepsEachToolsEffectiveModel()
    {
        var ai = new AiSettings
        {
            DefaultModel = OpenAiModelOptions.DefaultModel,
            Translation = new AiToolSettings { UseAppCredentials = false, Model = OpenAiModelOptions.FastModel, IsModelSelectionInitialized = true },
            QuickChat = new AiToolSettings { UseAppCredentials = true, Model = OpenAiModelOptions.SolModel }
        };

        AiRouting.Migrate(ai);

        Assert.Equal(AiRouting.CurrentVersion, ai.ConfigurationVersion);
        Assert.Equal(("OpenAI", OpenAiModelOptions.FastModel), (ai.Translation.Provider, ai.Translation.Model));
        Assert.Equal(("OpenAI", OpenAiModelOptions.FastModel), (ai.Hover.Provider, ai.Hover.Model));
        Assert.Equal(("OpenAI", OpenAiModelOptions.SolModel), (ai.QuickChat.Provider, ai.QuickChat.Model));
        // Notes AI used Quick Chat's model.
        Assert.Equal(("OpenAI", OpenAiModelOptions.SolModel), (ai.NotesEditing.Provider, ai.NotesEditing.Model));
        Assert.Equal(("OpenAI", OpenAiModelOptions.SolModel), (ai.NotesFormula.Provider, ai.NotesFormula.Model));
        Assert.Equal(("OpenAI", OpenAiModelOptions.SolModel), (ai.NotesOther.Provider, ai.NotesOther.Model));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(OpenAiModelOptions.DefaultModel)]
    public void Migration_AToolModelEqualToTheDefaultOrEmpty_Inherits(string? toolModel)
    {
        var ai = new AiSettings
        {
            DefaultModel = OpenAiModelOptions.DefaultModel,
            Translation = new AiToolSettings { Model = toolModel },
            QuickChat = new AiToolSettings { Model = toolModel }
        };

        AiRouting.Migrate(ai);

        foreach (var purpose in AiRouting.Purposes)
        {
            Assert.True(AiRouting.Override(ai, purpose)!.IsInherited, purpose.ToString());
        }
    }

    [Fact]
    public void Migration_RunsOnce_AndThenOnlyTidiesOverrides()
    {
        var ai = new AiSettings { QuickChat = new AiToolSettings { Model = OpenAiModelOptions.SolModel } };
        AiRouting.Migrate(ai);

        // A later choice in Settings is never undone by loading again.
        ai.NotesEditing.Clear();
        ai.Translation.Provider = "anthropic";
        ai.Translation.Model = "claude-opus-5-5";
        ai.Hover.Provider = "LocalModel";
        ai.Hover.Model = "x";
        AiRouting.Migrate(ai);

        Assert.True(ai.NotesEditing.IsInherited);
        Assert.Equal(("Anthropic", "claude-opus-5-5"), (ai.Translation.Provider, ai.Translation.Model));
        Assert.True(ai.Hover.IsInherited);
    }

    [Fact]
    public void Migration_FillsMissingSections()
    {
        var ai = new AiSettings { Hover = null!, NotesOther = null!, ConfigurationVersion = AiRouting.CurrentVersion };

        AiRouting.Migrate(ai);

        Assert.NotNull(ai.Hover);
        Assert.NotNull(ai.NotesOther);
    }

    [Fact]
    public void NotifyChanged_RaisesChanged()
    {
        var routing = new AiRouting(Current());
        var raised = 0;
        routing.Changed += (_, _) => raised++;

        routing.NotifyChanged();

        Assert.Equal(1, raised);
    }

    private static AppSettings Current()
    {
        var settings = new AppSettings();
        settings.Ai.ConfigurationVersion = AiRouting.CurrentVersion;
        return settings;
    }
}
