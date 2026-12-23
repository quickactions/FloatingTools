using System.Text.Json;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Controller;
using FloatingTools.App.Services.History;
using FloatingTools.App.Services.Navigation;
using FloatingTools.App.Services.Operations;
using FloatingTools.App.ViewModels;

namespace FloatingTools.Tests.Services.Controller;

/// <summary>
/// The Controller dispatcher against the real toolbar, tool order, history and settings, with a
/// fake window owner: success only when the state really changed, the state read after manual
/// changes, refusals (off, hidden, busy, redo of a deletion), guarded inverses that never undo a
/// later manual change, and truthful persistence.
/// </summary>
public sealed partial class ControllerDispatcherTests
{
    [Fact]
    public async Task Disabled_RefusesEverything_IncludingReads()
    {
        var world = new World { Enabled = false };

        var read = await world.Run(ControllerOperations.StateRead, new EmptyArguments());
        var activate = await world.Run(ControllerOperations.Activate, new ActivateArguments(ControllerTool.Notes));

        Assert.Equal(ControllerStatus.Denied, read.Status);
        Assert.Equal("controller_disabled", read.Code);
        Assert.Null(read.State);
        Assert.Equal(ControllerStatus.Denied, activate.Status);
        Assert.Equal(ToolId.Translation, world.Toolbar.ActiveTool);
        Assert.Empty(world.Activity);
    }

    [Fact]
    public async Task Hello_ListsTheOperationsAndTheState()
    {
        var world = new World();

        var hello = await world.Run(ControllerOperations.Hello, new EmptyArguments());

        Assert.Equal(ControllerStatus.Succeeded, hello.Status);
        Assert.Equal("FloatingTools", hello.Hello!.App);
        Assert.Equal([4], hello.Hello.ProtocolVersions);
        Assert.Equal(ControllerOperations.All, hello.Hello.Operations);
        Assert.Equal(ControllerTool.Translation, hello.State!.ActiveTool);
        Assert.Null(hello.Before);
        Assert.False(hello.Changed);
    }

    [Fact]
    public async Task StateRead_ReflectsManualChanges()
    {
        var world = new World();
        // Changes made in FloatingTools itself, not through the controller.
        world.Toolbar.SelectToolCommand.Execute(ToolId.Notes);
        world.Order.Move(ToolId.Calendar, 0);
        world.Window.Side = DockSide.Top;
        world.Settings.SelectedAppearance = AppAppearanceMode.Dark;
        world.Toolbar.SelectPanelSizeCommand.Execute(PanelSizePreset.Large);
        world.Language = ApplicationLanguageMode.Hebrew;

        var state = (await world.Run(ControllerOperations.StateRead, new EmptyArguments())).State!;

        Assert.Equal(ControllerTool.Notes, state.ActiveTool);
        Assert.Equal(ControllerTool.Translation, state.PreviousTool);
        Assert.Equal(ControllerPanel.ActiveTool, state.Panel);
        Assert.True(state.PanelVisible);
        Assert.True(state.AppVisible);
        Assert.Null(state.Busy);
        Assert.Equal([ControllerTool.Calendar, ControllerTool.Controller, ControllerTool.Translation, ControllerTool.Notes, ControllerTool.QuickChat], state.ToolOrder);
        Assert.False(state.DefaultToolOrder);
        Assert.Equal(ControllerDockSide.Top, state.DockSide);
        Assert.Equal(ControllerAppearance.Dark, state.Appearance);
        Assert.Equal(ControllerTheme.Dark, state.AppliedTheme);
        Assert.Equal(ControllerPanelSize.Large, state.PanelSize);
        Assert.Equal(100, state.ZoomMaximum);
        Assert.Equal(ControllerLanguage.Hebrew, state.ApplicationLanguage);
        Assert.Equal(1, state.History.Single(entry => entry.Context == ControllerHistoryContext.ToolOrder).Undo);
    }

