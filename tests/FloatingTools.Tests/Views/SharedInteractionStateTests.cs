using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Reflection;
using System.Xml.Linq;
using FloatingTools.App.SharedUi.Controls;
using FloatingTools.App.Views;

namespace FloatingTools.Tests.Views;

[Collection(WpfResourceCollection.Name)]
public sealed class SharedInteractionStateTests
{
    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void NavigationActive_TransfersAccentWithoutPersistentFill(string theme)
        => WpfTestApplication.RunInTheme(theme, () =>
        {
            var style = (Style)Application.Current.FindResource("FloatingToolsSharedNavigationButtonStyle");
            var first = new Button { Style = style, Content = "Saved words" };
            var second = new Button { Style = style, Content = "Settings" };
            first.ApplyTemplate();
            second.ApplyTemplate();
            var accent = ((SolidColorBrush)Application.Current.FindResource("FloatingToolsBrushAccent")).Color;
            var selected = ((SolidColorBrush)Application.Current.FindResource("FloatingToolsBrushSurfaceSelected")).Color;

            InteractionState.SetIsNavigationActive(first, true);
            Assert.Equal(accent, ((SolidColorBrush)first.Foreground).Color);
            Assert.NotEqual(selected, ((SolidColorBrush)((Border)first.Template.FindName("ButtonSurface", first)).Background).Color);
            InteractionState.SetIsNavigationActive(first, false);
            InteractionState.SetIsNavigationActive(second, true);
            Assert.NotEqual(accent, ((SolidColorBrush)first.Foreground).Color);
            Assert.Equal(accent, ((SolidColorBrush)second.Foreground).Color);
            InteractionState.SetIsNavigationActive(second, false);
            Assert.NotEqual(accent, ((SolidColorBrush)second.Foreground).Color);
        });

    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void SettingsSelection_HoverDoesNotReplaceFill_AndFocusKeepsBorderCue(string theme)
        => WpfTestApplication.RunInTheme(theme, () =>
        {
            var style = (Style)Application.Current.FindResource("SettingsComboBoxStyle");
            var combo = new ComboBox { Style = style, ItemsSource = new[] { "One", "Two" }, SelectedIndex = 0 };
            var window = new Window { Content = combo, Width = 200, Height = 80, Left = -5000,
                Top = -5000, ShowInTaskbar = false, WindowStyle = WindowStyle.None };
            try
            {
                window.Show();
                combo.ApplyTemplate();
                var toggle = (System.Windows.Controls.Primitives.ToggleButton)combo.Template.FindName("DropDownToggle", combo);
                toggle.ApplyTemplate();
                var border = (Border)toggle.Template.FindName("ComboBorder", toggle);
                var fill = ((SolidColorBrush)border.Background).Color;
                Assert.True(combo.Focus());
                Assert.Equal(fill, ((SolidColorBrush)border.Background).Color);
                Assert.Equal(((SolidColorBrush)Application.Current.FindResource("FloatingToolsBrushBorderFocus")).Color,
                    ((SolidColorBrush)border.BorderBrush).Color);
                var selectionStyle = FindStyle(Load("SettingsComboBoxes.xaml"), "SettingsComboBoxStyle");
                var toggleTemplate = selectionStyle.Descendants().Single(e =>
                    e.Name.LocalName == "ToggleButton.Template");
                Assert.DoesNotContain(toggleTemplate.Descendants(), e =>
                    e.Name.LocalName == "Trigger" && (string?)e.Attribute("Property") == "IsMouseOver");
                Assert.Contains(FindStyle(Load("SettingsComboBoxes.xaml"), "SettingsComboBoxItemStyle").Descendants(),
                    e => e.Name.LocalName == "Trigger" && (string?)e.Attribute("Property") == "IsMouseOver");
            }
            finally { window.Close(); }
        });

