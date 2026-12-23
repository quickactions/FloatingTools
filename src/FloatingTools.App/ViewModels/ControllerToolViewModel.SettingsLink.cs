using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FloatingTools.App.Services;

namespace FloatingTools.App.ViewModels;

/// <summary>
/// The Controller tool's way to the setting behind a problem: pairing (not paired, or another
/// program answered), the AI Menu control switch (off), or the permissions (a step refused by the
/// owner's own Deny). The link only opens Settings there; Pair, Forget and the permissions keep
/// their single command on that page.
/// </summary>
public sealed partial class ControllerToolViewModel
{
    /// <summary>Opens application Settings at a place (wired by the app).</summary>
    public Action<SettingsLink>? OpenSettingsLink { get; set; }

    /// <summary>The last instruction had steps the owner's permissions refused.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SettingsLink), nameof(HasSettingsLink), nameof(SettingsLinkText), nameof(ShowsSettingsLinkInRecovery), nameof(ShowsSettingsLinkAlone))]
    [NotifyCanExecuteChangedFor(nameof(OpenSettingsCommand))]
    private bool _permissionsRefused;

    /// <summary>Where the current problem is fixed (null: nothing in Settings fixes it).</summary>
    public SettingsLink? SettingsLink => Availability switch
    {
        ControllerAvailability.NotPaired or ControllerAvailability.UntrustedServer => SettingsLinks.ToPairing,
        ControllerAvailability.ControlOff => SettingsLinks.ToAiMenuControl,
        _ when OpenProblem is AiMenuOpenProblem.NoPath or AiMenuOpenProblem.Missing => SettingsLinks.ToPairing,
        _ when PermissionsRefused => SettingsLinks.ToPermissions,
        _ => null,
    };

    public bool HasSettingsLink => SettingsLink is not null && OpenSettingsLink is not null;

    /// <summary>Beside Retry in the recovery strip, when there is one; otherwise on its own line.</summary>
    public bool ShowsSettingsLinkInRecovery => HasSettingsLink && HasRecovery;

    public bool ShowsSettingsLinkAlone => HasSettingsLink && !HasRecovery;

    /// <summary>In the tool's own language (the tool follows the app language already).</summary>
    public string? SettingsLinkText => SettingsLink is { } link
        ? Hebrew ? $"פתיחת {link.Hebrew}" : $"Open {link.English}"
        : null;

    [RelayCommand(CanExecute = nameof(HasSettingsLink))]
    private void OpenSettings()
    {
        if (SettingsLink is { } link) OpenSettingsLink?.Invoke(link);
    }

    partial void OnAvailabilityChanged(ControllerAvailability value)
    {
        if (value is not (ControllerAvailability.AiMenuNotRunning or ControllerAvailability.AiMenuNotReady)) OpenProblem = null;
        OnPropertyChanged(nameof(ShowsOpenAiMenu));
        OpenAiMenuCommand.NotifyCanExecuteChanged();
        NotifySettingsLink();
    }

    private void NotifySettingsLink()
    {
        OnPropertyChanged(nameof(SettingsLink));
        OnPropertyChanged(nameof(HasSettingsLink));
        OnPropertyChanged(nameof(SettingsLinkText));
        OnPropertyChanged(nameof(ShowsSettingsLinkInRecovery));
        OnPropertyChanged(nameof(ShowsSettingsLinkAlone));
        OpenSettingsCommand.NotifyCanExecuteChanged();
    }

    partial void OnUiLanguageChanged(ApplicationDisplayLanguage value)
    {
        OnPropertyChanged(nameof(SettingsLinkText));
        OnPropertyChanged(nameof(OpenAiMenuText));
        OnPropertyChanged(nameof(OpenAiMenuStatus));
    }

    /// <summary>After an instruction: a line saying permissions refused some steps, and the link to them.</summary>
    private void NotePermissionDenials(int denials)
    {
        PermissionsRefused = denials > 0;
        if (denials == 0) return;
        Add(new ControllerEntry(ControllerEntryKind.Problem, Hebrew
            ? "חלק מהשינויים לא בוצעו: ההרשאות שלך בהגדרות ← בקרת AI Menu אינן מאפשרות אותם."
            : "Some changes weren't made: your permissions in Settings → AI Menu control don't allow them."));
    }
}