    [Fact]
    public async Task Activate_OpensTheToolAndReportsAGuardedInverse()
    {
        var world = new World();

        var response = await world.Run(ControllerOperations.Activate, new ActivateArguments(ControllerTool.Notes));

        Assert.Equal(ControllerStatus.Succeeded, response.Status);
        Assert.True(response.Changed);
        Assert.Equal(ControllerPersistence.Saved, response.Persistence);
        Assert.Equal(ToolId.Notes, world.Toolbar.ActiveTool);
        Assert.Equal(PanelState.ActiveTool, world.Toolbar.PanelState);
        Assert.Equal(ControllerPanel.Closed, response.Before!.Panel);
        Assert.Equal(ControllerTool.Notes, response.State!.ActiveTool);
        // The panel was closed before: undoing closes it again, only while Notes is still active.
        Assert.Equal(ControllerOperations.PanelClose, response.Inverse!.Operation);
        Assert.Equal(new ExpectedToolArguments(ControllerTool.Notes), Arguments<ExpectedToolArguments>(response.Inverse));

        var undo = await world.RunInverse(response.Inverse);
        Assert.Equal(ControllerStatus.Succeeded, undo.Status);
        Assert.Equal(PanelState.Closed, world.Toolbar.PanelState);
    }

    [Fact]
    public async Task Activate_TheOpenTool_IsNoChange()
    {
        var world = new World();
        world.Toolbar.SelectToolCommand.Execute(ToolId.Notes);

        var response = await world.Run(ControllerOperations.Activate, new ActivateArguments(ControllerTool.Notes));

        Assert.Equal(ControllerStatus.Succeeded, response.Status);
        Assert.False(response.Changed);
        Assert.Equal("no_change", response.Code);
        Assert.Null(response.Inverse);
        Assert.Equal(ControllerPersistence.NotApplicable, response.Persistence);
    }

    [Fact]
    public async Task NextAndPrevious_FollowTheOrder_AndInverseReturnsToTheTool()
    {
        var world = new World();
        world.Toolbar.SelectToolCommand.Execute(ToolId.Notes);

        var next = await world.Run(ControllerOperations.Next, new ExpectedToolArguments());
        Assert.Equal(ToolId.QuickChat, world.Toolbar.ActiveTool);
        Assert.Equal(ControllerOperations.Activate, next.Inverse!.Operation);
        Assert.Equal(new ActivateArguments(ControllerTool.Notes, ControllerTool.QuickChat), Arguments<ActivateArguments>(next.Inverse));

        var previous = await world.Run(ControllerOperations.Previous, new ExpectedToolArguments());
        Assert.True(previous.Changed);
        Assert.Equal(ToolId.Notes, world.Toolbar.ActiveTool);

        var back = await world.Run(ControllerOperations.ReturnToPrevious, new ExpectedToolArguments());
        Assert.Equal(ToolId.QuickChat, world.Toolbar.ActiveTool);
        Assert.Equal(ControllerTool.Notes, back.State!.PreviousTool);
    }

    [Fact]
    public async Task Inverse_AfterAManualChange_IsAConflictAndChangesNothing()
    {
        var world = new World();
        world.Toolbar.SelectToolCommand.Execute(ToolId.Notes);
        var next = await world.Run(ControllerOperations.Next, new ExpectedToolArguments());
        world.Toolbar.SelectToolCommand.Execute(ToolId.Calendar); // the user moved on by hand

        var undo = await world.RunInverse(next.Inverse!);

        Assert.Equal(ControllerStatus.Conflict, undo.Status);
        Assert.Equal("state_changed", undo.Code);
        Assert.False(undo.Changed);
        Assert.Equal(ToolId.Calendar, world.Toolbar.ActiveTool);
    }

    [Fact]
    public async Task Hidden_RefusesNavigation_ButShowWorks()
    {
        var world = new World();
        world.Window.Hidden = true;

        var activate = await world.Run(ControllerOperations.Activate, new ActivateArguments(ControllerTool.Notes));
        Assert.Equal(ControllerStatus.Unavailable, activate.Status);
        Assert.Equal("app_hidden", activate.Code);
        Assert.False(activate.Changed);
        Assert.Equal(ToolId.Translation, world.Toolbar.ActiveTool);

        var show = await world.Run(ControllerOperations.AppShow, new EmptyArguments());
        Assert.Equal(ControllerStatus.Succeeded, show.Status);
        Assert.True(show.Changed);
        Assert.Equal(ControllerPersistence.NotApplicable, show.Persistence);
        Assert.False(world.Window.Hidden);
        Assert.Equal(ControllerOperations.AppHide, show.Inverse!.Operation);

        var hide = await world.Run(ControllerOperations.AppHide, new EmptyArguments());
        Assert.True(hide.Changed);
        Assert.True(world.Window.Hidden);
        Assert.False(hide.State!.AppVisible);
    }

