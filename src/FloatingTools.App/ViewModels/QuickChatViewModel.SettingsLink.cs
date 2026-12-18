using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace FloatingTools.App.ViewModels;

/// <summary>
/// The link under the composer to the setting behind the last failure (a missing or refused key,
/// a spending limit, AI stopped, a provider not used). The failure's text stays where it was
/// (the composer or the reply); the link only opens Settings there.
/// </summary>
public partial class QuickChatViewModel
{
    /// <summary>Opens application Settings at a place (wired by the app).</summary>
    public Action<SettingsLink>? OpenSettingsLink { get; set; }

    /// <summary>Where the current configuration problem is fixed (wired by the app; API keys by default).</summary>
    public Func<SettingsLink?>? ConfigurationSettingsLink { get; set; }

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

    [RelayCommand(CanExecute = nameof(HasErrorSettingsLink))]
    private void OpenErrorSettings()
    {
        if (ErrorSettingsLink is { } link) OpenSettingsLink?.Invoke(link);
    }

    private SettingsLink? ConfigurationLink() => ConfigurationSettingsLink?.Invoke() ?? SettingsLinks.ToApiKeys;
}
