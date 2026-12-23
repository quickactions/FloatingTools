using System.Buffers.Binary;
using System.ComponentModel;
using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Controller;
using FloatingTools.App.ViewModels;

namespace FloatingTools.Tests.ViewModels;

/// <summary>
/// "Open AI Menu": only the owner's click starts the paired program, and what follows is the ordinary
/// check. No real AI Menu and no real process start here.
/// </summary>
public sealed partial class ControllerToolViewModelTests
{
    private const string PairedExe = @"C:\Apps\AiMenu\AiMenu.App.exe";

    private static AssistantCallResult NotThere() => new(AssistantCallKind.Unavailable, null, "not_running");

    private sealed class Machine
    {
        public string? Paired = PairedExe;
        public bool Exists = true;
        public bool Running;
        public Exception? Failure;
        public List<string> Started { get; } = [];
        public Action? OnStart;

        public PairedAiMenuLauncher Launcher() => new(() => Paired)
        {
            FileExists = _ => Exists,
            IsRunning = _ => Running,
            Start = path =>
            {
                if (Failure is not null) throw Failure;
                Started.Add(path);
                OnStart?.Invoke();
            },
        };
    }

    /// <summary>AI Menu that answers hello only once <see cref="Up"/>.</summary>
    private sealed class SwitchableAssistant : IAiMenuAssistant
    {
        public volatile bool Up;
        public AssistantCallResult Down = NotThere();
        public List<string> Operations { get; } = [];

        public Task<AssistantCallResult> SendAsync(string requestId, string operation, object arguments, CancellationToken cancellationToken)
        {
            Operations.Add(operation);
            return Task.FromResult(Up ? Hello() : Down);
        }
    }

    private static async Task<ControllerToolViewModel> Closed(IAiMenuAssistant assistant, IAiMenuLauncher launcher, int waitMilliseconds = 3000)
    {
        var model = new ControllerToolViewModel(assistant, () => true)
        {
            Launcher = launcher,
            OpenPoll = TimeSpan.FromMilliseconds(10),
            OpenWait = TimeSpan.FromMilliseconds(waitMilliseconds),
        };
        await model.ActivateAsync();
        return model;
    }

    [Fact]
    public async Task AiMenuClosed_OnlyTheClickStartsIt_ThenTheOrdinaryCheckConnects()
    {
        var machine = new Machine();
        var assistant = new SwitchableAssistant();
        machine.OnStart = () => assistant.Up = true;
        var model = await Closed(assistant, machine.Launcher());
        await model.ActivateAsync();
        await model.RetryCommand.ExecuteAsync(null);
        model.DraftText = "dock left";

        Assert.True(model.ShowsOpenAiMenu);
        Assert.Empty(machine.Started);       // showing the tool and Retry start nothing

        await model.OpenAiMenuCommand.ExecuteAsync(null);

        Assert.Equal([PairedExe], machine.Started);
        Assert.Equal(ControllerAvailability.Ready, model.Availability);
        Assert.False(model.ShowsOpenAiMenu);
        Assert.Null(model.OpenAiMenuStatus);
        Assert.Equal("dock left", model.DraftText);
        Assert.All(assistant.Operations, operation => Assert.Equal(AssistantOperations.Hello, operation));
    }

    [Fact]
    public async Task AiMenuStartedByHandMeanwhile_TheClickConnects_AndStartsNothing()
    {
        var machine = new Machine();
        var assistant = new SwitchableAssistant();
        var model = await Closed(assistant, machine.Launcher());
        assistant.Up = true;

        await model.OpenAiMenuCommand.ExecuteAsync(null);

        Assert.Equal(ControllerAvailability.Ready, model.Availability);
        Assert.Empty(machine.Started);
    }

    [Theory]
    [InlineData(false)]   // nothing listening
    [InlineData(true)]    // AI Menu answers that FloatingTools access is off
    public async Task AiMenuRunningWithAccessOff_IsNotStartedAgain(bool answersOff)
    {
        var machine = new Machine { Running = true };
        var assistant = new SwitchableAssistant();
        if (answersOff) assistant.Down = Answered(AssistantStatus.Unavailable, AssistantAccessCodes.IntegrationOff);
        var model = await Closed(assistant, machine.Launcher());

        await model.OpenAiMenuCommand.ExecuteAsync(null);

        Assert.Empty(machine.Started);
        Assert.Contains("already running", model.OpenAiMenuStatus);
        Assert.False(model.HasSettingsLink);
    }

    [Theory]
    [InlineData(null, true, "doesn't know where")]
    [InlineData(@"\\server\share\AiMenu.App.exe", true, "doesn't know where")]
    [InlineData("//server/share/AiMenu.App.exe", true, "doesn't know where")]
    [InlineData("AiMenu.App.exe", true, "doesn't know where")]
    [InlineData(@"C:\Apps\AiMenu\run.cmd", true, "doesn't know where")]
    [InlineData(PairedExe, false, "wasn't found")]
    public async Task NoUsableProgram_StartsNothing_AndLinksToPairing(string? paired, bool exists, string said)
    {
        var machine = new Machine { Paired = paired, Exists = exists };
        var model = await Closed(new SwitchableAssistant(), machine.Launcher());
        SettingsLink? opened = null;
        model.OpenSettingsLink = link => opened = link;

        await model.OpenAiMenuCommand.ExecuteAsync(null);

        Assert.Empty(machine.Started);
        Assert.Contains(said, model.OpenAiMenuStatus);
        Assert.True(model.ShowsSettingsLinkInRecovery);
        model.OpenSettingsCommand.Execute(null);
        Assert.Equal(SettingsLinks.ToPairing, opened);
    }