    [Fact]
    public void NotesMenuOwner_SelectsOnlyTheDotsButtonAndTransfersOnAnotherOpen()
        => WpfTestApplication.Run(() =>
        {
            var view = new NotesToolView();
            var firstRow = new Border { Child = new Button() };
            var secondRow = new Border { Child = new Button() };
            var firstButton = (Button)firstRow.Child;
            var secondButton = (Button)secondRow.Child;
            var firstMenu = new ContextMenu { PlacementTarget = firstRow.Child };
            var secondMenu = new ContextMenu { PlacementTarget = secondRow.Child };
            var opened = typeof(NotesToolView).GetMethod("NoteActionsMenu_OnOpened", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var closed = typeof(NotesToolView).GetMethod("NoteActionsMenu_OnClosed", BindingFlags.Instance | BindingFlags.NonPublic)!;
            opened.Invoke(view, new object[] { firstMenu, new RoutedEventArgs() });
            Assert.True(InteractionState.GetIsSelected(firstButton));
            Assert.False(InteractionState.GetIsSelected(firstRow));
            opened.Invoke(view, new object[] { secondMenu, new RoutedEventArgs() });
            Assert.False(InteractionState.GetIsSelected(firstButton));
            Assert.True(InteractionState.GetIsSelected(secondButton));
            Assert.False(InteractionState.GetIsSelected(secondRow));
            closed.Invoke(view, new object[] { firstMenu, new RoutedEventArgs() });
            Assert.True(InteractionState.GetIsSelected(secondButton));
            closed.Invoke(view, new object[] { secondMenu, new RoutedEventArgs() });
            Assert.False(InteractionState.GetIsSelected(secondButton));
        });

    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void OutsidePanelClick_ReleasesTextInputFocusAndRestoresItsBorder(string theme)
        => WpfTestApplication.RunInTheme(theme, () =>
        {
            var input = new TextBox { Style = (Style)Application.Current.FindResource("FloatingToolsInputBaseStyle") };
            var otherSurface = new Border { Height = 30, Background = Brushes.Transparent };
            var layout = new StackPanel();
            layout.Children.Add(input);
            layout.Children.Add(otherSurface);
            var window = new Window { Content = layout, Width = 220, Height = 100, Left = -5000,
                Top = -5000, ShowInTaskbar = false, WindowStyle = WindowStyle.None };
            try
            {
                window.Show();
                input.ApplyTemplate();
                var surface = (Border)input.Template.FindName("InputSurface", input);
                Assert.True(input.Focus());
                Assert.Equal(((SolidColorBrush)Application.Current.FindResource("FloatingToolsBrushBorderFocus")).Color,
                    ((SolidColorBrush)surface.BorderBrush).Color);
                PanelWindow.ReleaseInputFocusOnOutsideClick(window, surface);
                Assert.Same(input, System.Windows.Input.Keyboard.FocusedElement);
                PanelWindow.ReleaseInputFocusOnOutsideClick(window, otherSurface);
                Assert.NotSame(input, System.Windows.Input.Keyboard.FocusedElement);
                Assert.Equal(((SolidColorBrush)Application.Current.FindResource("FloatingToolsBrushBorderInput")).Color,
                    ((SolidColorBrush)surface.BorderBrush).Color);
            }
            finally { window.Close(); }
        });
    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void SharedButton_SelectedStateUpdatesItsRenderedSurface(string theme)
        => WpfTestApplication.RunInTheme(theme, () =>
        {
            Assert.False(InteractionState.GetIsSelected(new Button()));
            foreach (var styleName in new[]
            {
                "FloatingToolsSharedChromeButtonStyle", "FloatingToolsSharedToolTileButtonStyle",
                "FloatingToolsSharedIconButtonStyle", "FloatingToolsSharedActionButtonStyle"
            })
            {
                var button = new Button { Style = (Style)Application.Current.FindResource(styleName) };
                button.ApplyTemplate();
                var surface = (Border)button.Template.FindName("ButtonSurface", button);
                var selected = ((SolidColorBrush)Application.Current.FindResource(
                    "FloatingToolsBrushSurfaceSelected")).Color;
                InteractionState.SetIsSelected(button, true);
                Assert.Equal(selected, ((SolidColorBrush)surface.Background).Color);
                InteractionState.SetIsSelected(button, false);
                Assert.NotEqual(selected, ((SolidColorBrush)surface.Background).Color);
            }
        });

    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void InputFocus_ChangesOnlyTheBorderAndButtonFocusKeepsItsFill(string theme)
        => WpfTestApplication.RunInTheme(theme, () =>
        {
            var input = new TextBox
            {
                Style = (Style)Application.Current.FindResource(
                    "FloatingToolsSharedBorderedTextBoxStyle")
            };
            var button = new Button
            {
                Content = "Action",
                Style = (Style)Application.Current.FindResource(
                    "FloatingToolsSharedActionButtonStyle")
            };
            var stack = new StackPanel();
            stack.Children.Add(input);
            stack.Children.Add(button);
            var window = new Window
            {
                Content = stack, Width = 220, Height = 100, Left = -5000,
                Top = -5000, ShowInTaskbar = false, WindowStyle = WindowStyle.None
            };
            try
            {
                window.Show();
                input.ApplyTemplate();
                button.ApplyTemplate();
                var inputSurface = (Border)input.Template.FindName("InputSurface", input);
                var buttonSurface = (Border)button.Template.FindName("ButtonSurface", button);
                var inputFill = ((SolidColorBrush)inputSurface.Background).Color;
                var buttonFill = ((SolidColorBrush)buttonSurface.Background).Color;
                Assert.True(input.Focus());
                Assert.Equal(inputFill, ((SolidColorBrush)inputSurface.Background).Color);
                Assert.Equal(((SolidColorBrush)Application.Current.FindResource(
                    "FloatingToolsBrushBorderFocus")).Color,
                    ((SolidColorBrush)inputSurface.BorderBrush).Color);
                Assert.True(button.Focus());
                Assert.Equal(buttonFill, ((SolidColorBrush)buttonSurface.Background).Color);
                Assert.NotNull(button.FocusVisualStyle);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void ButtonTemplates_KeepSelectedOnHoverAndUsePressedForActivePress()
    {
        var document = Load("Buttons.xaml");
        var p = document.Root!.Name.Namespace;
        foreach (var name in new[]
        {
            "FloatingToolsSharedChromeButtonStyle", "FloatingToolsSharedToolTileButtonStyle",
            "FloatingToolsSharedIconButtonStyle", "FloatingToolsSharedActionButtonStyle"
        })
        {
            var style = FindStyle(document, name);
            var triggers = style.Descendants(p + "ControlTemplate.Triggers")
                .Elements(p + "Trigger").ToArray();
            var properties = triggers.Select(trigger => (string?)trigger.Attribute("Property")).ToArray();
            Assert.True(Array.IndexOf(properties, "IsMouseOver") <
                        Array.IndexOf(properties, "controls:InteractionState.IsSelected"));
            Assert.True(Array.IndexOf(properties, "controls:InteractionState.IsSelected") <
                        Array.IndexOf(properties, "IsPressed"));
            Assert.DoesNotContain(properties, property => property == "IsKeyboardFocused");
            Assert.Equal("{DynamicResource FloatingToolsBrushSurfaceHover}",
                (string?)triggers[Array.IndexOf(properties, "IsMouseOver")]
                    .Element(p + "Setter")?.Attribute("Value"));
            Assert.Equal("{DynamicResource FloatingToolsBrushSurfaceSelected}",
                (string?)triggers[Array.IndexOf(properties, "controls:InteractionState.IsSelected")]
                    .Element(p + "Setter")?.Attribute("Value"));
            Assert.Equal("{DynamicResource FloatingToolsBrushSurfacePressed}",
                (string?)triggers[Array.IndexOf(properties, "IsPressed")]
                    .Element(p + "Setter")?.Attribute("Value"));
        }
        var source = document.ToString();
        Assert.DoesNotContain("FloatingToolsBrushOverlayHover", source);
        Assert.DoesNotContain("FloatingToolsBrushOverlayPressed", source);
        Assert.DoesNotContain("FloatingToolsBrushSurfaceFocus", source);
        Assert.Contains("FloatingToolsBrushBorderFocus", source);
        Assert.Contains("FloatingToolsStrokeFocus", source); // FT-05: the 2 px ring
        Assert.Contains("FloatingToolsRadiusControl", source);
        Assert.Contains("FloatingToolsOpacityDisabled", source);
    }

    [Fact]
    public void Inputs_KeepFillStableAndUseFocusBorder()
    {
        foreach (var file in new[] { "Inputs.xaml", "TextBoxes.xaml" })
        {
            var document = Load(file);
            var p = document.Root!.Name.Namespace;
            foreach (var trigger in document.Descendants(p + "Trigger")
                .Where(element => (string?)element.Attribute("Property") == "IsKeyboardFocusWithin"))
            {
                Assert.Contains(trigger.Elements(p + "Setter"), setter =>
                    (string?)setter.Attribute("Property") == "BorderBrush" &&
                    (string?)setter.Attribute("Value") ==
                    "{DynamicResource FloatingToolsBrushBorderFocus}");
                Assert.DoesNotContain(trigger.Elements(p + "Setter"), setter =>
                    (string?)setter.Attribute("Property") == "Background");
            }
            Assert.Contains("FloatingToolsOpacityDisabled", document.ToString());
        }
        var inputs = Load("Inputs.xaml");
        Assert.Contains("FloatingToolsComposerSurfaceStyle", inputs.ToString());
        Assert.Contains("FloatingToolsRadiusOuter", inputs.ToString());
    }

    [Fact]
    public void Menus_KeepHighlightedFillWhileFocusUsesBorder()
    {
        var document = Load("ContextMenus.xaml");
        var p = document.Root!.Name.Namespace;
        var style = FindStyle(document, "FloatingToolsSharedMenuItemStyle");
        var triggers = style.Descendants(p + "ControlTemplate.Triggers")
            .Elements(p + "Trigger").ToArray();
        var focus = Assert.Single(triggers,
            trigger => (string?)trigger.Attribute("Property") == "IsKeyboardFocused");
        Assert.Equal("BorderBrush", (string?)focus.Element(p + "Setter")?.Attribute("Property"));
        Assert.Contains("FloatingToolsBrushSurfaceHover", style.ToString());
        Assert.Contains("FloatingToolsBrushSurfacePressed", style.ToString());
        Assert.Contains("FloatingToolsBrushSurfaceSelected", style.ToString());
        Assert.Contains("FloatingToolsOpacityDisabled", style.ToString());
    }

    private static XElement FindStyle(XDocument document, string name)
    {
        var p = document.Root!.Name.Namespace;
        var x = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        return document.Descendants(p + "Style").Single(style =>
            (string?)style.Attribute(x + "Key") == name);
    }

    private static XDocument Load(string file)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
             directory is not null; directory = directory.Parent)
        {
            var path = Path.Combine(directory.FullName, "src", "FloatingTools.App",
                "SharedUi", "Styles", file);
            if (File.Exists(path)) return XDocument.Load(path);
        }
        throw new FileNotFoundException(file);
    }
}
