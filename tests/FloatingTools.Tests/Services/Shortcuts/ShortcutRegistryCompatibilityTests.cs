using System.Windows.Input;
using FloatingTools.App.Services.Shortcuts;
using FloatingTools.App.ViewModels;

namespace FloatingTools.Tests.Services.Shortcuts;

/// <summary>Saved shortcuts across a reload, the unassigned "open" actions, and the reserved tool-order keys.</summary>
public sealed class ShortcutRegistryCompatibilityTests
{
    private static readonly ShortcutGesture AltPageDown = new(Key.PageDown, ModifierKeys.Alt);
    private static readonly ShortcutGesture AltPageUp = new(Key.PageUp, ModifierKeys.Alt);
    private static readonly ShortcutGesture AltK = new(Key.K, ModifierKeys.Alt);

    [Fact]
    public void SwappedKeys_SurviveAReload()
    {
        var registry = new ShortcutRegistry();
        Assert.True(registry.TrySet(ShortcutIds.NextTool, null).Succeeded);
        Assert.True(registry.TrySet(ShortcutIds.PreviousTool, AltPageDown).Succeeded);
        Assert.True(registry.TrySet(ShortcutIds.NextTool, AltPageUp).Succeeded);

        var reloaded = new ShortcutRegistry(registry.ToSettings());

        Assert.Equal("Alt+PageUp", reloaded.DisplayText(ShortcutIds.NextTool));
        Assert.Equal("Alt+PageDown", reloaded.DisplayText(ShortcutIds.PreviousTool));
        Assert.Equal(ShortcutIds.NextTool, reloaded.ResolveApplication(AltPageUp));
        Assert.Equal(registry.ToSettings(), reloaded.ToSettings());
    }

    /// <summary>As when a later version gives another shortcut the keys the user already chose.</summary>
    [Fact]
    public void ASavedKeyThatIsAnotherShortcutsDefault_IsKept_AndThatDefaultWaitsUntilItIsFree()
    {
        var registry = new ShortcutRegistry(new Dictionary<string, string> { [ShortcutIds.NextTool] = "Alt+Q" });

        Assert.Equal("Alt+Q", registry.DisplayText(ShortcutIds.NextTool));
        Assert.Equal(string.Empty, registry.DisplayText(ShortcutIds.ReturnToPreviousTool));
        Assert.False(registry.IsDisabled(ShortcutIds.ReturnToPreviousTool));
        Assert.Equal(ShortcutIds.NextTool, registry.ResolveApplication(new(Key.Q, ModifierKeys.Alt)));
        // The waiting default is not written as a change of the user's.
        Assert.Equal([ShortcutIds.NextTool], registry.ToSettings()!.Keys);

        Assert.True(registry.Reset(ShortcutIds.NextTool).Succeeded);

        Assert.Equal("Alt+Q", registry.DisplayText(ShortcutIds.ReturnToPreviousTool));
    }

    [Fact]
    public void AGlobalDefault_AlsoYieldsToASavedChoice()
    {
        var registry = new ShortcutRegistry(new Dictionary<string, string> { [ShortcutIds.OpenController] = "Ctrl+Alt+H" });

        Assert.Empty(registry.GesturesFor(ShortcutIds.ToggleVisibility));
        Assert.Equal("Ctrl+Alt+H", registry.DisplayText(ShortcutIds.OpenController));
    }

    [Fact]
    public void TurningOffAShortcutWhoseDefaultIsHeld_IsRemembered()
    {
        var registry = new ShortcutRegistry(new Dictionary<string, string> { [ShortcutIds.NextTool] = "Alt+Q" });

        Assert.Equal(ShortcutChangeStatus.Changed, registry.TrySet(ShortcutIds.ReturnToPreviousTool, null).Status);
        registry.Reset(ShortcutIds.NextTool);

        Assert.True(registry.IsDisabled(ShortcutIds.ReturnToPreviousTool));
    }

