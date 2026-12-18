using FloatingTools.App.Services;
using FloatingTools.App.Services.Ai;
using FloatingTools.App.Services.Ai.Spending;

namespace FloatingTools.App.ViewModels;

/// <summary>
/// A place in application Settings: a page, and optionally a named element on it
/// (<see cref="Anchor"/>, an x:Name on that page) or one row of a named list on it
/// (<see cref="ItemKey"/>: a shortcut id, a permission category, a provider id).
/// Showing a location only navigates: it opens the page, expands the section that holds the
/// element and scrolls it into view. It never presses, changes or approves anything.
/// </summary>
public sealed record SettingsLocation(SettingsPage Page, string? Anchor = null, string? ItemKey = null)
{
    public override string ToString() => ItemKey is null ? $"{Page}/{Anchor}" : $"{Page}/{Anchor}#{ItemKey}";
}

/// <summary>A message's way to the setting that fixes it: where to go, and the button's text.</summary>
public sealed record SettingsLink(SettingsLocation Location, string English, string Hebrew)
{
    public string Text(bool hebrew) => hebrew ? Hebrew : English;

    /// <summary>The button under a message, in the app's language.</summary>
    public string LabelIn(SettingsStrings text) => text.IsHebrew ? $"פתיחת {Hebrew}" : $"Open {English}";

    /// <summary>The English button text (tests and logs).</summary>
    public string Label => LabelIn(SettingsStrings.English);
}

/// <summary>
/// The places application messages send the owner to, and which message goes where. Every
/// link only navigates (docs/settings.md, "Links show; they don't act"): Pair, Ignore, Forget,
/// Stop, Resume, Acknowledge and the permissions keep their single command on their page.
/// </summary>
public static class SettingsLinks
{
    // ------------------------------------------------------------------ the places

    public static SettingsLocation ApiKeys { get; } = new(SettingsPage.AiProviders, "ApiKeysHeading");

    public static SettingsLocation DefaultModel { get; } = new(SettingsPage.AiProviders, "DefaultModelComboBox");

    /// <summary>The spending status, Stop and Resume (top of AI spending).</summary>
    public static SettingsLocation SpendingStatus { get; } = new(SettingsPage.AiSpending, "AiSpendingStatusText");

    /// <summary>Unresolved costs and their Acknowledge (shown only while some are unresolved).</summary>
    public static SettingsLocation SpendingUnresolved { get; } = new(SettingsPage.AiSpending, "AiSpendingUnresolvedText");

    public static SettingsLocation SpendingLimits { get; } = new(SettingsPage.AiSpending, "AiSpendingLimitsHeading");

    public static SettingsLocation AiMenuControl { get; } = new(SettingsPage.AiMenuControl, "ControllerSection");

    public static SettingsLocation Pairing { get; } = new(SettingsPage.AiMenuControl, "ControllerPairingHeading");

    public static SettingsLocation Permissions { get; } = new(SettingsPage.AiMenuControl, "ControllerPermissionsHeading");

    public static SettingsLocation ProviderPrivacy { get; } = new(SettingsPage.Privacy, "AiProviderPrivacyList");

    public static SettingsLocation GlobalShortcuts { get; } = new(SettingsPage.Shortcuts, "GlobalShortcutsStatusText");

    // ------------------------------------------------------------------ the links

    public static SettingsLink ToApiKeys { get; } = new(ApiKeys, "AI provider settings", "הגדרות ספקי AI");

    public static SettingsLink ToDefaultModel { get; } = new(DefaultModel, "AI model settings", "הגדרות מודל AI");

    public static SettingsLink ToSpendingStatus { get; } = new(SpendingStatus, "AI spending settings", "הגדרות הוצאות AI");

    public static SettingsLink ToSpendingLimits { get; } = new(SpendingLimits, "AI spending limits", "מגבלות הוצאות AI");

    public static SettingsLink ToSpendingUnresolved { get; } = new(SpendingUnresolved, "Unresolved AI costs", "עלויות AI לא פתורות");

    public static SettingsLink ToSpendingRecovery { get; } = new(SpendingStatus, "AI spending record", "רשומת הוצאות AI");

    public static SettingsLink ToPairing { get; } = new(Pairing, "AI Menu pairing", "הצמדת AI Menu");

    public static SettingsLink ToAiMenuControl { get; } = new(AiMenuControl, "AI Menu control settings", "הגדרות בקרת AI Menu");

    public static SettingsLink ToPermissions { get; } = new(Permissions, "AI Menu permissions", "הרשאות AI Menu");

    public static SettingsLink ToProviderPrivacy { get; } = new(ProviderPrivacy, "Provider privacy", "פרטיות הספקים");

    public static SettingsLink ToGlobalShortcuts { get; } = new(GlobalShortcuts, "Keyboard shortcut settings", "הגדרות קיצורי מקשים");

    // ------------------------------------------------------------------ which message goes where

    /// <summary>
    /// The setting that fixes an AI failure, or null when Settings can't fix it (a timeout, the
    /// network, a provider's own fault). Looks through the tools' own exception wrappers for the
    /// shared <see cref="AiProviderException"/>.
    /// </summary>
    public static SettingsLink? For(Exception? exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is AiProviderException provider) return For(provider.Kind, provider.SpendingCode);
            if (current is TranslationProviderNotConfiguredException) return ToApiKeys;
        }

        return null;
    }

    public static SettingsLink? For(AiErrorKind kind, string? spendingCode = null) => kind switch
    {
        AiErrorKind.NotConfigured or AiErrorKind.InvalidCredentials or AiErrorKind.PermissionDenied => ToApiKeys,
        AiErrorKind.ModelUnavailable or AiErrorKind.UnsupportedInput => ToDefaultModel,
        AiErrorKind.PrivacyBlocked => ToProviderPrivacy,
        AiErrorKind.AiDisabled => ToSpendingStatus,
        AiErrorKind.SpendingLimit => ForSpending(spendingCode),
        _ => null,
    };

    /// <summary>A refusal by the shared spending rules (<see cref="AiSpendingCodes"/>).</summary>
    public static SettingsLink? ForSpending(string? code) => code switch
    {
        AiSpendingCodes.AiDisabled => ToSpendingStatus,
        AiSpendingCodes.DailyLimit or AiSpendingCodes.MonthlyLimit or AiSpendingCodes.RequestLimit
            or AiSpendingCodes.ProviderLimit => ToSpendingLimits,
        AiSpendingCodes.SpendingUnresolved => ToSpendingUnresolved,
        AiSpendingCodes.PolicyInvalid or AiSpendingCodes.RecordsInconsistent or AiSpendingCodes.LedgerUnreadable => ToSpendingRecovery,
        AiSpendingCodes.PriceStale => ToSpendingStatus,
        // A busy record, too many requests, an unlisted price: waiting or another model fixes it.
        AiSpendingCodes.RateLimit or AiSpendingCodes.Concurrency or AiSpendingCodes.LedgerBusy => null,
        AiSpendingCodes.PriceUnknown => ToDefaultModel,
        _ => ToSpendingStatus,
    };
}
