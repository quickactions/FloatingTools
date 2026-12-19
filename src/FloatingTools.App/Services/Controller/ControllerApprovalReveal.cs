using FloatingTools.App.Models;
using FloatingTools.App.Services.Operations;
using FloatingTools.App.ViewModels;

namespace FloatingTools.App.Services.Controller;

/// <summary>
/// An approval is answered in the Controller tool: shows it while the question is open, then
/// puts the owner's view back (only if they did not move on) before anything of the request
/// runs. The visit is the app's, not the owner's, so "return to the last used tool" still
/// means the tool they chose themselves.
/// </summary>
internal static class ControllerApprovalReveal
{
    /// <summary>For <see cref="ControllerApprovals.Reveal"/>.</summary>
    public static Func<Task<Func<Task>?>> For(
        FloatingToolbarViewModel toolbar, NavigationOperations navigation, WindowOperations window) => async () =>
    {
        var panelShown = toolbar.PanelState == PanelState.ActiveTool && window.IsPanelShown;
        if (panelShown && toolbar.ActiveTool == ToolId.Controller) return null;
        var visit = toolbar.BeginAutomaticVisit(ToolId.Controller);
        if (!(await navigation.ActivateAsync(ToolId.Controller)).Succeeded)
        {
            visit.Dispose();
            return null;
        }

        visit.Arrived();
        return async () =>
        {
            using (visit)
            {
                if (visit.OwnerChoseTool) return;
                if (!visit.OwnerMoved)
                {
                    if (toolbar.ActiveTool != ToolId.Controller || toolbar.PanelState != PanelState.ActiveTool) return;
                    var putBack = panelShown
                        ? (await navigation.ActivateAsync(visit.Before)).Succeeded
                        : (await window.ClosePanelAsync()).Succeeded;
                    // The owner may have acted while the windows settled: then it is theirs. (Going
                    // back to the tool already leaves the history as it was.)
                    if (!putBack || visit.OwnerChoseTool) return;
                }

                visit.RestoreHistory();
            }
        };
    };
}
