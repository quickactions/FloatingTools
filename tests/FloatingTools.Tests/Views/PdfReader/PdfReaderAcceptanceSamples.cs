using System.IO;
using FloatingTools.App.Models;
using FloatingTools.Tests.Services.Pdf;
using FloatingTools.Tests.Services.Pdf.Reader;
using Xunit.Abstractions;

namespace FloatingTools.Tests.Views.PdfReader;

/// <summary>
/// Writes the synthetic PDFs for manual acceptance of the reader into
/// FLOATINGTOOLS_ACCEPTANCE_DIR (an ignored folder beside the acceptance build). Opt-in: does
/// nothing otherwise. No user documents are involved.
/// </summary>
public sealed class PdfReaderAcceptanceSamples(ITestOutputHelper output)
{
    [Fact]
    public void WriteSamples()
    {
        var folder = Environment.GetEnvironmentVariable("FLOATINGTOOLS_ACCEPTANCE_DIR");
        if (string.IsNullOrWhiteSpace(folder)) { output.WriteLine("Skipped: set FLOATINGTOOLS_ACCEPTANCE_DIR."); return; }
        Directory.CreateDirectory(folder);

        var blocks = new List<NoteBlock> { PdfTestSupport.Text("Reader acceptance — Notes export with Hebrew, English and formulas") };
        for (var section = 1; section <= 24; section++)
        {
            blocks.Add(PdfTestSupport.Text($"פרק {section}: הסתברות בדידה, משתנים מקריים ותוחלת."));
            blocks.Add(PdfTestSupport.Text($"Section {section}: discrete probability, random variables and expectation (case 2026-{section:D2})."));
            blocks.Add(PdfTestSupport.Text($"Inline formula: $E[X]=\\sum_x x\\,P(X=x)$ and mixed text: English and עברית together."));
            if (section % 4 == 0) blocks.Add(new FormulaNoteBlock { Source = @"P(A\mid B)=\frac{P(B\mid A)\,P(A)}{P(B)}" });
        }

        File.WriteAllBytes(Path.Combine(folder, "Reader sample - Hebrew and English (Notes export).pdf"),
            PdfTestSupport.Export(PdfTestSupport.Note("Reader sample", [.. blocks])).Content);
        File.WriteAllBytes(Path.Combine(folder, "Reader sample - 40 pages.pdf"), PdfFixtures.NumberedPages(40, "needle", 7, 19, 33));
        File.WriteAllBytes(Path.Combine(folder, "Reader sample - mixed sizes and rotation.pdf"), PdfFixtures.Pages(
            new FixturePage(612, 792, Lines: ["Letter portrait"]), new FixturePage(842, 595, Lines: ["A4 landscape"]),
            new FixturePage(612, 792, 90, ["Rotated 90 degrees"]), new FixturePage(300, 500, Lines: ["A small page"])));
        File.WriteAllBytes(Path.Combine(folder, "Reader sample - password protected.pdf"), PdfFixtures.PasswordProtected());
        foreach (var file in Directory.GetFiles(folder, "*.pdf")) output.WriteLine($"{Path.GetFileName(file)}: {new FileInfo(file).Length:N0} bytes");
    }
}
