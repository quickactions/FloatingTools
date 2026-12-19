using FloatingTools.App.Services.Navigation;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Controller;
using FloatingTools.App.Services.Operations;
using FloatingTools.App.ViewModels;

namespace FloatingTools.Tests.Services.Controller;

/// <summary>Showing the Controller for an approval, putting the view back, and the tool history "return" uses.</summary>
public sealed class ControllerApprovalRevealTests
{
    /// <summary>The user was in Notes, then Translation: "return" leads to Notes.</summary>
    private static (FloatingToolbarViewModel Toolbar, Func<Task<Func<Task>?>> Reveal) World(bool panelOpen = true)
    {
        var toolbar = new FloatingToolbarViewModel(ToolId.Notes);
        toolbar.SelectToolCommand.Execute(ToolId.Notes);
        toolbar.SelectToolCommand.Execute(ToolId.Translation);
        if (!panelOpen) toolbar.ClosePanelCommand.Execute(null);
        var window = new WindowOperations(new Window(toolbar), toolbar);
        var navigation = new NavigationOperations(toolbar, new ToolOrderService(toolbar, new AppSettings(), () => { }))
        {
            Window = window
        };
        return (toolbar, ControllerApprovalReveal.For(toolbar, navigation, window));
    }

    private static void AssertView(FloatingToolbarViewModel toolbar, PanelState state, ToolId tool, ToolId? previous)
    {
        Assert.Equal(state, toolbar.PanelState);
        Assert.Equal(tool, toolbar.ActiveTool);
        Assert.Equal(previous, toolbar.PreviouslyActiveTool);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RoundTrip_LeavesTheViewAndTheHistoryAsTheyWere(bool panelOpen)
    {
        var (toolbar, reveal) = World(panelOpen);

        var restore = await reveal();
        Assert.Equal(ToolId.Controller, toolbar.ActiveTool);
        await restore!();

        AssertView(toolbar, panelOpen ? PanelState.ActiveTool : PanelState.Closed, ToolId.Translation, ToolId.Notes);
    }

    [Fact]
    public async Task OpeningAnotherTool_WhileTheQuestionIsUp_Stands_AndReturnLeadsToTheToolTheyHadChosen()
    {
        var (toolbar, reveal) = World();
        var restore = await reveal();

        toolbar.SelectToolCommand.Execute(ToolId.Calendar);
        await restore!();

        AssertView(toolbar, PanelState.ActiveTool, ToolId.Calendar, ToolId.Translation);
    }

    [Fact]
    public async Task GoingBackToTheSameTool_KeepsTheEarlierPrevious()
    {
        var (toolbar, reveal) = World();
        var restore = await reveal();

        toolbar.SelectToolCommand.Execute(ToolId.Translation);
        await restore!();

        AssertView(toolbar, PanelState.ActiveTool, ToolId.Translation, ToolId.Notes);
    }

    [Fact]
    public async Task ChoosingTheController_MakesItARealVisit()
    {
        var (toolbar, reveal) = World();
        var restore = await reveal();

        toolbar.SelectToolCommand.Execute(ToolId.Controller); // the shortcut, or its button
        await restore!();

        AssertView(toolbar, PanelState.ActiveTool, ToolId.Controller, ToolId.Translation);
    }

    [Fact]
    public async Task AwayAndBackToTheController_IsNavigation_AndIsNotUndone()
    {
        var (toolbar, reveal) = World();
        var restore = await reveal();

        toolbar.SelectToolCommand.Execute(ToolId.Calendar);
        toolbar.SelectToolCommand.Execute(ToolId.Controller);
        await restore!();

        AssertView(toolbar, PanelState.ActiveTool, ToolId.Controller, ToolId.Calendar);
    }

    [Theory]
    [InlineData(PanelState.Closed)]
    [InlineData(PanelState.ApplicationSettings)]
    public async Task ClosingOrOpeningSettings_Stands_WithoutCountingTheVisit(PanelState state)
    {
        var (toolbar, reveal) = World();
        var restore = await reveal();

        if (state == PanelState.Closed) toolbar.ClosePanelCommand.Execute(null);
        else toolbar.OpenApplicationSettingsCommand.Execute(null);
        await restore!();

        AssertView(toolbar, state, ToolId.Translation, ToolId.Notes);
    }

    [Fact]
    public async Task AlreadyInTheController_NothingIsShownOrPutBack()
    {
        var (toolbar, reveal) = World();
        toolbar.SelectToolCommand.Execute(ToolId.Controller);

        Assert.Null(await reveal());
        AssertView(toolbar, PanelState.ActiveTool, ToolId.Controller, ToolId.Translation);
    }

    private sealed class Window(FloatingToolbarViewModel toolbar) : IWindowControl
    {
        public bool IsStopping => false;
        public bool IsCaptureActive => false;
        public bool IsDragActive => false;
        public bool IsApplicationHidden => false;
        public bool IsToolbarReady => true;
        public bool IsPanelVisible => toolbar.PanelState != PanelState.Closed;
        public DockSide? CurrentDockSide => DockSide.Right;
        public void ShowApplication() { }
        public void HideApplication() { }
        public void DockTo(DockSide side) { }
        public bool SaveSettingsNow() => true;
    }
}
