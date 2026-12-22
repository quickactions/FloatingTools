using System.Reflection;
using FloatingTools.App.Notes;
using FloatingTools.App.Services;

namespace FloatingTools.Tests.ViewModels;

/// <summary>The Notes interface speaks both app languages: no word may be missing in either.</summary>
public sealed class NotesStringsTests
{
    private static IEnumerable<PropertyInfo> TextProperties() =>
        typeof(NotesStrings).GetProperties(BindingFlags.Instance | BindingFlags.Public)
            .Where(property => property.PropertyType == typeof(string));

    [Fact]
    public void EveryWordExistsInBothLanguages()
    {
        var properties = TextProperties().ToList();
        Assert.True(properties.Count > 100, $"Only {properties.Count} Notes words found.");
        foreach (var property in properties)
        {
            Assert.False(string.IsNullOrWhiteSpace((string?)property.GetValue(NotesStrings.English)), $"English {property.Name}");
            Assert.False(string.IsNullOrWhiteSpace((string?)property.GetValue(NotesStrings.Hebrew)), $"Hebrew {property.Name}");
        }
    }

    [Fact]
    public void HebrewWordsAreTranslatedNotCopiedFromEnglish()
    {
        // Words that read the same in both languages by design (symbols, units, file kinds, brand names).
        var shared = new HashSet<string>(StringComparer.Ordinal);
        var untranslated = TextProperties()
            .Where(property => (string?)property.GetValue(NotesStrings.English) is { } english
                               && english.Any(char.IsLetter)
                               && english == (string?)property.GetValue(NotesStrings.Hebrew)
                               && !shared.Contains(property.Name))
            .Select(property => property.Name)
            .ToList();
        // A handful of file-format names (PDF, HTML, Markdown) legitimately match; anything more is a missed translation.
        Assert.True(untranslated.Count <= 8, "Not translated: " + string.Join(", ", untranslated));
    }

    [Fact]
    public void HebrewWordsContainHebrewLetters()
    {
        var withoutHebrew = TextProperties()
            .Where(property => ((string?)property.GetValue(NotesStrings.Hebrew))!.Any(char.IsLetter)
                               && !((string?)property.GetValue(NotesStrings.Hebrew))!.Any(c => c is >= '\u0590' and <= '\u05FF'))
            .Select(property => property.Name)
            .ToList();
        Assert.True(withoutHebrew.Count <= 12, "No Hebrew letters in: " + string.Join(", ", withoutHebrew));
    }

    [Fact]
    public void ForPicksTheInstanceOfTheLanguage()
    {
        Assert.Same(NotesStrings.Hebrew, NotesStrings.For(ApplicationDisplayLanguage.Hebrew));
        Assert.Same(NotesStrings.English, NotesStrings.For(ApplicationDisplayLanguage.English));
    }
}