    [Theory]
    [InlineData(true, false, "capture_active")]
    [InlineData(false, true, "drag_active")]
    public async Task Busy_RefusesChangesAsBusy_ReadsStillWork(bool capture, bool drag, string code)
    {
        var world = new World();
        world.Window.Capture = capture;
        world.Window.Drag = drag;

        var dock = await world.Run(ControllerOperations.Dock, new DockArguments(ControllerDockSide.Right));
        var read = await world.Run(ControllerOperations.StateRead, new EmptyArguments());

        Assert.Equal(ControllerStatus.Busy, dock.Status);
        Assert.Equal(code, dock.Code);
        Assert.Equal(DockSide.Left, world.Window.Side);
        Assert.Equal(ControllerStatus.Succeeded, read.Status);
        Assert.NotNull(read.State!.Busy);
    }

    [Fact]
    public async Task Stopping_RefusesAsUnavailable()
    {
        var world = new World();
        world.Window.Stopping = true;

        var response = await world.Run(ControllerOperations.PanelOpen, new ExpectedToolArguments());

        Assert.Equal(ControllerStatus.Unavailable, response.Status);
        Assert.Equal("stopping", response.Code);
    }

    [Fact]
    public async Task Dock_ChangesAndSaves_InverseGuardedBySide()
    {
        var world = new World();

        var dock = await world.Run(ControllerOperations.Dock, new DockArguments(ControllerDockSide.Right));

        Assert.True(dock.Changed);
        Assert.Equal(ControllerPersistence.Saved, dock.Persistence);
        Assert.Equal(1, world.Window.Saves);
        Assert.Equal(new DockArguments(ControllerDockSide.Left, ControllerDockSide.Right), Arguments<DockArguments>(dock.Inverse!));

        world.Window.Side = DockSide.Top; // moved by hand
        var conflict = await world.RunInverse(dock.Inverse!);
        Assert.Equal(ControllerStatus.Conflict, conflict.Status);
        Assert.Equal(DockSide.Top, world.Window.Side);
    }

    [Fact]
    public async Task Dock_WhenTheSaveFails_ReportsAppliedButNotSaved()
    {
        var world = new World();
        world.Window.SaveSucceeds = false;

        var dock = await world.Run(ControllerOperations.Dock, new DockArguments(ControllerDockSide.Top));

        Assert.Equal(ControllerStatus.Succeeded, dock.Status);
        Assert.True(dock.Changed);
        Assert.Equal(ControllerPersistence.NotSaved, dock.Persistence);
    }

    [Fact]
    public async Task Dock_ThatTheWindowsNeverShow_FailsAsNotShown()
    {
        var world = new World();
        world.Window.IgnoreActions = true;

        var dock = await world.Run(ControllerOperations.Dock, new DockArguments(ControllerDockSide.Top));

        Assert.Equal(ControllerStatus.Failed, dock.Status);
        Assert.Equal("not_shown", dock.Code);
        Assert.False(dock.Changed);
        Assert.Null(dock.Inverse);
    }

    [Fact]
    public async Task Appearance_IsSavedAndApplied_InverseRestoresIt()
    {
        var world = new World();

        var dark = await world.Run(ControllerOperations.AppearanceSet, new AppearanceArguments(ControllerAppearance.Dark));

        Assert.True(dark.Changed);
        Assert.Equal(ControllerPersistence.Saved, dark.Persistence);
        Assert.Equal(AppAppearanceMode.Dark, world.AppSettings.Appearance);
        Assert.Equal(ControllerTheme.Dark, dark.State!.AppliedTheme);
        Assert.Equal(new AppearanceArguments(ControllerAppearance.System, ControllerAppearance.Dark), Arguments<AppearanceArguments>(dark.Inverse!));

        var undo = await world.RunInverse(dark.Inverse!);
        Assert.Equal(ControllerStatus.Succeeded, undo.Status);
        Assert.Equal(AppAppearanceMode.System, world.Settings.SelectedAppearance);
    }

    [Fact]
    public async Task Appearance_ThatCannotBeSaved_ChangesNothing()
    {
        var world = new World();
        world.Store.Fail = true;

        var dark = await world.Run(ControllerOperations.AppearanceSet, new AppearanceArguments(ControllerAppearance.Dark));

        Assert.Equal(ControllerStatus.Failed, dark.Status);
        Assert.Equal("not_saved", dark.Code);
        Assert.False(dark.Changed);
        Assert.Equal(AppAppearanceMode.System, world.Settings.SelectedAppearance);
        Assert.Equal(AppTheme.Light, world.AppliedTheme);
    }

