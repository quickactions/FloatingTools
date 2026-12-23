using System.Globalization;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Controller;
using FloatingTools.App.Services.History;
using FloatingTools.App.Services.Operations;
using FloatingTools.App.Services.Shortcuts;
using FloatingTools.App.ViewModels;

namespace FloatingTools.Tests.Services.Controller;

/// <summary>
/// Codex closure review H2 and H3, through the real <see cref="ApplicationControllerWorkspace"/>,
/// the real Notes and Calendar view models and the dispatcher's own authorization. Authorization is
/// revoked, or the owner changes the same history, while a step waits for its tool to show (the
/// window hook below answers "not shown yet" once, and acts at that moment): deterministic, no
/// sleeps in the tests. Synthetic notes and events only.
/// </summary>
public sealed partial class ControllerDispatcherTests
{
    private sealed class RealTools
    {
        public required NotesToolViewModel Notes { get; init; }
        public required CalendarToolViewModel Calendar { get; init; }
    }

    private static async Task<(World World, RealTools Tools)> RealWorkspaceWorldAsync(
        Func<NotesStorageState, INotesStore>? notesStore = null,
        ICalendarStore? calendarStore = null,
        IActiveQuickChatConversation? conversation = null,
        TranslationToolViewModel? translation = null,
        AiOperations? ai = null,
        QuickChatViewModel? quickChat = null,
        Func<bool>? isFloatingComposerShown = null,
        TimeSpan? settle = null)
    {
        var start = new DateTimeOffset(2026, 11, 1, 9, 0, 0, TimeSpan.Zero);
        var notes = Enumerable.Range(0, 2).Select(index =>
        {
            var note = new NoteDocument
            {
                Id = Guid.NewGuid(),
                Title = $"Synthetic {index}",
                HasManualTitle = true,
                CreatedAt = start.AddDays(-index),
                UpdatedAt = start.AddHours(-index)
            };
            note.Blocks.Add(new TextNoteBlock { Text = $"Synthetic text {index}" });
            return note;
        }).ToList();
        var notesViewModel = new NotesToolViewModel(
            (notesStore ?? (state => new MemoryNotes(state)))(new NotesStorageState { Notes = notes, LastOpenedNoteId = notes[0].Id }), TimeSpan.Zero);
        await notesViewModel.InitializeAsync();
        var calendar = new CalendarToolViewModel(
            new CalendarSettings { Language = CalendarLanguageMode.English, DefaultView = CalendarView.Month, FirstDayOfWeek = FirstDayOfWeekMode.Sunday },
            new CalendarLanguageResolver(() => new CultureInfo("en-US")),
            new NoHolidays(),
            todayProvider: () => new DateOnly(2026, 12, 9),
            systemCulture: new CultureInfo("en-US"),
            calendarStore: calendarStore ?? new MemoryCalendar());
        await calendar.InitializeAsync();
        var tools = new RealTools { Notes = notesViewModel, Calendar = calendar };
        var world = new World
        {
            WorkspaceFactory = w =>
            {
                var window = new WindowOperations(w.Window, w.Toolbar) { SettleTimeout = settle ?? TimeSpan.FromSeconds(10) };
                return new ApplicationControllerWorkspace(
                    w.Toolbar,
                    new NavigationOperations(w.Toolbar, w.Order) { Window = window },
                    window,
                    notesViewModel,
                    calendar,
                    quickChat: quickChat!,
                    quickChatOperations: conversation is null ? null! : new QuickChatOperations(
                        conversation, UnavailableToolHandoff.Instance, () => OperationResult<bool>.Success(true), () => null),
                    translation: translation!,
                    // As App.xaml.cs wires the Controller's handoff.
                    new ApplicationToolHandoff(
                        (_, _) => throw new InvalidOperationException("The Controller uses the handoff that carries its authority."),
                        _ => OperationResult<bool>.Failure(OperationStatus.Unavailable, "test"),
                        text => translation?.ReceiveText(text) ?? OperationResult<bool>.Failure(OperationStatus.Unavailable, "test"),
                        addToNotesForStep: async (text, kind, noteId, authority) =>
                        {
                            var added = await notesViewModel.AddToNotesAsync(text, kind, noteId, authority.Token, authority);
                            if (added.Succeeded && authority.MayStillAct) w.Toolbar.SelectToolCommand.Execute(ToolId.Notes);
                            return added;
                        }),
                    new ShortcutRegistry(),
                    ai: ai!,
                    languages: null!,
                    applicationLanguage: () => ControllerLanguage.English,
                    showSettingsSection: _ => { },
                    showShortcutGuide: () => { },
                    isShortcutGuideOpen: () => false,
                    transcript: _ => null,
                    clipboard: null!,
                    isFloatingComposerShown: isFloatingComposerShown ?? (() => false));
            }
        };
        calendar.History = world.History;
        notesViewModel.History = world.History;
        return (world, tools);
    }

