namespace FloatingTools.App.Services.Controller;

/// <summary>
/// The authorization one Controller step runs under (Codex closure review H2). It decides nothing
/// itself: <see cref="Token"/> is the run's cancellation (the owner's instruction ended or was
/// replaced, control was turned off, the pairing or a permission changed), and
/// <see cref="ThrowIfRevoked"/> also asks the dispatcher again whether what it authorized still
/// holds, and cancels <see cref="Token"/> when it does not. Workspace operations call
/// <see cref="ThrowIfRevoked"/> right before each side effect, after every wait (a tool's
/// activation, a save, a provider call). An operation that itself waits before its effect (Notes
/// saves the open note first, Calendar and Quick Chat wait for their turn) receives this object and
/// asks again at the effect; null there means the owner's own command. What was already done stays done and is reported as done.
/// </summary>
public sealed class ControllerStepAuthority : IDisposable
{
    private readonly CancellationTokenSource _source;
    private readonly Func<bool> _stillAuthorized;

    public ControllerStepAuthority(CancellationToken run, Func<bool> stillAuthorized)
    {
        _stillAuthorized = stillAuthorized ?? throw new ArgumentNullException(nameof(stillAuthorized));
        _source = CancellationTokenSource.CreateLinkedTokenSource(run);
    }

    /// <summary>Outside the Controller (the owner's own commands, tests): only the token decides.</summary>
    public static ControllerStepAuthority Unchecked(CancellationToken token = default) => new(token, static () => true);

    /// <summary>Cancelled when the run is, and once <see cref="ThrowIfRevoked"/> found the authorization gone.</summary>
    public CancellationToken Token => _source.Token;

    /// <summary>
    /// Whether the step may still act, asked now (cancels <see cref="Token"/> when it may not): for
    /// an optional further effect after the main one was made, such as showing the tool.
    /// </summary>
    public bool MayStillAct
    {
        get
        {
            if (!_source.IsCancellationRequested && !_stillAuthorized()) _source.Cancel();
            return !_source.IsCancellationRequested;
        }
    }

    /// <summary>Throws <see cref="OperationCanceledException"/> (and cancels <see cref="Token"/>) unless the step may still act.</summary>
    public void ThrowIfRevoked()
    {
        if (!MayStillAct) _source.Token.ThrowIfCancellationRequested();
    }

    public void Dispose() => _source.Dispose();
}
