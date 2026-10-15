using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using FloatingTools.App.Models;
using FloatingTools.App.Views;

namespace FloatingTools.Tests.Views;

public sealed partial class PanelVisibilityRuntimeTests
{
    /// <summary>
    /// N7C, in the real panel — docked at the side or the top, Standard or Large: the Notes
    /// overview fills the Notes area (search, list, Settings row; only the list scrolls), and
    /// its Settings row opens the Settings page in its place, below the Notes header, with
    /// compact controls (filling a narrow column, 300 wide at most) and short dropdowns.
    /// </summary>
    [Theory]
    [InlineData(DockSide.Right, PanelSizePreset.Standard)]
    [InlineData(DockSide.Right, PanelSizePreset.Large)]
    [InlineData(DockSide.Top, PanelSizePreset.Standard)]
    [InlineData(DockSide.Top, PanelSizePreset.Large)]
    public void NotesOverviewAndSettingsPage_InTheRealPanel_FitEveryDockAndSize(DockSide side, PanelSizePreset size)
        => WpfTestApplication.Run(() =>
        {
            using var harness = OpenNotesWithManyNotes(side, size);
            var notes = harness.Fixture.Notes;
            var view = RichDescendants(harness.Panel).OfType<NotesToolView>().Single();
            var overlay = (FrameworkElement)view.FindName("NotesHeaderExpandedContent");
            var list = (ScrollViewer)view.FindName("NotesListScrollViewer");
            var settingsRow = (FrameworkElement)view.FindName("NotesSettingsRegion");
            var noteArea = (FrameworkElement)view.FindName("NotesContentSurface");
            Rect In(FrameworkElement element) => element.TransformToAncestor(view).TransformBounds(new Rect(element.RenderSize));

            notes.IsMenuOpen = true;
            Settle(harness);
            Assert.True(In(overlay).Top <= In(noteArea).Top + 0.5 && In(overlay).Bottom >= In(noteArea).Bottom - 0.5, $"{side}/{size}: the overview covers the page");
            Assert.Equal(view.ActualHeight, In(overlay).Bottom, 1);
            Assert.Equal(In(overlay).Bottom, In(settingsRow).Bottom, 1);
            Assert.True(In(list).Bottom <= In(settingsRow).Top + 0.5);
            Assert.True(list.ScrollableHeight > 0, $"{side}/{size}: 30 notes scroll");

            Click((Button)view.FindName("NotesSettingsButton"));
            Settle(harness);
            var page = (FrameworkElement)view.FindName("NotesSettingsPage");
            Assert.True(notes.IsSettingsPage);
            Assert.False(overlay.IsVisible);
            Assert.True(page.IsVisible);
            Assert.Equal(In(noteArea).Top, In(page).Top, 1);
            Assert.Equal(view.ActualHeight, In(page).Bottom, 1);

            var font = (ComboBox)view.FindName("NotesDefaultFontComboBox");
            var column = (FrameworkElement)VisualTreeHelper.GetParent(font);
            foreach (var name in new[] { "NotesDefaultFontComboBox", "NotesDefaultSizeComboBox", "NotesDefaultAlignmentComboBox" })
            {
                var combo = (ComboBox)view.FindName(name);
                Assert.Equal(Math.Min(column.ActualWidth, 300), combo.ActualWidth, 1);
                Assert.True(combo.ActualWidth <= 300.5, $"{side}/{size}: {name} is compact ({combo.ActualWidth})");
            }

            if (side == DockSide.Right && size == PanelSizePreset.Standard)
                Assert.True(column.ActualWidth < 300, "Side Standard: the controls fill the narrow column");
            else
                Assert.True(column.ActualWidth > 300, $"{side}/{size}: wider than the controls, which stay compact");

            font.IsDropDownOpen = true;
            Settle(harness);
            var dropDown = (FrameworkElement)((Popup)font.Template.FindName("PART_Popup", font)).Child;
            Assert.True(dropDown.ActualHeight <= 148.5, $"{side}/{size}: about five rows ({dropDown.ActualHeight})");
            font.IsDropDownOpen = false;
            Settle(harness);

            // N7D: every list opens inside the Settings page, on screen — never hanging past the panel.
            var shell = (FrameworkElement)view.FindName("NotesSettingsShell");
            Rect OnScreen(FrameworkElement element) => new(element.PointToScreen(new Point()), element.PointToScreen(new Point(element.ActualWidth, element.ActualHeight)));
            foreach (var name in new[] { "NotesDefaultFontComboBox", "NotesDefaultSizeComboBox", "NotesDefaultAlignmentComboBox" })
            {
                var combo = (ComboBox)view.FindName(name);
                combo.IsDropDownOpen = true;
                Settle(harness);
                var opened = (FrameworkElement)((Popup)combo.Template.FindName("PART_Popup", combo)).Child;
                var (inside, outside) = (OnScreen(shell), OnScreen(opened));
                inside.Inflate(1, 1);
                Assert.True(inside.Contains(outside), $"{side}/{size}: {name}'s list {outside} stays inside the page {inside}");
                combo.IsDropDownOpen = false;
                Settle(harness);
            }
        });

