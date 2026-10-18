using System.ComponentModel;
using System.Windows.Media;

namespace FloatingTools.App.Notes.Formatting;

/// <summary>
/// N7: how Notes text with no explicit formatting looks — the Notes-wide default font,
/// size (points) and paragraph alignment. A render-time default, never stored in a note:
/// explicit formatting (N5 marks, paragraph alignment) always wins over it, and text without
/// any shows whatever the default is now.
/// </summary>
public sealed record NoteTextDefaults(string FontFamily, double Points, NoteParagraphAlignment Alignment)
{
    public const string BuiltInFontFamily = "Segoe UI";

    /// <summary>The Notes base before N7: 15 device-independent pixels.</summary>
    public const double BuiltInPoints = 11.25;

    /// <summary>What Notes looked like before N7 (and after a reset).</summary>
    public static NoteTextDefaults BuiltIn { get; } = new(BuiltInFontFamily, BuiltInPoints, NoteParagraphAlignment.Auto);

    public bool IsBuiltInFontFamily => string.Equals(FontFamily, BuiltInFontFamily, StringComparison.OrdinalIgnoreCase);

    public bool IsBuiltInSize => Points.Equals(BuiltInPoints);

    /// <summary>The default size as the editor draws it.</summary>
    public double Dips => Points * NoteFontSizes.DipsPerPoint;

    /// <summary>The default font with the built-in Notes font behind it (a missing font falls back).</summary>
    public System.Windows.Media.FontFamily CreateFontFamily() => IsBuiltInFontFamily
        ? new System.Windows.Media.FontFamily(BuiltInFontFamily)
        : new System.Windows.Media.FontFamily($"{FontFamily}, {BuiltInFontFamily}");

    /// <summary>
    /// Safe values: a font name Notes accepts (else the built-in font), a finite size clamped
    /// to 6–72 pt in quarter points (else the built-in size), a known alignment (else Auto).
    /// </summary>
    public static NoteTextDefaults Normalize(string? fontFamily, double? points, NoteParagraphAlignment? alignment) => new(
        NoteFontFamilies.Normalize(fontFamily) ?? BuiltInFontFamily,
        NormalizePoints(points),
        alignment is { } value && Enum.IsDefined(value) ? value : NoteParagraphAlignment.Auto);

    public static double NormalizePoints(double? points) =>
        points is { } value && NoteFontSizes.IsUsable(value)
            ? Math.Round(Math.Clamp(value, NoteFontSizes.MinimumPoints, NoteFontSizes.MaximumPoints) * 4, MidpointRounding.AwayFromZero) / 4
            : BuiltInPoints;
}

/// <summary>
/// The one live source of the Notes defaults: the settings write it, open Notes views bind
/// to it (and re-render when it changes), exporters read it. No polling, no disk reads.
/// </summary>
public sealed class NotesTextDefaults : INotifyPropertyChanged
{
    public static NotesTextDefaults Shared { get; } = new();

    private FontFamily _fontFamily = Family(NoteTextDefaults.BuiltIn);

    public NoteTextDefaults Value { get; private set; } = NoteTextDefaults.BuiltIn;

    /// <summary>The default font with the built-in Notes font behind it (a missing font falls back).</summary>
    public FontFamily FontFamily => _fontFamily;

    /// <summary>The default size in device-independent pixels.</summary>
    public double FontSize => Value.Dips;

    public NoteParagraphAlignment Alignment => Value.Alignment;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Makes <paramref name="defaults"/> current; listeners hear only what changed.</summary>
    public void Apply(NoteTextDefaults defaults)
    {
        var normalized = NoteTextDefaults.Normalize(defaults.FontFamily, defaults.Points, defaults.Alignment);
        var previous = Value;
        if (normalized == previous) return;
        Value = normalized;
        if (!string.Equals(previous.FontFamily, normalized.FontFamily, StringComparison.Ordinal))
        {
            _fontFamily = Family(normalized);
            Raise(nameof(FontFamily));
        }

        if (!previous.Points.Equals(normalized.Points)) Raise(nameof(FontSize));
        if (previous.Alignment != normalized.Alignment) Raise(nameof(Alignment));
        Raise(nameof(Value));
    }

    private void Raise(string property) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));

    private static FontFamily Family(NoteTextDefaults defaults) => defaults.CreateFontFamily();
}
