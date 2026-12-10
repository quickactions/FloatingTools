using System.IO.Pipes;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Controller;
using FloatingTools.App.ViewModels;

namespace FloatingTools.Tests.Services.Controller;

/// <summary>
/// FloatingTools' pairing with one AI Menu program, in both pipe directions: nothing pairs by
/// answering or connecting first (the program is only offered), only the owner's Pair for the shown
/// path saves it, another program or Windows session is refused before a byte is written, and Forget.
/// </summary>
public sealed class AiMenuServerTrustTests
{
    private const string AiMenu = @"C:\Programs\AiMenu\AiMenu.exe";

    private static PairedAiMenuServer Trust(AppSettings settings, IAppSettingsStore store) =>
        new(settings, store) { SameSession = _ => true };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheFirstProgramToAnswerOrConnect_IsOnlyOffered_NeverPaired(bool asServer)
    {
        var store = new Store();
        var settings = new AppSettings();
        var trust = Trust(settings, store);
        var changes = 0;
        trust.Changed += (_, _) => changes++;
        var peer = new ControllerPeer(42, AiMenu);

        Assert.Equal(PairedAiMenuServer.NotPairedCode, asServer ? trust.Check(peer) : trust.CheckClient(peer));
        // Answering again (any number of times) never pairs it.
        Assert.Equal(PairedAiMenuServer.NotPairedCode, asServer ? trust.Check(peer) : trust.CheckClient(peer));

        Assert.Null(trust.PairedPath);
        Assert.Null(settings.Controller.PairedAiMenuPath);
        Assert.Equal(AiMenu, trust.PendingPath);
        Assert.Equal(0, store.Saves);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void TheOwnersPair_ForTheShownPath_PairsAndSaves()
    {
        var store = new Store();
        var settings = new AppSettings();
        var trust = Trust(settings, store);
        trust.Check(new ControllerPeer(42, AiMenu));

        Assert.True(trust.Pair(AiMenu));

        Assert.Equal(AiMenu, settings.Controller.PairedAiMenuPath);
        Assert.Null(trust.PendingPath);
        Assert.Equal(1, store.Saves);
        // The same program again (another process id, any letter case) is trusted both ways.
        Assert.Null(trust.Check(new ControllerPeer(43, AiMenu.ToUpperInvariant())));
        Assert.Null(trust.CheckClient(new ControllerPeer(44, AiMenu)));
    }

    /// <summary>
    /// A program that answers after Settings showed the owner another path replaces the candidate:
    /// the owner's Pair (for what was shown) then saves nothing.
    /// </summary>
    [Fact]
    public void APairForAPathThatIsNoLongerTheCandidate_SavesNothing()
    {
        var settings = new AppSettings();
        var trust = Trust(settings, new Store());
        trust.Check(new ControllerPeer(42, AiMenu));
        trust.CheckClient(new ControllerPeer(66, @"C:\Users\owner\Downloads\AiMenu.exe"));

        Assert.False(trust.Pair(AiMenu));
        Assert.Null(settings.Controller.PairedAiMenuPath);
        Assert.False(trust.Pair(@"C:\Other\Tool.exe"));
        Assert.Null(settings.Controller.PairedAiMenuPath);
    }

    [Fact]
    public void Ignore_DropsTheCandidate_AndPairsNothing()
    {
        var settings = new AppSettings();
        var trust = Trust(settings, new Store());
        trust.Check(new ControllerPeer(42, AiMenu));

        trust.Ignore();

        Assert.Null(trust.PendingPath);
        Assert.False(trust.Pair(AiMenu));
        Assert.Null(settings.Controller.PairedAiMenuPath);
    }

    [Theory]
    [InlineData(@"C:\Users\owner\Downloads\AiMenu.exe")]
    [InlineData(@"C:\Programs\AiMenu\AiMenu.exe.evil")]
    [InlineData(@"C:\Programs\Other\Tool.exe")]
    public void AnotherProgram_AfterPairing_IsRefused_BothWays_AndNotOffered(string path)
    {
        var settings = new AppSettings();
        settings.Controller.PairedAiMenuPath = AiMenu;
        var trust = Trust(settings, new Store());

        Assert.Equal(PairedAiMenuServer.UntrustedServerCode, trust.Check(new ControllerPeer(7, path)));
        Assert.Equal(PairedAiMenuServer.UntrustedClientCode, trust.CheckClient(new ControllerPeer(7, path)));
        Assert.Equal(AiMenu, settings.Controller.PairedAiMenuPath);
        Assert.Null(trust.PendingPath);
        Assert.False(trust.Pair(path));
    }

    [Theory]
    [InlineData(0, AiMenu)]
    [InlineData(5, null)]
    [InlineData(5, "")]
    [InlineData(5, "AiMenu.exe")]
    [InlineData(5, @"\\server\share\AiMenu.exe")]
    public void AnUnidentifiedPeer_IsRefused_AndNotOffered(int processId, string? path)
    {
        var settings = new AppSettings();
        var trust = Trust(settings, new Store());

        Assert.Equal(PairedAiMenuServer.UntrustedServerCode, trust.Check(new ControllerPeer(processId, path)));
        Assert.Equal(PairedAiMenuServer.UntrustedClientCode, trust.CheckClient(new ControllerPeer(processId, path)));
        Assert.Null(trust.PendingPath);
        Assert.Null(settings.Controller.PairedAiMenuPath);
    }

    [Fact]
    public void APeerInAnotherWindowsSession_IsRefused_EvenAtThePairedPath()
    {
        var settings = new AppSettings();
        settings.Controller.PairedAiMenuPath = AiMenu;
        var trust = new PairedAiMenuServer(settings, new Store()) { SameSession = _ => false };

        Assert.Equal(PairedAiMenuServer.UntrustedServerCode, trust.Check(new ControllerPeer(42, AiMenu)));
        Assert.Equal(PairedAiMenuServer.UntrustedClientCode, trust.CheckClient(new ControllerPeer(42, AiMenu)));
    }

    [Fact]
    public void TheRealSessionCheck_AcceptsThisProcess_AndRejectsNoProcess()
    {
        Assert.True(ProcessSessions.IsSameSession(Environment.ProcessId));
        Assert.False(ProcessSessions.IsSameSession(0));
        Assert.False(ProcessSessions.IsSameSession(-1));
    }

    [Fact]
    public void APairThatCannotBeSaved_PairsNothing()
    {
        var settings = new AppSettings();
        var trust = Trust(settings, new Store { Fails = true });
        trust.Check(new ControllerPeer(42, AiMenu));

        Assert.False(trust.Pair(AiMenu));
        Assert.Null(settings.Controller.PairedAiMenuPath);
        Assert.Equal(PairedAiMenuServer.NotPairedCode, trust.Check(new ControllerPeer(42, AiMenu)));
    }

    [Fact]
    public void Forget_LeavesNothingPaired_UntilTheOwnerPairsAgain()
    {
        var settings = new AppSettings();
        settings.Controller.PairedAiMenuPath = AiMenu;
        var store = new Store();
        var trust = Trust(settings, store);
        const string moved = @"D:\Apps\AiMenu\AiMenu.exe";

        Assert.True(trust.Forget());
        Assert.Null(settings.Controller.PairedAiMenuPath);
        Assert.Equal(PairedAiMenuServer.NotPairedCode, trust.Check(new ControllerPeer(9, moved)));
        Assert.Null(trust.PairedPath);
        Assert.True(trust.Pair(moved));
        Assert.Equal(moved, trust.PairedPath);
    }

    [Fact]
    public void AForgetThatCannotBeSaved_KeepsThePairing()
    {
        var settings = new AppSettings();
        settings.Controller.PairedAiMenuPath = AiMenu;
        var trust = Trust(settings, new Store { Fails = true });

        Assert.False(trust.Forget());
        Assert.Equal(AiMenu, settings.Controller.PairedAiMenuPath);
    }

    [Fact]
    public async Task Settings_OfferTheCandidate_PairOrIgnoreIt_AndForgetThePairing()
    {
        var settings = new AppSettings();
        var store = new Store();
        var trust = Trust(settings, store);
        await using var host = new ControllerHost(() => null!);
        var model = new ControllerSettingsViewModel(settings, store, host) { Pairing = trust };
        var changed = new List<string?>();
        model.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        Assert.False(model.HasPendingAiMenu);
        Assert.False(model.CanForgetAiMenu);
        Assert.DoesNotContain(AiMenu, model.PairedAiMenuText, StringComparison.Ordinal);

        trust.Check(new ControllerPeer(42, AiMenu));
        Assert.True(model.HasPendingAiMenu);
        Assert.Contains(AiMenu, model.PendingAiMenuText, StringComparison.Ordinal);
        Assert.Contains(nameof(ControllerSettingsViewModel.HasPendingAiMenu), changed);
        Assert.Null(trust.PairedPath);

        model.IgnoreAiMenuCommand.Execute(null);
        Assert.False(model.HasPendingAiMenu);
        Assert.Null(trust.PairedPath);

        trust.CheckClient(new ControllerPeer(43, AiMenu));
        model.PairAiMenuCommand.Execute(null);
        Assert.Equal(AiMenu, trust.PairedPath);
        Assert.False(model.HasPendingAiMenu);
        Assert.True(model.CanForgetAiMenu);
        Assert.Contains(AiMenu, model.PairedAiMenuText, StringComparison.Ordinal);

        model.ForgetAiMenuCommand.Execute(null);
        Assert.Null(trust.PairedPath);
        Assert.False(model.CanForgetAiMenu);
        Assert.DoesNotContain(AiMenu, model.PairedAiMenuText, StringComparison.Ordinal);
    }

    /// <summary>Unpaired: a real pipe server is offered, never written to.</summary>
    [Fact]
    public async Task AnUnpairedServer_ReceivesNothing_AndIsOffered()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = limit.Token;
        var name = "AiMenu.Assistant.FtTest-" + Guid.NewGuid().ToString("N")[..12];
        var settings = new AppSettings();
        var trust = new PairedAiMenuServer(settings, new Store());

        await using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var connected = server.WaitForConnectionAsync(token);
        var client = new AiMenuAssistantPipeClient(name) { ServerTrust = trust };

        var result = await client.SendAsync("ft-1", AssistantOperations.Submit,
            new AssistantSubmitArguments("CANARY-instruction-text", AssistantLanguage.En), token);

        Assert.Equal(AssistantCallKind.Unavailable, result.Kind);
        Assert.Equal(PairedAiMenuServer.NotPairedCode, result.Code);
        await connected;
        var buffer = new byte[64];
        Assert.Equal(0, await server.ReadAsync(buffer, token));
        Assert.Null(settings.Controller.PairedAiMenuPath);
        Assert.Equal(Path.GetFullPath(Environment.ProcessPath!), trust.PendingPath, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A real current-user pipe answered by a program that is not the paired AI Menu (this test
    /// process): the client refuses after connecting and the server reads end-of-stream, not a request.
    /// </summary>
    [Fact]
    public async Task AnUntrustedServer_ReceivesNothing()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = limit.Token;
        var name = "AiMenu.Assistant.FtTest-" + Guid.NewGuid().ToString("N")[..12];
        var settings = new AppSettings();
        settings.Controller.PairedAiMenuPath = AiMenu;
        var trust = new PairedAiMenuServer(settings, new Store());

        await using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var connected = server.WaitForConnectionAsync(token);
        var client = new AiMenuAssistantPipeClient(name) { ServerTrust = trust };

        var result = await client.SendAsync("ft-1", AssistantOperations.Submit,
            new AssistantSubmitArguments("CANARY-instruction-text", AssistantLanguage.En), token);

        Assert.Equal(AssistantCallKind.Unavailable, result.Kind);
        Assert.Equal(PairedAiMenuServer.UntrustedServerCode, result.Code);
        await connected;
        var buffer = new byte[64];
        Assert.Equal(0, await server.ReadAsync(buffer, token));
        Assert.Equal(AiMenu, settings.Controller.PairedAiMenuPath);
    }

    /// <summary>The path offered for pairing is the one Windows reports for the pipe's server process.</summary>
    [Fact]
    public void ThePipeServerPath_IsWhatGetsPaired()
    {
        var name = "AiMenu.Assistant.FtTest-" + Guid.NewGuid().ToString("N")[..12];
        using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.CurrentUserOnly);
        using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
        client.Connect(5000);
        server.WaitForConnection();

        var peer = PipePeers.Server(client);

        Assert.Equal(Environment.ProcessId, peer.ProcessId);
        Assert.Equal(Path.GetFullPath(Environment.ProcessPath!), peer.ImagePath, StringComparer.OrdinalIgnoreCase);
    }

    private sealed class Store : IAppSettingsStore
    {
        public bool Fails { get; init; }

        public int Saves { get; private set; }

        public AppSettings Load() => new();

        public bool Save(AppSettings settings)
        {
            if (Fails) return false;
            Saves++;
            return true;
        }
    }
}
