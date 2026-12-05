namespace FloatingTools.App.Models;

public enum ToolId
{
    Translation,
    Notes,
    QuickChat,
    Calendar,

    // Added last so a tool saved as a number by an early build keeps its meaning; the order
    // the user sees comes from ToolOrder.Default, where Controller is first.
    Controller
}
