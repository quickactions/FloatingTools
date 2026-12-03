using System.Diagnostics;

namespace FloatingTools.App.Services.Controller;

public enum ControllerEndpointState
{
    /// <summary>Controller access is off: nothing listens.</summary>
    Off,

    /// <summary>Listening for AI Menu.</summary>
    Listening,

    /// <summary>On, but another process already owns the endpoint name.</summary>
    NameTaken,

    /// <summary>On, but the endpoint could not start.</summary>
    Failed
}

/// <summary>
/// Starts and stops the Controller endpoint as access is turned on and off. While access is off
/// no pipe exists at all, so AI Menu finds FloatingTools exactly as if it were not running.
/// </summary>
public sealed class ControllerHost : IAsyncDisposable
{
    private readonly Func<ControllerPipeServer> _createServer;
    private ControllerPipeServer? _server;
    private Task _transition = Task.CompletedTask;

    public ControllerHost(Func<ControllerPipeServer> createServer)
    {
        _createServer = createServer ?? throw new ArgumentNullException(nameof(createServer));
    }

    public ControllerEndpointState State { get; private set; } = ControllerEndpointState.Off;

    public event EventHandler? StateChanged;

    /// <summary>Turns the endpoint on or off (call on the UI thread).</summary>
    public Task ApplyAsync(bool enabled)
    {
        _transition = ApplyAfterAsync(_transition, enabled);
        return _transition;
    }

    private async Task ApplyAfterAsync(Task previous, bool enabled)
    {
        await previous;
        if (!enabled)
        {
            var server = _server;
            _server = null;
            SetState(ControllerEndpointState.Off);
            if (server is not null) await server.DisposeAsync();
            return;
        }

        if (_server is not null) return;

        var created = _createServer();
        try
        {
            if (created.TryStart(out _))
            {
                _server = created;
                SetState(ControllerEndpointState.Listening);
                return;
            }

            SetState(ControllerEndpointState.NameTaken);
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or InvalidOperationException or System.IO.IOException)
        {
            Trace.TraceWarning($"FloatingTools Controller endpoint could not start: {exception.GetType().Name}");
            SetState(ControllerEndpointState.Failed);
        }

        await created.DisposeAsync();
    }

    public async ValueTask DisposeAsync() => await ApplyAsync(false);

    private void SetState(ControllerEndpointState state)
    {
        if (State == state) return;
        State = state;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }
}
