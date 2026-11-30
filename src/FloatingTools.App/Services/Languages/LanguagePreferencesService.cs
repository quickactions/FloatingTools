using FloatingTools.App.Models;

namespace FloatingTools.App.Services.Languages;

/// <summary>
/// The one place the user's languages are read and changed. Every translation entry point
/// (Translation, captured text, word hover, Notes AI) reads <see cref="Current"/>; settings
/// pages change it through <see cref="TryUpdate"/>, which persists before it notifies.
/// The old he/en <see cref="AppSettings.LanguageMode"/> is kept in step for older builds.
/// </summary>
public sealed class LanguagePreferencesService
{
    private readonly AppSettings _settings;
    private readonly IAppSettingsStore? _store;
    private LanguagePreferences _current;

    public LanguagePreferencesService(AppSettings settings, IAppSettingsStore? store = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _store = store;
        _settings.Languages ??= LanguageSettings.FromLegacy(_settings.LanguageMode);
        _current = LanguagePreferences.From(_settings.Languages);
        _current.WriteTo(_settings.Languages);
    }

    public LanguagePreferences Current => _current;

    public event EventHandler<LanguagePreferences>? Changed;

    /// <summary>Applies <paramref name="update"/> and saves; on a failed save nothing changes.</summary>
    /// <returns>False when the result was invalid (same language twice) or could not be saved.</returns>
    public bool TryUpdate(Func<LanguagePreferences, LanguagePreferences> update)
    {
        ArgumentNullException.ThrowIfNull(update);
        var next = update(_current);
        if (next == _current) return true;
        if (!SupportedLanguages.IsSupported(next.Primary)
            || !SupportedLanguages.IsSupported(next.Secondary)
            || next.Primary == next.Secondary
            || (next.TranslationTarget is { } target && !SupportedLanguages.IsSupported(target)))
            return false;

        var languages = _settings.Languages ??= new LanguageSettings();
        var previous = languages.Clone();
        var previousMode = _settings.LanguageMode;
        next.WriteTo(languages);
        _settings.LanguageMode = languages.ToLegacyMode();
        if (_store is not null && !_store.Save(_settings))
        {
            _settings.Languages = previous;
            _settings.LanguageMode = previousMode;
            return false;
        }

        _current = next;
        Changed?.Invoke(this, next);
        return true;
    }
}
