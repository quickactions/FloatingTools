using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FloatingTools.App.Services.Operations;
using FloatingTools.App.Services;

namespace FloatingTools.App.ViewModels;

/// <summary>
/// The link under a translation error to the setting that fixes it (a missing key, a spending
/// limit, AI stopped, a provider not used). It only opens Settings there.
/// </summary>
public partial class TranslationToolViewModel
{
    /// <summary>Opens application Settings at a place (wired by the app).</summary>
    public Action<SettingsLink>? OpenSettingsLink { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasErrorSettingsLink), nameof(ErrorSettingsLinkText))]
    [NotifyCanExecuteChangedFor(nameof(OpenErrorSettingsCommand))]
    private SettingsLink? _errorSettingsLink;

    /// <summary>The words of Settings links, in the app's language (the app keeps it current).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ErrorSettingsLinkText))]
    private SettingsStrings _settingsText = SettingsStrings.English;

    /// <summary>The link's button text, in the app's language.</summary>
    public string? ErrorSettingsLinkText => ErrorSettingsLink?.LabelIn(SettingsText);

    public bool HasErrorSettingsLink => ErrorSettingsLink is not null && OpenSettingsLink is not null;

    // A new message (or none) replaces the old message's link.
    partial void OnErrorMessageChanged(string? value) => ErrorSettingsLink = null;

    [RelayCommand(CanExecute = nameof(HasErrorSettingsLink))]
    private void OpenErrorSettings()
    {
        if (ErrorSettingsLink is { } link) OpenSettingsLink?.Invoke(link);
    }

    /// <summary>The link for a failed translation: from its cause, or a missing provider.</summary>
    internal static SettingsLink? LinkFor<T>(OperationResult<T> operation) =>
        SettingsLinks.For(operation.Cause)
        ?? (operation.Status == OperationStatus.NotConfigured ? SettingsLinks.ToApiKeys : null);

    private void ShowFailure(string? message, SettingsLink? link)
    {
        ErrorMessage = message;
        ErrorSettingsLink = link;
    }
}
