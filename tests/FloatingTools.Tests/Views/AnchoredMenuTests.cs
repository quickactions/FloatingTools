using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Languages;
using FloatingTools.App.Services.Operations;
using FloatingTools.App.SharedUi.Controls;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;
using FloatingTools.Tests.Services.Operations;
using FloatingTools.Tests.ViewModels;

namespace FloatingTools.Tests.Views;

/// <summary>
/// Menus opened from a control: the shared menu item can show a submenu (its template has the
/// popup WPF needs — without it "Add to Notes" in Translation opened nothing), the anchored menu
/// marks its origin open from opening until it closes for any reason, and closes with its origin.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class AnchoredMenuTests
{
    [Fact]
    public void TheSharedMenuItem_ShowsItsSubmenu_TheDestinationChoices_OneHandoffPerChoice() => WpfTestApplication.Run(() =>
    {
        var (window, origin) = Show();
        try
        {
            var source = new Source { Last = new NoteHandoffTarget(Guid.NewGuid(), "Groceries") };
            var item = SharedItem("Add to Notes");
            NotesDestinationMenu.SetSource(item, source);
            var menu = SharedMenu(item);

            AnchoredMenu.Open(menu, origin);
            Drain();
            item.IsSubmenuOpen = true;
            Drain();

            var popup = Assert.IsType<Popup>(item.Template.FindName("PART_Popup", item));
            Assert.True(popup.IsOpen, "the submenu is shown");
            var choices = item.Items.Cast<MenuItem>().ToList();
            Assert.Equal(["Add to “Groceries”", "New note"], choices.Select(choice => (string)choice.Header));
            Assert.All(choices, choice => Assert.True(choice.IsVisible));

            choices[1].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Drain();
            Assert.Equal([(Guid?)null], source.Added); // exactly one handoff, for the choice made
            menu.IsOpen = false;
            Drain();
            Assert.Single(source.Added);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void AnAnchoredMenu_MarksItsOriginOpen_UntilItCloses_AndClosesWithItsOrigin() => WpfTestApplication.Run(() =>
    {
        var (window, origin) = Show();
        try
        {
            var menu = SharedMenu(SharedItem("One"));
            AnchoredMenu.Open(menu, origin);
            Drain();
            Assert.True(menu.IsOpen);
            Assert.Same(origin, menu.PlacementTarget);
            Assert.True(InteractionState.GetIsMenuOpen(origin));

            menu.IsOpen = false; // a choice, Escape or an outside click all close it this way
            Assert.True(WaitFor(() => !InteractionState.GetIsMenuOpen(origin)), "closed: the origin is no longer open");

            // Reopened, then its origin is hidden (its panel or tool hidden): the menu goes too.
            AnchoredMenu.Open(menu, origin);
            Drain();
            Assert.True(InteractionState.GetIsMenuOpen(origin));
            origin.Visibility = Visibility.Collapsed;
            Drain();
            Assert.False(menu.IsOpen);
            Assert.True(WaitFor(() => !InteractionState.GetIsMenuOpen(origin)));

            // And when its origin is removed (its item deleted, the conversation switched).
            origin.Visibility = Visibility.Visible;
            Drain();
            AnchoredMenu.Open(menu, origin);
            Drain();
            Assert.True(menu.IsOpen);
            ((Panel)origin.Parent).Children.Remove(origin);
            Drain();
            Assert.False(menu.IsOpen);
            Assert.True(WaitFor(() => !InteractionState.GetIsMenuOpen(origin)));
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void TranslationMoreActions_AddToNotes_OpensTheDestinationsOnTheFirstClick_OneHandoff() => WpfTestApplication.Run(() =>
    {
        var handoff = new TranslationCaptureWorkflowTests.RecordingHandoff();
        var viewModel = TranslationViewModel(handoff);
        var view = new TranslationToolView { DataContext = viewModel };
        var window = new Window
        {
            Content = view, Width = 380, Height = 640, Left = -10_000, Top = -10_000,
            ShowInTaskbar = false, ShowActivated = false, WindowStyle = WindowStyle.None
        };
        window.Show();
        try
        {
            Drain();
            viewModel.Items[0].ToggleActionsCommand.Execute(null); // the entry's actions, as a click on it shows them
            Drain();
            var more = Descendants<Button>(view).First(button =>
                System.Windows.Automation.AutomationProperties.GetName(button) == "More translation actions" && button.IsVisible);

            more.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Drain();
            var menu = more.ContextMenu!;
            Assert.True(menu.IsOpen, "one click opens the actions");
            Assert.True(InteractionState.GetIsMenuOpen(more));
            var addToNotes = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Add to Notes"));
            Assert.Equal(Visibility.Visible, addToNotes.Visibility);
            Assert.Equal(MenuItemRole.SubmenuHeader, addToNotes.Role);

            addToNotes.IsSubmenuOpen = true;
            Drain();
            Assert.True(((Popup)addToNotes.Template.FindName("PART_Popup", addToNotes)).IsOpen, "its destinations are shown");
            var newNote = addToNotes.Items.OfType<MenuItem>().Single(item => Equals(item.Header, NotesDestinationMenu.NewNoteHeader));
            Assert.Empty(handoff.Notes); // nothing until a choice
            newNote.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.True(WaitFor(() => handoff.Notes.Count > 0));
            Assert.Equal(["שלום עולם\n[en] שלום עולם"], handoff.Notes); // the entry (original and translation), once
        }
        finally
        {
            window.Close();
        }
    });

    // ------------------------------------------------------------------ helpers

    private static TranslationToolViewModel TranslationViewModel(IToolHandoff handoff)
    {
        var settings = new AppSettings();
        var savedWords = new SavedWordsService(new InMemorySavedWordsStore());
        var frequentWords = new FrequentWordsService(new InMemoryFrequentWordsStore());
        Wait(savedWords.InitializeAsync());
        Wait(frequentWords.InitializeAsync());
        var viewModel = new TranslationToolViewModel(
            new RequestRecordingTranslationService(),
            new InMemoryTranslationHistoryStore(),
            new NullClipboardService(),
            savedWords,
            new NullSavedWordsExportService(),
            frequentWords,
            appSettings: settings,
            languagePreferences: new LanguagePreferencesService(settings),
            toolHandoff: handoff);
        Assert.True(viewModel.ReceiveText("שלום עולם").Succeeded);
        Wait(viewModel.SendCommand.ExecuteAsync(null));
        Assert.Single(viewModel.Items);
        return viewModel;
    }

    private static (Window Window, Button Origin) Show()
    {
        var origin = new Button { Content = "Actions", Width = 80, Height = 24 };
        var window = new Window
        {
            Content = new StackPanel { Children = { origin } },
            Width = 240, Height = 200, Left = -10_000, Top = -10_000,
            ShowInTaskbar = false, ShowActivated = false, WindowStyle = WindowStyle.None
        };
        window.Show();
        Drain();
        return (window, origin);
    }

    private static MenuItem SharedItem(string header)
    {
        var item = new MenuItem { Header = header };
        item.SetResourceReference(FrameworkElement.StyleProperty, "FloatingToolsSharedMenuItemStyle");
        return item;
    }

    private static ContextMenu SharedMenu(params MenuItem[] items)
    {
        var menu = new ContextMenu();
        menu.SetResourceReference(FrameworkElement.StyleProperty, "FloatingToolsSharedContextMenuStyle");
        foreach (var item in items) menu.Items.Add(item);
        return menu;
    }

    internal static bool WaitFor(Func<bool> condition)
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && stopwatch.Elapsed < TimeSpan.FromSeconds(2))
        {
            var frame = new DispatcherFrame();
            var tick = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(20) };
            tick.Tick += (_, _) =>
            {
                tick.Stop();
                frame.Continue = false;
            };
            tick.Start();
            Dispatcher.PushFrame(frame);
        }

        return condition();
    }

    private static void Wait(Task task)
    {
        var frame = new DispatcherFrame();
        task.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
        if (!task.IsCompleted) Dispatcher.PushFrame(frame);
        task.GetAwaiter().GetResult();
    }

    private static void Drain() =>
        Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => { }));

    internal static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    private sealed class Source : INotesDestinationSource
    {
        public NoteHandoffTarget? Last { get; set; }
        public List<Guid?> Added { get; } = [];
        public NoteHandoffTarget? LastOpenedNote => Last;

        public Task AddToNotesAsync(Guid? appendTo)
        {
            Added.Add(appendTo);
            return Task.CompletedTask;
        }
    }
}
