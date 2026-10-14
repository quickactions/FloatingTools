namespace FloatingTools.App.Notes.Formatting;

/// <summary>
/// The formatting of a selection, as a toolbar shows it. For bold and italic, null means
/// mixed. Size, family and link hold the one value the whole selection shares (null for the
/// Notes default, or when it is mixed; the Mixed flags tell which).
/// </summary>
public sealed record TextFormattingState
{
    public bool? Bold { get; init; }
    public bool? Italic { get; init; }

    /// <summary>The one link the whole selection is part of.</summary>
    public string? Link { get; init; }

    /// <summary>Some of the selection (or the caret's position) is linked.</summary>
    public bool HasLink { get; init; }

    public double? Points { get; init; }
    public bool MixedPoints { get; init; }
    public string? Family { get; init; }
    public bool MixedFamily { get; init; }

    /// <summary>The alignment every touched paragraph shares; null when they differ.</summary>
    public NoteParagraphAlignment? Alignment { get; init; }

    public bool CanFormat { get; init; } = true;
}
