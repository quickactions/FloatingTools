using CommunityToolkit.Mvvm.ComponentModel;
using FloatingTools.App.Services.Controller;

namespace FloatingTools.App.ViewModels;


/// <summary>One row of Settings → AI Menu control → Permissions: a kind of operation and the owner's policy for it.</summary>
public sealed partial class ControllerPermissionRowViewModel : ObservableObject
{
    private readonly ControllerPermissions _permissions;
    private SettingsStrings _text;

    public ControllerPermissionRowViewModel(ControllerPermissions permissions, ControllerPermissionCategory category, SettingsStrings? text = null)
    {
        _permissions = permissions;
        _text = text ?? SettingsStrings.English;
        Category = category;
        Choices = permissions.Choices(category).Select(policy => new ControllerPolicyChoice(policy, _text.PolicyName(policy))).ToArray();
    }

    /// <summary>Shows the row in a language; the choices keep their items, so the policy is never written.</summary>
    public void UseText(SettingsStrings text)
    {
        _text = text ?? SettingsStrings.English;
        foreach (var choice in Choices) choice.DisplayName = _text.PolicyName(choice.Value);
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(AutomationName));
        OnPropertyChanged(nameof(OffText));
    }

    public ControllerPermissionCategory Category { get; }

    public IReadOnlyList<ControllerPolicyChoice> Choices { get; }

    /// <summary>False for kinds the owner cannot turn on from here (not available yet, or never).</summary>
    public bool CanChoose => Choices.Count > 0;

    public string Title => _text.PermissionTitle(Category);

    public string Description => _text.PermissionDescription(Category, CanChoose);

    /// <summary>What a row that can't be turned on shows instead of a list.</summary>
    public string OffText => _text.Off;

    public bool HasDescription => Description.Length > 0;

    public ControllerPermissionPolicy Policy
    {
        get => _permissions.PolicyFor(Category);
        set
        {
            if (_permissions.Set(Category, value)) OnPropertyChanged();
        }
    }

    public string AutomationName => _text.PermissionName(Title);

    public void Refresh() => OnPropertyChanged(nameof(Policy));
}
