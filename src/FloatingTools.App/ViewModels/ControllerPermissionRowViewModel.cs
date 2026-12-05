using CommunityToolkit.Mvvm.ComponentModel;
using FloatingTools.App.Services.Controller;

namespace FloatingTools.App.ViewModels;

public sealed record ControllerPolicyChoice(ControllerPermissionPolicy Value, string DisplayName);

/// <summary>One row of Settings → AI Menu control → Permissions: a kind of operation and the owner's policy for it.</summary>
public sealed partial class ControllerPermissionRowViewModel : ObservableObject
{
    private readonly ControllerPermissions _permissions;

    public ControllerPermissionRowViewModel(ControllerPermissions permissions, ControllerPermissionCategory category)
    {
        _permissions = permissions;
        Category = category;
        Choices = permissions.Choices(category).Select(policy => new ControllerPolicyChoice(policy, policy switch
        {
            ControllerPermissionPolicy.Allow => "Always allow",
            ControllerPermissionPolicy.Ask => "Ask first",
            _ => "Deny",
        })).ToArray();
    }

    public ControllerPermissionCategory Category { get; }

    public IReadOnlyList<ControllerPolicyChoice> Choices { get; }

    /// <summary>False for kinds the owner cannot turn on from here (not available yet, or never).</summary>
    public bool CanChoose => Choices.Count > 0;

    public string Title => Category switch
    {
        ControllerPermissionCategory.AppControl => "Open tools, pages and windows",
        ControllerPermissionCategory.SettingsRead => "Read settings and shortcuts",
        ControllerPermissionCategory.SettingsChange => "Change appearance, layout and shortcuts",
        ControllerPermissionCategory.LocalContent => "Find and open notes by name",
        ControllerPermissionCategory.ItemCreate => "Create notes and events, add text, prepare drafts",
        ControllerPermissionCategory.ExternalSend => "Send text to the translation provider",
        ControllerPermissionCategory.ContentDisclosure => "Share notes or events with AI Menu",
        _ => "Delete anything",
    };

    public string Description => Category switch
    {
        ControllerPermissionCategory.LocalContent => "Titles stay in FloatingTools; nothing is sent to AI Menu.",
        ControllerPermissionCategory.ItemCreate => "Nothing existing is replaced. Ctrl+Z in the tool takes it back.",
        ControllerPermissionCategory.ExternalSend => "Asked every time: the request shows the text and the provider.",
        ControllerPermissionCategory.ContentDisclosure when !CanChoose => "Not available yet: it needs a real-provider evaluation first.",
        ControllerPermissionCategory.ContentDisclosure => "The content goes to AI Menu and its AI provider.",
        ControllerPermissionCategory.Destructive => "Never from the Controller. Delete in the tool itself.",
        _ => string.Empty,
    };

    public bool HasDescription => Description.Length > 0;

    public ControllerPermissionPolicy Policy
    {
        get => _permissions.PolicyFor(Category);
        set
        {
            if (_permissions.Set(Category, value)) OnPropertyChanged();
        }
    }

    public string AutomationName => "AI Menu permission: " + Title;

    public void Refresh() => OnPropertyChanged(nameof(Policy));
}