    [Fact]
    public void NotesSettingsPage_InTheRealPanel_EscClosesTheDropdownThenThePanel_AndThePageIsThereOnReturn()
        => WpfTestApplication.Run(() =>
        {
            using var harness = OpenNotesWithManyNotes(DockSide.Right, PanelSizePreset.Standard);
            var notes = harness.Fixture.Notes;
            var view = RichDescendants(harness.Panel).OfType<NotesToolView>().Single();
            notes.IsMenuOpen = true;
            Settle(harness);
            Click((Button)view.FindName("NotesSettingsButton"));
            Settle(harness);
            var size = (ComboBox)view.FindName("NotesDefaultSizeComboBox");
            size.Focus();
            size.IsDropDownOpen = true;
            Settle(harness);

            Assert.True(RaiseEscape(size).Handled);              // 1. the open dropdown
            Settle(harness);
            Assert.False(size.IsDropDownOpen);
            Assert.Equal(PanelState.ActiveTool, harness.ViewModel.PanelState);

            RaiseEscape(size);                                   // 2. the panel, as on every settings page
            Settle(harness);
            Assert.Equal(PanelState.Closed, harness.ViewModel.PanelState);
            Assert.False(harness.Panel.IsVisible);

            harness.ViewModel.SelectToolCommand.Execute(ToolId.Notes);   // reopened: where the user was
            Settle(harness);
            Assert.True(harness.Panel.IsVisible);
            Assert.True(notes.IsSettingsPage);
            Assert.True(((FrameworkElement)view.FindName("NotesSettingsPage")).IsVisible);

            notes.BackToNoteCommand.Execute(null);                     // Back: the note itself
            Settle(harness);
            Assert.False(notes.IsSettingsPage);
            Assert.False(notes.IsMenuOpen);
            Assert.False(((FrameworkElement)view.FindName("NotesHeaderExpandedContent")).IsVisible);
            Assert.True(((FrameworkElement)view.FindName("NotesContentSurface")).IsVisible);
        });

    private static ShortcutHarness OpenNotesWithManyNotes(DockSide side, PanelSizePreset size)
    {
        var harness = CreateDockHarness(side, ToolId.Translation);
        harness.Panel.Reveal.AnimationsEnabled = () => false;
        harness.ViewModel.SelectToolCommand.Execute(ToolId.Notes);
        DrainDispatcher();
        var notes = harness.Fixture.Notes;
        for (var index = 0; index < 30; index++)
        {
            notes.Content = $"Overview note {index}";
            notes.NewNoteCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        }

        if (harness.Settings.ActiveToolPanelSize != size)
        {
            ((Button)harness.Panel.FindName("PanelSizeButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        }

        Settle(harness);
        Assert.Equal(size, harness.Settings.ActiveToolPanelSize);
        return harness;
    }

    private static void Settle(ShortcutHarness harness)
    {
        DrainDispatcher();
        harness.Panel.UpdateLayout();
        DrainDispatcher();
    }

    private static void Click(Button button) =>
        ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();
}
