using System.Windows;
using System.Windows.Media;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Formatting;
using FloatingTools.App.Services.NotePdf;
using Xunit.Abstractions;
using static FloatingTools.Tests.Services.Pdf.PdfTestSupport;

namespace FloatingTools.Tests.Services.Pdf;

/// <summary>
/// N8B: fonts without a bold or italic face (WPF simulates one) and decorative fonts whose glyphs are
/// alternates with no character of their own. Their text must still be real, extractable text: a run
/// whose glyphs the font cannot map back to characters states its text explicitly (ActualText).
/// These do not render the PDF with Windows.Data.Pdf: that renderer keeps spinning on such fonts.
/// </summary>
[Collection(PdfExportCollection.Name)]
public sealed class NotePdfSimulatedStyleTests(ITestOutputHelper output)
{
    // Fonts that usually ship with one face only; whichever of them is installed and really needs a
    // simulated style here is used (none: the test has nothing to check on this machine).
    private static readonly string[] Candidates =
    [
        "Segoe Script", "Segoe Print", "Gabriola", "Ink Free", "Mistral", "Brush Script MT", "Lucida Handwriting",
        "Freestyle Script", "French Script MT", "Palace Script MT", "Pristina", "Papyrus", "Vivaldi", "Informal Roman",
        "Juice ITC", "Kunstler Script", "Curlz MT", "Jokerman", "Harrington", "Gigi", "Bradley Hand ITC", "Chiller"
    ];

    private static string? FamilyWithSimulation(FontWeight weight, FontStyle style, StyleSimulations wanted) =>
        OnSta(() =>
        {
            foreach (var family in Candidates)
            {
                var typeface = new Typeface(new FontFamily(family), style, weight, FontStretches.Normal);
                if (!typeface.TryGetGlyphTypeface(out var glyphTypeface)) continue;
                if (!string.Equals(glyphTypeface.FamilyNames.Values.FirstOrDefault(), family, StringComparison.OrdinalIgnoreCase)) continue; // not installed: WPF fell back
                if ((glyphTypeface.StyleSimulations & wanted) == 0) continue;
                if (!PdfFontBook.AllowsEmbedding(glyphTypeface)) continue;
                return family;
            }

            return null;
        });

    private void AssertTextSurvives(string family, NoteTextMark[] marks, string text)
    {
        using var document = Open(Export(Note("Simulated", Formatted(text, marks))));

        var page = document.GetPage(1);
        var explicitText = ActualTexts(page);
        output.WriteLine($"{family}: {explicitText.Count} explicit text span(s)");
        Assert.Equal(text, explicitText.Count > 0 ? string.Concat(explicitText) : Assert.Single(Lines(page)).Text);
        Assert.Empty(page.GetImages());
    }

    [Fact]
    public void TheTextOfASimulatedBoldFaceIsKept()
    {
        var family = FamilyWithSimulation(FontWeights.Bold, FontStyles.Normal, StyleSimulations.BoldSimulation);
        if (family is null)
        {
            output.WriteLine("No installed font needs simulated bold here: nothing to check.");
            return;
        }

        const string text = "Simulated bold text sample ABC xyz 123";
        AssertTextSurvives(family, [NoteTextMark.Bold(0, text.Length), NoteTextMark.FontFamily(0, text.Length, family), NoteTextMark.FontSize(0, text.Length, 14)], text);
    }

    [Fact]
    public void TheTextOfASimulatedItalicFaceIsKept()
    {
        var family = FamilyWithSimulation(FontWeights.Normal, FontStyles.Italic, StyleSimulations.ItalicSimulation);
        if (family is null)
        {
            output.WriteLine("No installed font needs simulated italic here: nothing to check.");
            return;
        }

        const string text = "Simulated italic text sample ABC xyz 123";
        AssertTextSurvives(family, [NoteTextMark.Italic(0, text.Length), NoteTextMark.FontFamily(0, text.Length, family), NoteTextMark.FontSize(0, text.Length, 14)], text);
    }

    [Fact]
    public void ADecorativeScriptFontKeepsItsTextWhenItsGlyphsAreAlternates()
    {
        var family = OnSta(() => new[] { "Segoe Script", "Gabriola", "Segoe Print", "Ink Free" }.FirstOrDefault(name =>
            new Typeface(new FontFamily(name), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal).TryGetGlyphTypeface(out var glyphTypeface)
            && string.Equals(glyphTypeface.FamilyNames.Values.FirstOrDefault(), name, StringComparison.OrdinalIgnoreCase)
            && PdfFontBook.AllowsEmbedding(glyphTypeface)));
        if (family is null)
        {
            output.WriteLine("No decorative script font installed here: nothing to check.");
            return;
        }

        const string text = "The quick brown fox jumps over the lazy dog";
        AssertTextSurvives(family, [NoteTextMark.FontFamily(0, text.Length, family), NoteTextMark.FontSize(0, text.Length, 14)], text);
    }
}
