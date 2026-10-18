using System.Diagnostics;
using System.IO;
using System.Text;
using FloatingTools.App.Models;
using FloatingTools.App.Notes;
using FloatingTools.App.Notes.Formatting;
using FloatingTools.App.Notes.Import;
using FloatingTools.App.Services.NotePdf;
using SkiaSharp;
using Xunit.Abstractions;
using static FloatingTools.Tests.Services.Pdf.PdfTestSupport;

namespace FloatingTools.Tests.Services.Pdf;

/// <summary>
/// N8B: where the time of an export goes (WPF layout, reading the pages, writing the PDF), for a
/// short note, a long prose note, a formula-heavy note, an image note and a large imported
/// Markdown note. The limits are generous guards against regressions; the numbers are printed.
/// </summary>
[Collection(PdfExportCollection.Name)]
public sealed class NotePdfPerformanceTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"FloatingTools-pdf-perf-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    private NotePdfRenderMetrics Measure(string name, NoteDocument note, double limitSeconds)
    {
        NotePdfRender? render = null;
        var allocatedBefore = GC.GetTotalAllocatedBytes(precise: false);
        OnSta(() => render = NotePdfRenderer.Render(note, NoteTextDefaults.BuiltIn), TimeSpan.FromSeconds(limitSeconds * 2));
        var metrics = render!.Metrics;
        var allocatedMb = (GC.GetTotalAllocatedBytes(precise: false) - allocatedBefore) / 1048576.0;
        var peakMb = Process.GetCurrentProcess().PeakWorkingSet64 / 1048576.0;
        output.WriteLine(
            $"{name}: pages={metrics.Pages} build={metrics.BuildMilliseconds}ms layout={metrics.LayoutMilliseconds}ms " +
            $"record={metrics.RecordMilliseconds}ms write={metrics.WriteMilliseconds}ms total={metrics.TotalMilliseconds}ms " +
            $"size={metrics.Bytes / 1024.0:0.#}KB allocated={allocatedMb:0}MB peakWorkingSet(process)={peakMb:0}MB");
        Assert.True(metrics.Pages > 0);
        Assert.True(metrics.TotalMilliseconds < limitSeconds * 1000, $"{name} took {metrics.TotalMilliseconds} ms");
        return metrics;
    }

    [Fact]
    public void ShortNote() =>
        Measure("short", Note("Short", Text("A short note\nwith three lines\nשורה בעברית"), new FormulaNoteBlock { Source = @"\dfrac{a}{b}" }), 10);

    [Fact]
    public void MultiPageProseNote()
    {
        var lines = Enumerable.Range(1, 800).Select(index => index % 4 == 0
            ? $"שורה {index} בעברית עם טקסט ארוך מספיק כדי להתעטף לשורה שנייה בעמוד"
            : $"Line {index}: readable English prose that is long enough to wrap onto a second line of the page, again and again.");
        Measure("prose", Note("Prose", Text(string.Join("\n", lines))), 60);
    }

    [Fact]
    public void FormulaHeavyNote()
    {
        var blocks = new List<NoteBlock>();
        for (var index = 1; index <= 150; index++)
        {
            blocks.Add(Text($"Rule {index}: with $\\dfrac{{n!}}{{k_{{{index}}}!(n-k)!}}$ inline and $x^{{{index}}}+\\binom{{n}}{{{index}}}$ again, and $\\sqrt{{a_{{{index}}}}}$ too."));
            blocks.Add(new FormulaNoteBlock { Source = $"\\dbinom{{n+{index}}}{{k}}=\\dfrac{{(n+{index})!}}{{k!\\,(n+{index}-k)!}}" });
        }

        Measure("formulas", Note("Formulas", [.. blocks]), 90);
    }

    [Fact]
    public void ImageNote()
    {
        Directory.CreateDirectory(_directory);
        var blocks = new List<NoteBlock>();
        for (var index = 0; index < 12; index++)
        {
            var path = Path.Combine(_directory, $"image{index}.png");
            using (var bitmap = new SKBitmap(1200, 900))
            {
                using var canvas = new SKCanvas(bitmap);
                canvas.Clear(new SKColor((byte)(index * 20), 120, 200));
                using var paint = new SKPaint { Color = SKColors.White, StrokeWidth = 8, Style = SKPaintStyle.Stroke };
                canvas.DrawCircle(600, 450, 300, paint);
                using var image = SKImage.FromBitmap(bitmap);
                using var data = image.Encode(SKEncodedImageFormat.Png, 100);
                File.WriteAllBytes(path, data.ToArray());
            }

            blocks.Add(Text($"Figure {index + 1}"));
            blocks.Add(new ImageNoteBlock { AssetPath = path, AssetFileName = Path.GetFileName(path), NaturalWidth = 1200, NaturalHeight = 900, DisplayWidth = 600 });
        }

        Measure("images", Note("Images", [.. blocks]), 60);
    }

    [Fact]
    public void LargeImportedMarkdownNote()
    {
        const string section = """
            # פרק {n}: קומבינטוריקה

            ## {n}.1 חוקים ונוסחאות

            **עיקרון הכפל:** אם שלב 1 אפשר לעשות ב-$a$ דרכים ושלב 2 ב-$b$ דרכים, יש בסך הכול $a\cdot b$ אפשרויות.

            | # | מה קורה | נוסחה |
            |---|---|---|
            | 1 | מסדרים $n$ עצמים שונים בשורה | $n!$ |
            | 2 | מסדרים $n$ עצמים, וחלקם זהים | $\dfrac{n!}{n_1!\,n_2!\cdots n_r!}$ |
            | 3 | בוחרים $r$ מתוך $n$, **עם** חשיבות לסדר | $\dfrac{n!}{(n-r)!}$ |
            | 4 | בוחרים $r$ מתוך $n$, **בלי** חשיבות לסדר | $\dbinom{n}{r}=\dfrac{n!}{r!\,(n-r)!}$ |

            - נקודה ראשונה עם $x^2$
            - נקודה שנייה עם $\binom{n}{k}$

            $$
            P(A\cup B)=P(A)+P(B)-P(A\cap B)
            $$

            """;
        var markdown = new StringBuilder();
        for (var index = 1; index <= 40; index++) markdown.Append(section.Replace("{n}", index.ToString()));

        NoteDocument? note = null;
        OnSta(() =>
        {
            var blocks = MarkdownNoteConverter.Convert(
                markdown.ToString().Replace("\r\n", "\n"),
                new MarkdownImportOptions(11.25, latex => InlineFormulaRendering.Render(latex, 20).IsRendered)).Blocks;
            note = Note("Large markdown", [.. blocks]);
        }, TimeSpan.FromSeconds(120));

        Measure($"markdown x40 ({markdown.Length / 1024} KB source)", note!, 120);
    }

    [Fact]
    public void TheRealStudyNoteFromTheEnvironment()
    {
        var path = Environment.GetEnvironmentVariable("FLOATINGTOOLS_N8B_STUDY_NOTE");
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return; // a manual diagnostic

        NoteDocument? note = null;
        OnSta(() =>
        {
            var blocks = MarkdownNoteConverter.Convert(
                File.ReadAllText(path),
                new MarkdownImportOptions(11.25, latex => InlineFormulaRendering.Render(latex, 20).IsRendered)).Blocks;
            note = Note("Study note", [.. blocks]);
        }, TimeSpan.FromSeconds(120));

        var metrics = Measure("study note", note!, 60);
        var outputFolder = Environment.GetEnvironmentVariable("FLOATINGTOOLS_PDF_DIAGNOSTICS");
        if (!string.IsNullOrEmpty(outputFolder))
        {
            Directory.CreateDirectory(outputFolder);
            File.WriteAllBytes(Path.Combine(outputFolder, "study-note.pdf"), Export(note!).Content);
        }

        Assert.True(metrics.Bytes > 0);
    }
}
