using System.Runtime.CompilerServices;
using FloatingTools.App.Models;
using FloatingTools.App.Services.Ai;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Controller;
using FloatingTools.App.Services.History;
using FloatingTools.App.Services.Operations;
using FloatingTools.App.ViewModels;

namespace FloatingTools.Tests.Services.Controller;

/// <summary>
/// Codex closure review H2, the waits inside the tools: the real Notes, Calendar and Quick Chat are
/// paused in the middle of the save (or lock) they wait for before their effect; authorization is
/// revoked there; after the pause is released the effect must not happen. A gate, no sleeps.
/// "control" turns control off without telling the running step (only asking the dispatcher again
/// can see it), "instruction" ends the owner's instruction, "permission" changes a permission,
/// "cancel" cancels the run. Synthetic content only.
/// </summary>
public sealed partial class ControllerDispatcherTests
{
    private static readonly TimeSpan GatePatience = TimeSpan.FromSeconds(10);

    public static TheoryData<string> Revocations => new() { "control", "instruction", "permission", "cancel" };

    /// <summary>Runs an operation, revokes while it is paused at <paramref name="gate"/>, releases it and returns its answer.</summary>
    private static async Task<ControllerResponse> RunPausedAsync(World world, Gate gate, string? revocation, string operation, object arguments,
        Action? whilePaused = null)
    {
        var instruction = OwnerInstruction(world);
        try
        {
            gate.Arm();
            var running = world.Run(operation, arguments, AiMenu);
            await gate.Entered.WaitAsync(GatePatience);
            whilePaused?.Invoke();
            switch (revocation)
            {
                case "control": world.Enabled = false; break;
                case "instruction": instruction.Dispose(); break;
                case "permission": world.Permissions.Set(ControllerPermissionCategory.ItemCreate, ControllerPermissionPolicy.Deny); break;
                case "cancel": world.CancelRunning(); break;
            }

            gate.Release();
            return await running.WaitAsync(GatePatience);
        }
        finally
        {
            gate.Release();
            instruction.Dispose();
        }
    }

    private static async Task<(World World, RealTools Tools, GatedNotes Store)> GatedNotesWorldAsync()
    {
        GatedNotes? store = null;
        var (world, tools) = await RealWorkspaceWorldAsync(state => store = new GatedNotes(state));
        AnswerApprovals(world, ControllerApprovalAnswer.AllowOnce);
        return (world, tools, store!);
    }

    private static string TextOf(NoteDocument note) => string.Join("\n", note.Blocks.OfType<TextNoteBlock>().Select(block => block.Text));

    // ------------------------------------------------------------------ Notes: open

    [Theory]
    [MemberData(nameof(Revocations))]
    public async Task OpeningANote_RevokedWhileTheOpenNoteIsBeingSaved_SelectsNothing(string revocation)
    {
        var (world, tools, store) = await GatedNotesWorldAsync();
        var before = tools.Notes.ActiveNote;

        var response = await RunPausedAsync(world, store.Gate, revocation, ControllerOperations.NotesOpen,
            new NoteTargetArguments(ControllerNoteTarget.Title, "Synthetic 1"));

        Assert.Equal("cancelled", response.Code);
        Assert.Same(before, tools.Notes.ActiveNote);
        Assert.Equal(2, tools.Notes.Notes.Count);
        Assert.Equal("Synthetic text 0", TextOf(tools.Notes.Notes.Single(note => note.Title == "Synthetic 0")));
        Assert.Equal(before!.Id, store.Saved.LastOpenedNoteId);
    }

    [Fact]
    public async Task OpeningANote_StillAuthorizedAfterTheSave_OpensIt()
    {
        var (world, tools, store) = await GatedNotesWorldAsync();

        var response = await RunPausedAsync(world, store.Gate, null, ControllerOperations.NotesOpen,
            new NoteTargetArguments(ControllerNoteTarget.Title, "Synthetic 1"));

        Assert.Equal(ControllerStatus.Succeeded, response.Status);
        Assert.Equal("Synthetic 1", tools.Notes.ActiveNote?.Title);
        Assert.Equal(tools.Notes.ActiveNote!.Id, store.Saved.LastOpenedNoteId);
    }