    [Fact]
    public async Task SizeAndZoom_ChangeAndPutBack()
    {
        var world = new World();

        var zoom = await world.Run(ControllerOperations.PanelZoom, new ZoomArguments(ControllerZoomChange.In));
        Assert.True(zoom.Changed);
        Assert.Equal(110, zoom.State!.ZoomPercent);
        Assert.Equal(new ZoomArguments(null, 100, 110), Arguments<ZoomArguments>(zoom.Inverse!));
        Assert.Equal(ControllerStatus.Succeeded, (await world.RunInverse(zoom.Inverse!)).Status);
        Assert.Equal(100, world.Toolbar.PanelZoomPercentage);

        var large = await world.Run(ControllerOperations.PanelSetSize, new PanelSizeArguments(ControllerPanelSize.Large));
        Assert.True(large.Changed);
        Assert.Equal(PanelSizePreset.Large, world.Toolbar.ActiveToolPanelSize);
        Assert.Equal(new PanelSizeArguments(ControllerPanelSize.Standard, ControllerPanelSize.Large), Arguments<PanelSizeArguments>(large.Inverse!));

        // Large stops at 100 %: zooming in further changes nothing.
        var atLimit = await world.Run(ControllerOperations.PanelZoom, new ZoomArguments(ControllerZoomChange.In));
        Assert.Equal(ControllerStatus.Succeeded, atLimit.Status);
        Assert.False(atLimit.Changed);

        var tooLarge = await world.Run(ControllerOperations.PanelZoom, new ZoomArguments(null, 140));
        Assert.Equal(ControllerStatus.InvalidInput, tooLarge.Status);
    }

    [Fact]
    public async Task PanelOpenAndClose_AreVerified()
    {
        var world = new World();

        var open = await world.Run(ControllerOperations.PanelOpen, new ExpectedToolArguments());
        Assert.True(open.Changed);
        Assert.True(open.State!.PanelVisible);
        Assert.Equal(ControllerOperations.PanelClose, open.Inverse!.Operation);

        var close = await world.Run(ControllerOperations.PanelClose, new ExpectedToolArguments());
        Assert.True(close.Changed);
        Assert.False(close.State!.PanelVisible);
        Assert.Equal(ControllerOperations.PanelOpen, close.Inverse!.Operation);

        var again = await world.Run(ControllerOperations.PanelClose, new ExpectedToolArguments());
        Assert.False(again.Changed);
    }

    [Fact]
    public async Task OrderMove_IsUndoneThroughTheSameHistory_UnlessChangedSince()
    {
        var world = new World();

        var move = await world.Run(ControllerOperations.OrderMove, new MoveToolArguments(ControllerTool.Notes, 1));
        Assert.True(move.Changed);
        Assert.Equal([ToolId.Notes, ToolId.Controller, ToolId.Translation, ToolId.QuickChat, ToolId.Calendar], world.Toolbar.OrderedTools);
        Assert.Equal(ControllerPersistence.Saved, move.Persistence);
        Assert.Equal(1, world.History.UndoCount(HistoryContext.ToolOrder)); // the same history as Settings and Ctrl+Z
        var inverse = Arguments<HistoryArguments>(move.Inverse!);
        Assert.Equal(ControllerOperations.HistoryUndo, move.Inverse!.Operation);
        Assert.Equal(ControllerHistoryContext.ToolOrder, inverse.Context);
        Assert.Equal(1, inverse.ExpectedUndoCount);

        // A manual change in Settings since then: the guarded undo refuses.
        world.Order.Move(ToolId.Calendar, 0);
        var conflict = await world.RunInverse(move.Inverse);
        Assert.Equal(ControllerStatus.Conflict, conflict.Status);
        Assert.Equal(ToolId.Calendar, world.Toolbar.OrderedTools[0]);
        Assert.Equal(2, world.History.UndoCount(HistoryContext.ToolOrder));
    }

    [Fact]
    public async Task OrderMove_Undo_RestoresTheOrder_AndRedoInverseWorks()
    {
        var world = new World();
        var move = await world.Run(ControllerOperations.OrderMove, new MoveToolArguments(ControllerTool.Calendar, 2));

        var undo = await world.RunInverse(move.Inverse!);

        Assert.Equal(ControllerStatus.Succeeded, undo.Status);
        Assert.True(undo.Changed);
        Assert.Equal(ToolOrder.All, world.Toolbar.OrderedTools);
        Assert.Equal(ControllerOperations.HistoryRedo, undo.Inverse!.Operation);

        var redo = await world.RunInverse(undo.Inverse);
        Assert.Equal(ControllerStatus.Succeeded, redo.Status);
        Assert.Equal(ToolId.Calendar, world.Toolbar.OrderedTools[1]);
    }

