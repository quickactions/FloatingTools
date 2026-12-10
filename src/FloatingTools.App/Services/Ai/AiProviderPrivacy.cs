using FloatingTools.App.Models;

namespace FloatingTools.App.Services.Ai;

/// <summary>
/// What FloatingTools knows about a provider's handling of API content, from the provider's own
/// published API terms on the date shown, kept apart by subject. FloatingTools cannot see the
/// owner's account, organization settings or contract, so this describes the providers' general API
/// terms, not a guarantee for one account. Zero data retention is never claimed: it needs the
/// provider's approval for the account, and no request parameter (store=false included) grants it.
/// </summary>
public sealed record AiProviderPrivacyInfo(
    AiProviderId Provider,
    bool Used,
    string Status,
    string Training,
    string Retention,
    string AbuseMonitoring,
    string Caching,
    string AccountConfiguration,
    string Eligibility,
    string WhatFloatingToolsSets,
    string Source,
    string CheckedOn);

/// <summary>
/// The privacy rule every request passes before its key is read. A provider is used only when its
/// published API terms, which apply without anything FloatingTools cannot check, say API content is
/// not used for training. Google Gemini is not: its no-training terms apply only to paid
/// (billing-enabled) projects, and FloatingTools cannot verify which kind a key belongs to; the
/// owner's word is not verification, so there is no setting that turns it on. The rule fails
/// closed and never falls back to another provider.
/// </summary>
public sealed class AiProviderPrivacy(AiSettings settings)
{
    public const string CheckedOn = "2026-12-06";

    /// <summary>
    /// Tests only: lets the Gemini adapter be exercised through the client against a fake server.
    /// Production never sets it (a source test checks App.xaml.cs).
    /// </summary>
    public bool GeminiAllowedForAdapterTests { get; init; }

    public static IReadOnlyList<AiProviderPrivacyInfo> Info { get; } =
    [
        new(
            AiProviderId.OpenAI,
            true,
            "Used.",
            "Training: API content is not used to train OpenAI models unless the organization opts in.",
            "Retention: abuse-monitoring logs are kept up to 30 days by default. store=false only stops OpenAI keeping the conversation state; it is not zero data retention.",
            "Abuse monitoring: automated classifiers; flagged content may be kept longer and reviewed by people.",
            "Caching: prompts are cached automatically, typically for 30 minutes on current models.",
            "Your account: zero data retention or modified abuse monitoring exist only with OpenAI's approval for your organization; FloatingTools cannot see or change this.",
            "Eligibility: OpenAI's business terms and supported countries apply to your account.",
            "FloatingTools sends every request with store=false and asks for no longer caching or background storage.",
            "https://developers.openai.com/api/docs/guides/your-data",
            CheckedOn),
        new(
            AiProviderId.Anthropic,
            true,
            "Used.",
            "Training: commercial API content is not used for training (feedback you choose to send can be).",
            "Retention: deleted within 30 days by default; content flagged by safety systems can be kept up to 2 years.",
            "Abuse monitoring: automated trust and safety systems, whatever the account arrangement.",
            "Caching: only when a request asks for it; FloatingTools never does.",
            "Your account: zero data retention needs Anthropic's approval for your organization; FloatingTools cannot see or change this.",
            "Eligibility: Anthropic's commercial terms and supported countries apply to your account.",
            "Nothing extra: the default commercial API terms apply.",
            "https://platform.claude.com/docs/en/manage-claude/api-and-data-retention",
            CheckedOn),
        new(
            AiProviderId.Gemini,
            false,
            "Not used: FloatingTools cannot verify that a key belongs to a paid (billing-enabled) project.",
            "Training: unpaid use may be used to improve Google products; paid (billing-enabled) projects are not used to improve them.",
            "Retention: paid use is logged for a limited, unstated time to detect abuse.",
            "Abuse monitoring: unpaid use may be read and annotated by human reviewers.",
            "Caching: implicit caching on Google's side.",
            "Your account: paid terms depend on the project's billing account, which only Google AI Studio shows.",
            "Eligibility: 18 or older; in the EEA, the UK and Switzerland only paid services may be offered to users.",
            "Nothing is sent to Gemini.",
            "https://aistudio.google.com/docs/terms",
            CheckedOn)
    ];

    public static AiProviderPrivacyInfo InfoFor(AiProviderId provider) => Info.First(info => info.Provider == provider);

    /// <summary>Null when the provider may be used; otherwise the error to show (nothing is sent).</summary>
    public AiProviderException? Check(AiProviderId provider)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (provider == AiProviderId.Gemini && !GeminiAllowedForAdapterTests)
        {
            return new AiProviderException(
                AiErrorKind.PrivacyBlocked,
                provider,
                "Google Gemini is not used. Unpaid Gemini API use may be used to improve Google products and read by human reviewers, " +
                "and FloatingTools cannot verify that a key belongs to a paid project. Choose OpenAI or Anthropic in Settings → AI. Nothing was sent.");
        }

        return null;
    }
}
