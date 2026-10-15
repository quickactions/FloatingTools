using System.Globalization;
using System.Windows.Media;
using FloatingTools.App.Notes.Formatting;

namespace FloatingTools.App.Controls.NoteRichText;

/// <summary>
/// What the formatting toolbar offers: preset sizes in points, and the fonts installed on
/// this computer (never a bundled font, never a font file). The installed list is read once
/// per app session, off the UI thread when possible (<see cref="Prepare"/>).
/// </summary>
internal static class NoteFontCatalog
{
    public static IReadOnlyList<double> PresetSizes { get; } = [8, 9, 10, 11, 12, 14, 16, 18, 20, 24, 28, 32, 36, 48, 72];

    private static readonly Lazy<IReadOnlyList<string>> Installed = new(LoadInstalled, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>Installed family names, sorted; usable as Notes font names only.</summary>
    public static IReadOnlyList<string> InstalledFamilies => Installed.Value;

    public static bool IsLoaded => Installed.IsValueCreated;

    /// <summary>Reads the installed fonts in the background, so the first font list opens at once.</summary>
    public static void Prepare()
    {
        if (!Installed.IsValueCreated) ThreadPool.QueueUserWorkItem(_ => _ = Installed.Value);
    }

    /// <summary>The presets, plus a size the text already has that is not one of them (shown as it is).</summary>
    public static IReadOnlyList<double> SizesWith(double? current)
    {
        if (current is not { } size || PresetSizes.Contains(size)) return PresetSizes;
        return [.. PresetSizes.Append(size).Order()];
    }

    public static string FormatSize(double points) => points.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>Families whose name starts with the query first, then those containing it.</summary>
    public static IReadOnlyList<string> Filter(IReadOnlyList<string> families, string? query)
    {
        var text = query?.Trim();
        if (string.IsNullOrEmpty(text)) return families;
        var starting = families.Where(name => name.StartsWith(text, StringComparison.CurrentCultureIgnoreCase));
        var containing = families.Where(name => !name.StartsWith(text, StringComparison.CurrentCultureIgnoreCase)
                                                && name.Contains(text, StringComparison.CurrentCultureIgnoreCase));
        return [.. starting, .. containing];
    }

    private static IReadOnlyList<string> LoadInstalled()
    {
        try
        {
            return [.. Fonts.SystemFontFamilies
                .Select(family => family.Source)
                .Where(name => !name.StartsWith('@') && NoteFontFamilies.IsValidName(name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.CurrentCultureIgnoreCase)];
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or System.IO.IOException or ArgumentException)
        {
            return []; // an unreadable fonts folder: the list offers Default only
        }
    }
}
