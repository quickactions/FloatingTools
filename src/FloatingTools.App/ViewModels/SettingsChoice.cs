using CommunityToolkit.Mvvm.ComponentModel;

namespace FloatingTools.App.ViewModels;

/// <summary>
/// One choice of a Settings list. Its name follows the app language in place: the list keeps the
/// same items, so a ComboBox keeps its selection and never writes a value back when the language
/// changes.
/// </summary>
public abstract partial class SettingsChoice<T>(T value, string displayName) : ObservableObject
{
    public T Value { get; } = value;

    [ObservableProperty]
    private string _displayName = displayName;

    public override string ToString() => DisplayName;
}

public sealed class ApplicationLanguageChoice(Models.ApplicationLanguageMode value, string displayName)
    : SettingsChoice<Models.ApplicationLanguageMode>(value, displayName);

public sealed class AppAppearanceChoice(Models.AppAppearanceMode value, string displayName)
    : SettingsChoice<Models.AppAppearanceMode>(value, displayName);

public sealed class AppAppearanceStyleChoice(Models.AppAppearanceStyle value, string displayName)
    : SettingsChoice<Models.AppAppearanceStyle>(value, displayName);

public sealed class PanelSizeChoice(Models.PanelSizePreset value, string displayName)
    : SettingsChoice<Models.PanelSizePreset>(value, displayName);

public sealed class ControllerAccessChoice(bool value, string displayName) : SettingsChoice<bool>(value, displayName);

public sealed class ControllerPolicyChoice(Services.Controller.ControllerPermissionPolicy value, string displayName)
    : SettingsChoice<Services.Controller.ControllerPermissionPolicy>(value, displayName);
