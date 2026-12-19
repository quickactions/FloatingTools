using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Formatting;
using FloatingTools.App.Services;
using FloatingTools.App.SharedUi.Controls;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;
using FloatingTools.Tests.Notes.Formatting;

namespace FloatingTools.Tests.Views;

/// <summary>
/// The Notes overview (N7 correction, N7C): search at the top, the notes list in the middle
/// (the only part that scrolls), the overview's actions at the bottom — Import Markdown… (N8)
/// and a Settings row that opens the Notes Settings page, the shared settings page of the
/// other tools, in the overview's place; Back returns
/// to the overview as it was. The list's rows keep one structure, set by the interface's
/// direction; each title reads in its own direction inside it.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NotesOverviewTests
{
    internal sealed class Overview : IDisposable
    {
        public Overview(int notes, double width = 300, double height = 500, List<NoteDocument>? documents = null)
        {
            var list = documents ?? Enumerable.Range(0, Math.Max(1, notes)).Select(index => new NoteDocument
            {
                Id = Guid.NewGuid(),
                Title = $"Note {index}",
                HasManualTitle = true,
                UpdatedAt = DateTimeOffset.Now.AddMinutes(-index),
                Blocks = new ObservableCollection<NoteBlock>([new TextNoteBlock { Text = $"Note {index} text" }])
            }).ToList();
            Vm = new NotesToolViewModel(new Store(new NotesStorageState { Notes = list, LastOpenedNoteId = list[0].Id }), TimeSpan.FromHours(1));
            Vm.InitializeAsync().GetAwaiter().GetResult();
            View = new NotesToolView { DataContext = Vm };
            Window = new Window { Width = width, Height = height, Left = -10000, Top = -10000, Content = View,
                WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false };
            Window.Show();
            Window.Activate();
            Vm.IsMenuOpen = true;
            Drain();
        }

        public NotesToolViewModel Vm { get; }
        public NotesToolView View { get; }
        public Window Window { get; }
        public FrameworkElement Overlay => (FrameworkElement)View.FindName("NotesHeaderExpandedContent");
        public TextBox Search => (TextBox)View.FindName("NotesSearchTextBox");
        public ScrollViewer List => (ScrollViewer)View.FindName("NotesListScrollViewer");
        public FrameworkElement SettingsRow => (FrameworkElement)View.FindName("NotesSettingsRegion");
        public Button SettingsButton => (Button)View.FindName("NotesSettingsButton");
        public FrameworkElement Page => (FrameworkElement)View.FindName("NotesSettingsPage");
        public SettingsPageShell Shell => (SettingsPageShell)View.FindName("NotesSettingsShell");
        public Button Back => (Button)Shell.Template.FindName("BackButton", Shell);
        public ComboBox Font => (ComboBox)View.FindName("NotesDefaultFontComboBox");
        public ComboBox Size => (ComboBox)View.FindName("NotesDefaultSizeComboBox");
        public ComboBox Alignment => (ComboBox)View.FindName("NotesDefaultAlignmentComboBox");
        public Button Reset => (Button)View.FindName("NotesDefaultsResetButton");

        public Rect Bounds(FrameworkElement element) =>
            element.TransformToAncestor(Overlay).TransformBounds(new Rect(element.RenderSize));

        /// <summary>Where an element is in the window: physical, whatever the flow direction.</summary>
        public Rect OnScreen(FrameworkElement element) =>
            element.TransformToAncestor(Window).TransformBounds(new Rect(element.RenderSize));

        public void Drain()
        {
            Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });
            Window.UpdateLayout();
        }

        /// <summary>A button's own click (the path a pointer click takes: OnClick, then its command).</summary>
        public void Click(Button button)
        {
            ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();
            Drain();
            Drain();
        }

        public void OpenSettings()
        {
            if (!Vm.IsMenuOpen) { Vm.IsMenuOpen = true; Drain(); }
            Click(SettingsButton);
            Assert.True(Vm.IsSettingsPage);
        }

        public void Dispose() => Window.Close();
    }

    private sealed class Store(NotesStorageState state) : INotesStore
    {
        public Task<NotesStorageState> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(state);
        public Task SaveAsync(NotesStorageState state, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    internal static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    private static IEnumerable<DependencyObject> Ancestors(DependencyObject element, DependencyObject stop)
    {
        for (var current = VisualTreeHelper.GetParent(element); current is not null && !ReferenceEquals(current, stop); current = VisualTreeHelper.GetParent(current))
            yield return current;
    }

    internal static void AssertThreeRegions(Overview o)
    {
        var overlay = new Rect(o.Overlay.RenderSize);
        var search = o.Bounds(o.Search);
        var list = o.Bounds(o.List);
        var settings = o.Bounds(o.SettingsRow);
        Assert.True(search.Top < 12, $"search at the top: {search}");
        Assert.True(list.Top >= search.Bottom - 0.5 && settings.Top >= list.Bottom - 0.5, $"{search} / {list} / {settings}");
        Assert.Equal(overlay.Bottom, settings.Bottom, 1);    // the overview's actions at the very bottom
        Assert.True(settings.Height < 90, $"two compact rows, Import Markdown… and Settings: {settings.Height}");
        Assert.True(list.Height > 0, "the list keeps room");
        // The only scrolling region: no viewer holds search or the Settings row.
        Assert.DoesNotContain(Ancestors(o.Search, o.Overlay), element => element is ScrollViewer);
        Assert.DoesNotContain(Ancestors(o.SettingsRow, o.Overlay), element => element is ScrollViewer);
    }

    private static bool Key(Overview o, Key key)
    {
        var target = Keyboard.FocusedElement ?? o.Window;
        var source = PresentationSource.FromVisual(o.Window)!;
        var down = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.KeyDownEvent, Source = target };
        InputManager.Current.ProcessInput(down);
        o.Drain();
        InputManager.Current.ProcessInput(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key)
            { RoutedEvent = Keyboard.KeyUpEvent, Source = Keyboard.FocusedElement ?? o.Window });
        o.Drain();
        o.Drain();
        return down.Handled;
    }

    private static ScrollViewer DropDownList(ComboBox combo) =>
        Descendants(((Popup)combo.Template.FindName("PART_Popup", combo)).Child).OfType<ScrollViewer>().First();

    private static IReadOnlyList<ComboBoxItem> WhollyVisibleItems(ComboBox combo)
    {
        var list = DropDownList(combo);
        var viewport = new Rect(0, 0, list.ViewportWidth, list.ViewportHeight);
        var visible = new List<ComboBoxItem>();
        for (var index = 0; index < combo.Items.Count; index++)
        {
            if (combo.ItemContainerGenerator.ContainerFromIndex(index) is not ComboBoxItem { IsVisible: true } item) continue;
            var bounds = item.TransformToAncestor(list).TransformBounds(new Rect(item.RenderSize));
            bounds.Inflate(-0.5, -0.5);
            if (viewport.Contains(bounds)) visible.Add(item);
        }

        return visible;
    }

    // ------------------------------------------------------------------ overview regions

    [Theory]
    [InlineData(3, 300, 500)]    // Side, Standard
    [InlineData(60, 300, 500)]
    [InlineData(3, 460, 300)]    // Top, Standard
    [InlineData(60, 460, 300)]
    [InlineData(60, 560, 760)]   // Side, Large
    [InlineData(60, 720, 560)]   // Top, Large
    public void SearchTop_ListMiddle_SettingsRowBottom_OnlyTheListScrolls(int notes, double width, double height) => WpfTestApplication.Run(() =>
    {
        using var o = new Overview(notes, width, height);
        var notesArea = o.View.TransformToAncestor(o.Window).TransformBounds(new Rect(o.View.RenderSize));
        Assert.True(o.Overlay.ActualHeight > notesArea.Height * 0.8, "the overview fills the Notes area: the page never peeks through");
        AssertThreeRegions(o);
        if (notes > 10) Assert.True(o.List.ScrollableHeight > 0, "many notes: the list scrolls");
        else Assert.Equal(0, o.List.ScrollableHeight);

        if (o.List.ScrollableHeight > 0)
        {
            var (search, settings) = (o.Bounds(o.Search), o.Bounds(o.SettingsRow));
            o.List.ScrollToVerticalOffset(o.List.ScrollableHeight);
            o.Drain();
            Assert.Equal(search, o.Bounds(o.Search));          // neither scrolls with the list
            Assert.Equal(settings, o.Bounds(o.SettingsRow));
        }

        // The Settings row is a plain navigation row: a gear and "Settings", nothing expands.
        Assert.Contains(Descendants(o.SettingsButton).OfType<TextBlock>(), text => text.Text == "Settings");
        Assert.Single(Descendants(o.SettingsButton).OfType<System.Windows.Shapes.Path>());
        Assert.Equal("Notes settings", AutomationProperties.GetName(o.SettingsButton));
        Assert.Empty(Descendants(o.SettingsRow).OfType<ComboBox>());
        Assert.False(o.Page.IsVisible);
    });

    [Fact]
    public void Resizing_KeepsTheRegions() => WpfTestApplication.Run(() =>
    {
        using var o = new Overview(40);
        foreach (var (width, height) in new[] { (260.0, 420.0), (700.0, 640.0), (300.0, 330.0) })
        {
            o.Window.Width = width;
            o.Window.Height = height;
            o.Drain();
            AssertThreeRegions(o);
        }
    });

    // ------------------------------------------------------------------ the Settings page

    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void TheSettingsRow_OpensTheSettingsPage_InTheOverviewsPlace_TheSharedShell(string theme) => WpfTestApplication.RunInTheme(theme, () =>
    {
        using var scope = new NotesDefaultsScope("Segoe UI", 11.25);
        using var o = new Overview(30);
        o.Click(o.SettingsButton);

        Assert.True(o.Vm.IsSettingsPage);
        Assert.False(o.Vm.IsMenuOpen);
        Assert.False(o.Overlay.IsVisible);                    // the overview and its list are gone
        Assert.False(o.List.IsVisible);
        Assert.True(o.Page.IsVisible);
        var header = Descendants(o.View).OfType<ToolHeaderControl>().Single();
        Assert.True(header.IsVisible);                        // the Notes header stays above the page
        var page = o.OnScreen(o.Page);
        Assert.Equal(o.OnScreen(header).Bottom, page.Top, 1);
        Assert.Equal(o.OnScreen(o.View).Bottom, page.Bottom, 1);

        // The shared settings page, as Translation's: title, Back, the shared body.
        Assert.Equal("Settings", o.Shell.Title);
        Assert.Equal("Notes settings", AutomationProperties.GetName(o.Shell));
        Assert.True(o.Back.IsVisible);
        Assert.Equal("Back to the note", AutomationProperties.GetName(o.Back));
        Assert.Equal(new Thickness(14, 4, 0, 12), o.Shell.BodyMargin);
        Assert.Equal(((SolidColorBrush)Application.Current.Resources["FloatingToolsBrushSurfaceBase"]).Color,
            ((SolidColorBrush)((Panel)o.Page).Background).Color);
        Assert.Equal(((SolidColorBrush)Application.Current.Resources["FloatingToolsBrushSurfaceInput"]).Color,
            ((SolidColorBrush)o.Font.Background).Color);
        var labels = Descendants(o.Shell).OfType<TextBlock>().Select(text => text.Text).ToList();
        Assert.True(labels.IndexOf("Default font") < labels.IndexOf("Default size")
            && labels.IndexOf("Default size") < labels.IndexOf("Default alignment"), string.Join(" | ", labels));
        Assert.True(o.OnScreen(o.Reset).Top > o.OnScreen(o.Alignment).Bottom, "Reset below the fields");
        Assert.Equal(o.OnScreen(o.Font).Left, o.OnScreen(o.Reset).Left, 1);   // at the start edge

        // Only the four settings, and the formula shortcuts guide below them.
        Assert.Equal(3, Descendants(o.Shell).OfType<ComboBox>().Count());
        var buttons = Descendants(o.Shell).OfType<Button>().Where(button => button.IsVisible && !ReferenceEquals(button, o.Back)).ToList();
        Assert.Equal(2, buttons.Count);
        Assert.Contains(buttons, button => button.Name == "FormulaGuideButton");
        Assert.True(o.OnScreen(buttons.Single(button => button.Name == "FormulaGuideButton")).Top > o.OnScreen(o.Reset).Bottom, "the guide after the settings");
    });

    [Fact]
    public void TheKeyboard_EnterOrSpaceOpensTheSettings_TheFocusFollows_BackReturnsIntoTheNote() => WpfTestApplication.Run(() =>
    {
        using var o = new Overview(5);
        o.Vm.IsMenuOpen = false;
        o.Drain();
        var editor = Descendants(o.View).OfType<RichTextBox>().First();
        editor.Focus();
        editor.Selection.Select(editor.Document.ContentStart.GetPositionAtOffset(3, LogicalDirection.Forward)!,
            editor.Document.ContentStart.GetPositionAtOffset(6, LogicalDirection.Forward)!);
        var selected = editor.Selection.Text;
        o.Vm.IsMenuOpen = true;
        o.Drain();

        o.SettingsButton.Focus();
        Key(o, System.Windows.Input.Key.Enter);
        Assert.True(o.Vm.IsSettingsPage);
        Assert.True(o.Back.IsKeyboardFocused, "the keyboard moves with the page, to its Back button");
        Key(o, System.Windows.Input.Key.Tab);
        Assert.True(o.Font.IsKeyboardFocusWithin, "Tab goes on to the first setting");

        o.Back.Focus();
        Key(o, System.Windows.Input.Key.Enter);
        Assert.False(o.Vm.IsSettingsPage);
        Assert.False(o.Vm.IsMenuOpen);                                   // the note, not the overview
        Assert.True(editor.IsKeyboardFocused, "…and back into the note's text");
        Assert.Equal(selected, editor.Selection.Text);                   // with its selection as it was

        o.Vm.IsMenuOpen = true;
        o.Drain();
        o.SettingsButton.Focus();
        Key(o, System.Windows.Input.Key.Space);
        Assert.True(o.Vm.IsSettingsPage);
    });

    [Fact]
    public void Esc_ClosesAnOpenDropdown_OtherwiseThePageLeavesItToThePanel() => WpfTestApplication.Run(() =>
    {
        using var o = new Overview(5);
        o.OpenSettings();
        o.Size.Focus();
        o.Size.IsDropDownOpen = true;
        o.Drain();
        Key(o, System.Windows.Input.Key.Escape);
        Assert.False(o.Size.IsDropDownOpen);                    // 1. the dropdown
        Assert.True(o.Vm.IsSettingsPage);

        // 2. Not consumed here: the panel's own Esc (closing the panel) applies, as on the
        //    Translation, Quick Chat and Calendar settings pages. No Notes-only Esc = Back.
        Assert.False(Key(o, System.Windows.Input.Key.Escape));
        Assert.True(o.Vm.IsSettingsPage);
        Assert.False(o.Vm.IsMenuOpen);
    });

    // N7D: Back leaves the Settings page for the note the user was in; the overview was only
    // the way there, and keeps its search and scroll for the next time it opens.
    [Fact]
    public void Back_ReturnsToTheActiveNote_AsItWas_TheOverviewKeepsItsSearchAndScroll() => WpfTestApplication.Run(() =>
    {
        var notes = Enumerable.Range(0, 120).Select(index => new NoteDocument
        {
            Id = Guid.NewGuid(),
            Title = $"Note {index}",
            HasManualTitle = true,
            UpdatedAt = DateTimeOffset.Now.AddMinutes(-index),
            Blocks = new ObservableCollection<NoteBlock>([new TextNoteBlock
                { Text = string.Join("\n", Enumerable.Range(1, 60).Select(line => $"Note {index} line {line}")) }])
        }).ToList();
        using var o = new Overview(0, documents: notes);
        var active = o.Vm.ActiveNote;
        var page = Descendants(o.View).OfType<ScrollViewer>().First(viewer => viewer.Name == "NotePageScrollViewer");
        o.Vm.IsMenuOpen = false;
        o.Drain();
        page.ScrollToVerticalOffset(page.ScrollableHeight / 2);                // reading half-way down
        o.Drain();
        var reading = page.VerticalOffset;
        Assert.True(reading > 100, $"{reading}");

        o.Vm.IsMenuOpen = true;
        o.Drain();
        o.Search.Text = "Note 1";                                             // Note 1, 10–19, 100–119
        o.Drain();
        o.List.ScrollToVerticalOffset(o.List.ScrollableHeight / 2);
        o.Drain();
        var listOffset = o.List.VerticalOffset;

        o.Click(o.SettingsButton);
        Assert.True(o.Vm.IsSettingsPage);
        o.Click(o.Back);

        Assert.False(o.Vm.IsSettingsPage);
        Assert.False(o.Vm.IsMenuOpen);                                        // the note, not the overview
        Assert.False(o.Overlay.IsVisible);
        Assert.False(o.Page.IsVisible);
        Assert.Same(active, o.Vm.ActiveNote);
        Assert.Equal(reading, page.VerticalOffset, 1);                       // where the user was reading
        Assert.Equal("Back to the note", AutomationProperties.GetName(o.Back));

        o.Vm.IsMenuOpen = true;                                               // the overview, as it was left
        o.Drain();
        Assert.Equal("Note 1", o.Search.Text);
        Assert.Equal(listOffset, o.List.VerticalOffset, 1);
    });

    [Fact]
    public void Back_WithNoNoteToShow_FallsBackToTheOverview() => WpfTestApplication.Run(() =>
    {
        using var o = new Overview(3);
        o.OpenSettings();
        o.Vm.ActiveNote = null;                                               // no note could be shown
        o.Vm.BackToNoteCommand.Execute(null);
        o.Drain();
        Assert.False(o.Vm.IsSettingsPage);
        Assert.True(o.Vm.IsMenuOpen);
        Assert.True(o.Overlay.IsVisible);
    });

    [Fact]
    public void AnythingThatShowsANote_LeavesTheSettingsPage() => WpfTestApplication.Run(() =>
    {
        using var o = new Overview(4);
        var other = o.Vm.Notes.First(note => !ReferenceEquals(note, o.Vm.ActiveNote));

        // The overview, opened from the header, shows over the page; a note chosen there leaves it.
        o.OpenSettings();
        o.Vm.ToggleMenuCommand.Execute(null);
        o.Drain();
        Assert.True(o.Overlay.IsVisible);
        Assert.True(o.Page.IsVisible);
        Assert.True(Panel.GetZIndex(o.Overlay) > Panel.GetZIndex(o.Page));
        Assert.True(InteractionState.GetIsNavigationActive(o.SettingsButton));
        o.Vm.SelectNoteCommand.ExecuteAsync(other).GetAwaiter().GetResult();
        o.Drain();
        Assert.False(o.Vm.IsSettingsPage);
        Assert.False(o.Page.IsVisible);
        Assert.Same(other, o.Vm.ActiveNote);

        o.OpenSettings();                                       // the note already shown, chosen again
        o.Vm.SelectNoteCommand.ExecuteAsync(o.Vm.ActiveNote).GetAwaiter().GetResult();
        Assert.False(o.Vm.IsSettingsPage);

        o.OpenSettings();                                       // Ctrl+N
        o.Vm.NewNoteCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Assert.False(o.Vm.IsSettingsPage);

        o.OpenSettings();                                       // Ctrl+Shift+N
        o.Vm.NewTemporaryNoteCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        o.Drain();
        Assert.False(o.Vm.IsSettingsPage);
        Assert.False(o.Page.IsVisible);
    });

    // ------------------------------------------------------------------ the form

    [Theory]
    [InlineData(300, 500)]   // Side Standard: the controls fill the narrow column
    [InlineData(460, 300)]   // Top Standard
    [InlineData(560, 760)]   // Side Large
    [InlineData(720, 560)]   // Top Large
    public void TheControls_FillANarrowColumn_AndStopAt300InWiderPanels(double width, double height) => WpfTestApplication.Run(() =>
    {
        using var o = new Overview(3, width, height);
        o.OpenSettings();
        var column = (FrameworkElement)VisualTreeHelper.GetParent(o.Font);
        var maximum = (double)Application.Current.Resources["FloatingToolsSizeFormControlMaxWidth"];
        Assert.Equal(300, maximum);
        foreach (var combo in new[] { o.Font, o.Size, o.Alignment })
        {
            Assert.Equal(Math.Min(column.ActualWidth, maximum), combo.ActualWidth, 1);
            Assert.Equal(o.OnScreen(column).Left, o.OnScreen(combo).Left, 1);   // at the start edge
        }

        if (width <= 300) Assert.True(column.ActualWidth < maximum, $"narrow column: {column.ActualWidth}");
        else Assert.True(column.ActualWidth > maximum + 20, "wider panels leave the rest of the width open");
    });

    [Fact]
    public void TheFontList_ShowsAboutFiveRows_ThenScrolls_WithTheSelectedFontInView() => WpfTestApplication.Run(() =>
    {
        using var scope = new NotesDefaultsScope("Segoe UI", 11.25);
        using var o = new Overview(3, 300, 600);
        o.OpenSettings();
        o.Font.IsDropDownOpen = true;
        o.Drain();
        var list = DropDownList(o.Font);
        var popupBorder = (FrameworkElement)((Popup)o.Font.Template.FindName("PART_Popup", o.Font)).Child;
        Assert.True(popupBorder.ActualHeight <= 148.5, $"{popupBorder.ActualHeight}");
        // Room for exactly five rows (where the list stops when it opens at the selected font
        // decides whether five are whole or four and two halves).
        Assert.All(WhollyVisibleItems(o.Font), item => Assert.Equal(28, item.ActualHeight, 1));
        Assert.Equal(5 * 28, list.ViewportHeight, 1);
        Assert.True(WhollyVisibleItems(o.Font).Count >= 4);
        Assert.True(list.ScrollableHeight > 0);
        Assert.Equal(Visibility.Visible, list.ComputedVerticalScrollBarVisibility);
        Assert.Contains(WhollyVisibleItems(o.Font), item => Equals(item.Content, "Segoe UI")); // the selected font, in view

        var before = list.VerticalOffset;
        list.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120) { RoutedEvent = UIElement.MouseWheelEvent });
        o.Drain();
        Assert.True(list.VerticalOffset > before, "the wheel scrolls the list");
        Assert.True(o.Font.IsDropDownOpen, "…which stays open (its own scrolling never closes it)");
        o.Font.IsDropDownOpen = false;
        o.Drain();

        // The keyboard: Down then Enter chooses the next size; Esc closes without choosing.
        o.Size.Focus();
        o.Size.IsDropDownOpen = true;
        o.Drain();
        Assert.True(WhollyVisibleItems(o.Size).Count <= 5);
        var next = o.Vm.Defaults.FontSizeChoices.SkipWhile(choice => choice.Points != 11.25).Skip(1).First().Points;
        Key(o, System.Windows.Input.Key.Down);
        Key(o, System.Windows.Input.Key.Enter);
        Assert.False(o.Size.IsDropDownOpen);
        Assert.Equal(next, NotesTextDefaults.Shared.Value.Points);
        o.Size.IsDropDownOpen = true;
        o.Drain();
        Key(o, System.Windows.Input.Key.Escape);
        Assert.False(o.Size.IsDropDownOpen);
        Assert.Equal(next, NotesTextDefaults.Shared.Value.Points);
    });

    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void TheSettings_ShowTheSavedValues_ApplyLive_AndResetReturnsTheBuiltIns(string theme) => WpfTestApplication.RunInTheme(theme, () =>
    {
        using var scope = new NotesDefaultsScope("Segoe UI", 11.25);
        using var o = new Overview(3);
        o.OpenSettings();
        Assert.Equal("Segoe UI", o.Font.SelectedItem);
        Assert.Equal(11.25, o.Size.SelectedValue);
        Assert.Equal(NoteParagraphAlignment.Auto, o.Alignment.SelectedValue);
        Assert.False(o.Reset.IsEnabled);

        o.Size.SelectedValue = 14d;
        o.Alignment.SelectedValue = NoteParagraphAlignment.Center;
        o.Drain();
        Assert.Equal(new NoteTextDefaults("Segoe UI", 14, NoteParagraphAlignment.Center), NotesTextDefaults.Shared.Value);
        Assert.True(o.Reset.IsEnabled);
        o.Click(o.Reset);
        Assert.Equal(NoteTextDefaults.BuiltIn, NotesTextDefaults.Shared.Value);
        Assert.Equal(11.25, o.Size.SelectedValue);
        Assert.False(o.Reset.IsEnabled);
    });

    // ------------------------------------------------------------------ list rows

    private static readonly string[] MixedTitles =
    [
        "תוספות ותיקונים נוספים",
        "Time Dilation",
        "10/09 באגים",
        "AGENTBRIDGE שיפורים ופיצ'רים",
        "123 בדיקה test",
        "Meeting",
        "Meeting",
        "A long English title that will certainly not fit beside the date in a side panel"
    ];

    private static List<NoteDocument> Rows()
    {
        var now = DateTimeOffset.Now;
        return MixedTitles.Select((title, index) => new NoteDocument
        {
            Id = Guid.NewGuid(),
            Title = title,
            HasManualTitle = true,
            UpdatedAt = index switch { 0 => now, 5 => now.AddDays(-3), 6 => now.AddYears(-1), _ => now.AddDays(-index - 10) },
            Blocks = new ObservableCollection<NoteBlock>([new TextNoteBlock { Text = title }])
        }).ToList();
    }

    private sealed record Row(TextBlock Title, TextBlock Date, Button Actions, Button RowButton);

    private static List<Row> RowsOf(Overview o) =>
        Descendants(o.List).OfType<Button>().Where(button => button.Name == "NoteRowButton").Select(button =>
        {
            var row = (FrameworkElement)VisualTreeHelper.GetParent(VisualTreeHelper.GetParent(button)); // the row grid
            return new Row(
                Descendants(button).OfType<TextBlock>().Single(text => text.Name == "NoteRowTitle"),
                Descendants(button).OfType<TextBlock>().Single(text => text.Name == "NoteRowModified"),
                Descendants(row).OfType<Button>().Single(other => other.Name == "NoteActionsButton"),
                button);
        }).ToList();

    /// <summary>
    /// On screen, the edge before each character of the title in reading order, then the edge
    /// after the last one (so the smallest and largest are where the text's ink begins and ends).
    /// </summary>
    private static List<double> CharacterEdges(Overview o, TextBlock title)
    {
        var edges = new List<double>();
        var position = title.ContentStart.GetInsertionPosition(LogicalDirection.Forward);
        for (var index = 0; index < title.Text.Length && position is not null; index++)
        {
            edges.Add(OnScreenX(o, title, position.GetCharacterRect(LogicalDirection.Forward)));
            position = position.GetPositionAtOffset(1, LogicalDirection.Forward);
        }

        if (position is not null) edges.Add(OnScreenX(o, title, position.GetCharacterRect(LogicalDirection.Backward)));
        return edges;
    }

    private static double OnScreenX(Overview o, TextBlock title, Rect rect) =>
        title.TransformToAncestor(o.Window).Transform(rect.TopLeft).X;

    /// <summary>On screen, where the title's text begins and ends (every character edge, both sides).</summary>
    private static (double Left, double Right) Ink(Overview o, TextBlock title)
    {
        var edges = new List<double>();
        var position = title.ContentStart.GetInsertionPosition(LogicalDirection.Forward);
        for (var index = 0; index <= title.Text.Length && position is not null; index++)
        {
            edges.Add(OnScreenX(o, title, position.GetCharacterRect(LogicalDirection.Forward)));
            edges.Add(OnScreenX(o, title, position.GetCharacterRect(LogicalDirection.Backward)));
            position = position.GetPositionAtOffset(1, LogicalDirection.Forward);
        }

        return (edges.Min(), edges.Max());
    }

    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void EveryRow_HasOneStructure_TitleColumn_DateColumn_FixedMenu_WhateverTheTitlesLanguage(string theme) => WpfTestApplication.RunInTheme(theme, () =>
    {
        using var o = new Overview(0, 340, 560, Rows()); // wide enough for the short titles to fit
        var rows = RowsOf(o);
        Assert.Equal(MixedTitles.Length, rows.Count);

        // Fixed columns: every title column, every date column, every ⋯ at the same place.
        var first = rows[0];
        foreach (var row in rows)
        {
            Assert.Equal(o.OnScreen(first.Title).Left, o.OnScreen(row.Title).Left, 1);
            Assert.Equal(o.OnScreen(first.Title).Right, o.OnScreen(row.Title).Right, 1);
            Assert.Equal(o.OnScreen(first.Date).Left, o.OnScreen(row.Date).Left, 1);
            Assert.Equal(o.OnScreen(first.Date).Right, o.OnScreen(row.Date).Right, 1);
            Assert.Equal(o.OnScreen(first.Actions).Left, o.OnScreen(row.Actions).Left, 1);
            Assert.Equal(o.OnScreen(first.Actions).Width, o.OnScreen(row.Actions).Width, 1);
            Assert.True(o.OnScreen(row.Title).Right <= o.OnScreen(row.Date).Left + 0.5);   // [ title  date  ⋯ ]
            Assert.True(o.OnScreen(row.Date).Right <= o.OnScreen(row.Actions).Left + 0.5);
            Assert.Equal(11, row.Date.FontSize);
            Assert.False(string.IsNullOrWhiteSpace(row.Date.Text));
            Assert.DoesNotContain("אוק", row.Date.Text);                                   // English interface, English dates
        }

        // Each title reads in its own direction, and starts at the interface's start edge.
        foreach (var row in rows.Where(row => row.Title.Text.Length < 30))
        {
            var ink = Ink(o, row.Title);
            Assert.True(ink.Left - o.OnScreen(row.Title).Left < 3, $"'{row.Title.Text}' starts at the left edge");
        }

        var hebrew = rows.Single(row => row.Title.Text.StartsWith("תוספות", StringComparison.Ordinal));
        Assert.Equal(FlowDirection.RightToLeft, hebrew.Title.FlowDirection);
        var h = CharacterEdges(o, hebrew.Title);
        Assert.True(h[0] > h[6], "Hebrew reads right to left");
        var english = rows.Single(row => row.Title.Text == "Time Dilation");
        var e = CharacterEdges(o, english.Title);
        Assert.True(e[0] < e[5], "English reads left to right");
        var dated = rows.Single(row => row.Title.Text.StartsWith("10/09", StringComparison.Ordinal));
        var d = CharacterEdges(o, dated.Title);
        Assert.True(d[0] > d[6], "'10/09' comes first, at the right of 'באגים' in a Hebrew line");
        Assert.True(d[0] < d[1], "…and its digits still read left to right");
        var bridge = rows.Single(row => row.Title.Text.StartsWith("AGENTBRIDGE", StringComparison.Ordinal));
        var b = CharacterEdges(o, bridge.Title);
        Assert.Equal(FlowDirection.LeftToRight, bridge.Title.FlowDirection);
        Assert.True(b[0] < b[12] && b[12] > b[18], "AGENTBRIDGE first, then the Hebrew words reading right to left");
        var digits = rows.Single(row => row.Title.Text.StartsWith("123", StringComparison.Ordinal));
        var g = CharacterEdges(o, digits.Title);
        Assert.True(g[0] > g[4] && g[10] < g[4] && g[10] < g[13], "'123' then 'בדיקה' then 'test', each readable");

        var longTitle = rows.Single(row => row.Title.Text.StartsWith("A long", StringComparison.Ordinal));
        Assert.Equal(TextTrimming.CharacterEllipsis, longTitle.Title.TextTrimming);
        Assert.True(longTitle.Title.DesiredSize.Width <= o.OnScreen(longTitle.Title).Width + 0.5);

        // Duplicate titles are told apart by their dates; the active note is the selected row.
        var meetings = rows.Where(row => row.Title.Text == "Meeting").ToList();
        Assert.NotEqual(meetings[0].Date.Text, meetings[1].Date.Text);
        Assert.Single(rows, row => InteractionState.GetIsSelected(row.RowButton));
        Assert.Equal("Modified " + rows[0].Date.Text, AutomationProperties.GetName(rows[0].Date));
    });

    /// <summary>
    /// At the Standard panel width the long Hebrew title is cut off. The ellipsis has no
    /// character positions, so the start edge is judged from the rendered pixels.
    /// </summary>
    [Theory]
    [InlineData("Dark", false)]
    [InlineData("Dark", true)]
    [InlineData("Light", false)]
    [InlineData("Light", true)]
    public void ATruncatedHebrewTitle_IsDrawnFromTheInterfacesStartEdge(string theme, bool mirrored) => WpfTestApplication.RunInTheme(theme, () =>
    {
        using var o = new Overview(0, 300, 560, Rows());
        if (mirrored) o.Vm.UiFlowDirection = FlowDirection.RightToLeft;
        o.Drain();
        var title = RowsOf(o)[0].Title;
        var full = new TextBlock
        {
            Text = title.Text, FontFamily = title.FontFamily, FontSize = title.FontSize,
            FontWeight = title.FontWeight, FlowDirection = title.FlowDirection
        };
        full.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Assert.True(full.DesiredSize.Width > title.ActualWidth, "the title is meant to be cut off here");

        var column = o.OnScreen(title);
        var drawn = DrawnColumns(o, column);
        var characters = Ink(o, title);
        if (mirrored)
        {
            Assert.InRange(column.Right - drawn.Right, -1, 3);
            Assert.True(characters.Left - drawn.Left > 4, "an ellipsis is drawn past the last character");
        }
        else
        {
            // Right to left text in a left to right interface: the ellipsis is at the start edge.
            Assert.InRange(drawn.Left - column.Left, -1, 3);
            Assert.True(characters.Left - drawn.Left > 4, "an ellipsis is drawn before the text");
        }
    });

    /// <summary>The first and last pixel columns (window coordinates) drawn inside an area.</summary>
    private static (double Left, double Right) DrawnColumns(Overview o, Rect area)
    {
        var view = o.View;
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth), (int)Math.Ceiling(view.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(view);
        var stride = bitmap.PixelWidth * 4;
        var pixels = new byte[stride * bitmap.PixelHeight];
        bitmap.CopyPixels(pixels, stride, 0);
        int left = (int)Math.Floor(area.Left), right = (int)Math.Ceiling(area.Right);
        int top = (int)Math.Ceiling(area.Top), bottom = (int)Math.Floor(area.Bottom);
        var background = top * stride + left * 4;
        var drawn = Enumerable.Range(left, right - left).Where(x => Enumerable.Range(top, bottom - top).Any(y =>
        {
            var at = y * stride + x * 4;
            return Math.Abs(pixels[at] - pixels[background]) + Math.Abs(pixels[at + 1] - pixels[background + 1])
                + Math.Abs(pixels[at + 2] - pixels[background + 2]) > 60;
        })).ToList();
        Assert.NotEmpty(drawn);
        return (drawn[0], drawn[^1] + 1);
    }

    [Fact]
    public void ARightToLeftInterface_MirrorsEveryRowTogether_NeverRowByRow() => WpfTestApplication.Run(() =>
    {
        using var o = new Overview(0, 460, 560, Rows()); // wide enough for the short titles to fit
        o.Vm.UiFlowDirection = FlowDirection.RightToLeft;          // the future Hebrew interface
        o.Drain();
        var rows = RowsOf(o);
        var first = rows[0];
        foreach (var row in rows)
        {
            Assert.True(o.OnScreen(row.Actions).Right <= o.OnScreen(row.Date).Left + 0.5, "[ ⋯ date title ]");
            Assert.True(o.OnScreen(row.Date).Right <= o.OnScreen(row.Title).Left + 0.5);
            Assert.Equal(o.OnScreen(first.Actions).Left, o.OnScreen(row.Actions).Left, 1);
            Assert.Equal(o.OnScreen(first.Date).Right, o.OnScreen(row.Date).Right, 1);
        }

        foreach (var row in rows.Where(row => row.Title.Text.Length < 30))
        {
            var ink = Ink(o, row.Title);
            Assert.True(o.OnScreen(row.Title).Right - ink.Right < 3, $"'{row.Title.Text}' starts at the right edge");
        }

        var english = rows.Single(row => row.Title.Text == "Time Dilation");
        Assert.Equal(FlowDirection.LeftToRight, english.Title.FlowDirection);   // content keeps its own direction
        var e = CharacterEdges(o, english.Title);
        Assert.True(e[0] < e[5]);
    });

    // ------------------------------------------------------------------ rename

    [Fact]
    public void RenameFromTheActionsMenu_PutsTheKeyboardInTheRenameBox_AndTypingRenames() => WpfTestApplication.Run(() =>
    {
        // Found by the N7 real-input flow (it was so before N7 too): the rename began, but the
        // list was rebuilt for the note's IsRenaming flag and the new rename box never took the
        // keyboard, which stayed in the note's text.
        using var o = new Overview(3);
        var note = o.Vm.Notes.First();
        var rows = Descendants(o.List).OfType<ItemsControl>().First();
        var resets = 0;
        rows.ItemContainerGenerator.ItemsChanged += (_, _) => resets++;
        var actions = Descendants(o.List).OfType<Button>().First(button => button.Name == "NoteActionsButton" && ReferenceEquals(button.DataContext, note));
        actions.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        o.Drain();
        Assert.True(actions.ContextMenu!.IsOpen);
        var rename = actions.ContextMenu.Items.OfType<MenuItem>().First(item => Equals(item.Header, "Rename"));
        // The menu item's own click path: it closes the menu (which hands the keyboard back) first.
        ((IInvokeProvider)new MenuItemAutomationPeer(rename).GetPattern(PatternInterface.Invoke)).Invoke();
        o.Drain();
        o.Drain();

        Assert.True(note.IsRenaming);
        Assert.Equal(0, resets);                                     // the rows stay; the box shows in place
        var box = Assert.IsAssignableFrom<TextBox>(Keyboard.FocusedElement);
        Assert.Same(note, box.DataContext);
        Assert.Equal(box.Text.Length, box.SelectionLength);          // the whole name, ready to replace

        box.SelectedText = "Renamed";
        InputManager.Current.ProcessInput(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(o.Window)!, 0, System.Windows.Input.Key.Enter)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent, Source = box });
        o.Drain();
        Assert.Equal("Renamed", note.Title);
        Assert.True(note.HasManualTitle);
        Assert.False(note.IsRenaming);
    });
}
