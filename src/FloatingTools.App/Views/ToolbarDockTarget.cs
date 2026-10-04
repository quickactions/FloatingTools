using FloatingTools.App.Models;

namespace FloatingTools.App.Views;

/// <summary>
/// A toolbar dock snap that has been decided but not yet applied natively: the
/// requested placement, the placement it resolves to, and the final native bounds,
/// including the destination dock's size.
/// </summary>
internal sealed record ToolbarDockTarget(
    WindowPlacement Requested,
    WindowPlacement Placement,
    PixelRect Bounds);
