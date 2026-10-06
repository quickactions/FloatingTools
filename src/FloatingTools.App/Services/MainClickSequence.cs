namespace FloatingTools.App.Services;

public interface IMainClickTimer
{
    void Start(TimeSpan interval, Action onElapsed);
    void Cancel();
}

public enum MainClickAction { Single, Double, Triple }

/// <summary>Defers a double dock move until a possible third press is ruled out.</summary>
public sealed class MainClickSequence(
    IMainClickTimer timer,
    TimeSpan doubleClickInterval,
    Action<MainClickAction> dispatch)
{
    private enum State { Idle, SinglePending, DoublePending, Consumed }
    private State _state;

    public void FirstClick()
    {
        timer.Cancel();
        _state = State.SinglePending;
        timer.Start(doubleClickInterval, Expire);
    }

    public void SecondPress()
    {
        timer.Cancel();
        _state = State.DoublePending;
        timer.Start(doubleClickInterval, Expire);
    }

    public void ThirdPress()
    {
        if (_state != State.DoublePending) return;
        timer.Cancel();
        _state = State.Consumed;
        dispatch(MainClickAction.Triple);
    }

    public void Expire()
    {
        var action = _state switch
        {
            State.SinglePending => MainClickAction.Single,
            State.DoublePending => MainClickAction.Double,
            _ => (MainClickAction?)null
        };
        timer.Cancel();
        _state = State.Idle;
        if (action is { } ready) dispatch(ready);
    }

    public void Cancel()
    {
        timer.Cancel();
        _state = State.Idle;
    }
}
