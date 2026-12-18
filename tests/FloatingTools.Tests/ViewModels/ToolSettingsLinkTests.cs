using FloatingTools.App.Services;
using FloatingTools.App.Services.Ai;
using FloatingTools.App.Services.Ai.Spending;
using FloatingTools.App.Services.Controller;
using FloatingTools.App.ViewModels;
using FloatingTools.Tests.Services.Operations;

namespace FloatingTools.Tests.ViewModels;

/// <summary>
/// Settings redesign, Phase 2: the Controller tool's link to the setting behind a problem. The
/// link only opens Settings: it never pairs, turns control on, or changes a permission.
/// </summary>
public sealed class ToolSettingsLinkTests
{
    private sealed class Assistant(Func<AssistantCallResult> answer, Action? during = null) : IAiMenuAssistant
    {
        public Task<AssistantCallResult> SendAsync(string requestId, string operation, object arguments, CancellationToken cancellationToken)
        {
            during?.Invoke();
            return Task.FromResult(answer());
        }
    }

    private static AssistantCallResult Completed() =>
        new(AssistantCallKind.Answered, new AssistantResponse(AssistantProtocol.Name, AssistantProtocol.Version, "x", AssistantStatus.Completed, null,
            "Done.", null, null, null), "");

    [Theory]
    [InlineData(PairedAiMenuServer.NotPairedCode, "AiMenuControl/ControllerPairingHeading")]
    [InlineData(PairedAiMenuServer.UntrustedServerCode, "AiMenuControl/ControllerPairingHeading")]
    public async Task NotPairedOrUntrusted_LinksToPairing_AndOnlyNavigates(string code, string expected)
    {
        var turnedOn = 0;
        var model = new ControllerToolViewModel(new Assistant(() => new AssistantCallResult(AssistantCallKind.Unavailable, null, code)),
            () => true, () => turnedOn++);
        SettingsLink? opened = null;
        model.OpenSettingsLink = link => opened = link;

        await model.ActivateAsync();

        Assert.True(model.HasSettingsLink);
        Assert.Equal("Open AI Menu pairing", model.SettingsLinkText);
        model.OpenSettingsCommand.Execute(null);
        Assert.Equal(expected, opened!.Location.ToString());
        Assert.Equal(0, turnedOn);
    }

    [Fact]
    public async Task ControlOff_LinksToTheSwitch_WithoutTurningItOn()
    {
        var turnedOn = 0;
        var model = new ControllerToolViewModel(new Assistant(Completed), () => false, () => turnedOn++)
        {
            UiLanguage = ApplicationDisplayLanguage.Hebrew,
        };
        SettingsLink? opened = null;
        model.OpenSettingsLink = link => opened = link;

        await model.ActivateAsync();
        model.OpenSettingsCommand.Execute(null);

        Assert.Equal(SettingsLinks.ToAiMenuControl, opened);
        Assert.StartsWith("פתיחת", model.SettingsLinkText);
        Assert.Equal(0, turnedOn);
    }

    [Fact]
    public async Task StepsRefusedByTheOwnersPermissions_AreNamed_WithALinkToThem()
    {
        var scope = new ControllerInstructionScope();
        var model = new ControllerToolViewModel(new Assistant(Completed, () =>
        {
            // What the dispatcher does when a step of this instruction meets a Deny.
            scope.CountPermissionDenial();
        }), () => true, () => { })
        {
            Instruction = scope,
            OpenSettingsLink = _ => { },
        };

        model.DraftText = "dock left and change the theme";
        await model.SubmitCommand.ExecuteAsync(null);

        Assert.True(model.PermissionsRefused);
        Assert.Equal(SettingsLinks.ToPermissions, model.SettingsLink);
        Assert.Contains(model.Entries, entry => entry.IsProblem && entry.Text.Contains("permissions", StringComparison.Ordinal));

        // The next instruction without a refusal clears it.
        var clean = new ControllerToolViewModel(new Assistant(Completed), () => true, () => { }) { Instruction = new ControllerInstructionScope() };
        clean.DraftText = "dock left";
        await clean.SubmitCommand.ExecuteAsync(null);
        Assert.False(clean.PermissionsRefused);
        Assert.Null(clean.SettingsLink);
        Assert.DoesNotContain(clean.Entries, entry => entry.IsProblem);
    }

    [Theory]
    [InlineData(AiErrorKind.SpendingLimit, AiSpendingCodes.MonthlyLimit, "AiSpending/AiSpendingLimitsHeading")]
    [InlineData(AiErrorKind.AiDisabled, AiSpendingCodes.AiDisabled, "AiSpending/AiSpendingStatusText")]
    [InlineData(AiErrorKind.SpendingLimit, AiSpendingCodes.SpendingUnresolved, "AiSpending/AiSpendingUnresolvedText")]
    [InlineData(AiErrorKind.NotConfigured, null, "AiProviders/ApiKeysHeading")]
    public async Task ATranslationRefused_ShowsItsReason_AndALinkThatOnlyNavigates(AiErrorKind kind, string? code, string expected)
    {
        var refusal = new AiProviderException(kind, AiProviderId.OpenAI, "Synthetic refusal.") { SpendingCode = code };
        var service = new RequestRecordingTranslationService { Failure = AiTranslationService.ToTranslationException(refusal) };
        var model = new TranslationToolViewModel(service, new InMemoryTranslationHistoryStore(), new NullClipboardService());
        var opened = new List<SettingsLink>();
        model.OpenSettingsLink = opened.Add;

        model.InputText = "Good morning";
        await model.RequestTranslationAsync();

        Assert.False(string.IsNullOrEmpty(model.ErrorMessage));
        Assert.True(model.HasErrorSettingsLink);
        Assert.Empty(opened);                               // shown, never followed by itself
        model.OpenErrorSettingsCommand.Execute(null);
        Assert.Equal(expected, Assert.Single(opened).Location.ToString());

        // A new message replaces the old one's link.
        model.ErrorMessage = null;
        Assert.False(model.HasErrorSettingsLink);
    }

    [Fact]
    public async Task WithoutTheAppsWiring_NoLinkIsOffered()
    {
        var model = new ControllerToolViewModel(new Assistant(() => new AssistantCallResult(AssistantCallKind.Unavailable, null, PairedAiMenuServer.NotPairedCode)),
            () => true, () => { });
        await model.ActivateAsync();
        Assert.NotNull(model.SettingsLink);
        Assert.False(model.HasSettingsLink);
        Assert.False(model.OpenSettingsCommand.CanExecute(null));
    }
}
