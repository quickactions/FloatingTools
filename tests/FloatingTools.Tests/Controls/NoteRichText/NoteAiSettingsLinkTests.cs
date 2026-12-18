using System.Windows;
using System.Windows.Automation;
using FloatingTools.App.Notes.Ai;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Ai;
using FloatingTools.App.Services.Ai.Spending;
using FloatingTools.App.ViewModels;
using static FloatingTools.Tests.Controls.NoteRichText.NoteAiToolbarTests;
using static FloatingTools.Tests.Controls.NoteRichText.NoteFormattingToolbarTests;
using Mode = FloatingTools.App.Controls.NoteRichText.NoteFormattingToolbar.ToolbarMode;

namespace FloatingTools.Tests.Controls.NoteRichText;

/// <summary>
/// Notes AI and Settings: a failure Settings can fix says what happened (a spending limit, AI
/// stopped, a provider not used, a missing key), never a generic error, and offers one compact
/// Settings button in the result's existing button row. The button only opens Settings at the
/// place, through the same links and route as the other tools; the note, its text and its
/// selection stay as they were.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NoteAiSettingsLinkTests
{
    private sealed class Route(Action<SettingsLocation> open) : INoteAiSettingsRoute
    {
        private readonly NoteAiSettingsRoute _inner = new(open);

        public string? Describe(Exception cause, bool hebrew) => _inner.Describe(cause, hebrew);

        public bool Open(Exception cause) => _inner.Open(cause);
    }

    private static Func<NoteAiRequest, CancellationToken, Task<NoteAiResponse>> Refused(AiErrorKind kind, string? spendingCode = null) =>
        (_, _) => Task.FromException<NoteAiResponse>(AiNoteService.ToNoteAiException(
            new AiProviderException(kind, AiProviderId.OpenAI, "synthetic provider message") { SpendingCode = spendingCode }));

    [Theory]
    [InlineData(AiErrorKind.SpendingLimit, AiSpendingCodes.DailyLimit, "AiSpending/AiSpendingLimitsHeading")]
    [InlineData(AiErrorKind.AiDisabled, AiSpendingCodes.AiDisabled, "AiSpending/AiSpendingStatusText")]
    [InlineData(AiErrorKind.SpendingLimit, AiSpendingCodes.SpendingUnresolved, "AiSpending/AiSpendingUnresolvedText")]
    [InlineData(AiErrorKind.PrivacyBlocked, null, "Privacy/AiProviderPrivacyList")]
    [InlineData(AiErrorKind.NotConfigured, null, "AiProviders/ApiKeysHeading")]
    [InlineData(AiErrorKind.ModelUnavailable, null, "AiProviders/DefaultModelComboBox")]
    public void AFailureSettingsCanFix_SaysWhat_AndItsButtonOnlyOpensThatPlace(AiErrorKind kind, string? code, string place) => RunAi(h =>
    {
        var opened = new List<SettingsLocation>();
        h.Assistant.SettingsRoute = new Route(opened.Add);
        var toolbar = h.OpenAi(4, 5);
        var selection = (h.Editor.SelectionStart, h.Editor.SelectionLength);
        h.Service.Handler = Refused(kind, code);
        Press(h.F, toolbar.AiRewriteButton);
        h.Finish();

        var notice = Assert.IsType<NoteAiOutcome.Notice>(toolbar.AiOutcome);
        Assert.True(notice.IsError);
        Assert.NotEqual(NoteAiStrings.EnglishStrings.ProviderUnavailable, h.ResultText);
        Assert.NotEqual(NoteAiStrings.EnglishStrings.InvalidResponse, h.ResultText);
        Assert.DoesNotContain("synthetic provider message", h.ResultText); // never the provider's own words
        Assert.Equal(Visibility.Visible, toolbar.AiSettingsButton.Visibility);
        Assert.Equal("Settings", toolbar.AiSettingsButton.Content);
        var description = Assert.IsType<string>(toolbar.AiSettingsButton.ToolTip);
        Assert.StartsWith("Open ", description, StringComparison.Ordinal);
        Assert.Equal(description, AutomationProperties.GetName(toolbar.AiSettingsButton));
        // Retry stays the result's first action: the Settings button never takes the keyboard by itself.
        Assert.False(toolbar.AiSettingsButton.IsKeyboardFocused);
        Assert.Empty(opened);

        Press(h.F, toolbar.AiSettingsButton);

        Assert.Equal(place, Assert.Single(opened).ToString());
        Assert.Equal(Mode.Formatting, toolbar.Mode);
        Assert.Equal(Sample, h.Editor.Text);
        Assert.Equal(selection, (h.Editor.SelectionStart, h.Editor.SelectionLength));
        Assert.Single(h.Service.Requests); // opening Settings sent nothing again
    });

    [Theory]
    [InlineData(AiSpendingCodes.DailyLimit, "היומית")]
    [InlineData(AiSpendingCodes.MonthlyLimit, "החודשית")]
    [InlineData(AiSpendingCodes.AiDisabled, "עצור")]
    public void ASpendingRefusal_IsSaidInTheAppLanguage_WithAHebrewButton(string code, string words) => RunAi(h =>
    {
        h.Assistant.SettingsRoute = new Route(_ => { });
        var toolbar = h.OpenAi(4, 5);
        h.Service.Handler = Refused(code == AiSpendingCodes.AiDisabled ? AiErrorKind.AiDisabled : AiErrorKind.SpendingLimit, code);
        Press(h.F, toolbar.AiRewriteButton);
        h.Finish();

        Assert.Contains(words, h.ResultText, StringComparison.Ordinal);
        Assert.Equal(AiSpendingRefusalText.For(code, hebrew: true), h.ResultText);
        Assert.Equal("הגדרות", toolbar.AiSettingsButton.Content);
        Assert.StartsWith("פתיחת ", (string)toolbar.AiSettingsButton.ToolTip, StringComparison.Ordinal);
    }, language: ApplicationDisplayLanguage.Hebrew);

    [Theory]
    [InlineData(NoteAiFailureKind.Timeout)]
    [InlineData(NoteAiFailureKind.Offline)]
    [InlineData(NoteAiFailureKind.InvalidResponse)]
    public void AFailureSettingsCannotFix_HasNoSettingsButton(NoteAiFailureKind kind) => RunAi(h =>
    {
        h.Assistant.SettingsRoute = new Route(_ => throw new InvalidOperationException("must not open"));
        var toolbar = h.OpenAi(4, 5);
        h.Service.Fails(kind);
        Press(h.F, toolbar.AiRewriteButton);
        h.Finish();

        Assert.Equal(Visibility.Collapsed, toolbar.AiSettingsButton.Visibility);
        Assert.False(toolbar.OpenAiSettings());
    });

    [Fact]
    public void WithoutARoute_ThereIsNoSettingsButton_ButTheMessageStillSaysWhat() => RunAi(h =>
    {
        var toolbar = h.OpenAi(4, 5);
        h.Service.Handler = Refused(AiErrorKind.SpendingLimit, AiSpendingCodes.MonthlyLimit);
        Press(h.F, toolbar.AiRewriteButton);
        h.Finish();

        Assert.Equal(AiSpendingRefusalText.For(AiSpendingCodes.MonthlyLimit, hebrew: false), h.ResultText);
        Assert.Equal(Visibility.Collapsed, toolbar.AiSettingsButton.Visibility);
        Assert.False(toolbar.OpenAiSettings());
    });

    [Fact]
    public void ASuccessfulResult_HasNoSettingsButton() => RunAi(h =>
    {
        h.Assistant.SettingsRoute = new Route(_ => throw new InvalidOperationException("must not open"));
        var toolbar = h.OpenAi(4, 5);
        h.Service.Replies(NoteAiResponseKind.Replacement, "swift");
        Press(h.F, toolbar.AiRewriteButton);
        h.Finish();

        Assert.Equal(Visibility.Collapsed, toolbar.AiSettingsButton.Visibility);
        Assert.False(toolbar.OpenAiSettings());
    });
}