    [Fact]
    public async Task OpeningANote_TheOwnersEditMadeDuringTheSave_IsKept_WhenTheStepIsRevoked()
    {
        var (world, tools, store) = await GatedNotesWorldAsync();
        var owners = tools.Notes.ActiveNote!;

        await RunPausedAsync(world, store.Gate, "control", ControllerOperations.NotesOpen,
            new NoteTargetArguments(ControllerNoteTarget.Title, "Synthetic 1"),
            whilePaused: () => owners.Blocks.OfType<TextNoteBlock>().First().Text = "Owner's newer text");
        await tools.Notes.LeaveAsync();

        Assert.Same(owners, tools.Notes.ActiveNote);
        Assert.Equal("Owner's newer text", TextOf(store.Saved.Notes.Single(note => note.Id == owners.Id)));
    }

    // ------------------------------------------------------------------ Notes: create

    [Theory]
    [MemberData(nameof(Revocations))]
    public async Task CreatingAnEmptyNote_RevokedWhileTheOpenNoteIsBeingSaved_CreatesNothing(string revocation)
    {
        var (world, tools, store) = await GatedNotesWorldAsync();
        var before = tools.Notes.ActiveNote;

        var response = await RunPausedAsync(world, store.Gate, revocation, ControllerOperations.NotesCreate, new NoteCreateArguments());

        Assert.Equal("cancelled", response.Code);
        Assert.Equal(2, tools.Notes.Notes.Count);
        Assert.Same(before, tools.Notes.ActiveNote);
    }

    [Theory]
    [MemberData(nameof(Revocations))]
    public async Task CreatingANoteWithText_RevokedWhileTheOpenNoteIsBeingSaved_ImportsNothing(string revocation)
    {
        var (world, tools, store) = await GatedNotesWorldAsync();
        var before = tools.Notes.ActiveNote;

        var response = await RunPausedAsync(world, store.Gate, revocation, ControllerOperations.NotesCreate, new NoteCreateArguments("Synthetic handoff"));

        Assert.Equal("cancelled", response.Code);
        Assert.Equal(2, tools.Notes.Notes.Count);
        Assert.Same(before, tools.Notes.ActiveNote);
        Assert.Equal(ToolId.Translation, world.Toolbar.ActiveTool); // Notes was not shown either
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Synthetic handoff")]
    public async Task CreatingANote_StillAuthorizedAfterTheSave_CreatesExactlyOne(string? text)
    {
        var (world, tools, store) = await GatedNotesWorldAsync();

        var response = await RunPausedAsync(world, store.Gate, null, ControllerOperations.NotesCreate, new NoteCreateArguments(text));

        Assert.Equal(ControllerStatus.Succeeded, response.Status);
        Assert.Equal(3, tools.Notes.Notes.Count);
        Assert.Equal(text ?? string.Empty, TextOf(tools.Notes.ActiveNote!));
    }

    [Fact]
    public async Task ANoteCreatedBeforeTheRevocation_StaysSaved_AndIsReported_ButNotesIsNotShown()
    {
        var (world, tools, store) = await GatedNotesWorldAsync();
        store.Gate.Skip = 1; // pause at the save after the note was added, not at the one before

        var response = await RunPausedAsync(world, store.Gate, "control", ControllerOperations.NotesCreate, new NoteCreateArguments("Synthetic handoff"));

        Assert.Equal(ControllerStatus.Succeeded, response.Status);
        Assert.True(response.Changed);
        Assert.Equal(3, store.Saved.Notes.Count);
        Assert.Equal(ToolId.Translation, world.Toolbar.ActiveTool);
    }

    // ------------------------------------------------------------------ Notes: append

    [Theory]
    [MemberData(nameof(Revocations))]
    public async Task AppendingToANote_RevokedWhileTheOpenNoteIsBeingSaved_ChangesNeitherNote(string revocation)
    {
        var (world, tools, store) = await GatedNotesWorldAsync();
        var before = tools.Notes.ActiveNote;

        var response = await RunPausedAsync(world, store.Gate, revocation, ControllerOperations.NotesAppend,
            new NoteAppendArguments(ControllerNoteTarget.Title, "Synthetic 1", "Appended"));

        Assert.Equal("cancelled", response.Code);
        Assert.Same(before, tools.Notes.ActiveNote);
        Assert.Equal("Synthetic text 1", TextOf(tools.Notes.Notes.Single(note => note.Title == "Synthetic 1")));
    }

    [Fact]
    public async Task AppendingToANote_RevokedAfterItOpenedButBeforeItsTextChanged_AppendsNothing()
    {
        var (world, tools, store) = await GatedNotesWorldAsync();
        store.Gate.Skip = 1; // the save that follows the selection

        var response = await RunPausedAsync(world, store.Gate, "control", ControllerOperations.NotesAppend,
            new NoteAppendArguments(ControllerNoteTarget.Title, "Synthetic 1", "Appended"));

        Assert.Equal("cancelled", response.Code);
        Assert.Equal("Synthetic 1", tools.Notes.ActiveNote?.Title); // what happened before stays
        Assert.Equal("Synthetic text 1", TextOf(tools.Notes.ActiveNote!));
    }

    [Fact]
    public async Task TextAppendedBeforeTheRevocation_IsSaved_AndReportedAsAdded()
    {
        var (world, tools, store) = await GatedNotesWorldAsync();
        store.Gate.Skip = 2; // the save of the appended text itself

        var response = await RunPausedAsync(world, store.Gate, "cancel", ControllerOperations.NotesAppend,
            new NoteAppendArguments(ControllerNoteTarget.Title, "Synthetic 1", "Appended"));

        Assert.Equal(ControllerStatus.Succeeded, response.Status);
        Assert.True(response.Changed);
        Assert.Contains("Appended", TextOf(store.Saved.Notes.Single(note => note.Title == "Synthetic 1")));
    }

    // ------------------------------------------------------------------ Notes: Markdown handoff, temporary note

    [Fact]
    public async Task AMarkdownHandoff_RevokedWhileTheOpenNoteIsBeingSaved_ImportsNothing()
    {
        var (_, tools, store) = await GatedNotesWorldAsync();
        var allowed = true;
        using var authority = new ControllerStepAuthority(CancellationToken.None, () => allowed);
        store.Gate.Arm();

        var running = tools.Notes.AddToNotesAsync("# Synthetic\n\nText", NotesContentKind.Markdown, null, authority.Token, authority);
        await store.Gate.Entered.WaitAsync(GatePatience);
        allowed = false;
        store.Gate.Release();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running.WaitAsync(GatePatience));
        Assert.Equal(2, tools.Notes.Notes.Count);
    }

