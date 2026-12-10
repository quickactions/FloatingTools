using System.Buffers.Binary;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Controller;
using FloatingTools.App.ViewModels;

namespace FloatingTools.Tests.Services.Controller;

/// <summary>
/// The real named-pipe endpoint: framing, size and time limits, current-user-only access, never
/// sharing a name, nothing listening while off, clean shutdown; and the single-instance guard
/// that stops two FloatingTools from answering for the same data.
/// </summary>
public sealed class ControllerEndpointTests
{
    private static string NewPipeName() => "FloatingTools.Controller-Test" + Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();

    private static Task<ControllerResponse> Echo(ParsedControllerRequest request) =>
        Task.FromResult(ControllerRequestParser.Error(request.RequestId, ControllerStatus.Succeeded, "echo", request.Operation));

    private static byte[] Request(string operation = "state.read", string id = "req-1") => Encoding.UTF8.GetBytes(
        $"{{\"protocol\":\"floatingtools.controller\",\"version\":3,\"request_id\":\"{id}\",\"operation\":\"{operation}\",\"arguments\":{{}}}}");

    [Fact]
    public async Task RoundTrip_AnswersOneFramedRequestPerConnection()
    {
        var name = NewPipeName();
        await using var server = new ControllerPipeServer(name, Echo);
        Assert.True(server.TryStart(out _));

        var response = await SendAsync(name, Request());

        Assert.Equal(ControllerStatus.Succeeded, response!.Status);
        Assert.Equal("req-1", response.RequestId);
        Assert.Equal("state.read", response.Message);
    }

    [Fact]
    public async Task InvalidRequests_AreAnsweredWithoutReachingTheOperations()
    {
        var name = NewPipeName();
        var reached = 0;
        await using var server = new ControllerPipeServer(name, request => { Interlocked.Increment(ref reached); return Echo(request); });
        Assert.True(server.TryStart(out _));

        var unknown = await SendAsync(name, Request("notes.delete"));
        var malformed = await SendAsync(name, "{"u8.ToArray());

        Assert.Equal(ControllerStatus.UnsupportedOperation, unknown!.Status);
        Assert.Equal("malformed_json", malformed!.Code);
        Assert.Equal(0, reached);
    }

    [Fact]
    public async Task OversizedFrame_IsRefusedUnread()
    {
        var name = NewPipeName();
        await using var server = new ControllerPipeServer(name, Echo);
        Assert.True(server.TryStart(out _));

        await using var client = await ConnectAsync(name);
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, 10 * 1024 * 1024);
        await client.WriteAsync(header);
        await client.FlushAsync();
        var answer = await ReadAsync(client);