    [Fact]
    public void DuplicateSavedKeys_GoToTheSameShortcutWhateverTheirOrderInTheFile()
    {
        KeyValuePair<string, string>[] saved =
        [
            new(ShortcutIds.PreviousTool, "Alt+K"),
            new(ShortcutIds.NextTool, "Alt+K")
        ];

        foreach (var order in new[] { saved, saved.Reverse().ToArray() })
        {
            var registry = new ShortcutRegistry(new Dictionary<string, string>(order));
            Assert.Equal(ShortcutIds.NextTool, registry.ResolveApplication(AltK));
            Assert.Equal("Alt+PageUp", registry.DisplayText(ShortcutIds.PreviousTool));
        }
    }

    [Theory]
    [InlineData(Key.Up)]
    [InlineData(Key.Down)]
    public void ToolOrderKeys_AreRefused_ByTheRecorderAndAtLoad(Key key)
    {
        var gesture = new ShortcutGesture(key, ModifierKeys.Alt);
        var registry = new ShortcutRegistry(new Dictionary<string, string> { [ShortcutIds.NextTool] = gesture.ToString()! });
        Assert.Equal("Alt+PageDown", registry.DisplayText(ShortcutIds.NextTool));

        var refused = registry.TrySet(ShortcutIds.NextTool, gesture);

        Assert.Equal(ShortcutChangeStatus.Conflict, refused.Status);
        Assert.Equal(ShortcutIds.MoveTool, refused.ConflictingId);
        Assert.Null(registry.ResolveApplication(gesture));
    }

    [Theory]
    [InlineData(ShortcutIds.OpenController)]
    [InlineData(ShortcutIds.OpenCurrentTool)]
    public void OpenActions_AreOptionalGlobalShortcuts(string id)
    {
        var definition = ShortcutCatalog.Find(id)!;
        var registry = new ShortcutRegistry();
        Assert.Equal((ShortcutScope.Global, true), (definition.Scope, definition.IsCustomizable));
        Assert.Empty(registry.GesturesFor(id));
        Assert.False(registry.IsDisabled(id));
        Assert.Null(registry.ToSettings());

        Assert.Equal(ShortcutChangeStatus.Invalid, registry.TrySet(id, AltK).Status); // one modifier
        var keys = new ShortcutGesture(Key.K, ModifierKeys.Control | ModifierKeys.Alt);
        Assert.True(registry.TrySet(id, keys).Succeeded);
        var reloaded = new ShortcutRegistry(registry.ToSettings());
        Assert.Equal(keys.ToString(), reloaded.DisplayText(id));

        // Default is "no keys": restoring it, or turning it off, leaves nothing saved.
        Assert.True(reloaded.TrySet(id, null).Succeeded);
        Assert.Null(reloaded.ToSettings());
    }

    [Fact]
    public void Settings_SayNotSetOrOff_InBothLanguages()
    {
        var registry = new ShortcutRegistry();
        var settings = new ShortcutSettingsViewModel(registry);
        ShortcutSettingItem Item(string id) => settings.Items.Single(item => item.Id == id);

        Assert.Equal("Not set", Item(ShortcutIds.OpenController).KeysLabel);
        Assert.Equal("Alt+Q", Item(ShortcutIds.ReturnToPreviousTool).KeysLabel);
        registry.TrySet(ShortcutIds.ReturnToPreviousTool, null);
        Assert.Equal("Off", Item(ShortcutIds.ReturnToPreviousTool).KeysLabel);

        settings.UseText(SettingsStrings.Hebrew);

        Assert.Equal("לא הוגדר", Item(ShortcutIds.OpenController).KeysLabel);
        Assert.Equal("כבוי", Item(ShortcutIds.ReturnToPreviousTool).KeysLabel);
        Assert.Equal(System.Windows.FlowDirection.RightToLeft, Item(ShortcutIds.OpenController).KeysFlowDirection);
        Assert.Equal(System.Windows.FlowDirection.LeftToRight, Item(ShortcutIds.CaptureText).KeysFlowDirection);
        Assert.EndsWith("לא הוגדר", Item(ShortcutIds.OpenCurrentTool).AutomationName);
    }
}
