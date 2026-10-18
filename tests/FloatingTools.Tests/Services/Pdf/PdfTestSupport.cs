using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Formatting;
using FloatingTools.App.Services;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace FloatingTools.Tests.Services.Pdf;

/// <summary>Exports Notes to PDF on the shared WPF test thread and reads the result with PdfPig (test-only).</summary>
internal static class PdfTestSupport
{
    public const double A4Width = 210d / 25.4 * 72d;
    public const double A4Height = 297d / 25.4 * 72d;
    public const double Margin = 20d / 25.4 * 72d;

    public static NoteDocument Note(string title, params NoteBlock[] blocks) => new()
    {
        Id = Guid.NewGuid(),
        Title = title,
        HasManualTitle = true,
        Blocks = new ObservableCollection<NoteBlock>(blocks)
    };

    public static TextNoteBlock Text(string text) => new() { Text = text };

    public static TextNoteBlock Formatted(string text, NoteTextMark[] marks, NoteParagraphFormat[]? paragraphs = null)
    {
        var block = new TextNoteBlock { Text = text };
        block.Formatting = NoteTextFormatting.From(TextFormatting.Create(marks, paragraphs ?? [], TextUnits.FromBlock(block)), text, false);
        return block;
    }

    public static NoteExportResult Export(NoteDocument note, NoteTextDefaults? defaults = null, TimeSpan? timeout = null) =>
        OnSta(() => NotePdfExporter.Create(note, defaults ?? NoteTextDefaults.BuiltIn), timeout);

    /// <summary>
    /// Runs WPF work on a thread of its own. PDF export tests can be long, and the shared WPF test
    /// dispatcher runs everything in the suite one at a time: a long export there would make every
    /// other test queue behind it.
    /// </summary>
    public static T OnSta<T>(Func<T> action, TimeSpan? timeout = null)
    {
        T? result = default;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                result = action();
            }
            catch (Exception exception)
            {
                error = exception;
            }
        })
        {
            IsBackground = true,
            Name = "PDF export test thread"
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(timeout ?? TimeSpan.FromMinutes(5))) throw new TimeoutException("The PDF export did not finish in time.");
        if (error is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
        return result!;
    }

    public static void OnSta(Action action, TimeSpan? timeout = null) => OnSta(() =>
    {
        action();
        return 0;
    }, timeout);

    public static PdfDocument Open(NoteExportResult result) => PdfDocument.Open(result.Content);

    public static IEnumerable<Page> Pages(PdfDocument document)
    {
        for (var number = 1; number <= document.NumberOfPages; number++) yield return document.GetPage(number);
    }

    /// <summary>The page's lines in the order the PDF's text is stored: logical text, as a copy or a search sees it.</summary>
    public static IReadOnlyList<PdfLine> Lines(Page page)
    {
        var lines = new List<PdfLine>();
        List<Letter>? current = null;
        double baseline = 0;
        foreach (var letter in page.Letters)
        {
            var y = letter.StartBaseLine.Y;
            if (current is null || Math.Abs(y - baseline) > Math.Max(2, letter.PointSize * 0.4))
            {
                if (current is not null) lines.Add(new PdfLine(current));
                current = [];
                baseline = y;
            }

            current.Add(letter);
        }

        if (current is not null) lines.Add(new PdfLine(current));
        return lines;
    }

    public static string LogicalText(Page page) => string.Join("\n", Lines(page).Select(line => line.Text));

    /// <summary>The explicit text (ActualText) the PDF states for runs whose glyphs have no Unicode of their own.</summary>
    public static IReadOnlyList<string> ActualTexts(Page page) =>
        page.Operations.OfType<UglyToad.PdfPig.Graphics.Operations.MarkedContent.BeginMarkedContentWithProperties>()
            .Select(operation => operation.Properties is { } properties
                                 && properties.TryGet(UglyToad.PdfPig.Tokens.NameToken.Create("ActualText"), out var token)
                                 && token is UglyToad.PdfPig.Tokens.StringToken text ? text.Data : null)
            .OfType<string>()
            .ToList();

    public static string AllText(PdfDocument document) => string.Join("\n", Pages(document).Select(LogicalText));

    public static string Reverse(string text)
    {
        var characters = text.ToCharArray();
        Array.Reverse(characters);
        return new string(characters);
    }

    public static string TempPath(string name) => Path.Combine(Path.GetTempPath(), $"FloatingTools-pdf-{Guid.NewGuid():N}-{name}");

    public static string EncodeText(string text) => Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(text));
}

/// <summary>One line of a page's text: its letters, in stored order.</summary>
internal sealed class PdfLine(List<Letter> letters)
{
    public IReadOnlyList<Letter> Letters { get; } = letters;

    public string Text => string.Concat(Letters.Select(letter => letter.Value));

    public double Left => Letters.Min(letter => letter.BoundingBox.Left);

    public double Right => Letters.Max(letter => letter.BoundingBox.Right);

    public double Top => Letters.Max(letter => letter.BoundingBox.Top);

    public double Bottom => Letters.Min(letter => letter.BoundingBox.Bottom);

    public double Baseline => Letters[0].StartBaseLine.Y;
}

/// <summary>
/// Every PDF export test runs in this collection, alone: exports are CPU-heavy, and the rest of the suite
/// has timing-sensitive UI tests that heavy parallel work can push over their limits.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class PdfExportCollection
{
    public const string Name = "PDF export";
}
