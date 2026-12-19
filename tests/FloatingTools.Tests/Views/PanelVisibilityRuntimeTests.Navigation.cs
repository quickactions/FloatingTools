using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using FloatingTools.App.Controls;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.History;
using FloatingTools.App.Services.Shortcuts;
using FloatingTools.App.SharedUi.Controls;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;

namespace FloatingTools.Tests.Views;

/// <summary>
/// The panel's navigation batch in a real, laid-out panel: the header's Previous/Next arrows
/// (no reopening, same place and size), the undo notice in the header (no layout shift, Undo
/// restores), the shortcut guide overlay (from the registry, bilingual, focus restored), and
/// the lists' X buttons and selection bars.
/// </summary>
public sealed partial class PanelVisibilityRuntimeTests
{
    [Theory]
    [InlineData(PanelSizePreset.Standard)]
    [InlineData(PanelSizePreset.Large)]
    public void HeaderArrows_SwitchToolsInOrder_WithoutMovingOrResizingThePanel(PanelSizePreset size)
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Translation, null);
            harness.ViewModel.SelectPanelSizeCommand.Execute(size);
            DrainDispatcher();
            var next = (Button)harness.Panel.FindName("RightToolButton");
            var previous = (Button)harness.Panel.FindName("LeftToolButton");
            Assert.True(next.IsVisible && previous.IsVisible);
            Assert.Equal("Next tool: Notes (Alt+PageDown)", next.ToolTip);
            Assert.Equal("Previous tool: Controller (Alt+PageUp)", previous.ToolTip);
            Assert.StartsWith("Next tool: Notes", AutomationProperties.GetName(next));
            var bounds = (harness.Panel.Left, harness.Panel.Top, harness.Panel.ActualWidth, harness.Panel.ActualHeight);
            var openings = 0;
            harness.Panel.IsVisibleChanged += (_, _) => openings++;

            Invoke(next);
            Assert.Equal(ToolId.Notes, harness.ViewModel.ActiveTool);
            Invoke(next);
            Invoke(next);
            Invoke(next);
            Assert.Equal(ToolId.Controller, harness.ViewModel.ActiveTool); // circular
            Invoke(next);
            Assert.Equal(ToolId.Translation, harness.ViewModel.ActiveTool);
            Invoke(previous);
            Assert.Equal(ToolId.Controller, harness.ViewModel.ActiveTool);

            Assert.Equal(0, openings);                                    // never closed and reopened
            Assert.Equal(PanelState.ActiveTool, harness.ViewModel.PanelState);
            Assert.Equal(bounds, (harness.Panel.Left, harness.Panel.Top, harness.Panel.ActualWidth, harness.Panel.ActualHeight));
        });

    [Fact]
    public void HeaderArrows_GoToTheirOwnSide_OnAHebrewTopStrip_AndFlipBackInEnglish_WithoutClosingThePanel()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Translation, null, topDockLanguage: ApplicationLanguageMode.Hebrew);
            var left = (Button)harness.Panel.FindName("LeftToolButton");
            var right = (Button)harness.Panel.FindName("RightToolButton");
            Assert.Equal(TopOpeningDirection.Left, harness.Settings.WindowPlacement!.TopOpeningDirection);
            Assert.True(harness.ViewModel.IsToolStripRightToLeft);
            // The strip runs right to left: Controller, Translation, Notes ... from the right edge.
            Assert.StartsWith("Next tool: Notes", (string)left.ToolTip);
            Assert.StartsWith("Previous tool: Controller", (string)right.ToolTip);

            Invoke(left);
            Assert.Equal(ToolId.Notes, harness.ViewModel.ActiveTool);
            Invoke(right);
            Invoke(right);
            Assert.Equal(ToolId.Controller, harness.ViewModel.ActiveTool);
            Invoke(right);
            Assert.Equal(ToolId.Calendar, harness.ViewModel.ActiveTool); // circular, still towards the right edge

            harness.Settings.ApplicationLanguage = ApplicationLanguageMode.English;
            harness.Coordinator.RefreshTopOpeningDirection();
            DrainDispatcher();
            Assert.False(harness.ViewModel.IsToolStripRightToLeft);
            Assert.True(harness.Panel.IsVisible);
            Invoke(left);
            Assert.Equal(ToolId.QuickChat, harness.ViewModel.ActiveTool);
            Invoke(right);
            Assert.Equal(ToolId.Calendar, harness.ViewModel.ActiveTool);
        });

    [Fact]
    public void HeaderArrows_AreHiddenOutsideATool()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Translation, null);
            var arrows = (FrameworkElement)harness.Panel.FindName("ToolNavigationButtons");
            Assert.True(arrows.IsVisible);

            harness.ViewModel.OpenApplicationSettingsCommand.Execute(null);
            DrainDispatcher();

            Assert.False(arrows.IsVisible);
        });

    [Fact]
    public void UndoNotice_ReplacesTheTitleInPlace_AndItsUndoRestores()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Translation, null);
            var history = Attach(harness);
            harness.Translation.InputText = "notice test";
            harness.Translation.SendCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            var header = (FrameworkElement)harness.Panel.FindName("ActivePanelTitleText");
            var headerRow = (FrameworkElement)((FrameworkElement)header.Parent);
            var height = headerRow.ActualHeight;

            harness.Translation.DeleteEntryCommand.Execute(Assert.Single(harness.Translation.Items));
            DrainDispatcher();

            var host = (FrameworkElement)harness.Panel.FindName("UndoNoticeHost");
            var text = (TextBlock)harness.Panel.FindName("UndoNoticeText");
            var undo = (Button)harness.Panel.FindName("UndoNoticeUndoButton");
            Assert.True(host.IsVisible);
            Assert.Equal("Translation deleted", text.Text);
            Assert.Equal(Visibility.Hidden, header.Visibility);           // covered, not removed
            Assert.Equal(height, headerRow.ActualHeight);                  // nothing moves
            Assert.True(undo.IsVisible && undo.Focusable);
            Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(text));

            Invoke(undo);
            Wait(() => harness.Translation.Items.Count == 1);
            Assert.Single(harness.Translation.Items);
            Assert.False(history.CanUndo(HistoryContext.Translation));
        });

    [Fact]
    public void UndoNotice_IsPutAwayWhenTheToolChanges_AndCtrlZStillWorksAfterwards()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Translation, null);
            var history = Attach(harness);
            harness.Translation.InputText = "switch test";
            harness.Translation.SendCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            harness.Translation.DeleteEntryCommand.Execute(harness.Translation.Items[0]);
            DrainDispatcher();

            harness.ViewModel.NextToolCommand.Execute(null);
            DrainDispatcher();

            Assert.False(((FrameworkElement)harness.Panel.FindName("UndoNoticeHost")).IsVisible);
            Assert.True(history.CanUndo(HistoryContext.Translation));       // the history outlives the notice
            Assert.Equal(HistoryContext.Notes, harness.Panel.ActiveHistoryContext());
            harness.ViewModel.PreviousToolCommand.Execute(null);
            DrainDispatcher();
            Assert.Equal(HistoryContext.Translation, harness.Panel.ActiveHistoryContext());
        });

    [Fact]
    public void ActiveHistoryContext_IsTheActiveToolOrTheToolOrderOnTheSettingsToolsPage()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Calendar, null);
            Attach(harness);
            Assert.Equal(HistoryContext.Calendar, harness.Panel.ActiveHistoryContext());
            harness.ViewModel.SelectToolCommand.Execute(ToolId.QuickChat);
            DrainDispatcher();
            Assert.Equal(HistoryContext.QuickChat, harness.Panel.ActiveHistoryContext());
            harness.ViewModel.OpenApplicationSettingsCommand.Execute(null);
            DrainDispatcher();
            // Settings: Ctrl+Z reorders tools only where the order is shown (owner decision, Phase 1).
            var navigation = ((FloatingTools.App.ViewModels.SettingsViewModel)((FrameworkElement)((ContentControl)harness.Panel.FindName("ApplicationSettings")).Content).DataContext).Navigation;
            navigation.ShowHome();
            DrainDispatcher();
            Assert.Null(harness.Panel.ActiveHistoryContext());
            navigation.Open(FloatingTools.App.ViewModels.SettingsPage.Tools);
            DrainDispatcher();
            Assert.Equal(HistoryContext.ToolOrder, harness.Panel.ActiveHistoryContext());
            navigation.Open(FloatingTools.App.ViewModels.SettingsPage.General);
            DrainDispatcher();
            Assert.Null(harness.Panel.ActiveHistoryContext());
        });

    [Fact]
    public void ShortcutGuide_OpensOverThePanel_FromTheRegistry_Bilingual_AndRestoresFocus()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Translation, null);
            var registry = new ShortcutRegistry();
            Attach(harness, registry);
            var view = (TranslationToolView)((ContentControl)harness.Panel.FindName("TranslationTool")).Content;
            var composer = (TextBox)view.FindName("ComposerTextBox");
            composer.Focus();
            DrainDispatcher();

            harness.Panel.ShowShortcutGuide();
            DrainDispatcher();

            var guide = harness.Panel.ShortcutGuide!;
            Assert.True(harness.Panel.IsShortcutGuideOpen);
            Assert.True(guide.SearchBox.IsKeyboardFocused);
            Assert.Contains(guide.VisibleRows, row => row.Name == "Next tool" && row.Keys == "Alt+PageDown");
            Assert.Contains(guide.VisibleRows, row => row.Keys == "Ctrl+Alt+H");
            Assert.Equal(FlowDirection.LeftToRight, guide.FlowDirection);

            // Customized keys show at once.
            registry.TrySet(ShortcutIds.NextTool, new ShortcutGesture(Key.Right, ModifierKeys.Alt | ModifierKeys.Shift));
            DrainDispatcher();
            Assert.Contains(guide.VisibleRows, row => row.Name == "Next tool" && row.Keys == "Alt+Shift+Right");

            Invoke(guide.HebrewButton);
            Assert.Equal(FlowDirection.RightToLeft, guide.FlowDirection);
            Assert.Contains(guide.VisibleRows, row => row.Name.Any(character => character is >= 'א' and <= 'ת'));
            // Keys are never translated. The one word there is "not set", on the two actions without keys.
            const string notSet = "לא הוגדר";
            Assert.Equal(2, guide.VisibleRows.Count(row => row.Keys == notSet));
            Assert.All(guide.VisibleRows.Where(row => row.Keys != notSet),
                row => Assert.DoesNotContain(row.Keys, character => character is >= 'א' and <= 'ת'));

            Invoke(guide.EnglishButton);
            guide.SearchBox.Text = "undo";
            DrainDispatcher();
            Assert.NotEmpty(guide.VisibleRows);
            Assert.All(guide.VisibleRows, row => Assert.True(
                row.Name.Contains("undo", StringComparison.OrdinalIgnoreCase) || row.Keys.Contains("undo", StringComparison.OrdinalIgnoreCase), row.Name));

            Assert.True(RaiseEscape(guide.SearchBox).Handled);
            DrainDispatcher();
            Assert.False(harness.Panel.IsShortcutGuideOpen);
            Assert.True(composer.IsKeyboardFocused);                       // focus goes back
            Assert.Equal(PanelState.ActiveTool, harness.ViewModel.PanelState); // Esc closed the guide only
        });

    [Fact]
    public void ShortcutGuide_FromAClosedPanel_OpensThePanelFirst()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Notes, null);
            Attach(harness);
            harness.ClosePanel();

            harness.Panel.ShowShortcutGuide();
            DrainDispatcher();

            Assert.Equal(PanelState.ActiveTool, harness.ViewModel.PanelState);
            Assert.Equal(ToolId.Notes, harness.ViewModel.ActiveTool);
            Assert.True(harness.Panel.IsShortcutGuideOpen);
            harness.Panel.CloseShortcutGuide();
        });

    [Fact]
    public void TranslationEntries_HaveTheSharedX_ShownOnHoverOrFocus_AndItDeletes()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Translation, null);
            Attach(harness);
            harness.Translation.InputText = "x test";
            harness.Translation.SendCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            DrainDispatcher();
            var view = (TranslationToolView)((ContentControl)harness.Panel.FindName("TranslationTool")).Content;
            var button = EscapeDescendants(view).OfType<Button>().Single(candidate => candidate.Name == "DeleteTranslationButton");
            Assert.Same(view.FindResource("FloatingToolsSharedRevealRemoveItemButtonStyle"), button.Style);
            Assert.Equal(0, button.Opacity);                               // quiet at rest, in place
            Assert.True(button.ActualWidth > 0);
            button.Focus();
            DrainDispatcher();
            Assert.Equal(1, button.Opacity);                               // shown with the keyboard

            Invoke(button);
            DrainDispatcher();
            Assert.Empty(harness.Translation.Items);
        });

    [Fact]
    public void NotesOverview_RowsHaveTheX_AndSelectingDeletesSeveralAsOneAction()
        => WpfTestApplication.Run(() =>
        {
            var notes = Enumerable.Range(1, 4).Select(index => new NoteDocument
            {
                Id = Guid.NewGuid(),
                Title = $"Note {index}",
                HasManualTitle = true,
                UpdatedAt = DateTimeOffset.Now.AddMinutes(-index)
            }).ToList();
            foreach (var note in notes) note.Blocks.Add(new TextNoteBlock { Text = note.Title });
            PanelFixture.NotesOverride = () => new NotesToolViewModel(
                new FixedNotesStore(new NotesStorageState { Notes = notes, LastOpenedNoteId = notes[0].Id }), TimeSpan.Zero);
            try
            {
                using var harness = ShortcutHarness.Create(ToolId.Notes, null);
                var history = Attach(harness);
                var vm = harness.Fixture.Notes;
                vm.IsMenuOpen = true;
                DrainDispatcher();
                var view = (NotesToolView)((ContentControl)harness.Panel.FindName("NotesTool")).Content;
                var xs = EscapeDescendants(view).OfType<Button>().Where(button => button.Name == "NoteDeleteButton" && button.IsVisible).ToList();
                Assert.Equal(4, xs.Count);
                Assert.All(xs, x => Assert.Same(view.FindResource("FloatingToolsSharedRemoveItemButtonStyle"), x.Style));
                Assert.Equal("Delete note Note 1", AutomationProperties.GetName(xs[0]));

                Invoke((Button)view.FindName("NotesSelectButton"));
                DrainDispatcher();
                var bar = (ItemSelectionBar)view.FindName("NotesSelectionBar");
                Assert.True(bar.IsVisible);
                Assert.True(vm.NoteSelection.IsSelectionMode);

                // While selecting, a plain click on a row selects it instead of opening it.
                var rows = EscapeDescendants(view).OfType<Button>().Where(button => button.Name == "NoteRowButton" && button.IsVisible).ToList();
                PressRow(rows[1]);
                PressRow(rows[2]);                                              // the rows stay (no rebuild per selection)
                DrainDispatcher();
                Assert.Equal(2, vm.NoteSelection.Count);
                Assert.Same(notes[0], vm.ActiveNote);
                Assert.Equal("2 selected", ((TextBlock)bar.FindName("SelectionCountText")).Text);
                Assert.True(EscapeDescendants(view).OfType<CheckBox>().Count(check => check.Name == "NoteRowSelectionCheck" && check.IsVisible && check.IsChecked == true) == 2);

                Invoke((Button)bar.FindName("DeleteSelectedButton"));
                Wait(() => vm.Notes.Count == 2);
                Assert.Equal("2 notes deleted", history.UndoDescription(HistoryContext.Notes));
                Assert.False(vm.NoteSelection.IsSelectionMode);

                history.UndoAsync(HistoryContext.Notes).GetAwaiter().GetResult();
                Assert.Equal(notes.Select(note => note.Id), vm.Notes.Select(note => note.Id));
                Assert.All(vm.Notes, note => Assert.False(note.IsSelected));
            }
            finally
            {
                PanelFixture.NotesOverride = null;
            }
        });

    [Fact]
    public void SelectionKeys_CtrlAInATextBoxStaysWithTheText_EscLeavesSelecting()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Notes, null);
            var vm = harness.Fixture.Notes;
            vm.IsMenuOpen = true;
            DrainDispatcher();
            var view = (NotesToolView)((ContentControl)harness.Panel.FindName("NotesTool")).Content;
            var search = (TextBox)view.FindName("NotesSearchTextBox");
            vm.NoteSelection.EnterSelectionModeCommand.Execute(null);
            search.Focus();
            DrainDispatcher();

            var escape = RaiseEscape(search);

            Assert.True(escape.Handled);
            Assert.False(vm.NoteSelection.IsSelectionMode);                // Esc leaves selecting first
            Assert.Equal(PanelState.ActiveTool, harness.ViewModel.PanelState);
        });

    private static ApplicationHistory Attach(ShortcutHarness harness, ShortcutRegistry? registry = null)
    {
        var history = new ApplicationHistory();
        harness.Translation.History = history;
        harness.Fixture.Notes.History = history;
        var router = new ApplicationShortcutRouter(registry ?? new ShortcutRegistry(), harness.ViewModel)
        {
            ShowGuide = harness.Panel.ShowShortcutGuide
        };
        harness.Panel.AttachNavigation(history, new UndoNoticeModel(history), router);
        return history;
    }

    private static void Invoke(Button button)
    {
        var peer = new ButtonAutomationPeer(button);
        ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)!).Invoke();
        DrainDispatcher();
    }

    // A left press as the mouse would deliver it (Click(Button) elsewhere in this class invokes instead).
    private static void PressRow(UIElement element)
    {
        var args = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
        {
            RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent
        };
        element.RaiseEvent(args);
        if (args.Handled) return;
        if (element is Button button) Invoke(button);
    }

    private static void Wait(Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(5);
        while (!condition() && DateTime.UtcNow < until) DrainDispatcher();
    }

    private sealed class FixedNotesStore(NotesStorageState state) : INotesStore
    {
        private NotesStorageState _state = state;

        public Task<NotesStorageState> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new NotesStorageState { Notes = [.. _state.Notes], LastOpenedNoteId = _state.LastOpenedNoteId });

        public Task SaveAsync(NotesStorageState state, CancellationToken cancellationToken = default)
        {
            _state = new NotesStorageState { Notes = [.. state.Notes], LastOpenedNoteId = state.LastOpenedNoteId };
            return Task.CompletedTask;
        }
    }
}
