using System.Windows.Media;
using System.Xml.Linq;

namespace FloatingTools.Tests.Views;

public sealed class DesignSystemStageTwoFinalTests
{
    private static readonly XNamespace P = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void TopMenuHeaderAndNavigationRows_DoNotUseBackgroundHoverOrPressedFill()
    {
        AssertNoHoverOrPressedTrigger(Style(Load("SharedUi", "Styles", "ToolHeader.xaml"),
            "FloatingToolsSharedToolHeaderStyle"));
        var buttons = Load("SharedUi", "Styles", "Buttons.xaml");
        AssertNoHoverOrPressedTrigger(Style(buttons, "FloatingToolsSharedRowButtonBaseStyle"));
        AssertNoHoverOrPressedTrigger(Style(buttons, "FloatingToolsSharedNavigationButtonStyle"));
        Assert.Equal("{StaticResource FloatingToolsSharedRowButtonBaseStyle}",
            (string?)Style(buttons, "FloatingToolsSharedNavigationButtonStyle").Attribute("BasedOn"));
        foreach (var (view, header, row) in new[]
        {
            ("TranslationToolView.xaml", "TranslationToolHeaderStyle", "MenuItemButtonStyle"),
            ("QuickChatToolView.xaml", "QuickChatToolHeaderStyle", "QuickChatMenuItemButtonStyle"),
            ("CalendarToolView.xaml", "CalendarToolHeaderStyle", "CalendarMenuItemButtonStyle"),
            ("NotesToolView.xaml", "NotesToolHeaderStyle", null)
        })
        {
            var document = Load("Views", view);
            AssertNoHoverOrPressedTrigger(Style(document, header));
            if (row is null) continue;
            AssertNoHoverOrPressedTrigger(Style(document, row));
            Assert.Equal("{StaticResource FloatingToolsSharedNavigationButtonStyle}",
                (string?)Style(document, row).Attribute("BasedOn"));
        }

        var sharedNavigation = Style(buttons, "FloatingToolsSharedNavigationButtonStyle");
        Assert.Contains(sharedNavigation.Descendants(P + "Trigger"), trigger =>
            (string?)trigger.Attribute("Property") == "controls:InteractionState.IsNavigationActive"
            && trigger.Descendants(P + "Setter").Any(setter =>
                (string?)setter.Attribute("Property") == "Foreground"
                && (string?)setter.Attribute("Value") == "{DynamicResource FloatingToolsBrushAccent}"));
        Assert.Contains(sharedNavigation.Descendants(P + "Trigger"), trigger =>
            (string?)trigger.Attribute("Property") == "controls:InteractionState.IsNavigationActive"
            && trigger.Descendants(P + "Setter").Any(setter =>
                (string?)setter.Attribute("Property") == "FontWeight"
                && (string?)setter.Attribute("Value") == "SemiBold"));
    }

    [Fact]
    public void NoteTitleOwnsSelectableRowStates_AndDotsHaveTheirOwnHoverAndOpenSurface()
    {
        var notes = Load("Views", "NotesToolView.xaml");
        var row = notes.Descendants(P + "Border").Single(element =>
            (string?)element.Attribute("Margin") == "10,1" &&
            element.Descendants(P + "ContextMenu").Any(menu =>
                (string?)menu.Attribute("Opened") == "NoteActionsMenu_OnOpened"));
        // The row container paints nothing, so the dots' open surface stays visible on the active note.
        Assert.Null(row.Attribute("Background"));
        Assert.Empty(row.Elements(P + "Border.Style"));
        var title = row.Descendants(P + "Button").Single(button =>
            (string?)button.Attribute(X + "Name") == "NoteRowButton");
        Assert.Equal("{Binding IsActive}", (string?)title.Attributes().Single(attribute =>
            attribute.Name.LocalName == "InteractionState.IsSelected"));
        Assert.Equal("{StaticResource FloatingToolsSharedSelectableRowButtonStyle}",
            (string?)Style(notes, "NotesMenuItemStyle").Attribute("BasedOn"));
        Assert.Null(Setter(Style(notes, "NotesMenuItemStyle"), "Margin", required: false));

        var selectable = Style(Load("SharedUi", "Styles", "Buttons.xaml"),
            "FloatingToolsSharedSelectableRowButtonStyle");
        foreach (var (state, brush) in new[]
        {
            ("IsMouseOver", "{DynamicResource FloatingToolsBrushSurfaceHover}"),
            ("IsPressed", "{DynamicResource FloatingToolsBrushSurfacePressed}")
        })
        {
            Assert.Contains(selectable.Descendants(P + "MultiTrigger"), trigger =>
                trigger.Descendants(P + "Condition").Any(condition =>
                    (string?)condition.Attribute("Property") == state
                    && (string?)condition.Attribute("Value") == "True")
                && trigger.Descendants(P + "Condition").Any(condition =>
                    (string?)condition.Attribute("Property") == "controls:InteractionState.IsSelected"
                    && (string?)condition.Attribute("Value") == "False")
                && trigger.Descendants(P + "Setter").Any(setter =>
                    (string?)setter.Attribute("Value") == brush));
        }

        var dots = row.Descendants(P + "Button").Single(button =>
            (string?)button.Attribute("ToolTip") == "{notesText:NotesText NoteActions}");
        Assert.Equal("{StaticResource NotesTextActionStyle}", (string?)dots.Attribute("Style"));
        var actionStyle = Style(notes, "NotesTextActionStyle");
        var states = actionStyle.Descendants(P + "ControlTemplate.Triggers")
            .Elements(P + "Trigger").Select(trigger => (string?)trigger.Attribute("Property")).ToArray();
        Assert.True(Array.IndexOf(states, "IsMouseOver") <
                    Array.IndexOf(states, "sharedControls:InteractionState.IsSelected"));
        Assert.Contains("IsPressed", states);
        var sharedAction = Style(Load("SharedUi", "Styles", "Buttons.xaml"),
            "FloatingToolsSharedActionButtonStyle");
        Assert.Contains(sharedAction.Descendants(P + "Trigger"), trigger =>
            (string?)trigger.Attribute("Property") == "IsPressed" &&
            trigger.Descendants(P + "Setter").Any(setter =>
                (string?)setter.Attribute("Value") ==
                "{DynamicResource FloatingToolsBrushSurfacePressed}"));
    }