    /// <summary>
    /// Runs <paramref name="during"/> once, at the moment <paramref name="tool"/> has been selected
    /// but its panel is not shown yet (the operation is awaiting the windows); then the panel shows.
    /// </summary>
    private static Func<bool> WhileShowing(World world, ToolId tool, Action during)
    {
        var done = false;
        world.Window.PanelVisibility = () =>
        {
            var selected = world.Toolbar.ActiveTool == tool && world.Toolbar.PanelState == PanelState.ActiveTool;
            if (selected && !done)
            {
                done = true;
                during();
                return false;
            }

            return world.Toolbar.PanelState != PanelState.Closed;
        };
        return () => done;
    }

    // ------------------------------------------------------------------ H2 inside asynchronous operations

    [Fact]
    public async Task OpeningANote_WhenControlIsTurnedOffWhileNotesOpens_SelectsNothing_AndSaysItWasStopped()
    {
        var (world, tools) = await RealWorkspaceWorldAsync();
        AnswerApprovals(world, ControllerApprovalAnswer.AllowOnce);
        var before = tools.Notes.ActiveNote;
        var target = tools.Notes.Notes.Single(note => note.Title == "Synthetic 1");
        Assert.NotSame(target, before);
        // Control off is not pushed to the run in this world: only the step's own re-check can see it.
        var acted = WhileShowing(world, ToolId.Notes, () => world.Enabled = false);

        ControllerResponse response;
        using (OwnerInstruction(world))
            response = await world.Run(ControllerOperations.NotesOpen, new NoteTargetArguments(ControllerNoteTarget.Title, "Synthetic 1"), AiMenu);

        Assert.True(acted());
        Assert.Equal("cancelled", response.Code);
        Assert.NotEqual(ControllerStatus.Succeeded, response.Status);
        Assert.Same(before, tools.Notes.ActiveNote); // the note was not selected
        // What already happened is reported: Notes was shown before the revocation.
        Assert.Equal(ToolId.Notes, world.Toolbar.ActiveTool);
        Assert.True(response.Changed);
    }

    [Fact]
    public async Task OpeningANote_WithoutARevocation_OpensIt_TheHarnessReachesTheSelection()
    {
        var (world, tools) = await RealWorkspaceWorldAsync();
        AnswerApprovals(world, ControllerApprovalAnswer.AllowOnce);
        var acted = WhileShowing(world, ToolId.Notes, () => { });

        ControllerResponse response;
        using (OwnerInstruction(world))
            response = await world.Run(ControllerOperations.NotesOpen, new NoteTargetArguments(ControllerNoteTarget.Title, "Synthetic 1"), AiMenu);

        Assert.True(acted());
        Assert.Equal(ControllerStatus.Succeeded, response.Status);
        Assert.Equal("Synthetic 1", tools.Notes.ActiveNote?.Title);
    }

    [Fact]
    public async Task CreatingAnEmptyNote_WhenTheInstructionEndsWhileNotesOpens_CreatesNothing()
    {
        var (world, tools) = await RealWorkspaceWorldAsync();
        AnswerApprovals(world, ControllerApprovalAnswer.AllowOnce);
        var count = tools.Notes.Notes.Count;
        var active = tools.Notes.ActiveNote;
        var instruction = OwnerInstruction(world);
        var acted = WhileShowing(world, ToolId.Notes, instruction.Dispose);

        ControllerResponse response;
        try
        {
            response = await world.Run(ControllerOperations.NotesCreate, new NoteCreateArguments(), AiMenu);
        }
        finally
        {
            instruction.Dispose();
        }

        Assert.True(acted());
        Assert.Equal("cancelled", response.Code);
        Assert.Equal(count, tools.Notes.Notes.Count);
        Assert.Same(active, tools.Notes.ActiveNote);
    }

