using FloatingTools.App.Models;
using FloatingTools.App.Services.History;
using FloatingTools.App.Services.Navigation;
using FloatingTools.App.Services.Operations;
using FloatingTools.App.ViewModels;

namespace FloatingTools.Tests.Services.Navigation;

public sealed class ToolOrderTests
{
    [Fact]
    public void Default_BeginsWithController_ThenTranslationNotesQuickChatCalendar()
    {
        Assert.Equal([ToolId.Controller, ToolId.Translation, ToolId.Notes, ToolId.QuickChat, ToolId.Calendar], ToolOrder.Default);
        Assert.Equal(Enum.GetValues<ToolId>().Length, ToolOrder.Default.Count);
    }

    [Fact]
    public void Migration_AnOrderSavedBeforeController_KeepsTheUsersOrder_AndPutsControllerFirst()
    {
        // A customised four-tool order saved by the previous build.
        var order = ToolOrder.Normalize(["Calendar", "QuickChat", "Translation", "Notes"]);

        Assert.Equal([ToolId.Controller, ToolId.Calendar, ToolId.QuickChat, ToolId.Translation, ToolId.Notes], order);
    }

    [Fact]
    public void Migration_AControllerNameKeptByThePreviousBuild_StaysWhereTheUserPutIt()
    {
        // The previous build kept names it did not know at their places.
        var order = ToolOrder.Normalize(["Translation", "Notes", "Controller", "QuickChat", "Calendar"]);

        Assert.Equal([ToolId.Translation, ToolId.Notes, ToolId.Controller, ToolId.QuickChat, ToolId.Calendar], order);
    }

    [Fact]
    public void Normalize_NullOrEmpty_GivesDefault()
    {
        Assert.Equal(ToolOrder.Default, ToolOrder.Normalize((IEnumerable<string>?)null));
        Assert.Equal(ToolOrder.Default, ToolOrder.Normalize(Array.Empty<string>()));
    }

    [Fact]
    public void Normalize_SkipsUnknownAndRepeatedNames()
    {
        var order = ToolOrder.Normalize(["Calendar", "Timer", "calendar", "Notes", "Controller", "QuickChat", "Translation", ""]);

        Assert.Equal([ToolId.Calendar, ToolId.Notes, ToolId.Controller, ToolId.QuickChat, ToolId.Translation], order);
    }

    [Fact]
    public void Normalize_MissingTool_IsInsertedAfterItsDefaultPredecessor()
    {
        // Notes is missing: it goes right after Translation, its predecessor in the default order.
        var order = ToolOrder.Normalize(["Calendar", "Translation", "QuickChat", "Controller"]);

        Assert.Equal([ToolId.Calendar, ToolId.Translation, ToolId.Notes, ToolId.QuickChat, ToolId.Controller], order);
    }

    [Fact]
    public void Normalize_MissingFirstTool_GoesFirst()
    {
        var order = ToolOrder.Normalize(["Calendar", "QuickChat", "Notes"]);

        // Controller has no predecessor, so it goes first; Translation follows it, its default predecessor.
        Assert.Equal([ToolId.Controller, ToolId.Translation, ToolId.Calendar, ToolId.QuickChat, ToolId.Notes], order);
    }

    [Fact]
    public void ToSaved_KeepsNamesOfNewerToolsAtTheirPlaces()
    {
        var saved = ToolOrder.ToSaved(
            [ToolId.Notes, ToolId.Controller, ToolId.Translation, ToolId.QuickChat, ToolId.Calendar],
            ["Timer", "Translation", "Controller", "Notes", "QuickChat", "Calendar"]);

        Assert.Equal(["Timer", "Notes", "Controller", "Translation", "QuickChat", "Calendar"], saved);
    }

    [Theory]
    [InlineData(ToolId.Translation, 1, ToolId.Notes)]
    [InlineData(ToolId.Calendar, 1, ToolId.Controller)]
    [InlineData(ToolId.Controller, -1, ToolId.Calendar)]
    [InlineData(ToolId.Translation, -1, ToolId.Controller)]
    [InlineData(ToolId.QuickChat, -1, ToolId.Notes)]
    public void Step_IsCircular(ToolId current, int step, ToolId expected)
    {
        Assert.Equal(expected, ToolOrder.Step(ToolOrder.Default, current, step));
    }

