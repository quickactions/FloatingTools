using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace FloatingTools.App.SharedUi.Controls;

/// <summary>
/// Opens a <see cref="ContextMenu"/> as a floating overlay anchored to the control that asked
/// for it, and tells that control while its menu is open: <see cref="InteractionState.IsMenuOpenProperty"/>
/// is true from opening until the menu closes for any reason (a choice, an outside click,
/// Escape). Hover-revealed actions show their row while it is true, so the origin of an open
/// menu never fades out from under it, and the button shows an open state. The menu closes
/// when its origin leaves the screen (unloaded, hidden with its panel or tool, or its item
/// removed), so it is never left floating without the control it belongs to.
/// </summary>
public static class AnchoredMenu
{
    public static void Open(ContextMenu menu, FrameworkElement origin, PlacementMode placement = PlacementMode.Bottom)
    {
        ArgumentNullException.ThrowIfNull(menu);
        ArgumentNullException.ThrowIfNull(origin);
        if (menu.IsOpen) menu.IsOpen = false;

        menu.PlacementTarget = origin;
        menu.Placement = placement;

        void CloseWithOrigin(object? sender, EventArgs e) => menu.IsOpen = false;
        void OnVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (e.NewValue is false) menu.IsOpen = false;
        }
        void OnClosed(object sender, RoutedEventArgs e)
        {
            menu.Closed -= OnClosed;
            origin.Unloaded -= CloseWithOrigin;
            origin.IsVisibleChanged -= OnVisibleChanged;
            // A late Closed from an earlier opening must not clear the state of the one now open.
            if (!(menu.IsOpen && ReferenceEquals(menu.PlacementTarget, origin))) InteractionState.SetIsMenuOpen(origin, false);
        }

        menu.Closed += OnClosed;
        origin.Unloaded += CloseWithOrigin;
        origin.IsVisibleChanged += OnVisibleChanged;
        InteractionState.SetIsMenuOpen(origin, true);
        menu.IsOpen = true;
        if (!menu.IsOpen) OnClosed(menu, new RoutedEventArgs()); // refused to open (origin not shown)
    }
}