        Assert.Equal("request_size", answer!.Code);
    }

    [Fact]
    public async Task SlowClient_TimesOut()
    {
        var name = NewPipeName();
        await using var server = new ControllerPipeServer(name, Echo);
        Assert.True(server.TryStart(out _));

        await using var client = await ConnectAsync(name);
        await client.WriteAsync(new byte[] { 50, 0 }); // half a header, then nothing
        await client.FlushAsync();
        var answer = await ReadAsync(client);

        Assert.Equal("request_timeout", answer!.Code);
    }

    [Fact]
    public async Task SeveralClients_AreAllAnswered()
    {
        var name = NewPipeName();
        await using var server = new ControllerPipeServer(name, async request =>
        {
            await Task.Delay(50);
            return await Echo(request);
        });
        Assert.True(server.TryStart(out _));

        var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(index => SendAsync(name, Request(id: $"c{index}"), connectTimeoutMilliseconds: 10_000)));

        Assert.Equal(Enumerable.Range(0, 8).Select(index => $"c{index}"), answers.Select(answer => answer!.RequestId).Order());
    }

    [Fact]
    public async Task ASlowAnswer_WhileEveryInstanceIsBusy_DoesNotStopListening()
    {
        var name = NewPipeName();
        var slowGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new ControllerPipeServer(name, async request =>
        {
            if (request.RequestId == "slow") await slowGate.Task;
            return await Echo(request);
        });
        Assert.True(server.TryStart(out _));

        try
        {
            // Fill all four instances: three quiet clients, then the slow request as the fourth.
            var quiet = new List<NamedPipeClientStream>();
            for (var index = 0; index < 3; index++) quiet.Add(await ConnectAsync(name));
            await using var slowClient = await ConnectAsync(name);
            await ControllerPipeServer.WriteFrameAsync(slowClient, Request(id: "slow"), CancellationToken.None);

            // The three quiet clients are answered and their instances freed.
            foreach (var (client, index) in quiet.Select((client, index) => (client, index)))
            {
                await ControllerPipeServer.WriteFrameAsync(client, Request(id: $"q{index}"), CancellationToken.None);
                Assert.Equal($"q{index}", (await ReadAsync(client))!.RequestId);
                await client.DisposeAsync();
            }

            // The slow answer is still running, yet a new client is accepted and answered.
            var next = await SendAsync(name, Request(id: "next"));
            Assert.Equal("next", next!.RequestId);
            Assert.False(slowGate.Task.IsCompleted);

            slowGate.SetResult();
            Assert.Equal("slow", (await ReadAsync(slowClient))!.RequestId);
        }
        finally
        {
            slowGate.TrySetResult();
        }
    }

    [Fact]
    public async Task AFailingOperation_IsAnsweredAsAnInternalError_AndTheEndpointKeepsRunning()
    {
        var name = NewPipeName();
        var calls = 0;
        await using var server = new ControllerPipeServer(name, request =>
            Interlocked.Increment(ref calls) == 1 ? throw new InvalidOperationException("secret detail") : Echo(request));
        Assert.True(server.TryStart(out _));

        var failed = await SendAsync(name, Request());
        var next = await SendAsync(name, Request());

        Assert.Equal("internal_error", failed!.Code);
        Assert.DoesNotContain("secret", failed.Message);
        Assert.Equal(ControllerStatus.Succeeded, next!.Status);
    }

    [Fact]
    public async Task ANameAlreadyOwned_IsNeverShared()
    {
        var name = NewPipeName();
        // Something else (another FloatingTools, or any program) created the name first.
        using var squatter = new NamedPipeServerStream(name, PipeDirection.InOut, 4, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        await using var server = new ControllerPipeServer(name, Echo);

        Assert.False(server.TryStart(out var problem));
        Assert.NotNull(problem);
    }

    [Fact]
    public async Task SecondServer_ForTheSameName_DoesNotStart()
    {
        var name = NewPipeName();
        await using var first = new ControllerPipeServer(name, Echo);
        await using var second = new ControllerPipeServer(name, Echo);

        Assert.True(first.TryStart(out _));
        Assert.False(second.TryStart(out _));
        Assert.Equal(ControllerStatus.Succeeded, (await SendAsync(name, Request()))!.Status);
    }

    [Fact]
    public void Security_AllowsOnlyTheCurrentUser_AndDeniesNetworkLogons()
    {
        var security = ControllerPipeServer.CreateSecurity();
        var rules = security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<PipeAccessRule>().ToList();

        Assert.True(security.AreAccessRulesProtected); // nothing inherited
        var allow = Assert.Single(rules, rule => rule.AccessControlType == AccessControlType.Allow);
        Assert.Equal(WindowsIdentity.GetCurrent().User, allow.IdentityReference);
        Assert.False(allow.PipeAccessRights.HasFlag(PipeAccessRights.ChangePermissions));
        Assert.False(allow.PipeAccessRights.HasFlag(PipeAccessRights.TakeOwnership));
        var deny = Assert.Single(rules, rule => rule.AccessControlType == AccessControlType.Deny);
        Assert.Equal(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), deny.IdentityReference);
    }

    [Fact]
    public async Task RunningPipe_CarriesThatSecurity()
    {
        var name = NewPipeName();
        await using var server = new ControllerPipeServer(name, Echo);
        Assert.True(server.TryStart(out _));

        await using var client = await ConnectAsync(name);
        var security = client.GetAccessControl();
        var rules = security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<PipeAccessRule>().ToList();

        Assert.DoesNotContain(rules, rule => rule.AccessControlType == AccessControlType.Allow
            && !rule.IdentityReference.Equals(WindowsIdentity.GetCurrent().User));
        Assert.Contains(rules, rule => rule.AccessControlType == AccessControlType.Deny
            && rule.IdentityReference.Equals(new SecurityIdentifier(WellKnownSidType.NetworkSid, null)));
    }

    [Fact]
    public async Task RemotePath_IsRejected()
    {
        var name = NewPipeName();
        await using var server = new ControllerPipeServer(name, Echo);
        Assert.True(server.TryStart(out _));

        // The same machine through the network redirector counts as a remote client.
        await using var remote = new NamedPipeClientStream("127.0.0.1", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        var exception = await Record.ExceptionAsync(() => remote.ConnectAsync(3000));

        Assert.True(exception is TimeoutException or IOException or UnauthorizedAccessException, exception?.ToString() ?? "connected");
    }

    [Fact]
    public async Task Stopped_NothingListens()
    {
        var name = NewPipeName();
        var server = new ControllerPipeServer(name, Echo);
        Assert.True(server.TryStart(out _));
        await server.DisposeAsync();

        await using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await Assert.ThrowsAsync<TimeoutException>(() => client.ConnectAsync(300));
    }

    /// <summary>
    /// A client that sends a request and then never reads or closes: the answer is written (it fits
    /// the pipe's buffer) but the connection is closed after the response deadline, so neither this
    /// instance nor FloatingTools' exit waits on it, and the endpoint keeps serving others.
    /// </summary>
    [Fact]
    public async Task AClientThatNeverReads_IsDroppedAfterTheDeadline_AndStopIsNotHeldUp()
    {
        var name = NewPipeName();
        var server = new ControllerPipeServer(name, Echo);
        Assert.True(server.TryStart(out _));

        await using var silent = await ConnectAsync(name);
        await ControllerPipeServer.WriteFrameAsync(silent, Request(), CancellationToken.None);
        // Others are still served meanwhile.
        Assert.Equal(ControllerStatus.Succeeded, (await SendAsync(name, Request(id: "req-2")))!.Status);

        var watch = System.Diagnostics.Stopwatch.StartNew();
        await server.StopAsync().WaitAsync(ControllerProtocol.ResponseWriteTimeout + TimeSpan.FromSeconds(10));
        Assert.True(watch.Elapsed < ControllerProtocol.ResponseWriteTimeout + TimeSpan.FromSeconds(5), $"Stop took {watch.Elapsed}.");
        await server.DisposeAsync();
    }

    /// <summary>A client that disconnects right after sending: the request may still run, and the endpoint keeps serving.</summary>
    [Fact]
    public async Task AClientThatDisconnects_DoesNotStopTheEndpoint()
    {
        var name = NewPipeName();
        var ran = 0;
        await using var server = new ControllerPipeServer(name, async request =>
        {
            Interlocked.Increment(ref ran);
            return await Echo(request);
        });
        Assert.True(server.TryStart(out _));

        for (var attempt = 0; attempt < 3; attempt++)
        {
            await using var leaving = await ConnectAsync(name);
            await ControllerPipeServer.WriteFrameAsync(leaving, Request(id: $"gone-{attempt}"), CancellationToken.None);
        }

        Assert.Equal(ControllerStatus.Succeeded, (await SendAsync(name, Request(id: "after")))!.Status);
    }

    [Fact]
    public async Task WaitingForTheClientToClose_EndsAtEndOfStream_OrAtTheDeadline()
    {
        await ControllerPipeServer.WaitForClientToCloseAsync(new MemoryStream([1, 2, 3]), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));

        // An open pipe whose other end never closes: only the deadline ends the wait.
        using var reader = new System.IO.Pipes.AnonymousPipeServerStream(System.IO.Pipes.PipeDirection.In);
        await using var writer = new System.IO.Pipes.AnonymousPipeClientStream(System.IO.Pipes.PipeDirection.Out, reader.ClientSafePipeHandle);
        using var deadline = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ControllerPipeServer.WaitForClientToCloseAsync(reader, deadline.Token).WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task Stop_WaitsForARequestInProgress()
    {
        var name = NewPipeName();
        var release = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        var server = new ControllerPipeServer(name, async request =>
        {
            started.SetResult();
            await release.Task;
            return await Echo(request);
        });
        Assert.True(server.TryStart(out _));

        var pending = SendAsync(name, Request());
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var stopping = server.StopAsync();
        await Task.Delay(100);
        Assert.False(stopping.IsCompleted);

        release.SetResult();
        await stopping.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(ControllerStatus.Succeeded, (await pending)!.Status);
        await server.DisposeAsync();
    }

    // ------------------------------------------------------------------ host

    [Fact]
    public async Task Host_ListensOnlyWhileOn()
    {
        var name = NewPipeName();
        await using var host = new ControllerHost(() => new ControllerPipeServer(name, Echo));
        Assert.Equal(ControllerEndpointState.Off, host.State);

        await host.ApplyAsync(true);
        Assert.Equal(ControllerEndpointState.Listening, host.State);
        Assert.Equal(ControllerStatus.Succeeded, (await SendAsync(name, Request()))!.Status);

        await host.ApplyAsync(false);
        Assert.Equal(ControllerEndpointState.Off, host.State);
        await using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await Assert.ThrowsAsync<TimeoutException>(() => client.ConnectAsync(300));
    }

    [Fact]
    public async Task Host_ReportsANameThatIsTaken_AndRecoversWhenItIsFree()
    {
        var name = NewPipeName();
        await using var other = new ControllerHost(() => new ControllerPipeServer(name, Echo));
        await using var host = new ControllerHost(() => new ControllerPipeServer(name, Echo));
        await other.ApplyAsync(true);

        await host.ApplyAsync(true);
        Assert.Equal(ControllerEndpointState.NameTaken, host.State);

        await other.ApplyAsync(false);
        await host.ApplyAsync(false);
        await host.ApplyAsync(true);
        Assert.Equal(ControllerEndpointState.Listening, host.State);
    }

    [Fact]
    public async Task Host_QuickTogglesEndInTheLastState()
    {
        var name = NewPipeName();
        await using var host = new ControllerHost(() => new ControllerPipeServer(name, Echo));

        _ = host.ApplyAsync(true);
        _ = host.ApplyAsync(false);
        _ = host.ApplyAsync(true);
        await host.ApplyAsync(false);

        Assert.Equal(ControllerEndpointState.Off, host.State);
    }

    // ------------------------------------------------------------------ settings

    [Fact]
    public async Task Settings_AccessIsOffByDefault_AndSavedBeforeTheEndpointFollows()
    {
        var name = NewPipeName();
        var settings = new AppSettings();
        var store = new Store();
        await using var host = new ControllerHost(() => new ControllerPipeServer(name, Echo));
        var viewModel = new ControllerSettingsViewModel(settings, store, host);

        Assert.False(viewModel.IsEnabled);
        Assert.StartsWith("Off.", viewModel.StatusText);

        viewModel.IsEnabled = true;
        await host.ApplyAsync(true);
        Assert.Equal(1, store.Saves);
        Assert.True(store.Last!.Controller.Enabled);
        Assert.Equal(ControllerEndpointState.Listening, host.State);
        Assert.Equal("On. Waiting for AI Menu.", viewModel.StatusText);

        viewModel.Record(new ControllerActivity(DateTimeOffset.Now, ControllerOperations.Dock, ControllerStatus.Succeeded, true));
        Assert.StartsWith("Connected. Last request: dock", viewModel.StatusText);
        viewModel.Record(new ControllerActivity(DateTimeOffset.Now, ControllerOperations.NotesOpen, ControllerStatus.NothingToDo, false, "no_last_note"));
        Assert.EndsWith("(nothing to do: no last note).", viewModel.StatusText);

        viewModel.IsEnabled = false;
        await host.ApplyAsync(false);
        Assert.Equal(ControllerEndpointState.Off, host.State);
        Assert.StartsWith("Off.", viewModel.StatusText);
    }

    [Fact]
    public async Task Settings_ThatCannotBeSaved_LeaveAccessOff()
    {
        var name = NewPipeName();
        var settings = new AppSettings();
        await using var host = new ControllerHost(() => new ControllerPipeServer(name, Echo));
        var viewModel = new ControllerSettingsViewModel(settings, new Store { Fail = true }, host);

        viewModel.IsEnabled = true;
        await host.ApplyAsync(false);

        Assert.False(viewModel.IsEnabled);
        Assert.False(settings.Controller.Enabled);
        Assert.Equal("Could not save settings.", viewModel.ErrorMessage);
        Assert.Equal(ControllerEndpointState.Off, host.State);
    }

    [Fact]
    public void SettingsFile_WithoutAControllerSection_LoadsAsOff()
    {
        var directory = Path.Combine(Path.GetTempPath(), "FloatingTools.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "settings.json");
            File.WriteAllText(path, "{\"appearance\":\"Dark\"}");
            var service = new SettingsService(path);

            var loaded = service.Load();
            Assert.False(loaded.Controller.Enabled);

            loaded.Controller.Enabled = true;
            Assert.True(service.Save(loaded));
            Assert.True(new SettingsService(path).Load().Controller.Enabled);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // ------------------------------------------------------------------ single instance

    [Fact]
    public void SingleInstance_TheSecondLaunchSignalsTheFirst_AndOwnsNothing()
    {
        var hash = "TEST" + Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
        using var activated = new ManualResetEventSlim();
        using var acquired = new ManualResetEventSlim();
        using var finish = new ManualResetEventSlim();
        var firstOwned = false;
        // The first instance's UI thread: it owns the mutex for as long as it runs.
        var owner = new Thread(() =>
        {
            using var first = SingleInstanceGuard.AcquireByHash(hash);
            firstOwned = first.IsFirstInstance;
            first.ListenForActivation(activated.Set);
            acquired.Set();
            finish.Wait();
        });
        owner.Start();
        Assert.True(acquired.Wait(TimeSpan.FromSeconds(5)));
        try
        {
            OnThread(() =>
            {
                using var second = SingleInstanceGuard.AcquireByHash(hash);
                Assert.False(second.IsFirstInstance);
                second.SignalFirstInstance();
            });
            Assert.True(firstOwned);
            Assert.True(activated.Wait(TimeSpan.FromSeconds(5)));
        }
        finally
        {
            finish.Set();
            owner.Join();
        }

        // Released on exit: the next launch is the instance again.
        OnThread(() =>
        {
            using var next = SingleInstanceGuard.AcquireByHash(hash);
            Assert.True(next.IsFirstInstance);
        });
    }

    [Fact]
    public void SingleInstance_AfterACrash_TheNextLaunchTakesOver()
    {
        var hash = "TEST" + Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
        // Owned by a thread that ends without releasing it: the mutex is abandoned.
        OnThread(() => Assert.True(SingleInstanceGuard.AcquireByHash(hash).IsFirstInstance));

        OnThread(() =>
        {
            using var next = SingleInstanceGuard.AcquireByHash(hash);
            Assert.True(next.IsFirstInstance);
        });
    }

    [Fact]
    public void SingleInstance_DifferentDataRoots_AreDifferentInstances()
    {
        var a = AppDataLocation.InstanceHash(AppDataLocation.NormalizeScope(Path.Combine(Path.GetTempPath(), "ft-a")));
        var b = AppDataLocation.InstanceHash(AppDataLocation.NormalizeScope(Path.Combine(Path.GetTempPath(), "ft-b")));
        Assert.NotEqual(a, b);
        Assert.NotEqual(SingleInstanceGuard.MutexName(a), SingleInstanceGuard.MutexName(b));
        Assert.StartsWith(@"Local\", SingleInstanceGuard.MutexName(a)); // per logon session, never global
    }

    // ------------------------------------------------------------------ helpers

    private static void OnThread(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception exception) { failure = exception; }
        });
        thread.Start();
        thread.Join();
        if (failure is not null) throw failure;
    }

    private static async Task<NamedPipeClientStream> ConnectAsync(string name, int timeoutMilliseconds = 2000)
    {
        var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await client.ConnectAsync(timeoutMilliseconds);
        return client;
    }

    private static async Task<ControllerResponse?> SendAsync(string name, byte[] body, int connectTimeoutMilliseconds = 2000)
    {
        await using var client = await ConnectAsync(name, connectTimeoutMilliseconds);
        await ControllerPipeServer.WriteFrameAsync(client, body, CancellationToken.None);
        return await ReadAsync(client);
    }

    private static async Task<ControllerResponse?> ReadAsync(Stream client)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var frame = await ControllerPipeServer.ReadFrameAsync(client, ControllerProtocol.MaximumResponseBytes, timeout.Token);
        return frame is null ? null : JsonSerializer.Deserialize<ControllerResponse>(frame, ControllerProtocol.Json);
    }

    private sealed class Store : IAppSettingsStore
    {
        public bool Fail { get; init; }
        public int Saves { get; private set; }
        public AppSettings? Last { get; private set; }

        public AppSettings Load() => new();

        public bool Save(AppSettings settings)
        {
            if (Fail) return false;
            Saves++;
            Last = settings;
            return true;
        }
    }
}