    [Fact]
    public async Task ALaunchThatFails_SaysSo_AndCanBeTriedAgain()
    {
        var machine = new Machine { Failure = new Win32Exception(5, "Access is denied.") };
        var assistant = new SwitchableAssistant();
        machine.OnStart = () => assistant.Up = true;
        var model = await Closed(assistant, machine.Launcher());

        await model.OpenAiMenuCommand.ExecuteAsync(null);

        Assert.Equal(AiMenuOpenProblem.Failed, model.OpenProblem);
        Assert.Contains("Access is denied.", model.OpenAiMenuStatus);
        Assert.Equal(ControllerAvailability.AiMenuNotRunning, model.Availability);
        Assert.True(model.OpenAiMenuCommand.CanExecute(null));
        Assert.True(model.RetryCommand.CanExecute(null));

        machine.Failure = null;
        await model.OpenAiMenuCommand.ExecuteAsync(null);
        Assert.Equal(ControllerAvailability.Ready, model.Availability);
        Assert.Null(model.OpenProblem);
    }

    [Fact]
    public async Task StartedButSilent_IsReportedAfterTheWait_AndASecondClickWaitsForTheFirst()
    {
        var machine = new Machine();
        var model = await Closed(new SwitchableAssistant(), machine.Launcher(), waitMilliseconds: 150);

        var opening = model.OpenAiMenuCommand.ExecuteAsync(null);
        Assert.True(model.IsOpeningAiMenu);
        Assert.False(model.OpenAiMenuCommand.CanExecute(null));
        Assert.False(model.RetryCommand.CanExecute(null));
        await opening;

        Assert.Single(machine.Started);
        Assert.Equal(AiMenuOpenProblem.NotAnswering, model.OpenProblem);
        Assert.True(model.OpenAiMenuCommand.CanExecute(null));
        model.UiLanguage = ApplicationDisplayLanguage.Hebrew;
        Assert.Contains("הופעל אך עדיין לא ענה", model.OpenAiMenuStatus);
    }

    // ------------------------------------------------------------------ reconnecting over a real pipe

    private sealed class MemorySettings : IAppSettingsStore
    {
        public AppSettings Load() => new();
        public bool Save(AppSettings settings) => true;
    }

    private static async Task ServeHellosAsync(string name, List<byte[]> received, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            await using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await server.WaitForConnectionAsync(token);
            try
            {
                var header = new byte[4];
                await server.ReadExactlyAsync(header, token);
                var body = new byte[BinaryPrimitives.ReadInt32LittleEndian(header)];
                await server.ReadExactlyAsync(body, token);
                received.Add(body);
                var id = (string)JsonNode.Parse(body)!["request_id"]!;
                var answer = Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(
                    new AssistantResponse(AssistantProtocol.Name, AssistantProtocol.Version, id, AssistantStatus.Completed, null, null, null, null,
                        new AssistantHello("AI Menu", "1.0", [1], AssistantOperations.All, true)), AssistantProtocol.Json));
                BinaryPrimitives.WriteInt32LittleEndian(header, answer.Length);
                await server.WriteAsync(header, token);
                await server.WriteAsync(answer, token);
                await server.FlushAsync(token);
            }
            catch (IOException) { }      // the client left without writing (a refused server)
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]   // something else answers: the pairing check still decides, and nothing is sent to it
    public async Task AfterTheStart_TheRealClientReconnects_ThroughThePairingCheck(bool answeredByThePairedProgram)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var name = "AiMenu.Assistant.FtOpen-" + Guid.NewGuid().ToString("N")[..12];
        var answering = Environment.ProcessPath!;      // the pipe server below runs in this process
        var settings = new AppSettings();
        settings.Controller.PairedAiMenuPath = answeredByThePairedProgram ? answering : PairedExe;
        var pairing = new PairedAiMenuServer(settings, new MemorySettings()) { SameSession = _ => true };
        var received = new List<byte[]>();
        Task serving = Task.CompletedTask;
        var machine = new Machine { Paired = pairing.PairedPath };
        machine.OnStart = () => serving = ServeHellosAsync(name, received, stop.Token);
        var model = await Closed(new AiMenuAssistantPipeClient(name) { ServerTrust = pairing, ConnectTimeout = TimeSpan.FromMilliseconds(100) },
            machine.Launcher(), waitMilliseconds: 10_000);
        Assert.Equal(ControllerAvailability.AiMenuNotRunning, model.Availability);

        await model.OpenAiMenuCommand.ExecuteAsync(null);

        Assert.Equal(answeredByThePairedProgram ? ControllerAvailability.Ready : ControllerAvailability.UntrustedServer, model.Availability);
        Assert.Equal(answeredByThePairedProgram ? 1 : 0, received.Count);
        Assert.Null(model.OpenProblem);
        await stop.CancelAsync();
        // The fake server ends either between connections or while waiting for one.
        try { await serving; }
        catch (OperationCanceledException) { }
    }

    [Fact]
    public void TheDefaultRunningCheck_FindsThisProcessByItsFullPath()
    {
        var self = Environment.ProcessPath!;
        Assert.True(PairedAiMenuLauncher.IsRunningInThisSession(self));
        Assert.False(PairedAiMenuLauncher.IsRunningInThisSession(Path.Combine(Path.GetTempPath(), Path.GetFileName(self))));
    }
}
