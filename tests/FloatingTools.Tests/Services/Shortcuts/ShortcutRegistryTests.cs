using System.Windows.Input;
using FloatingTools.App.Models;
using FloatingTools.App.Services.Shortcuts;
using FloatingTools.App.ViewModels;

namespace FloatingTools.Tests.Services.Shortcuts;

public sealed class ShortcutRegistryTests
{
    [Theory]
    [InlineData(Key.PageDown, ModifierKeys.Alt, "Alt+PageDown")]
    [InlineData(Key.H, ModifierKeys.Control | ModifierKeys.Alt, "Ctrl+Alt+H")]
    [InlineData(Key.Z, ModifierKeys.Control | ModifierKeys.Shift, "Ctrl+Shift+Z")]
    [InlineData(Key.D1, ModifierKeys.Control, "Ctrl+1")]
    [InlineData(Key.F1, ModifierKeys.None, "F1")]
    [InlineData(Key.OemPlus, ModifierKeys.Control, "Ctrl+Plus")]
    public void Gesture_FormatsAndParsesBack(Key key, ModifierKeys modifiers, string text)
    {
        var gesture = new ShortcutGesture(key, modifiers);

        Assert.Equal(text, gesture.ToString());
        Assert.True(ShortcutGesture.TryParse(text, out var parsed));
        Assert.Equal(gesture, parsed);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Ctrl+")]
    [InlineData("Banana+Q")]
    [InlineData("Ctrl+Ctrl")]
    public void Gesture_InvalidText_DoesNotParse(string text)
    {
        Assert.False(ShortcutGesture.TryParse(text, out _));
    }

    [Fact]
    public void Catalog_EveryEntryIsBilingualAndUnique()
    {
        var all = ShortcutCatalog.All;
        Assert.Equal(all.Count, all.Select(definition => definition.Id).Distinct().Count());
        Assert.All(all, definition =>
        {
            Assert.False(string.IsNullOrWhiteSpace(definition.NameEn), definition.Id);
            Assert.False(string.IsNullOrWhiteSpace(definition.NameHe), definition.Id);
            Assert.Contains(definition.NameHe, character => character is >= 'א' and <= 'ת');
        });
    }

    [Fact]
    public void Catalog_CustomizableDefaults_CollideWithNothing()
    {
        var registry = new ShortcutRegistry();
        foreach (var definition in ShortcutCatalog.All.Where(definition => definition.IsCustomizable))
        {
            foreach (var gesture in definition.Defaults)
            {
                Assert.Null(registry.FindConflict(definition.Id, gesture));
                Assert.Null(ShortcutRegistry.Validate(definition, gesture));
            }
        }
    }

    [Fact]
    public void Catalog_KeepsEstablishedShortcuts()
    {
        var registry = new ShortcutRegistry();

        Assert.Equal("Ctrl+Alt+H", registry.DisplayText(ShortcutIds.ToggleVisibility));
        Assert.Equal("Ctrl+Alt+T", registry.DisplayText(ShortcutIds.CaptureAndTranslate));
        Assert.Equal("Ctrl+Alt+C", registry.DisplayText(ShortcutIds.CaptureText));
        Assert.Equal("Ctrl+1", registry.DisplayText(ShortcutIds.ToolAtPrefix + "1"));
        Assert.Equal("Alt+PageDown", registry.DisplayText(ShortcutIds.NextTool));
        Assert.Equal("Alt+PageUp", registry.DisplayText(ShortcutIds.PreviousTool));
        Assert.Equal("Alt+Q", registry.DisplayText(ShortcutIds.ReturnToPreviousTool));
        Assert.Equal("F1", registry.DisplayText(ShortcutIds.ShortcutGuide));
        Assert.Contains(new ShortcutGesture(Key.Z, ModifierKeys.Control), registry.GesturesFor(ShortcutIds.Undo));
        Assert.Contains(new ShortcutGesture(Key.Y, ModifierKeys.Control), registry.GesturesFor(ShortcutIds.Redo));
        Assert.Contains(new ShortcutGesture(Key.Z, ModifierKeys.Control | ModifierKeys.Shift), registry.GesturesFor(ShortcutIds.Redo));
    }

    [Fact]
    public void TrySet_Conflict_IsRefusedAndNamesTheOtherShortcut()
    {
        var registry = new ShortcutRegistry();

        var result = registry.TrySet(ShortcutIds.NextTool, new ShortcutGesture(Key.Z, ModifierKeys.Control));

        Assert.Equal(ShortcutChangeStatus.Conflict, result.Status);
        Assert.Equal(ShortcutIds.Undo, result.ConflictingId);
        Assert.Equal("Alt+PageDown", registry.DisplayText(ShortcutIds.NextTool));
    }

    [Fact]
    public void TrySet_ConflictWithAnotherCustomizableShortcut_IsRefused()
    {
        var registry = new ShortcutRegistry();

        var result = registry.TrySet(ShortcutIds.NextTool, new ShortcutGesture(Key.Q, ModifierKeys.Alt));

        Assert.Equal(ShortcutChangeStatus.Conflict, result.Status);
        Assert.Equal(ShortcutIds.ReturnToPreviousTool, result.ConflictingId);
    }

    [Theory]
    [InlineData(Key.N, ModifierKeys.None)]          // typing
    [InlineData(Key.N, ModifierKeys.Shift)]         // typing
    [InlineData(Key.F4, ModifierKeys.Alt)]          // Windows
    [InlineData(Key.Tab, ModifierKeys.Alt)]         // Windows
    [InlineData(Key.E, ModifierKeys.Control | ModifierKeys.Alt)] // AltGr types characters
    [InlineData(Key.LeftCtrl, ModifierKeys.Control)]
    public void TrySet_ApplicationShortcut_RefusesKeysThatTypeOrBelongToWindows(Key key, ModifierKeys modifiers)
    {
        var registry = new ShortcutRegistry();

        var result = registry.TrySet(ShortcutIds.NextTool, new ShortcutGesture(key, modifiers));

        Assert.Equal(ShortcutChangeStatus.Invalid, result.Status);
        Assert.False(registry.IsCustomized(ShortcutIds.NextTool));
    }

    [Theory]
    [InlineData(Key.T, ModifierKeys.Control)]
    [InlineData(Key.T, ModifierKeys.Alt)]
    public void TrySet_GlobalShortcut_NeedsTwoModifiers(Key key, ModifierKeys modifiers)
    {
        var registry = new ShortcutRegistry();

        Assert.Equal(ShortcutChangeStatus.Invalid,
            registry.TrySet(ShortcutIds.ToggleVisibility, new ShortcutGesture(key, modifiers)).Status);
        Assert.Equal(ShortcutChangeStatus.Changed,
            registry.TrySet(ShortcutIds.ToggleVisibility, new ShortcutGesture(Key.J, ModifierKeys.Control | ModifierKeys.Shift)).Status);
    }

    [Fact]
    public void TrySet_FixedShortcut_IsNotCustomizable()
    {
        var registry = new ShortcutRegistry();

        var result = registry.TrySet(ShortcutIds.Undo, new ShortcutGesture(Key.U, ModifierKeys.Control));

        Assert.Equal(ShortcutChangeStatus.NotCustomizable, result.Status);
    }

    [Fact]
    public void Changes_PersistAndReload()
    {
        var registry = new ShortcutRegistry();
        var changed = new List<string>();
        registry.Changed += (_, id) => changed.Add(id);

        registry.TrySet(ShortcutIds.NextTool, new ShortcutGesture(Key.Right, ModifierKeys.Alt | ModifierKeys.Shift));
        registry.TrySet(ShortcutIds.ShortcutGuide, null);
        var saved = registry.ToSettings();

        Assert.Equal([ShortcutIds.NextTool, ShortcutIds.ShortcutGuide], changed);
        Assert.Equal("Alt+Shift+Right", saved![ShortcutIds.NextTool]);
        Assert.Equal(string.Empty, saved[ShortcutIds.ShortcutGuide]);

        var reloaded = new ShortcutRegistry(saved);
        Assert.Equal("Alt+Shift+Right", reloaded.DisplayText(ShortcutIds.NextTool));
        Assert.True(reloaded.IsDisabled(ShortcutIds.ShortcutGuide));
        Assert.Equal(string.Empty, reloaded.DisplayText(ShortcutIds.ShortcutGuide));
    }

    [Fact]
    public void Load_IgnoresInvalidConflictingAndUnknownEntries()
    {
        var registry = new ShortcutRegistry(new Dictionary<string, string>
        {
            [ShortcutIds.NextTool] = "Ctrl+Z",          // conflicts with Undo
            [ShortcutIds.PreviousTool] = "Not a key",   // unreadable
            [ShortcutIds.Undo] = "Ctrl+U",              // not customizable
            ["app.controller"] = "Alt+K"                // unknown
        });

        Assert.Equal("Alt+PageDown", registry.DisplayText(ShortcutIds.NextTool));
        Assert.Equal("Alt+PageUp", registry.DisplayText(ShortcutIds.PreviousTool));
        Assert.Null(registry.ToSettings());
    }

    [Fact]
    public void Reset_RestoresDefault_UnlessItWasTakenSince()
    {
        var registry = new ShortcutRegistry();
        registry.TrySet(ShortcutIds.NextTool, new ShortcutGesture(Key.Right, ModifierKeys.Alt | ModifierKeys.Shift));
        registry.TrySet(ShortcutIds.PreviousTool, new ShortcutGesture(Key.PageDown, ModifierKeys.Alt));

        var refused = registry.Reset(ShortcutIds.NextTool);

        Assert.Equal(ShortcutChangeStatus.Conflict, refused.Status);
        Assert.Equal(ShortcutIds.PreviousTool, refused.ConflictingId);

        registry.Reset(ShortcutIds.PreviousTool);
        Assert.Equal(ShortcutChangeStatus.Changed, registry.Reset(ShortcutIds.NextTool).Status);
        Assert.Equal("Alt+PageDown", registry.DisplayText(ShortcutIds.NextTool));
    }

    [Fact]
    public void ResetAll_ClearsEveryChange()
    {
        var registry = new ShortcutRegistry();
        registry.TrySet(ShortcutIds.NextTool, new ShortcutGesture(Key.Right, ModifierKeys.Alt | ModifierKeys.Shift));
        string? raised = null;
        registry.Changed += (_, id) => raised = id;

        registry.ResetAll();

        Assert.Equal(string.Empty, raised);
        Assert.Null(registry.ToSettings());
    }

    [Fact]
    public void ResolveApplication_ReturnsOnlyCustomizableApplicationShortcuts()
    {
        var registry = new ShortcutRegistry();

        Assert.Equal(ShortcutIds.NextTool, registry.ResolveApplication(new ShortcutGesture(Key.PageDown, ModifierKeys.Alt)));
        Assert.Equal(ShortcutIds.ToolAtPrefix + "2", registry.ResolveApplication(new ShortcutGesture(Key.D2, ModifierKeys.Control)));
        Assert.Null(registry.ResolveApplication(new ShortcutGesture(Key.Z, ModifierKeys.Control)));
        Assert.Null(registry.ResolveApplication(new ShortcutGesture(Key.H, ModifierKeys.Control | ModifierKeys.Alt)));
        Assert.Null(registry.ResolveApplication(new ShortcutGesture(Key.Q, ModifierKeys.None)));
    }

    [Fact]
    public void Router_RunsNavigationShortcuts()
    {
        var toolbar = new FloatingToolbarViewModel(ToolId.Translation);
        toolbar.SelectToolCommand.Execute(ToolId.Translation);
        var guideShown = 0;
        var router = new ApplicationShortcutRouter(new ShortcutRegistry(), toolbar) { ShowGuide = () => guideShown++ };

        Assert.True(router.Execute(ShortcutIds.NextTool));
        Assert.Equal(ToolId.Notes, toolbar.ActiveTool);
        Assert.True(router.Execute(ShortcutIds.ReturnToPreviousTool));
        Assert.Equal(ToolId.Translation, toolbar.ActiveTool);
        Assert.True(router.Execute(ShortcutIds.ToolAtPrefix + "5"));
        Assert.Equal(ToolId.Calendar, toolbar.ActiveTool);
        Assert.True(router.Execute(ShortcutIds.PreviousTool));
        Assert.Equal(ToolId.QuickChat, toolbar.ActiveTool);
        Assert.True(router.Execute(ShortcutIds.ToolAtPrefix + "1"));
        Assert.Equal(ToolId.Controller, toolbar.ActiveTool);
        Assert.True(router.Execute(ShortcutIds.ShortcutGuide));
        Assert.Equal(1, guideShown);
        Assert.False(router.Execute(ShortcutIds.Undo));
    }
}