    [Fact]
    public void Step_FollowsACustomOrder()
    {
        IReadOnlyList<ToolId> order = [ToolId.Calendar, ToolId.Translation, ToolId.QuickChat, ToolId.Notes, ToolId.Controller];

        Assert.Equal(ToolId.Translation, ToolOrder.Step(order, ToolId.Calendar, 1));
        Assert.Equal(ToolId.Controller, ToolOrder.Step(order, ToolId.Notes, 1));
        Assert.Equal(ToolId.Calendar, ToolOrder.Step(order, ToolId.Controller, 1));
        Assert.Equal(ToolId.Controller, ToolOrder.Step(order, ToolId.Calendar, -1));
    }

    [Fact]
    public void Move_ClampsAndKeepsEveryTool()
    {
        Assert.Equal([ToolId.Controller, ToolId.Notes, ToolId.QuickChat, ToolId.Calendar, ToolId.Translation],
            ToolOrder.Move(ToolOrder.Default, ToolId.Translation, 99));
        Assert.Equal([ToolId.Calendar, ToolId.Controller, ToolId.Translation, ToolId.Notes, ToolId.QuickChat],
            ToolOrder.Move(ToolOrder.Default, ToolId.Calendar, -5));
        Assert.Equal([ToolId.Translation, ToolId.Notes, ToolId.QuickChat, ToolId.Calendar, ToolId.Controller],
            ToolOrder.Move(ToolOrder.Default, ToolId.Controller, 4));
    }

    [Fact]
    public async Task Service_Move_AppliesSavesAndIsUndoable()
    {
        var (service, toolbar, settings, saves, history) = Create();

        var result = service.Move(ToolId.Calendar, 0);

        Assert.True(result.Succeeded);
        Assert.Equal([ToolId.Calendar, ToolId.Controller, ToolId.Translation, ToolId.Notes, ToolId.QuickChat], toolbar.OrderedTools);
        Assert.Equal(["Calendar", "Controller", "Translation", "Notes", "QuickChat"], settings.ToolOrder);
        Assert.Equal(1, saves());
        Assert.True(history.CanUndo(HistoryContext.ToolOrder));

        Assert.True((await history.UndoAsync(HistoryContext.ToolOrder)).Succeeded);
        Assert.Equal(ToolOrder.Default, toolbar.OrderedTools);

        Assert.True((await history.RedoAsync(HistoryContext.ToolOrder)).Succeeded);
        Assert.Equal(ToolId.Calendar, toolbar.OrderedTools[0]);
    }

    [Fact]
    public void Service_Move_NeverActivatesATool()
    {
        var (service, toolbar, _, _, _) = Create();
        var before = (toolbar.ActiveTool, toolbar.PanelState);

        service.Move(ToolId.Calendar, 0);
        service.Move(ToolId.Controller, 4);
        service.ResetToDefault();

        Assert.Equal(before, (toolbar.ActiveTool, toolbar.PanelState));
    }

    [Fact]
    public void Service_SetOrder_RefusesIncompleteOrRepeatedOrders()
    {
        var (service, toolbar, _, saves, history) = Create();

        // The four tools of the previous build are now incomplete.
        var missing = service.SetOrder([ToolId.Notes, ToolId.Translation, ToolId.QuickChat, ToolId.Calendar]);
        var repeated = service.SetOrder([ToolId.Notes, ToolId.Notes, ToolId.Translation, ToolId.QuickChat, ToolId.Calendar]);

        Assert.Equal(OperationStatus.InvalidInput, missing.Status);
        Assert.Equal(OperationStatus.InvalidInput, repeated.Status);
        Assert.Equal(ToolOrder.Default, toolbar.OrderedTools);
        Assert.Equal(0, saves());
        Assert.False(history.CanUndo(HistoryContext.ToolOrder));
    }

    [Fact]
    public async Task Service_Reset_RestoresDefaultAndIsUndoable()
    {
        var (service, toolbar, _, _, history) = Create();
        service.Move(ToolId.Translation, 4);

        service.ResetToDefault();

        Assert.True(service.IsDefault);
        await history.UndoAsync(HistoryContext.ToolOrder);
        Assert.Equal(ToolId.Translation, toolbar.OrderedTools[4]);
    }

    [Fact]
    public void Service_MoveToSamePlace_RecordsNothing()
    {
        var (service, _, _, saves, history) = Create();

        service.Move(ToolId.Controller, 0);

        Assert.Equal(0, saves());
        Assert.False(history.CanUndo(HistoryContext.ToolOrder));
    }