    [Fact]
    public async Task OrderReset_WhenDefault_IsNoChange_OtherwiseUndoable()
    {
        var world = new World();
        var nothing = await world.Run(ControllerOperations.OrderReset, new OrderArguments());
        Assert.Equal(ControllerStatus.Succeeded, nothing.Status);
        Assert.False(nothing.Changed);

        world.Order.Move(ToolId.QuickChat, 0);
        var reset = await world.Run(ControllerOperations.OrderReset, new OrderArguments());
        Assert.True(reset.Changed);
        Assert.True(reset.State!.DefaultToolOrder);
        Assert.Equal(ControllerOperations.HistoryUndo, reset.Inverse!.Operation);
    }

    [Fact]
    public async Task HistoryRedo_InAnItemContext_IsDenied()
    {
        var world = new World();

        var redo = await world.Run(ControllerOperations.HistoryRedo, new HistoryArguments(ControllerHistoryContext.Notes));

        Assert.Equal(ControllerStatus.Denied, redo.Status);
        Assert.Equal("redo_not_allowed", redo.Code);
    }

    [Fact]
    public async Task HistoryUndo_WithNothingToUndo_IsNothingToDo()
    {
        var world = new World();

        var undo = await world.Run(ControllerOperations.HistoryUndo, new HistoryArguments(ControllerHistoryContext.ToolOrder));

        Assert.Equal(ControllerStatus.NothingToDo, undo.Status);
        Assert.Equal("nothing_to_do", undo.Code);
        Assert.False(undo.Changed);
    }

    [Fact]
    public async Task HistoryUndo_OfTheOwnersOwnItemChange_IsRefused_AndUndoesNothing()
    {
        // Codex review H3: an Undo in a content history is not App Control. Without the receipt of a
        // change the Controller made, nothing in Notes, Quick Chat, Translation or Calendar is undone.
        foreach (var context in new[] { ControllerHistoryContext.Calendar, ControllerHistoryContext.Notes, ControllerHistoryContext.QuickChat, ControllerHistoryContext.Translation })
        {
            var world = new World();
            var restored = false;
            world.History.Record(new TestAction(Enum.Parse<HistoryContext>(context.ToString()), () => restored = true));

            var undo = await world.Run(ControllerOperations.HistoryUndo, new HistoryArguments(context));

            Assert.Equal(ControllerStatus.Denied, undo.Status);
            Assert.Equal("receipt_required", undo.Code);
            Assert.False(restored);
            Assert.False(undo.Changed);
            Assert.True(world.History.CanUndo(Enum.Parse<HistoryContext>(context.ToString())));
        }
    }

    [Fact]
    public async Task Requests_RunOneAtATime_AndAQueuedRequestTimesOutAsBusy()
    {
        var world = new World { QueueTimeout = TimeSpan.FromMilliseconds(100) };
        world.Window.IgnoreActions = true;
        world.WindowOperationsSettle = TimeSpan.FromMilliseconds(600);

        var slow = world.Run(ControllerOperations.Dock, new DockArguments(ControllerDockSide.Top));
        var queued = await world.Run(ControllerOperations.StateRead, new EmptyArguments());

        Assert.Equal(ControllerStatus.Busy, queued.Status);
        Assert.Equal("controller_busy", queued.Code);
        Assert.Equal("not_shown", (await slow).Code);
        Assert.Equal(ControllerStatus.Succeeded, (await world.Run(ControllerOperations.StateRead, new EmptyArguments())).Status);
    }

    [Fact]
    public async Task TurnedOffWhileQueued_RefusesTheQueuedRequest()
    {
        var world = new World();
        world.Window.IgnoreActions = true;
        world.WindowOperationsSettle = TimeSpan.FromMilliseconds(300);

        var slow = world.Run(ControllerOperations.Dock, new DockArguments(ControllerDockSide.Top));
        var queued = world.Run(ControllerOperations.StateRead, new EmptyArguments());
        world.Enabled = false;

        Assert.Equal(ControllerStatus.Denied, (await queued).Status);
        await slow;
    }