    [Fact]
    public void NotesHeaderUsesSharedShell_AndQuickChatPlusKeepsActionHover()
    {
        var notes = Load("Views", "NotesToolView.xaml");
        var translation = Load("Views", "TranslationToolView.xaml");
        var notesHeader = Style(notes, "NotesToolHeaderStyle");
        var translationHeader = Style(translation, "TranslationToolHeaderStyle");
        foreach (var property in new[] { "Height", "Padding", "Background", "ChevronBrush", "CornerRadius" })
        {
            Assert.Equal(Setter(translationHeader, property), Setter(notesHeader, property));
        }
        Assert.DoesNotContain(notes.Descendants(), element =>
            (string?)element.Attribute(X + "Key") == "NotesToolHeaderChevronTemplate");
        Assert.Contains(notes.Descendants(P + "ScrollViewer"), viewer =>
            (string?)viewer.Attribute("Style") == "{StaticResource FloatingToolsSharedScrollViewerStyle}"
            && viewer.Parent?.Parent?.Attribute(X + "Name")?.Value == "NotesHeaderExpandedContent");

        var shared = Load("SharedUi", "Styles", "ToolHeader.xaml");
        var plus = shared.Descendants(P + "Button").Single(button =>
            (string?)button.Attribute(X + "Name") == "PART_SecondaryAction");
        Assert.Equal("{StaticResource FloatingToolsSharedIconButtonStyle}",
            (string?)plus.Descendants(P + "Style").Single().Attribute("BasedOn"));
        var icon = Style(Load("SharedUi", "Styles", "Buttons.xaml"),
            "FloatingToolsSharedIconButtonStyle");
        Assert.Contains(icon.Descendants(P + "Trigger"), trigger =>
            (string?)trigger.Attribute("Property") == "IsMouseOver" &&
            trigger.Descendants(P + "Setter").Any(setter =>
                (string?)setter.Attribute("Value") == "{DynamicResource FloatingToolsBrushSurfaceHover}"));
    }

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void CalendarTodayNumberMeetsNormalTextContrastTarget(string theme)
    {
        var colors = Load("SharedUi", "Tokens", $"Colors.{theme}.xaml");
        var fill = ReadColor(colors, "FloatingToolsColorAccentToday");
        var foreground = ReadColor(colors, "FloatingToolsColorForegroundOnAccentToday");
        Assert.True(Contrast(fill, foreground) >= 4.5,
            $"{theme} Today contrast was {Contrast(fill, foreground):F2}:1");

        var calendar = Load("Views", "CalendarToolView.xaml");
        var today = Style(calendar, "CalendarMonthDayButtonStyle")
            .Descendants(P + "DataTrigger").Single(trigger =>
                (string?)trigger.Attribute("Binding") == "{Binding IsToday}");
        Assert.Contains(today.Descendants(P + "Setter"), setter =>
            (string?)setter.Attribute("TargetName") == "DayNumber"
            && (string?)setter.Attribute("Value") ==
                "{DynamicResource FloatingToolsBrushForegroundOnAccentToday}");
    }

    private static void AssertNoHoverOrPressedTrigger(XElement style)
    {
        Assert.DoesNotContain(style.Descendants(P + "Trigger"), trigger =>
            (string?)trigger.Attribute("Property") is "IsMouseOver" or "IsPressed");
        Assert.DoesNotContain(style.Descendants(P + "Condition"), condition =>
            (string?)condition.Attribute("Property") is "IsMouseOver" or "IsPressed");
    }

    private static string? Setter(XElement style, string property, bool required = true)
    {
        var setter = style.Elements(P + "Setter").SingleOrDefault(element =>
            (string?)element.Attribute("Property") == property);
        if (setter is null && required) throw new InvalidOperationException($"Missing setter {property}.");
        return (string?)setter?.Attribute("Value");
    }

    private static XElement Style(XDocument document, string key) =>
        document.Descendants(P + "Style").Single(style =>
            (string?)style.Attribute(X + "Key") == key);

    private static Color ReadColor(XDocument document, string key) =>
        (Color)ColorConverter.ConvertFromString(document.Descendants(P + "Color")
            .Single(color => (string?)color.Attribute(X + "Key") == key).Value)!;

    private static double Contrast(Color a, Color b)
    {
        static double Channel(byte value)
        {
            var normalized = value / 255d;
            return normalized <= 0.04045 ? normalized / 12.92 :
                Math.Pow((normalized + 0.055) / 1.055, 2.4);
        }
        static double Luminance(Color color) =>
            0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);
        var first = Luminance(a);
        var second = Luminance(b);
        return (Math.Max(first, second) + 0.05) / (Math.Min(first, second) + 0.05);
    }

    private static XDocument Load(params string[] segments)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
             directory is not null; directory = directory.Parent)
        {
            var path = Path.Combine([directory.FullName, "src", "FloatingTools.App", .. segments]);
            if (File.Exists(path)) return XDocument.Load(path);
        }
        throw new FileNotFoundException(string.Join('/', segments));
    }
}
