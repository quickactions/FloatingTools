using System.Windows;
using System.Windows.Controls;

namespace FloatingTools.App.SharedUi.Scrolling;

/// <summary>A logical, non-virtualized item position within a scrolling viewport.</summary>
internal sealed record KeyedScrollAnchor<TKey>(
    TKey Key,
    IReadOnlyList<TKey> PreviousOrder,
    double ViewportY,
    double ItemFraction,
    double FallbackOffset) where TKey : notnull
{
    internal static KeyedScrollAnchor<TKey>? Capture(
        ScrollViewer viewer, ItemsControl items, Func<object, TKey> keyOf)
    {
        if (viewer.ViewportHeight <= 0) return null;
        var order = items.Items.Cast<object>().Select(keyOf).ToArray();
        for (var index = 0; index < order.Length; index++)
        {
            if (items.ItemContainerGenerator.ContainerFromIndex(index) is not FrameworkElement element
                || element.ActualHeight <= 0) continue;
            var top = element.TranslatePoint(new Point(), viewer).Y;
            if (top + element.ActualHeight <= 0 || top >= viewer.ViewportHeight) continue;
            var fraction = Math.Clamp(-top / element.ActualHeight, 0, 1);
            return new KeyedScrollAnchor<TKey>(order[index], order,
                Math.Max(0, top), fraction, viewer.VerticalOffset);
        }
        return null;
    }

    internal double ResolveOffset(ScrollViewer viewer, ItemsControl items,
        Func<object, TKey> keyOf)
    {
        var current = items.Items.Cast<object>().Select(keyOf).ToArray();
        var index = Array.IndexOf(current, Key);
        if (index < 0)
        {
            var oldIndex = -1;
            for (var i = 0; i < PreviousOrder.Count; i++)
                if (EqualityComparer<TKey>.Default.Equals(PreviousOrder[i], Key))
                {
                    oldIndex = i;
                    break;
                }
            for (var distance = 1; oldIndex >= 0 && distance < PreviousOrder.Count; distance++)
            {
                // Prefer the following item when the top-visible item was deleted.
                foreach (var neighbour in new[] { oldIndex + distance, oldIndex - distance })
                    if (neighbour >= 0 && neighbour < PreviousOrder.Count
                        && (index = Array.IndexOf(current, PreviousOrder[neighbour])) >= 0)
                        break;
                if (index >= 0) break;
            }
        }

        if (index >= 0
            && items.ItemContainerGenerator.ContainerFromIndex(index) is FrameworkElement element
            && element.ActualHeight > 0)
        {
            var y = element.TranslatePoint(new Point(), viewer).Y
                + Math.Clamp(ItemFraction, 0, 1) * element.ActualHeight;
            // A narrower viewport may no longer contain the old viewport-relative Y.
            // Keep the logical point visible rather than preserving an offscreen Y.
            var visibleY = Math.Min(ViewportY, Math.Max(0, viewer.ViewportHeight - 1));
            return Math.Clamp(viewer.VerticalOffset + y - visibleY,
                0, viewer.ScrollableHeight);
        }
        return Math.Clamp(FallbackOffset, 0, viewer.ScrollableHeight);
    }
}
