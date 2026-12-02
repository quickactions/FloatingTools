using System.Windows.Threading;
using FloatingTools.App.Services.History;

namespace FloatingTools.Tests.Services.History;

public sealed class ApplicationHistoryTests
{
    [Fact]
    public async Task UndoRedo_MoveTheActionBetweenStacks()
    {
        var history = new ApplicationHistory();
        var log = new List<string>();
        history.Record(Action(HistoryContext.Notes, "Note deleted", log));

        var undone = await history.UndoAsync(HistoryContext.Notes);
        Assert.True(undone.Succeeded);
        Assert.False(history.CanUndo(HistoryContext.Notes));
        Assert.True(history.CanRedo(HistoryContext.Notes));

        var redone = await history.RedoAsync(HistoryContext.Notes);
        Assert.True(redone.Succeeded);
        Assert.Equal(["undo Note deleted", "redo Note deleted"], log);
        Assert.True(history.CanUndo(HistoryContext.Notes));
    }

    [Fact]
    public async Task Contexts_AreIndependent()
    {
        var history = new ApplicationHistory();
        var log = new List<string>();
        history.Record(Action(HistoryContext.Notes, "Note deleted", log));
        history.Record(Action(HistoryContext.Translation, "Translation deleted", log));

        var result = await history.UndoAsync(HistoryContext.QuickChat);

        Assert.Equal(HistoryOutcome.NothingToDo, result.Outcome);
        Assert.Empty(log);
        await history.UndoAsync(HistoryContext.Translation);
        Assert.Equal(["undo Translation deleted"], log);
        Assert.True(history.CanUndo(HistoryContext.Notes));
    }

    [Fact]
    public async Task Record_ClearsRedoAndReleasesWhatCanNoLongerReturn()
    {
        var history = new ApplicationHistory();
        var log = new List<string>();
        var first = Action(HistoryContext.Notes, "first", log);
        history.Record(first);
        await history.UndoAsync(HistoryContext.Notes); // "first" is undone: its redo is pending

        history.Record(Action(HistoryContext.Notes, "second", log));

        Assert.False(history.CanRedo(HistoryContext.Notes));
        // Undone (not in effect): releasing it must not finish the deletion.
        Assert.True(first.IsReleased || !first.IsInEffect);
        Assert.DoesNotContain("finish first", log);
    }

    [Fact]
    public async Task Bounds_EvictTheOldestAndFinishIt()
    {
        var history = new ApplicationHistory();
        var log = new List<string>();
        var actions = Enumerable.Range(1, ApplicationHistory.MaximumEntriesPerContext + 2)
            .Select(index => Action(HistoryContext.Translation, $"a{index}", log))
            .ToList();

        foreach (var action in actions) history.Record(action);
        await history.ReleaseAllAsync();

        Assert.Contains("finish a1", log);
        Assert.Contains("finish a2", log);
        Assert.True(actions[0].IsReleased);
    }

    [Fact]
    public async Task Bounds_KeepTwentyPerContext()
    {
        var history = new ApplicationHistory();
        for (var index = 0; index < 30; index++) history.Record(Action(HistoryContext.Calendar, $"e{index}", []));

        Assert.Equal(ApplicationHistory.MaximumEntriesPerContext, history.UndoCount(HistoryContext.Calendar));
        Assert.Equal("e29", history.UndoDescription(HistoryContext.Calendar));
        await history.ReleaseAllAsync();
    }

    [Fact]
    public async Task FailedUndo_KeepsTheActionAndReportsIt()
    {
        var history = new ApplicationHistory();
        var changes = new List<HistoryChange>();
        history.Changed += (_, change) => changes.Add(change);
        history.Record(new ReversibleAction(HistoryContext.Notes, "Note deleted",
            () => Task.FromResult(HistoryResult.Failed("Could not restore the note.")),
            () => Task.FromResult(HistoryResult.Done("Note deleted"))));

        var result = await history.UndoAsync(HistoryContext.Notes);

        Assert.Equal(HistoryOutcome.Failed, result.Outcome);
        Assert.True(history.CanUndo(HistoryContext.Notes));
        Assert.False(history.CanRedo(HistoryContext.Notes));
        Assert.Equal(HistoryChangeKind.Failed, changes[^1].Kind);
    }

    [Fact]
    public async Task ThrowingUndo_BecomesAFailure()
    {
        var history = new ApplicationHistory();
        history.Record(new ReversibleAction(HistoryContext.Notes, "Note deleted",
            () => throw new IOException("disk"),
            () => Task.FromResult(HistoryResult.Done("Note deleted"))));

        var result = await history.UndoAsync(HistoryContext.Notes);

        Assert.Equal(HistoryOutcome.Failed, result.Outcome);
        Assert.True(history.CanUndo(HistoryContext.Notes));
    }