    [Fact]
    public void Service_KeepsUnknownSavedNames()
    {
        var settings = new AppSettings { ToolOrder = ["Timer", "Controller", "Translation", "Notes", "QuickChat", "Calendar"] };
        var toolbar = new FloatingToolbarViewModel(toolOrder: ToolOrder.Normalize(settings.ToolOrder));
        var service = new ToolOrderService(toolbar, settings, () => { });

        service.Move(ToolId.Calendar, 0);

        Assert.Equal("Timer", settings.ToolOrder![0]);
        Assert.Equal(["Timer", "Calendar", "Controller", "Translation", "Notes", "QuickChat"], settings.ToolOrder);
    }

    [Fact]
    public void Toolbar_NextPreviousAndPositions_FollowTheOrder()
    {
        var toolbar = new FloatingToolbarViewModel(ToolId.Calendar,
            toolOrder: [ToolId.Calendar, ToolId.QuickChat, ToolId.Translation, ToolId.Notes, ToolId.Controller]);
        toolbar.SelectToolCommand.Execute(ToolId.Calendar);

        toolbar.NextToolCommand.Execute(null);
        Assert.Equal(ToolId.QuickChat, toolbar.ActiveTool);
        toolbar.PreviousToolCommand.Execute(null);
        toolbar.PreviousToolCommand.Execute(null);
        Assert.Equal(ToolId.Controller, toolbar.ActiveTool);

        toolbar.SelectToolAtCommand.Execute(3);
        Assert.Equal(ToolId.Translation, toolbar.ActiveTool);
        toolbar.SelectToolAtCommand.Execute(5);
        Assert.Equal(ToolId.Controller, toolbar.ActiveTool);
        toolbar.SelectToolAtCommand.Execute(9);
        Assert.Equal(ToolId.Controller, toolbar.ActiveTool);
        Assert.Equal(PanelState.ActiveTool, toolbar.PanelState);
    }

    [Fact]
    public void Toolbar_ReturnToPreviousTool_TogglesBetweenTheLastTwo()
    {
        var toolbar = new FloatingToolbarViewModel(ToolId.Translation);
        toolbar.SelectToolCommand.Execute(ToolId.Translation);
        toolbar.SelectToolCommand.Execute(ToolId.Controller);

        toolbar.ReturnToPreviousToolCommand.Execute(null);
        Assert.Equal(ToolId.Translation, toolbar.ActiveTool);
        toolbar.ReturnToPreviousToolCommand.Execute(null);
        Assert.Equal(ToolId.Controller, toolbar.ActiveTool);
        Assert.Equal(ToolId.Translation, toolbar.PreviouslyActiveTool);
    }

    [Fact]
    public void Toolbar_ReturnToPreviousTool_WithoutHistory_OpensTheCurrentTool()
    {
        var toolbar = new FloatingToolbarViewModel(ToolId.Notes);

        toolbar.ReturnToPreviousToolCommand.Execute(null);

        Assert.Equal(ToolId.Notes, toolbar.ActiveTool);
        Assert.Equal(PanelState.ActiveTool, toolbar.PanelState);
    }

    [Fact]
    public void Toolbar_ToolTips_NameTheNeighbours()
    {
        var toolbar = new FloatingToolbarViewModel(ToolId.Translation);
        toolbar.SelectToolCommand.Execute(ToolId.Translation);

        Assert.Equal("Notes", toolbar.NextToolName);
        Assert.Equal("Controller", toolbar.PreviousToolName);
        Assert.StartsWith("Next tool: Notes", toolbar.NextToolToolTip);
    }

    [Fact]
    public void Toolbar_LastUsedController_IsRestored()
    {
        var toolbar = new FloatingToolbarViewModel(ToolId.Controller);

        Assert.Equal(ToolId.Controller, toolbar.LastUsedTool);
        Assert.Equal("Controller", toolbar.LastUsedToolName);
    }

    private static (ToolOrderService Service, FloatingToolbarViewModel Toolbar, AppSettings Settings, Func<int> Saves, ApplicationHistory History) Create()
    {
        var settings = new AppSettings();
        var toolbar = new FloatingToolbarViewModel(ToolId.Translation);
        var saves = 0;
        var history = new ApplicationHistory();
        var service = new ToolOrderService(toolbar, settings, () => saves++) { History = history };
        return (service, toolbar, settings, () => saves, history);
    }
}
