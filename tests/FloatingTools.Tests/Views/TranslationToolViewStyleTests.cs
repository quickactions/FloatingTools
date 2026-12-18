using System.Xml.Linq;

namespace FloatingTools.Tests.Views;

public sealed class TranslationToolViewStyleTests
{
    [Fact]
    public void Feed_DeleteActionIsTheSharedXAndTargetsItsOwnEntry()
    {
        XNamespace p = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var button = XDocument.Load(FindTranslationToolViewPath()).Descendants(p + "Button")
            .Single(element => ((string?)element.Attribute("Command"))?.Contains("DeleteEntryCommand") == true);
        Assert.Equal("{Binding}", (string?)button.Attribute("CommandParameter"));
        Assert.Equal("{StaticResource FloatingToolsSharedRevealRemoveItemButtonStyle}", (string?)button.Attribute("Style"));
        Assert.Empty(button.Descendants(p + "TextBlock"));
        Assert.Equal("Delete this translation (Ctrl+Z restores it)", (string?)button.Attribute("ToolTip"));
        Assert.Equal("Delete this translation", (string?)button.Attribute("AutomationProperties.Name"));
        Assert.Empty(button.Descendants(p + "Path")); // the X is drawn by the shared style
    }

    [Fact]
    public void TranslationMenuItemStyle_UsesSharedButtonFoundationAcrossTheButton()
    {
        var document = XDocument.Load(FindTranslationToolViewPath());
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";

        var style = document.Descendants(presentation + "Style")
            .Single(element =>
                (string?)element.Attribute(x + "Key") == "MenuItemButtonStyle");
        Assert.Equal(
            "{StaticResource FloatingToolsSharedNavigationButtonStyle}",
            (string?)style.Attribute("BasedOn"));
        Assert.Equal(
            6, // … and "Select translations"
            document.Descendants(presentation + "Button").Count(element =>
                (string?)element.Attribute("Style")
                == "{StaticResource MenuItemButtonStyle}"));
    }

    [Fact]
    public void ClearHistory_UsesLastMenuRowAndNotPermanentFeedRow()
    {
        XNamespace p = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var document = XDocument.Load(FindTranslationToolViewPath());
        var menu = document.Descendants(p + "ScrollViewer")
            .Single(element => (string?)element.Attribute(x + "Name") ==
                "TranslationHeaderMenuScrollViewer");
        var menuItems = menu.Descendants(p + "Button").ToArray();
        var clear = menuItems.Last();
        Assert.Equal("{Binding ClearHistoryCommand}", (string?)clear.Attribute("Command"));
        Assert.Equal("{StaticResource MenuItemButtonStyle}", (string?)clear.Attribute("Style"));
        Assert.Equal("Clear history", (string?)clear.Descendants(p + "TextBlock").Single().Attribute("Text"));
        Assert.Equal("Remove all translations from the feed", (string?)clear.Attribute("ToolTip"));
        Assert.Equal("Clear translation history", (string?)clear.Attribute("AutomationProperties.Name"));
        Assert.Equal(p + "Border", clear.ElementsBeforeSelf().Last().Name);
        Assert.DoesNotContain(document.Descendants(p + "Button"), button =>
            (string?)button.Attribute("Command") == "{Binding ClearHistoryCommand}"
            && button.Parent?.Name == p + "Grid");

        var menuStyle = document.Descendants(p + "Style")
            .Single(element => (string?)element.Attribute(x + "Key") == "MenuItemButtonStyle");
        Assert.DoesNotContain(menuStyle.Descendants(p + "Trigger"), element =>
            (string?)element.Attribute("Property") == "IsMouseOver");
    }
    [Fact]
    public void SettingsControls_UseDarkCustomTemplates()
    {
        var document = XDocument.Load(FindTranslationToolViewPath());
        var sharedComboBoxes = XDocument.Load(FindSharedSettingsComboBoxesPath());
        XNamespace presentation =
            "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";

        var comboStyle = FindStyle(
            sharedComboBoxes, presentation, x, "SettingsComboBoxStyle");
        Assert.Equal("{StaticResource SettingsComboBoxStyle}",
            (string?)FindStyle(sharedComboBoxes, presentation, x, "CompactFormComboBoxStyle").Attribute("BasedOn"));
        // API keys are entered once, in Settings → AI providers, with the shared dark custom template.
        var sharedSettings = XDocument.Load(Path.Combine(Path.GetDirectoryName(FindTranslationToolViewPath())!, "..", "SharedUi", "Styles", "Settings.xaml"));
        var passwordStyle = FindStyle(
            sharedSettings, presentation, x, "FloatingToolsSharedPasswordBoxStyle");

        Assert.Equal(
            "{DynamicResource FloatingToolsBrushSurfaceInput}",
            GetSetterValue(comboStyle, presentation, "Background"));
        Assert.Equal(
            "{DynamicResource FloatingToolsBrushForegroundPrimary}",
            GetSetterValue(comboStyle, presentation, "Foreground"));
        Assert.NotEmpty(comboStyle.Descendants(presentation + "ControlTemplate"));
        Assert.Equal(
            "{DynamicResource FloatingToolsBrushSurfaceInput}",
            GetSetterValue(passwordStyle, presentation, "Background"));
        Assert.Equal(
            "{DynamicResource FloatingToolsBrushForegroundPrimary}",
            GetSetterValue(passwordStyle, presentation, "Foreground"));
        Assert.NotEmpty(passwordStyle.Descendants(presentation + "ControlTemplate"));

        Assert.Equal(
            3,
            document.Descendants(presentation + "ComboBox").Count(element =>
                (string?)element.Attribute("Style")
                == "{StaticResource CompactFormComboBoxStyle}"));
        Assert.Empty(document.Descendants(presentation + "PasswordBox"));
        var aiSettings = XDocument.Load(Path.Combine(Path.GetDirectoryName(FindTranslationToolViewPath())!, "AiSettingsView.xaml"));
        Assert.NotEmpty(aiSettings.Descendants(presentation + "PasswordBox"));
        Assert.All(
            aiSettings.Descendants(presentation + "PasswordBox"),
            passwordBox => Assert.Equal(
                "{StaticResource FloatingToolsSharedPasswordBoxStyle}",
                (string?)passwordBox.Attribute("Style")));
    }