    [Fact]
    public async Task Activity_IsRecordedWithoutArguments()
    {
        var world = new World();

        await world.Run(ControllerOperations.Dock, new DockArguments(ControllerDockSide.Right));

        var activity = Assert.Single(world.Activity);
        Assert.Equal(ControllerOperations.Dock, activity.Operation);
        Assert.Equal(ControllerStatus.Succeeded, activity.Status);
        Assert.True(activity.Changed);
    }

    [Fact]
    public async Task Responses_SerializeWithinTheLimit()
    {
        var world = new World();
        var response = await world.Run(ControllerOperations.OrderMove, new MoveToolArguments(ControllerTool.Notes, 1));

        var bytes = JsonSerializer.SerializeToUtf8Bytes(response, ControllerProtocol.Json);

        Assert.InRange(bytes.Length, 1, ControllerProtocol.MaximumResponseBytes);
    }

    // ------------------------------------------------------------------ batches (protocol v2)

    private static ParsedBatch Batch(BatchExpectation? expected, params (string Operation, object Arguments)[] steps) =>
        new(steps.Select((step, index) => new ParsedControllerRequest($"test-1.{index + 1}", step.Operation, step.Arguments)).ToArray(), expected);

    private static ParsedBatch Undo(ControllerResponse response) =>
        new(response.Steps!.Reverse().Select((step, index) => new ParsedControllerRequest($"undo.{index + 1}", step.Inverse!.Operation,
            step.Inverse.Arguments.Deserialize(ControllerOperations.Arguments[step.Inverse.Operation], ControllerProtocol.Json)!)).ToArray(), null);

    [Fact]
    public async Task Batch_RunsEveryStepInOrder_WithItsOwnResultAndInverse()
    {
        var world = new World();

        var response = await world.Run(ControllerOperations.BatchRun, Batch(null,
            (ControllerOperations.Activate, new ActivateArguments(ControllerTool.Controller)),
            (ControllerOperations.Dock, new DockArguments(ControllerDockSide.Top))));

        Assert.Equal(ControllerStatus.Succeeded, response.Status);
        Assert.True(response.Changed);
        Assert.Equal([ControllerOperations.Activate, ControllerOperations.Dock], response.Steps!.Select(step => step.Operation));
        Assert.All(response.Steps!, step => Assert.Equal(ControllerStatus.Succeeded, step.Status));
        Assert.All(response.Steps!, step => Assert.NotNull(step.Inverse));
        Assert.Equal(ToolId.Controller, world.Toolbar.ActiveTool);
        Assert.Equal(DockSide.Top, world.Window.Side);
        Assert.Equal(ControllerTool.Controller, response.State!.ActiveTool);
        // Each step is reported as its own activity (the Settings status and the Controller tool see them).
        Assert.Equal([ControllerOperations.Activate, ControllerOperations.Dock], world.Activity.Select(activity => activity.Operation));
    }

    [Fact]
    public async Task Batch_WhoseExpectationNoLongerHolds_RunsNothing()
    {
        var world = new World();
        world.Order.Move(ToolId.Calendar, 0); // a manual change after AI Menu read the state

        var response = await world.Run(ControllerOperations.BatchRun, Batch(
            new BatchExpectation(ToolOrder: [ControllerTool.Controller, ControllerTool.Translation, ControllerTool.Notes, ControllerTool.QuickChat, ControllerTool.Calendar]),
            (ControllerOperations.OrderMove, new MoveToolArguments(ControllerTool.Notes, 1)),
            (ControllerOperations.Dock, new DockArguments(ControllerDockSide.Top))));

        Assert.Equal(ControllerStatus.Conflict, response.Status);
        Assert.Equal("state_changed", response.Code);
        Assert.Empty(response.Steps!);
        Assert.False(response.Changed);
        Assert.Equal(ToolId.Calendar, world.Toolbar.OrderedTools[0]);
        Assert.Equal(DockSide.Left, world.Window.Side);
        Assert.Empty(world.Activity);
    }

    [Fact]
    public async Task Batch_StopsAtTheFirstStepThatDoesNotSucceed_AndKeepsWhatWasDone()
    {
        var world = new World();

        var response = await world.Run(ControllerOperations.BatchRun, Batch(null,
            (ControllerOperations.Dock, new DockArguments(ControllerDockSide.Top)),
            (ControllerOperations.Activate, new ActivateArguments(ControllerTool.Notes, ExpectedTool: ControllerTool.Calendar)),
            (ControllerOperations.AppearanceSet, new AppearanceArguments(ControllerAppearance.Dark))));

        Assert.Equal(ControllerStatus.Conflict, response.Status);
        Assert.True(response.Changed); // the dock happened and is reported, never rolled back here
        Assert.Equal(2, response.Steps!.Count);
        Assert.Equal(ControllerStatus.Succeeded, response.Steps[0].Status);
        Assert.NotNull(response.Steps[0].Inverse);
        Assert.Equal(ControllerStatus.Conflict, response.Steps[1].Status);
        Assert.Null(response.Steps[1].Inverse);
        Assert.Equal(DockSide.Top, world.Window.Side);
        Assert.Equal(AppAppearanceMode.System, world.Settings.SelectedAppearance); // step 3 never ran
    }