    [Fact]
    public async Task ATemporaryNote_IsDiscardedOnlyOnceTheOtherNoteIsOpen_NeverByARevokedStep()
    {
        var (_, tools, _) = await GatedNotesWorldAsync();
        await tools.Notes.NewTemporaryNoteCommand.ExecuteAsync(null);
        var temporary = tools.Notes.ActiveNote!;
        var target = tools.Notes.Notes.Single(note => note.Title == "Synthetic 1");
        var asked = 0;
        using var revoked = new ControllerStepAuthority(CancellationToken.None, () => ++asked < 2); // allowed on entry, refused at the effect
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tools.Notes.SelectNoteForStepAsync(target, revoked));
        Assert.Same(temporary, tools.Notes.ActiveNote);
        // Still tracked (not discarded): the owner can type in it and keep it.
        var edits = 0;
        tools.Notes.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(NotesToolViewModel.ActiveBlocks)) edits++; };
        temporary.Blocks.OfType<TextNoteBlock>().First().Text = "Owner's temporary text";
        Assert.True(edits > 0, "The temporary note is no longer followed.");
        await tools.Notes.KeepTemporaryNoteCommand.ExecuteAsync(null);
        Assert.Contains(temporary, tools.Notes.Notes);

        using var allowed = ControllerStepAuthority.Unchecked();
        await tools.Notes.SelectNoteForStepAsync(target, allowed);
        Assert.Same(target, tools.Notes.ActiveNote);
    }

    // ------------------------------------------------------------------ Notes: the owner's own commands

    [Fact]
    public async Task TheOwnersOwnNotesCommands_AreNotAskedForAuthority()
    {
        var (world, tools, store) = await GatedNotesWorldAsync();
        world.Enabled = false;
        var target = tools.Notes.Notes.Single(note => note.Title == "Synthetic 1");

        store.Gate.Arm();
        var selecting = tools.Notes.SelectNoteCommand.ExecuteAsync(target);
        await store.Gate.Entered.WaitAsync(GatePatience);
        world.CancelRunning();
        store.Gate.Release();
        await selecting.WaitAsync(GatePatience);
        Assert.Same(target, tools.Notes.ActiveNote);

        await tools.Notes.NewNoteCommand.ExecuteAsync(null);
        Assert.Equal(3, tools.Notes.Notes.Count);
        Assert.True((await tools.Notes.AddTextNoteAsync("Owner's text")).Succeeded);
        Assert.Contains(tools.Notes.Notes, note => TextOf(note) == "Owner's text");
    }

    // ------------------------------------------------------------------ Calendar, and a receipt's Undo

    [Theory]
    [MemberData(nameof(Revocations))]
    public async Task AddingAnEvent_RevokedWhileAnotherCalendarSaveRuns_AddsNothing(string revocation)
    {
        var store = new GatedCalendar();
        var (world, tools) = await RealWorkspaceWorldAsync(calendarStore: store);
        AnswerApprovals(world, ControllerApprovalAnswer.AllowOnce);
        store.Gate.Arm();
        var owners = tools.Calendar.AddEventAsync(new DateOnly(2026, 12, 10), "Owner's event"); // holds the calendar's lock
        await store.Gate.Entered.WaitAsync(GatePatience);

        var instruction = OwnerInstruction(world);
        var running = world.Run(ControllerOperations.CalendarAddEvent, new CalendarEventArguments("2026-12-20", "Synthetic event"), AiMenu);
        Assert.False(running.IsCompleted);
        switch (revocation)
        {
            case "control": world.Enabled = false; break;
            case "instruction": instruction.Dispose(); break;
            case "permission": world.Permissions.Set(ControllerPermissionCategory.ItemCreate, ControllerPermissionPolicy.Deny); break;
            case "cancel": world.CancelRunning(); break;
        }

        store.Gate.Release();
        var response = await running.WaitAsync(GatePatience);
        instruction.Dispose();
        Assert.True((await owners).Succeeded);

        Assert.Equal("cancelled", response.Code);
        Assert.Equal("Owner's event", Assert.Single(tools.Calendar.EventEntries).Text);
        Assert.Equal(1, store.Saves);
    }

    [Fact]
    public async Task AReceiptsUndo_RevokedWhileAnotherCalendarSaveRuns_RemovesNothing_AndCanBeUsedLater()
    {
        var store = new GatedCalendar();
        var (world, tools) = await RealWorkspaceWorldAsync(calendarStore: store);
        AnswerApprovals(world, ControllerApprovalAnswer.AllowOnce);
        ControllerResponse added;
        using (OwnerInstruction(world))
            added = await world.Run(ControllerOperations.CalendarAddEvent, new CalendarEventArguments("2026-12-20", "Synthetic event"), AiMenu);
        Assert.Equal(ControllerStatus.Succeeded, added.Status);

        // A save already running keeps the calendar's lock; it records no history step of its own here.
        store.Gate.Arm();
        var history = tools.Calendar.History;
        tools.Calendar.History = null;
        var owners = tools.Calendar.AddEventAsync(new DateOnly(2026, 12, 10), "Owner's event");
        await store.Gate.Entered.WaitAsync(GatePatience);
        Task<ControllerResponse> running;
        using (OwnerInstruction(world))
        {
            running = RunInverse(world, added.Inverse!, AiMenu);
            Assert.False(running.IsCompleted);
            world.Enabled = false;
            store.Gate.Release();
            Assert.Equal("cancelled", (await running.WaitAsync(GatePatience)).Code);
        }

        await owners;
        tools.Calendar.History = history;
        Assert.Contains(tools.Calendar.EventEntries, entry => entry.Text == "Synthetic event");
        Assert.True(world.History.CanUndo(HistoryContext.Calendar)); // the step stays, and nothing is stuck running
        // The owner's own Undo still works.
        Assert.True((await world.History.UndoAsync(HistoryContext.Calendar)).Succeeded);
        Assert.DoesNotContain(tools.Calendar.EventEntries, entry => entry.Text == "Synthetic event");
    }

    // ------------------------------------------------------------------ Quick Chat

    [Theory]
    [InlineData("control")]
    [InlineData("instruction")]
    [InlineData("cancel")]
    [InlineData(null)]
    public async Task StartingAChat_RevokedWhileItWaitsForItsTurn_StopsNothingAndOpensNothing(string? revocation)
    {
        var store = new GatedChat();
        var conversation = new ActiveQuickChatConversation(store, new SilentChat(), new NoChatImages());
        await conversation.InitializeAsync();
        var (world, _) = await RealWorkspaceWorldAsync(conversation: conversation);
        AnswerApprovals(world, ControllerApprovalAnswer.AllowOnce);
        // Another conversation operation holds the conversation's lock while it saves.
        store.Gate.Arm();
        var other = conversation.SetAdditionalInstructionsAsync("Synthetic instructions");
        await store.Gate.Entered.WaitAsync(GatePatience);

        var instruction = OwnerInstruction(world);
        var running = world.Run(ControllerOperations.QuickChatNew, new EmptyArguments(), AiMenu);
        Assert.False(running.IsCompleted);
        switch (revocation)
        {
            case "control": world.Enabled = false; break;
            case "instruction": instruction.Dispose(); break;
            case "cancel": world.CancelRunning(); break;
        }

        store.Gate.Release();
        await other.WaitAsync(GatePatience);
        var response = await running.WaitAsync(GatePatience);
        instruction.Dispose();

        Assert.Equal(revocation is null ? null : "cancelled", response.Code);
        Assert.Equal(revocation is null ? 0 : 1, conversation.Messages.Count);
    }

    // ------------------------------------------------------------------ fakes

    /// <summary>Pauses the next pass through it (after <see cref="Skip"/> more) until released.</summary>
    private sealed class Gate
    {
        private TaskCompletionSource _entered = New();
        private TaskCompletionSource _release = New();
        private bool _armed;

        public int Skip { get; set; }

        public Task Entered => _entered.Task;

        public void Arm() => _armed = true;

        public void Release() => _release.TrySetResult();

        public Task PassAsync()
        {
            if (!_armed) return Task.CompletedTask;
            if (Skip > 0) { Skip--; return Task.CompletedTask; }
            _armed = false;
            _entered.TrySetResult();
            return _release.Task;
        }

        private static TaskCompletionSource New() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class GatedNotes(NotesStorageState state) : INotesStore
    {
        private readonly MemoryNotes _inner = new(state);

        public Gate Gate { get; } = new();

        public NotesStorageState Saved { get; private set; } = state;

        public Task<NotesStorageState> LoadAsync(CancellationToken cancellationToken = default) => _inner.LoadAsync(cancellationToken);

        public async Task SaveAsync(NotesStorageState state, CancellationToken cancellationToken = default)
        {
            await Gate.PassAsync();
            cancellationToken.ThrowIfCancellationRequested(); // as the file store does
            await _inner.SaveAsync(state, cancellationToken);
            Saved = await _inner.LoadAsync(cancellationToken);
        }
    }

    private sealed class GatedCalendar : ICalendarStore
    {
        private readonly MemoryCalendar _inner = new();

        public Gate Gate { get; } = new();

        public int Saves { get; private set; }

        public Task<CalendarState> LoadAsync(CancellationToken cancellationToken = default) => _inner.LoadAsync(cancellationToken);

        public async Task SaveAsync(CalendarState state, CancellationToken cancellationToken = default)
        {
            await Gate.PassAsync();
            Saves++;
            await _inner.SaveAsync(state, cancellationToken);
        }

        public Task SaveForStepAsync(CalendarState state, ControllerStepAuthority authority) => SaveAsync(state, authority.Token);
    }

    private sealed class GatedChat : IQuickChatStore
    {
        public Gate Gate { get; } = new();

        public Task<QuickChatConversationState> LoadAsync(CancellationToken cancellationToken = default)
        {
            var state = new QuickChatConversationState();
            state.Messages.Add(new QuickChatMessage { Id = Guid.NewGuid(), Role = QuickChatMessageRole.User, Text = "Synthetic", Status = QuickChatMessageStatus.Completed });
            return Task.FromResult(state);
        }

        public Task SaveAsync(QuickChatConversationState state, CancellationToken cancellationToken = default) => Gate.PassAsync();
    }

    private sealed class SilentChat : IQuickChatAiService
    {
        public async IAsyncEnumerable<QuickChatStreamEvent> StreamResponseAsync(QuickChatConversationState conversation,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            yield break;
        }

        public Task<string> GetResponseAsync(QuickChatConversationState conversation, CancellationToken cancellationToken = default) => Task.FromResult("");
    }

    private sealed class NoChatImages : IQuickChatImageStore
    {
        public Task<ManagedQuickChatImage> ImportFileAsync(string sourcePath, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<ManagedQuickChatImage> ImportBytesAsync(ReadOnlyMemory<byte> imageBytes, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public string GetAbsolutePath(string assetFileName) => assetFileName;

        public IReadOnlyList<string> GetManagedAssetFileNames() => [];

        public Task DeleteAsync(string assetFileName, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