    [Fact]
    public void TranslationSettings_ExcludeApplicationAiAndRetainTranslationAi()
    {
        var document = XDocument.Load(FindTranslationToolViewPath());
        XNamespace presentation =
            "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

        Assert.DoesNotContain(document.Descendants(presentation + "TextBlock"),
            element => (string?)element.Attribute("Text") == "Application AI");
        Assert.Contains(document.Descendants(presentation + "TextBlock"),
            element => (string?)element.Attribute("Text") == "Translation AI");
        Assert.DoesNotContain(document.Descendants(presentation + "TextBlock"),
            element => ((string?)element.Attribute("Text"))
                ?.Contains("Settings.Application") == true);
        // Keys and connection tests live once, in Settings → AI; Translation chooses its model.
        Assert.DoesNotContain(document.Descendants(presentation + "PasswordBox"), _ => true);
        Assert.DoesNotContain(document.Descendants(presentation + "Button"),
            element => ((string?)element.Attribute("Command"))?.Contains("TestConnection") == true);
        Assert.Contains(document.Descendants(presentation + "TextBlock"),
            element => (string?)element.Attribute("Text") == "API keys for every provider are in Settings → AI.");
    }

    [Fact]
    public void TranslationAiSettings_ExposeTheSharedPerToolModelChoice()
    {
        var document = XDocument.Load(FindTranslationToolViewPath());
        XNamespace presentation =
            "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

        var modelSelector = document.Descendants(presentation + "ComboBox")
            .Single(element => (string?)element.Attribute("ItemsSource")
                == "{Binding Settings.TranslationRoute.Options}");

        Assert.Equal(
            "{Binding Settings.TranslationRoute.Selected, Mode=TwoWay}",
            (string?)modelSelector.Attribute("SelectedItem"));
        AssertChoiceDisplayTemplate(modelSelector, presentation);
        Assert.DoesNotContain(document.Descendants(presentation + "CheckBox"),
            element => (string?)element.Attribute("Content") == "Use app credentials");
    }

