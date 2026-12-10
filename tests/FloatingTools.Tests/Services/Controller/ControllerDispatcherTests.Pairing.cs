using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Controller;

namespace FloatingTools.Tests.Services.Controller;

/// <summary>
/// The Controller endpoint serves only the AI Menu the owner paired: an unpaired or unexpected
/// client is refused before the operation runs, and the refusal carries no FloatingTools state.
/// </summary>
public sealed partial class ControllerDispatcherTests
{
    private const string PairedAiMenu = @"C:\Programs\AiMenu\AiMenu.exe";

    [Fact]
    public async Task NothingPaired_TheFirstClient_IsOnlyOffered_AndGetsNothing()
    {
        var pairing = new PairedAiMenuServer(new AppSettings(), new NullStore()) { SameSession = _ => true };
        var world = new World { ClientTrust = pairing };

        var read = await world.Run(ControllerOperations.StateRead, new EmptyArguments(), new ControllerPeer(42, PairedAiMenu));
        var activate = await world.Run(ControllerOperations.Activate, new ActivateArguments(ControllerTool.Notes), new ControllerPeer(42, PairedAiMenu));

        Assert.Equal(ControllerStatus.Denied, read.Status);
        Assert.Equal(PairedAiMenuServer.NotPairedCode, read.Code);
        Assert.Null(read.State);
        Assert.Null(read.Hello);
        Assert.Equal(PairedAiMenuServer.NotPairedCode, activate.Code);
        Assert.Equal(ToolId.Translation, world.Toolbar.ActiveTool);
        Assert.Null(pairing.PairedPath);
        Assert.Equal(PairedAiMenu, pairing.PendingPath);
    }

    [Fact]
    public async Task AfterTheOwnersPair_ThePairedClient_IsServed_AndAnotherIsRefused()
    {
        var pairing = new PairedAiMenuServer(new AppSettings(), new NullStore()) { SameSession = _ => true };
        var world = new World { ClientTrust = pairing };
        await world.Run(ControllerOperations.Hello, new EmptyArguments(), new ControllerPeer(42, PairedAiMenu));
        Assert.True(pairing.Pair(PairedAiMenu));

        var served = await world.Run(ControllerOperations.StateRead, new EmptyArguments(), new ControllerPeer(43, PairedAiMenu));
        var other = await world.Run(ControllerOperations.Activate, new ActivateArguments(ControllerTool.Notes),
            new ControllerPeer(44, @"C:\Users\owner\Downloads\AiMenu.exe"));

        Assert.Equal(ControllerStatus.Succeeded, served.Status);
        Assert.NotNull(served.State);
        Assert.Equal(ControllerStatus.Denied, other.Status);
        Assert.Equal(PairedAiMenuServer.UntrustedClientCode, other.Code);
        Assert.Null(other.State);
        Assert.Equal(ToolId.Translation, world.Toolbar.ActiveTool);
        Assert.Contains(world.Activity, activity => activity.Code == PairedAiMenuServer.UntrustedClientCode);
    }

    [Fact]
    public async Task AClientInAnotherWindowsSession_IsRefused_EvenAtThePairedPath()
    {
        var settings = new AppSettings();
        settings.Controller.PairedAiMenuPath = PairedAiMenu;
        var pairing = new PairedAiMenuServer(settings, new NullStore()) { SameSession = _ => false };
        var world = new World { ClientTrust = pairing };

        var read = await world.Run(ControllerOperations.StateRead, new EmptyArguments(), new ControllerPeer(42, PairedAiMenu));

        Assert.Equal(PairedAiMenuServer.UntrustedClientCode, read.Code);
        Assert.Null(read.State);
    }

    private sealed class NullStore : IAppSettingsStore
    {
        public AppSettings Load() => new();

        public bool Save(AppSettings settings) => true;
    }
}
