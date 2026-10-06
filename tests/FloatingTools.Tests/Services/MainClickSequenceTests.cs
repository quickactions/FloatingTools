using FloatingTools.App.Services;

namespace FloatingTools.Tests.Services;

public sealed class MainClickSequenceTests
{
    [Fact]
    public void SingleClick_UsesExistingSystemInterval()
    {
        var timer = new FakeTimer();
        var actions = new List<MainClickAction>();
        var sequence = new MainClickSequence(timer, TimeSpan.FromMilliseconds(473), actions.Add);

        sequence.FirstClick();
        Assert.Equal(TimeSpan.FromMilliseconds(473), timer.Interval);
        Assert.Empty(actions);
        timer.Fire();

        Assert.Equal([MainClickAction.Single], actions);
    }

    [Fact]
    public void SecondPress_WaitsForPossibleTripleBeforeOneDouble()
    {
        var timer = new FakeTimer();
        var actions = new List<MainClickAction>();
        var sequence = new MainClickSequence(timer, TimeSpan.FromMilliseconds(500), actions.Add);

        sequence.FirstClick();
        sequence.SecondPress();
        Assert.Empty(actions);
        timer.Fire();
        sequence.Expire();

        Assert.Equal([MainClickAction.Double], actions);
    }

    [Fact]
    public void ThirdPress_DispatchesOnceAndCancelsPendingDoubleAndFourthPress()
    {
        var timer = new FakeTimer();
        var actions = new List<MainClickAction>();
        var sequence = new MainClickSequence(timer, TimeSpan.FromMilliseconds(500), actions.Add);

        sequence.FirstClick();
        sequence.SecondPress();
        sequence.ThirdPress();
        sequence.ThirdPress();
        timer.Fire();

        Assert.Equal([MainClickAction.Triple], actions);
    }

    [Fact]
    public void DragOrOtherInteraction_CancelsPendingSingleOrDouble()
    {
        var timer = new FakeTimer();
        var actions = new List<MainClickAction>();
        var sequence = new MainClickSequence(timer, TimeSpan.FromMilliseconds(500), actions.Add);

        sequence.FirstClick();
        sequence.Cancel();
        timer.Fire();
        sequence.FirstClick();
        sequence.SecondPress();
        sequence.Cancel();
        timer.Fire();

        Assert.Empty(actions);
    }

    private sealed class FakeTimer : IMainClickTimer
    {
        private Action? _callback;
        public TimeSpan Interval { get; private set; }

        public void Start(TimeSpan interval, Action onElapsed)
        {
            Interval = interval;
            _callback = onElapsed;
        }

        public void Cancel() => _callback = null;

        public void Fire()
        {
            var callback = _callback;
            _callback = null;
            callback?.Invoke();
        }
    }
}