    [Fact]
    public async Task CreatingAnEmptyNote_WithoutARevocation_CreatesOne()
    {
        var (world, tools) = await RealWorkspaceWorldAsync();
        AnswerApprovals(world, ControllerApprovalAnswer.AllowOnce);
        var count = tools.Notes.Notes.Count;
        var acted = WhileShowing(world, ToolId.Notes, () => { });

        ControllerResponse response;
        using (OwnerInstruction(world))
            response = await world.Run(ControllerOperations.NotesCreate, new NoteCreateArguments(), AiMenu);

        Assert.True(acted());
        Assert.Equal(ControllerStatus.Succeeded, response.Status);
        Assert.Equal(count + 1, tools.Notes.Notes.Count);
    }

    [Fact]
    public async Task ShowingADate_WhenAPermissionChangesWhileCalendarOpens_DoesNotMoveTheCalendar_AndTheBatchStops()
    {
        var (world, tools) = await RealWorkspaceWorldAsync();
        var selected = tools.Calendar.SelectedDate;
        var acted = WhileShowing(world, ToolId.Calendar,
            () => world.Permissions.Set(ControllerPermissionCategory.ItemCreate, ControllerPermissionPolicy.Deny));
        var batch = new ParsedBatch([
            new ParsedControllerRequest("s1", ControllerOperations.CalendarShowDate, new DateArguments("2026-12-24")),
            new ParsedControllerRequest("s2", ControllerOperations.Activate, new ActivateArguments(ControllerTool.Translation)),
        ], null);


        var response = await world.RunBatch(batch, AiMenu);

        Assert.True(acted());
        Assert.Equal(selected, tools.Calendar.SelectedDate);
        var steps = response.Steps!;
        Assert.Single(steps); // the second step never ran
        Assert.Equal("cancelled", steps[0].Code);
        Assert.Equal(ToolId.Calendar, world.Toolbar.ActiveTool);
    }

    [Fact]
    public async Task AddingAnEvent_WhenControlIsTurnedOffWhileCalendarOpens_KeepsTheEvent_ReportsIt_AndDoesNothingMore()
    {
        var (world, tools) = await RealWorkspaceWorldAsync();
        AnswerApprovals(world, ControllerApprovalAnswer.AllowOnce);
        var acted = WhileShowing(world, ToolId.Calendar, () => world.Enabled = false);

        ControllerResponse response;
        using (OwnerInstruction(world))
            response = await world.Run(ControllerOperations.CalendarAddEvent, new CalendarEventArguments("2026-12-20", "Synthetic event"), AiMenu);

        Assert.True(acted());
        // The event was saved before the revocation: it stays, and the answer says so truthfully.
        Assert.Equal(ControllerStatus.Succeeded, response.Status);
        Assert.True(response.Changed);
        Assert.Single(tools.Calendar.EventEntries);
        Assert.Equal(ControllerOperations.HistoryUndo, response.Inverse?.Operation);
    }

    // ------------------------------------------------------------------ H3 exact attribution

    [Fact]
    public async Task TheOwnersCalendarChange_WhileTheControllersAddShowsCalendar_NeverGetsAReceipt()
    {
        var (world, tools) = await RealWorkspaceWorldAsync();
        AnswerApprovals(world, ControllerApprovalAnswer.AllowOnce);
        var ownersUndone = false;
        // The Codex path: the event is added and recorded, then Calendar is shown; meanwhile the owner
        // changes the Calendar history. The latest step afterwards is the owner's.
        var acted = WhileShowing(world, ToolId.Calendar,
            () => world.History.Record(new TestAction(HistoryContext.Calendar, () => ownersUndone = true)));

        ControllerResponse added;
        using (OwnerInstruction(world))
            added = await world.Run(ControllerOperations.CalendarAddEvent, new CalendarEventArguments("2026-12-20", "Synthetic event"), AiMenu);
        Assert.True(acted());
        Assert.Equal(ControllerStatus.Succeeded, added.Status);

        ControllerResponse undo;
        using (OwnerInstruction(world))
            undo = await RunInverse(world, added.Inverse!, AiMenu);

        // The receipt names the Controller's own step, which is no longer the latest: nothing is undone.
        Assert.Equal("receipt_stale", undo.Code);
        Assert.False(ownersUndone);
        Assert.Single(tools.Calendar.EventEntries);
        Assert.Equal(2, world.History.UndoCount(HistoryContext.Calendar));

        // The owner's own Undo and Redo work as always: Undo takes back the owner's latest change.
        var ownersUndo = await world.History.UndoAsync(HistoryContext.Calendar);
        Assert.True(ownersUndo.Succeeded);
        Assert.True(ownersUndone);
        Assert.Single(tools.Calendar.EventEntries);
        Assert.True((await world.History.UndoAsync(HistoryContext.Calendar)).Succeeded);
        Assert.Empty(tools.Calendar.EventEntries);
        Assert.True((await world.History.RedoAsync(HistoryContext.Calendar)).Succeeded);
        Assert.Single(tools.Calendar.EventEntries);
    }