    [Fact]
    public void ChoiceSelectors_RenderDisplayNameForSelectedAndDropDownItems()
    {
        var document = XDocument.Load(FindTranslationToolViewPath());
        XNamespace presentation =
            "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

        var modelSelector = document.Descendants(presentation + "ComboBox")
            .Single(element => (string?)element.Attribute("ItemsSource")
                == "{Binding Settings.TranslationRoute.Options}");
        var languageSelector = document.Descendants(presentation + "ComboBox")
            .Single(element => (string?)element.Attribute("ItemsSource")
                == "{Binding Settings.TranslationTargetChoices}");

        AssertChoiceDisplayTemplate(modelSelector, presentation);
        var itemContainerStyle = modelSelector
            .Element(presentation + "ComboBox.ItemContainerStyle")
            ?.Element(presentation + "Style");
        Assert.Equal(
            "{StaticResource SettingsComboBoxItemStyle}",
            (string?)itemContainerStyle?.Attribute("BasedOn"));
        Assert.Contains(
            itemContainerStyle!.Elements(presentation + "Setter"),
            setter => (string?)setter.Attribute("Property") == "IsEnabled"
                && (string?)setter.Attribute("Value") == "{Binding IsSelectable}");
        AssertChoiceDisplayTemplate(languageSelector, presentation);
        Assert.Null(modelSelector.Attribute("DisplayMemberPath"));
        Assert.Null(languageSelector.Attribute("DisplayMemberPath"));
        Assert.Equal("Value", (string?)languageSelector.Attribute("SelectedValuePath"));
    }

    [Fact]
    public void AiToLanguageSpacing_CollapsesEmptyStatusAndUsesStandardSectionRhythm()
    {
        var document = XDocument.Load(FindTranslationToolViewPath());
        XNamespace presentation =
            "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";

        var status = document.Descendants(presentation + "TextBlock")
            .Single(element => (string?)element.Attribute(x + "Name")
                == "SettingsRouteStatusText");
        var languageHeader = document.Descendants(presentation + "TextBlock")
            .Single(element => (string?)element.Attribute("Text") == "Language");
        var triggers = status.Descendants(presentation + "DataTrigger").ToArray();

        Assert.Contains(triggers, trigger =>
            (string?)trigger.Attribute("Value") == "{x:Null}"
            && TriggerCollapses(trigger, presentation));
        Assert.Contains(triggers, trigger =>
            (string?)trigger.Attribute("Value") == string.Empty
            && TriggerCollapses(trigger, presentation));
        Assert.Equal("0,14,0,6", (string?)languageHeader.Attribute("Margin"));
        Assert.Null(status.Attribute("Height"));
        Assert.Null(status.Attribute("MinHeight"));
        Assert.Null(languageHeader.Attribute("Height"));
        Assert.Null(languageHeader.Attribute("MinHeight"));
        Assert.DoesNotContain(
            document.Descendants(presentation + "TextBlock"),
            element => (string?)element.Attribute("Text") == "Writing Model");
    }

    [Fact]
    public void SharedMenu_RendersAboveEveryInternalPageAndIncludesFeed()
    {
        var document = XDocument.Load(FindTranslationToolViewPath());
        XNamespace presentation =
            "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

        var menu = document.Descendants(presentation + "Border")
            .Single(element =>
                (string?)element.Attribute("Visibility")
                == "{Binding IsAppMenuOpen, Converter={StaticResource BooleanToVisibilityConverter}}");

        Assert.Equal("100", (string?)menu.Attribute("Panel.ZIndex"));
        Assert.Contains(
            menu.Descendants(presentation + "Button"),
            button => (string?)button.Attribute("Command")
                == "{Binding OpenFeedCommand}");
    }

    [Fact]
    public void Composer_ExposesCompactCaptureTextAction()
    {
        var document = XDocument.Load(FindTranslationToolViewPath());
        XNamespace presentation =
            "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

        var captureButton = document.Descendants(presentation + "Button")
            .Single(element => (string?)element.Attribute("Command")
                == "{Binding CaptureTextCommand}");

        Assert.Equal(
            "{StaticResource IconButtonStyle}",
            (string?)captureButton.Attribute("Style"));
        Assert.Equal("Capture Text", (string?)captureButton.Attribute("ToolTip"));
    }

