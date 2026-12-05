using System.Windows.Input;
using System.Xml.Linq;
using FloatingTools.App.Models;
using FloatingTools.App.Services.Navigation;
using FloatingTools.App.Services.Shortcuts;

namespace FloatingTools.Tests.Views;

public sealed class ToolbarWindowKeyboardShortcutContractTests
{
    private static readonly XNamespace Presentation =
        "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    /// <summary>
    /// Ctrl+1…5 (one per tool) come from the shortcut registry (one route for the toolbar and the panel,
    /// customizable, following the configured tool order), so no window keeps its own copy.
    /// </summary>
    [Fact]
    public void ToolSwitchShortcuts_AreCtrl1To4FromTheRegistry_NotWindowKeyBindings()
    {
        Assert.Empty(LoadView().Descendants(Presentation + "KeyBinding"));
        AssertCtrlDigitsSelectTheDefaultOrder();
    }

    [Fact]
    public void ToolbarWindow_HasNoCtrlFBindingAndNoCommandBindings()
    {
        var document = LoadView();
        var keyBindings = document.Descendants(Presentation + "KeyBinding").ToArray();

        Assert.DoesNotContain(keyBindings, binding => (string?)binding.Attribute("Key") == "F");
        Assert.Empty(document.Descendants(Presentation + "CommandBinding"));
    }

    internal static void AssertCtrlDigitsSelectTheDefaultOrder()
    {
        var registry = new ShortcutRegistry();
        var expected = new[] { ToolId.Controller, ToolId.Translation, ToolId.Notes, ToolId.QuickChat, ToolId.Calendar };
        Assert.Equal(expected, ToolOrder.Default);
        for (var position = 1; position <= expected.Length; position++)
        {
            var key = (Key)((int)Key.D0 + position);
            Assert.Equal(ShortcutIds.ToolAt(position), registry.ResolveApplication(new ShortcutGesture(key, ModifierKeys.Control)));
        }

        // One position per tool: Ctrl+6 is not a tool shortcut.
        Assert.Null(registry.ResolveApplication(new ShortcutGesture(Key.D6, ModifierKeys.Control)));
    }

    private static XDocument LoadView() =>
        XDocument.Load(FindSourcePath("Views", "ToolbarWindow.xaml"));

    private static string FindSourcePath(params string[] parts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "FloatingTools.sln")))
            {
                return Path.Combine(
                    [directory.FullName, "src", "FloatingTools.App", .. parts]);
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException("Could not locate the FloatingTools solution.");
    }
}