    [Fact]
    public async Task Batch_OfTheInverses_NewestFirst_PutsEverythingBack()
    {
        var world = new World();
        var applied = await world.Run(ControllerOperations.BatchRun, Batch(null,
            (ControllerOperations.Activate, new ActivateArguments(ControllerTool.QuickChat)),
            (ControllerOperations.OrderMove, new MoveToolArguments(ControllerTool.Calendar, 1)),
            (ControllerOperations.AppearanceSet, new AppearanceArguments(ControllerAppearance.Dark))));
        Assert.Equal(ControllerStatus.Succeeded, applied.Status);

        var undone = await world.Run(ControllerOperations.BatchRun, Undo(applied));

        Assert.Equal(ControllerStatus.Succeeded, undone.Status);
        Assert.Equal(3, undone.Steps!.Count);
        Assert.Equal(ToolOrder.Default, world.Toolbar.OrderedTools);
        Assert.Equal(AppAppearanceMode.System, world.Settings.SelectedAppearance);
        Assert.Equal(PanelState.Closed, world.Toolbar.PanelState);
    }

    [Fact]
    public async Task Batch_WhenControlIsTurnedOff_RunsNothing()
    {
        var world = new World { Enabled = false };

        var response = await world.Run(ControllerOperations.BatchRun, Batch(null,
            (ControllerOperations.Dock, new DockArguments(ControllerDockSide.Top))));

        Assert.Equal(ControllerStatus.Denied, response.Status);
        Assert.Equal(DockSide.Left, world.Window.Side);
    }

    private static T Arguments<T>(ControllerInverse inverse) =>
        inverse.Arguments.Deserialize<T>(ControllerProtocol.Json)!;

    // ------------------------------------------------------------------ the world

    private sealed class World
    {
        private ControllerDispatcher? _dispatcher;

        public World()
        {
            Toolbar = new FloatingToolbarViewModel(ToolId.Translation);
            History = new ApplicationHistory();
            Order = new ToolOrderService(Toolbar, AppSettings, () => { }) { History = History };
            Settings = new SettingsViewModel(AppSettings, Store, _ => { });
            Settings.AppearanceChanged += mode =>
            {
                AppliedMode = mode;
                AppliedTheme = mode == AppAppearanceMode.Dark ? AppTheme.Dark : AppTheme.Light;
            };
            Settings.AppearanceStyleChanged += style => { if (!IgnoreStyle) AppliedStyle = style; };
            Window = new FakeWindow(Toolbar);
        }

        public AppSettings AppSettings { get; } = new();
        public FailingStore Store { get; } = new();
        public FloatingToolbarViewModel Toolbar { get; }
        public ApplicationHistory History { get; }
        public ToolOrderService Order { get; }
        public SettingsViewModel Settings { get; }
        public FakeWindow Window { get; }
        public AppAppearanceMode AppliedMode { get; private set; } = AppAppearanceMode.System;
        public AppTheme AppliedTheme { get; private set; } = AppTheme.Light;
        public AppAppearanceStyle AppliedStyle { get; private set; } = AppAppearanceStyle.Slate;
        /// <summary>The colours do not follow the saved style.</summary>
        public bool IgnoreStyle { get; set; }
        public ApplicationLanguageMode Language { get; set; } = ApplicationLanguageMode.System;
        public bool Enabled { get; set; } = true;
        public TimeSpan QueueTimeout { get; init; } = ControllerProtocol.QueueTimeout;
        public TimeSpan WindowOperationsSettle { get; set; } = TimeSpan.FromMilliseconds(200);
        public List<ControllerActivity> Activity { get; } = [];
        public IControllerWorkspace? Workspace { get; init; }

