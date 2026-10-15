using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Formatting;
using FloatingTools.App.Services;

namespace FloatingTools.App.ViewModels;

/// <summary>
/// N7: the Notes settings on the Notes Settings page (opened from the Notes overview) — the
/// default font, size and alignment of Notes text without explicit formatting. The values are application
/// preferences (settings.json, <see cref="AppSettings.Notes"/>, saved with the other
/// settings); this is only where they are shown and changed. Each change is saved and made
/// live at once (<see cref="NotesTextDefaults.Shared"/>): open notes re-render, nothing in any
/// note is rewritten. Reset returns these three to the built-in defaults.
/// </summary>
public sealed partial class NotesDefaultsViewModel : ObservableObject
{
    private readonly AppSettings _settings;
    private readonly IAppSettingsStore _store;
    private IReadOnlyList<string>? _fontChoices;
    private IReadOnlyList<NotesFontSizeChoice>? _fontSizeChoices;

    [ObservableProperty]
    private string? _errorMessage;

    /// <param name="settings">The app's one settings object (shared with the global settings, saved whole).</param>
    public NotesDefaultsViewModel(AppSettings settings, IAppSettingsStore store)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _settings.Notes ??= new NotesSettings();
    }

    /// <summary>Unsaved, built-in values (tests and views without the app's settings).</summary>
    public static NotesDefaultsViewModel Detached() => new(new AppSettings(), new InMemoryAppSettingsStore());

    private NoteTextDefaults Defaults => _settings.Notes.ToDefaults();

    /// <summary>Installed fonts (read when the list is first shown), plus the current one if it is not installed.</summary>
    public IReadOnlyList<string> FontChoices => _fontChoices ??= CreateFontChoices(Defaults.FontFamily);

    public IReadOnlyList<NotesFontSizeChoice> FontSizeChoices => _fontSizeChoices ??= CreateFontSizeChoices(Defaults.Points);

    public IReadOnlyList<NotesAlignmentChoice> AlignmentChoices { get; } =
    [
        new(NoteParagraphAlignment.Auto, "Auto (follows the text direction)"),
        new(NoteParagraphAlignment.Left, "Left"),
        new(NoteParagraphAlignment.Center, "Center"),
        new(NoteParagraphAlignment.Right, "Right")
    ];

    public string SelectedFontFamily
    {
        get => Defaults.FontFamily;
        set => Change(Defaults with { FontFamily = value });
    }

    public double SelectedFontSize
    {
        get => Defaults.Points;
        set => Change(Defaults with { Points = value });
    }

    public NoteParagraphAlignment SelectedAlignment
    {
        get => Defaults.Alignment;
        set => Change(Defaults with { Alignment = value });
    }

    public bool AreBuiltIn => Defaults == NoteTextDefaults.BuiltIn;

    /// <summary>Segoe UI, 11.25 pt, Auto: how Notes looked before N7.</summary>
    [RelayCommand]
    private void Reset() => Change(NoteTextDefaults.BuiltIn);

    private void Change(NoteTextDefaults requested)
    {
        var normalized = NoteTextDefaults.Normalize(requested.FontFamily, requested.Points, requested.Alignment);
        var previous = Defaults;
        if (normalized == previous) return;
        _settings.Notes.Set(normalized);
        if (!_store.Save(_settings))
        {
            _settings.Notes.Set(previous);
            ErrorMessage = "Could not save settings.";
            RaiseChanged(); // the selectors go back to what is saved
            return;
        }

        ErrorMessage = null;
        NotesTextDefaults.Shared.Apply(normalized);
        // A value the lists do not hold yet (a font that is not installed, a custom size) joins them.
        if (_fontChoices is { } fonts && !fonts.Contains(normalized.FontFamily)) _fontChoices = null;
        if (_fontSizeChoices is { } sizes && !sizes.Any(choice => choice.Points.Equals(normalized.Points))) _fontSizeChoices = null;
        RaiseChanged();
    }

    private void RaiseChanged()
    {
        OnPropertyChanged(nameof(FontChoices));
        OnPropertyChanged(nameof(FontSizeChoices));
        OnPropertyChanged(nameof(SelectedFontFamily));
        OnPropertyChanged(nameof(SelectedFontSize));
        OnPropertyChanged(nameof(SelectedAlignment));
        OnPropertyChanged(nameof(AreBuiltIn));
    }

    private static IReadOnlyList<string> CreateFontChoices(string current)
    {
        var installed = NoteFontCatalog.InstalledFamilies;
        return installed.Contains(current, StringComparer.OrdinalIgnoreCase)
            ? installed
            : [current, .. installed];
    }

    private static IReadOnlyList<NotesFontSizeChoice> CreateFontSizeChoices(double current) =>
        NoteFontCatalog.PresetSizes.Append(NoteTextDefaults.BuiltInPoints).Append(current)
            .Distinct()
            .Order()
            .Select(points => new NotesFontSizeChoice(points, points.Equals(NoteTextDefaults.BuiltInPoints)
                ? $"{NoteFontCatalog.FormatSize(points)} pt (built-in)"
                : $"{NoteFontCatalog.FormatSize(points)} pt"))
            .ToList();
}

public sealed record NotesFontSizeChoice(double Points, string DisplayName);

public sealed record NotesAlignmentChoice(NoteParagraphAlignment Value, string DisplayName);
