using FloatingTools.App.Models;

namespace FloatingTools.App.Services.Navigation;

/// <summary>
/// The order of the tools: the one source for the toolbar strip, the panel's Previous/Next
/// buttons, Alt+PageUp/PageDown and Ctrl+1…9. The user changes it in Settings; a tool added by
/// a later build takes its place from <see cref="Default"/> without disturbing the user's order.
/// </summary>
public static class ToolOrder
{
    /// <summary>
    /// The default order, beginning with Controller. A saved order from a build without
    /// Controller gets it inserted at the front (it has no predecessor in this list) and keeps the
    /// user's order of the other tools.
    /// </summary>
    public static IReadOnlyList<ToolId> Default { get; } =
        [ToolId.Controller, ToolId.Translation, ToolId.Notes, ToolId.QuickChat, ToolId.Calendar];

    public static IReadOnlyList<ToolId> All => Default;

    /// <summary>
    /// A complete order from saved tool names: unknown names (a tool of a newer build) and
    /// repeats are skipped, and a tool missing from the list is inserted after the tool that
    /// precedes it in <see cref="Default"/> (or first when none does).
    /// </summary>
    public static IReadOnlyList<ToolId> Normalize(IEnumerable<string>? saved)
    {
        var order = new List<ToolId>();
        foreach (var name in saved ?? [])
        {
            if (TryParse(name, out var tool) && !order.Contains(tool)) order.Add(tool);
        }

        return Complete(order);
    }

    public static IReadOnlyList<ToolId> Normalize(IEnumerable<ToolId>? order) =>
        Complete((order ?? []).Where(Default.Contains).Distinct().ToList());

    private static IReadOnlyList<ToolId> Complete(List<ToolId> order)
    {
        for (var index = 0; index < Default.Count; index++)
        {
            var tool = Default[index];
            if (order.Contains(tool)) continue;
            var insertAt = 0;
            for (var previous = index - 1; previous >= 0; previous--)
            {
                var at = order.IndexOf(Default[previous]);
                if (at < 0) continue;
                insertAt = at + 1;
                break;
            }

            order.Insert(insertAt, tool);
        }

        return order.AsReadOnly();
    }

    /// <summary>
    /// The names to save: <paramref name="order"/>, with any names this build did not
    /// understand kept at their earlier positions so a newer build finds its tools where the
    /// user put them.
    /// </summary>
    public static List<string> ToSaved(IReadOnlyList<ToolId> order, IReadOnlyList<string>? previous)
    {
        var names = order.Select(tool => tool.ToString()).ToList();
        if (previous is null) return names;
        for (var index = 0; index < previous.Count; index++)
        {
            var name = previous[index];
            if (string.IsNullOrWhiteSpace(name) || TryParse(name, out _)) continue;
            if (names.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
            names.Insert(Math.Min(index, names.Count), name);
        }

        return names;
    }

    public static bool IsDefault(IReadOnlyList<ToolId> order) => order.SequenceEqual(Default);

    /// <summary>The tool <paramref name="step"/> places after <paramref name="current"/>, wrapping around.</summary>
    public static ToolId Step(IReadOnlyList<ToolId> order, ToolId current, int step)
    {
        if (order.Count == 0) return current;
        var index = IndexOf(order, current);
        if (index < 0) return order[0];
        var next = ((index + step) % order.Count + order.Count) % order.Count;
        return order[next];
    }

    public static int IndexOf(IReadOnlyList<ToolId> order, ToolId tool)
    {
        for (var index = 0; index < order.Count; index++)
        {
            if (order[index] == tool) return index;
        }

        return -1;
    }

    /// <summary>The order with <paramref name="tool"/> moved to <paramref name="newIndex"/> (clamped).</summary>
    public static IReadOnlyList<ToolId> Move(IReadOnlyList<ToolId> order, ToolId tool, int newIndex)
    {
        var list = order.ToList();
        if (!list.Remove(tool)) return order;
        list.Insert(Math.Clamp(newIndex, 0, list.Count), tool);
        return list.AsReadOnly();
    }

    public static string DisplayName(ToolId tool) => tool switch
    {
        ToolId.Translation => "Translation",
        ToolId.Notes => "Notes",
        ToolId.QuickChat => "Quick Chat",
        ToolId.Calendar => "Calendar",
        ToolId.Controller => "Controller",
        _ => tool.ToString()
    };

    private static bool TryParse(string? name, out ToolId tool)
    {
        tool = default;
        return !string.IsNullOrWhiteSpace(name)
            && !int.TryParse(name, out _)
            && Enum.TryParse(name.Trim(), ignoreCase: true, out tool)
            && Enum.IsDefined(tool);
    }
}