        /// <summary>Builds a workspace from this world's own toolbar, order, window and history (the real workspace in tests).</summary>
        public Func<World, IControllerWorkspace>? WorkspaceFactory { get; init; }
        public ControllerSettings ControllerSettings { get; } = new();
        public int PermissionSaves { get; private set; }
        public ControllerPermissions Permissions => _permissions ??= new(ControllerSettings, () => PermissionSaves++, ContentDisclosureAvailable);
        private ControllerPermissions? _permissions;
        public bool ContentDisclosureAvailable { get; init; }
        public ControllerApprovals Approvals { get; init; } = new();
        public ControllerInstructionScope Instruction { get; } = new();
        public IAiMenuClientTrust? ClientTrust { get; init; }

        private ControllerDispatcher Dispatcher => _dispatcher ??= Create();

        private ControllerDispatcher Create()
        {
            var window = new WindowOperations(Window, Toolbar) { SettleTimeout = WindowOperationsSettle };
            var operations = new ApplicationOperations(null!, null!, null!, null!)
            {
                Navigation = new NavigationOperations(Toolbar, Order) { Window = window },
                Window = window,
                Appearance = new AppearanceOperations(Settings, () => AppliedMode, () => AppliedTheme, () => AppliedStyle),
                Items = new ItemOperations(History, null, null, null, null)
            };
            var dispatcher = new ControllerDispatcher(operations, () => Language, () => Enabled, "1.0.0.0") { QueueTimeout = QueueTimeout,
                Workspace = Workspace ?? WorkspaceFactory?.Invoke(this), Permissions = Permissions, Approvals = Approvals, Instruction = Instruction, ClientTrust = ClientTrust };
            dispatcher.Activity += Activity.Add;
            return dispatcher;
        }

        public Task<ControllerResponse> Run(string operation, object arguments) =>
            Dispatcher.ExecuteAsync(new ParsedControllerRequest("test-1", operation, arguments));

        public Task<ControllerResponse> Run(string operation, object arguments, ControllerPeer peer) =>
            Dispatcher.ExecuteAsync(new ParsedControllerRequest("test-1", operation, arguments), peer);

        public Task<ControllerResponse> RunBatch(ParsedBatch batch, ControllerPeer peer) => Run(ControllerOperations.BatchRun, batch, peer);

        public void CancelRunning() => Dispatcher.CancelRunning();

        public Task<ControllerResponse> RunInverse(ControllerInverse inverse) =>
            Run(inverse.Operation, inverse.Arguments.Deserialize(ControllerOperations.Arguments[inverse.Operation], ControllerProtocol.Json)!);
    }

    private sealed class FakeWindow(FloatingToolbarViewModel toolbar) : IWindowControl
    {
        public bool Stopping { get; set; }
        public bool Capture { get; set; }
        public bool Drag { get; set; }
        public bool Hidden { get; set; }
        public DockSide Side { get; set; } = DockSide.Left;
        public bool IgnoreActions { get; set; }
        public bool SaveSucceeds { get; set; } = true;
        public int Saves { get; private set; }

        public bool IsStopping => Stopping;
        public bool IsCaptureActive => Capture;
        public bool IsDragActive => Drag;
        public bool IsApplicationHidden => Hidden;
        public bool IsToolbarReady => !Hidden;
        /// <summary>When set, decides whether the panel shows (a test acts while an operation waits for it).</summary>
        public Func<bool>? PanelVisibility { get; set; }

        public bool IsPanelVisible => PanelVisibility?.Invoke() ?? (!Hidden && toolbar.PanelState != PanelState.Closed);

        public DockSide? CurrentDockSide => Side;

        public void ShowApplication() { if (!IgnoreActions) Hidden = false; }
        public void HideApplication() { if (!IgnoreActions) Hidden = true; }
        public void DockTo(DockSide side) { if (!IgnoreActions) Side = side; }

        public bool SaveSettingsNow()
        {
            Saves++;
            return SaveSucceeds;
        }
    }

    private sealed class FailingStore : IAppSettingsStore
    {
        public bool Fail { get; set; }

        public AppSettings Load() => new();

        public bool Save(AppSettings settings) => !Fail;
    }

    private sealed class TestAction(HistoryContext context, Action undo) : IReversibleAction
    {
        public HistoryContext Context => context;

        public string Description => "test";

        public Task<HistoryResult> UndoAsync() { undo(); return Task.FromResult(HistoryResult.Done("Restored")); }

        public Task<HistoryResult> RedoAsync() => Task.FromResult(HistoryResult.Done("Deleted"));

        public Task ReleaseAsync() => Task.CompletedTask;
    }
}
