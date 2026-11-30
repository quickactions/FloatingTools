using FloatingTools.App.Models;
using FloatingTools.App.Services.Languages;

namespace FloatingTools.App.ViewModels;

/// <summary>One language in a settings list: the stored code and the name shown.</summary>
public sealed record LanguageChoice(string Value, string DisplayName);

/// <summary>The shared language preferences, as the Application and Translation settings pages show them.</summary>
public sealed partial class SettingsViewModel
{
    /// <summary>The "Translate into" value meaning "between my two languages".</summary>
    public const string AutomaticTarget = "auto";

    public LanguagePreferencesService Languages { get; }

    public IReadOnlyList<LanguageChoice> LanguageChoices { get; } =
    [
        .. SupportedLanguages.All.Select(language => new LanguageChoice(
            language.Code,
            language.NativeName == language.EnglishName
                ? language.NativeName
                : $"{language.NativeName} ({language.EnglishName})"))
    ];

    public IReadOnlyList<LanguageChoice> TranslationTargetChoices =>
    [
        new(AutomaticTarget, $"Automatic ({ShortName(Languages.Current.Primary)} ↔ {ShortName(Languages.Current.Secondary)})"),
        .. LanguageChoices
    ];

    /// <summary>"My language": translations go into it by default.</summary>
    public string SelectedPrimaryLanguage
    {
        get => Languages.Current.Primary;
        set => UpdateLanguages(current =>
        {
            var code = SupportedLanguages.Normalize(value) ?? current.Primary;
            // Choosing my second language as my language swaps the two, never leaves them equal.
            return code == current.Secondary
                ? current with { Primary = code, Secondary = current.Primary }
                : current with { Primary = code };
        });
    }

    /// <summary>"Second language": where text already in my language goes.</summary>
    public string SelectedSecondaryLanguage
    {
        get => Languages.Current.Secondary;
        set => UpdateLanguages(current =>
        {
            var code = SupportedLanguages.Normalize(value) ?? current.Secondary;
            return code == current.Primary
                ? current with { Secondary = code, Primary = current.Secondary }
                : current with { Secondary = code };
        });
    }

    /// <summary>The Translation tool's target: <see cref="AutomaticTarget"/> or a language code.</summary>
    public string SelectedTranslationTarget
    {
        get => Languages.Current.TranslationTarget ?? AutomaticTarget;
        set => UpdateLanguages(current => current with
        {
            TranslationTarget = value == AutomaticTarget ? null : SupportedLanguages.Normalize(value)
        });
    }

    /// <summary>Captured screen text is translated right away (off: it waits in the composer).</summary>
    public bool TranslateCapturedText
    {
        get => Languages.Current.TranslateCapturedText;
        set => UpdateLanguages(current => current with { TranslateCapturedText = value });
    }

    /// <summary>Resting the pointer on a word of a translation shows its meaning.</summary>
    public bool TranslateWordsOnHover
    {
        get => Languages.Current.TranslateWordsOnHover;
        set => UpdateLanguages(current => current with { TranslateWordsOnHover = value });
    }

    private void UpdateLanguages(Func<LanguagePreferences, LanguagePreferences> update)
    {
        if (Languages.TryUpdate(update))
        {
            ErrorMessage = null;
        }
        else
        {
            ErrorMessage = "Could not save settings.";
            RaiseLanguagePropertiesChanged(); // the controls go back to what is stored
        }
    }

    private void RaiseLanguagePropertiesChanged()
    {
        var legacy = _settings.LanguageMode;
        if (legacy != _selectedLanguageMode)
        {
            _selectedLanguageMode = legacy;
            OnPropertyChanged(nameof(SelectedLanguageMode));
        }

        OnPropertyChanged(nameof(SelectedPrimaryLanguage));
        OnPropertyChanged(nameof(SelectedSecondaryLanguage));
        OnPropertyChanged(nameof(TranslationTargetChoices));
        OnPropertyChanged(nameof(SelectedTranslationTarget));
        OnPropertyChanged(nameof(TranslateCapturedText));
        OnPropertyChanged(nameof(TranslateWordsOnHover));
    }

    private static string ShortName(string code) => SupportedLanguages.Find(code)?.NativeName ?? code;
}