    [Fact]
    public async Task TheControllersCalendarReceipt_UndoesExactlyItsOwnEvent_WhenNothingCameBetween()
    {
        var (world, tools) = await RealWorkspaceWorldAsync();
        AnswerApprovals(world, ControllerApprovalAnswer.AllowOnce);
        var acted = WhileShowing(world, ToolId.Calendar, () => { });

        ControllerResponse added, undo;
        using (OwnerInstruction(world))
            added = await world.Run(ControllerOperations.CalendarAddEvent, new CalendarEventArguments("2026-12-20", "Synthetic event"), AiMenu);
        using (OwnerInstruction(world))
            undo = await RunInverse(world, added.Inverse!, AiMenu);

        Assert.True(acted());
        Assert.Equal(ControllerStatus.Succeeded, undo.Status);
        Assert.Empty(tools.Calendar.EventEntries);
    }

    [Fact]
    public async Task AnOwnersChange_RecordedWhileTheControllerAddsAnEvent_IsNeverTheReceiptsStep()
    {
        var (world, workspace) = CalendarWorld();
        AnswerApprovals(world, ControllerApprovalAnswer.AllowOnce);
        IReversibleAction? owners = null;
        workspace.AfterAddEvent = () =>
        {
            owners = new TestAction(HistoryContext.Calendar, () => { });
            world.History.Record(owners);
            return Task.CompletedTask;
        };

        ControllerResponse added;
        using (OwnerInstruction(world))
            added = await world.Run(ControllerOperations.CalendarAddEvent, new CalendarEventArguments("2026-12-20", "Synthetic"), AiMenu);

        Assert.NotNull(owners);
        Assert.Same(owners, world.History.LatestUndo(HistoryContext.Calendar));
        ControllerResponse undo;
        using (OwnerInstruction(world))
            undo = await RunInverse(world, added.Inverse!, AiMenu);
        Assert.Equal("receipt_stale", undo.Code);
        Assert.Same(owners, world.History.LatestUndo(HistoryContext.Calendar));
        Assert.Single(workspace.Events);
    }

    [Fact]
    public async Task AnOwnersNotesChange_DuringAControllerNoteCreate_GivesTheControllerNoReceipt()
    {
        var (world, workspace) = CalendarWorld();
        AnswerApprovals(world, ControllerApprovalAnswer.AllowOnce);
        var ownersUndone = false;
        // Creating a note records no step in the item history; the owner's deletion meanwhile does.
        workspace.AfterCreate = () => world.History.Record(new TestAction(HistoryContext.Notes, () => ownersUndone = true));

        ControllerResponse created;
        using (OwnerInstruction(world))
            created = await world.Run(ControllerOperations.NotesCreate, new NoteCreateArguments(), AiMenu);

        Assert.Equal(ControllerStatus.Succeeded, created.Status);
        Assert.NotEqual(ControllerOperations.HistoryUndo, created.Inverse?.Operation);
        Assert.False(ownersUndone);
        Assert.True(world.History.CanUndo(HistoryContext.Notes));
    }

    // ------------------------------------------------------------------ fakes

    private sealed class MemoryNotes(NotesStorageState state) : INotesStore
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

    private sealed class MemoryCalendar : ICalendarStore
    {
        private CalendarState _state = new() { Entries = [] };

        public Task<CalendarState> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new CalendarState { Entries = _state.Entries.ToList() });

        public Task SaveAsync(CalendarState state, CancellationToken cancellationToken = default)
        {
            _state = new CalendarState { Entries = state.Entries.ToList() };
            return Task.CompletedTask;
        }

        public Task SaveForStepAsync(CalendarState state, ControllerStepAuthority authority)
        {
            authority.ThrowIfRevoked();
            return SaveAsync(state, authority.Token);
        }
    }

    private sealed class NoHolidays : IHolidayProvider
    {
        public IReadOnlyList<CalendarHoliday> GetHolidays(DateOnly date) => [];
    }
}