    [Fact]
    public void CaptureStatus_UsesDistinctThemeAwareInformationalAndNoTextColors()
    {
        var document = XDocument.Load(FindTranslationToolViewPath());
        XNamespace presentation =
            "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

        var status = document.Descendants(presentation + "TextBlock")
            .Single(element => (string?)element.Attribute("Text")
                == "{Binding CaptureMessage}");
        var triggers = status.Descendants(presentation + "DataTrigger").ToArray();

        Assert.Equal("SemiBold", (string?)status.Attribute("FontWeight"));
        Assert.Contains(triggers, trigger =>
            (string?)trigger.Attribute("Value") == "Reading text…"
            && TriggerSets(
                trigger,
                presentation,
                "Foreground",
                "{DynamicResource FloatingToolsBrushAccentHoliday}"));
        Assert.Contains(triggers, trigger =>
            (string?)trigger.Attribute("Value") == "No text detected."
            && TriggerSets(
                trigger,
                presentation,
                "Foreground",
                "{DynamicResource FloatingToolsBrushStatusWarning}"));
    }

    [Fact]
    public void Composer_UsesFullWidthEditorWithBottomActionRow()
    {
        var document = XDocument.Load(FindTranslationToolViewPath());
        XNamespace presentation =
            "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";

        var composer = document.Descendants()
            .Single(element =>
                (string?)element.Attribute(x + "Name") == "ComposerTextBox");
        var editorHost = Assert.IsType<XElement>(composer.Parent);
        var composerGrid = Assert.IsType<XElement>(editorHost.Parent);
        var actionRow = composerGrid.Elements(presentation + "StackPanel")
            .Single(element =>
                (string?)element.Attribute("Grid.Row") == "1");
        // The "More composer actions" menu button opens a context menu (Click, no Command).
        var commands = actionRow.Elements(presentation + "Button")
            .Select(button => (string?)button.Attribute("Command"))
            .Where(command => command is not null)
            .ToArray();

        Assert.Equal("0", (string?)editorHost.Attribute("Grid.Row"));
        Assert.Empty(composerGrid.Elements(presentation + "Grid.ColumnDefinitions"));
        Assert.Equal(
            2,
            composerGrid.Element(presentation + "Grid.RowDefinitions")!
                .Elements(presentation + "RowDefinition").Count());
        Assert.Collection(
            commands,
            command => Assert.Equal("{Binding CaptureTextCommand}", command),
            command => Assert.Equal("{Binding ClearInputCommand}", command),
            command => Assert.Equal("{Binding SendCommand}", command));
        Assert.Equal("Wrap", (string?)composer.Attribute("TextWrapping"));
        Assert.Equal("144", (string?)composer.Attribute("MaxHeight"));
        Assert.Equal(
            "Auto",
            (string?)composer.Attribute("VerticalScrollBarVisibility"));
    }

    [Fact]
    public void TranslationScrolling_UsesSharedScrollbarAndNormalizedWheelBehavior()
    {
        var translation = File.ReadAllText(FindTranslationToolViewPath());
        var shared = XDocument.Load(FindSharedScrollBarsPath());
        XNamespace presentation =
            "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";

        Assert.Contains(
            "controls:SmoothWheelScrollBehavior.IsEnabled\" Value=\"True\"",
            translation);
        Assert.Contains(
            "BasedOn=\"{StaticResource FloatingToolsSharedScrollViewerStyle}\"",
            translation);
        Assert.DoesNotContain("DockSideToFeedScrollBarColumnConverter", translation);
        var style = shared.Descendants(presentation + "Style")
            .Single(element => (string?)element.Attribute(x + "Key")
                == "FloatingToolsSharedMinimalScrollBarStyle");
        Assert.Contains(style.Elements(presentation + "Setter"), setter =>
            (string?)setter.Attribute("Property") == "Width"
            && (string?)setter.Attribute("Value")
                == "{StaticResource FloatingToolsSizeScrollBarWidth}");
        var thumb = shared.Descendants(presentation + "Border")
            .Single(element => (string?)element.Attribute(x + "Name") == "ThumbSurface");
        Assert.Equal(
            "{StaticResource FloatingToolsSizeScrollThumbWidth}",
            (string?)thumb.Attribute("Width"));
    }