    [Fact]
    public async Task Conflict_IsReportedAndNothingMoves()
    {
        var history = new ApplicationHistory();
        history.Record(new ReversibleAction(HistoryContext.Translation, "Translation deleted",
            () => Task.FromResult(HistoryResult.Conflict("It already exists.")),
            () => Task.FromResult(HistoryResult.Done("x"))));

        var result = await history.UndoAsync(HistoryContext.Translation);

        Assert.Equal(HistoryOutcome.Conflict, result.Outcome);
        Assert.True(history.CanUndo(HistoryContext.Translation));
    }

    [Fact]
    public async Task OneStepAtATime()
    {
        var history = new ApplicationHistory();
        var gate = new TaskCompletionSource<HistoryResult>();
        history.Record(Action(HistoryContext.Notes, "b", []));
        history.Record(new ReversibleAction(HistoryContext.Notes, "a", () => gate.Task, () => Task.FromResult(HistoryResult.Done("a"))));

        var first = history.UndoAsync(HistoryContext.Notes);
        var second = await history.UndoAsync(HistoryContext.Notes);

        Assert.Equal(HistoryOutcome.NothingToDo, second.Outcome);
        gate.SetResult(HistoryResult.Done("restored"));
        Assert.True((await first).Succeeded);
    }

    [Fact]
    public async Task ReleaseAll_FinishesInEffectActionsOnceAndCloses()
    {
        var history = new ApplicationHistory();
        var log = new List<string>();
        history.Record(Action(HistoryContext.Notes, "kept", log));
        history.Record(Action(HistoryContext.QuickChat, "undone", log));
        await history.UndoAsync(HistoryContext.QuickChat);

        await history.ReleaseAllAsync();
        await history.ReleaseAllAsync();

        Assert.Equal(1, log.Count(entry => entry == "finish kept"));
        Assert.DoesNotContain("finish undone", log);
        Assert.True(history.IsClosed);
        history.Record(Action(HistoryContext.Notes, "late", log));
        await history.ReleaseAllAsync();
        Assert.Contains("finish late", log); // recorded after closing: final at once
        Assert.False(history.CanUndo(HistoryContext.Notes));
    }

    [Fact]
    public void Count_NamesOneOrMany()
    {
        Assert.Equal("Note deleted", ReversibleAction.Count(1, "Note", "notes", "deleted"));
        Assert.Equal("3 notes deleted", ReversibleAction.Count(3, "Note", "notes", "deleted"));
    }

    [Fact]
    public void Notice_ShowsReplacesAndDismisses()
    {
        WpfTestApplication.Run(() =>
        {
            var history = new ApplicationHistory();
            var notice = new UndoNoticeModel(history, Dispatcher.CurrentDispatcher)
            {
                DurationFor = _ => TimeSpan.FromMilliseconds(30)
            };

            history.Record(Action(HistoryContext.Notes, "Note deleted", []));
            Assert.True(notice.IsVisible);
            Assert.True(notice.CanUndo);
            Assert.Equal("Note deleted", notice.Message);

            history.Record(Action(HistoryContext.Translation, "3 translations deleted", []));
            Assert.Equal("3 translations deleted", notice.Message); // replaced, never stacked
            Assert.Equal(HistoryContext.Translation, notice.Context);

            notice.SetHeld(true);
            Pump(TimeSpan.FromMilliseconds(120));
            Assert.True(notice.IsVisible); // held while pointed at or focused
            notice.SetHeld(false);
            Assert.False(notice.IsVisible);

            // Ctrl+Z still works after the notice is gone.
            Assert.True(history.CanUndo(HistoryContext.Translation));
        });
    }

    [Fact]
    public void Notice_UndoActsInItsOwnContext()
    {
        WpfTestApplication.Run(() =>
        {
            var history = new ApplicationHistory();
            var log = new List<string>();
            var notice = new UndoNoticeModel(history, Dispatcher.CurrentDispatcher);
            history.Record(Action(HistoryContext.Notes, "Note deleted", log));
            history.Record(Action(HistoryContext.Calendar, "Event deleted", log));

            var result = notice.UndoAsync().GetAwaiter().GetResult();

            Assert.True(result.Succeeded);
            Assert.Equal(["undo Event deleted"], log);
            Assert.True(history.CanUndo(HistoryContext.Notes));
            notice.Dismiss();
        });
    }

    [Fact]
    public void Notice_Durations_AreBounded()
    {
        Assert.InRange(UndoNoticeModel.ActionDuration, TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(10));
        Assert.True(UndoNoticeModel.FailureDuration >= UndoNoticeModel.ActionDuration);
    }

    private static void Pump(TimeSpan duration)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = duration };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private static ReversibleAction Action(HistoryContext context, string name, List<string> log) =>
        new(context, name,
            () => { log.Add($"undo {name}"); return Task.FromResult(HistoryResult.Done($"{name} undone")); },
            () => { log.Add($"redo {name}"); return Task.FromResult(HistoryResult.Done(name)); },
            () => { log.Add($"finish {name}"); return Task.CompletedTask; });
}