    [Fact]
    public void TranslationChrome_UsesSharedFoundationsWhileRetainingApprovedSpecializations()
    {
        var document = XDocument.Load(FindTranslationToolViewPath());
        XNamespace presentation =
            "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";

        foreach (var styleKey in new[]
                 {
                     "IconButtonStyle",
                     "ActionButtonStyle",
                     "MenuItemButtonStyle",
                     "BarButtonStyle"
                 })
        {
            var style = FindStyle(document, presentation, x, styleKey);
            Assert.Equal(
                styleKey == "MenuItemButtonStyle"
                    ? "{StaticResource FloatingToolsSharedNavigationButtonStyle}"
                    : "{StaticResource FloatingToolsSharedButtonBaseStyle}",
                (string?)style.Attribute("BasedOn"));
        }

        var iconStyle = FindStyle(document, presentation, x, "IconButtonStyle");
        var actionStyle = FindStyle(document, presentation, x, "ActionButtonStyle");
        var barStyle = FindStyle(document, presentation, x, "BarButtonStyle");

        Assert.Equal(
            "{StaticResource FloatingToolsSharedToolTipStyle}",
            (string?)document.Descendants(presentation + "Style")
                .Single(style =>
                    style.Attribute(x + "Key") is null
                    && (string?)style.Attribute("TargetType") == "{x:Type ToolTip}")
                .Attribute("BasedOn"));
        Assert.Equal(
            "{DynamicResource FloatingToolsBrushSurfaceHover}",
            FindTriggerSetterValue(iconStyle, presentation, "IsMouseOver"));
        Assert.Equal(
            "{DynamicResource FloatingToolsBrushSurfaceControl}",
            FindTriggerSetterValue(actionStyle, presentation, "IsMouseOver"));
        Assert.Equal(
            "{DynamicResource FloatingToolsBrushSurfaceHeader}",
            GetSetterValue(barStyle, presentation, "Background"));
    }

    private static XElement FindStyle(
        XDocument document,
        XNamespace presentation,
        XNamespace x,
        string key) =>
        document.Descendants(presentation + "Style")
            .Single(element => (string?)element.Attribute(x + "Key") == key);

    private static string? GetSetterValue(
        XElement style,
        XNamespace presentation,
        string property) =>
        (string?)style.Elements(presentation + "Setter")
            .Single(element => (string?)element.Attribute("Property") == property)
            .Attribute("Value");

    private static string? FindTriggerSetterValue(
        XElement style,
        XNamespace presentation,
        string triggerProperty) =>
        (string?)style.Descendants(presentation + "Trigger")
            .Single(trigger => (string?)trigger.Attribute("Property") == triggerProperty)
            .Elements(presentation + "Setter")
            .Single(setter => (string?)setter.Attribute("Property") == "Background")
            .Attribute("Value");

    private static void AssertChoiceDisplayTemplate(
        XElement comboBox,
        XNamespace presentation)
    {
        var itemTemplate = comboBox.Element(presentation + "ComboBox.ItemTemplate")
            ?.Element(presentation + "DataTemplate");
        var label = itemTemplate?.Descendants(presentation + "TextBlock").Single();

        Assert.NotNull(itemTemplate);
        Assert.Equal("{Binding DisplayName}", (string?)label?.Attribute("Text"));
    }

    private static bool TriggerCollapses(
        XElement trigger,
        XNamespace presentation) =>
        trigger.Elements(presentation + "Setter").Any(setter =>
            (string?)setter.Attribute("Property") == "Visibility"
            && (string?)setter.Attribute("Value") == "Collapsed");

    private static bool TriggerSets(
        XElement trigger,
        XNamespace presentation,
        string property,
        string value) =>
        trigger.Elements(presentation + "Setter").Any(setter =>
            (string?)setter.Attribute("Property") == property
            && (string?)setter.Attribute("Value") == value);

    private static string FindTranslationToolViewPath()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var solution = Path.Combine(directory.FullName, "FloatingTools.sln");
            if (File.Exists(solution))
            {
                return Path.Combine(
                    directory.FullName,
                    "src",
                    "FloatingTools.App",
                    "Views",
                    "TranslationToolView.xaml");
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException("Could not locate the FloatingTools solution.");
    }

    private static string FindSharedScrollBarsPath() =>
        Path.Combine(
            Path.GetDirectoryName(FindTranslationToolViewPath())!,
            "..",
            "SharedUi",
            "Styles",
            "ScrollBars.xaml");

    private static string FindSharedSettingsComboBoxesPath() =>
        Path.Combine(
            Path.GetDirectoryName(FindTranslationToolViewPath())!,
            "..",
            "SharedUi",
            "Styles",
            "SettingsComboBoxes.xaml");
}
