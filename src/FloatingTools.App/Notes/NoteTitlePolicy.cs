using System.Text;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.MathInput;
using FloatingTools.App.Services;

namespace FloatingTools.App.Notes;

/// <summary>
/// The title a note shows. A manual title (the user renamed the note) is kept exactly as it
/// is. Otherwise the title is automatic: the blocks are asked in document order, and the first
/// one that offers a title gives it (<see cref="Register{TBlock}"/>):
///
/// - text: its first meaningful visible line — inline formulas as the user typed them
///   (their original input), else their LaTeX; never the saved form ($…$, \( \), \$);
/// - formula block: its source;
/// - image: its own title, when the user gave it one;
/// - document: its original file name without the extension;
/// - link list: its first link's name, else its host;
/// - table: its first cell that offers a title (row by row).
///
/// With no title anywhere: "Image note" for a note with images, else "Untitled note". New
/// block types (an imported document's file name, a Markdown heading) plug in with
/// <see cref="Register{TBlock}"/>; nothing else changes.
/// </summary>
public static class NoteTitlePolicy
{
    private static readonly List<(Type Block, Func<NoteBlock, string?> Title)> Sources = [];

    static NoteTitlePolicy()
    {
        Register<TextNoteBlock>(TextTitle);
        Register<FormulaNoteBlock>(formula => NoteTitleGenerator.FromText(formula.Source));
        Register<ImageNoteBlock>(image => NoteTitleGenerator.FromLine(image.Title));
        // N9: a document's original name without its extension ("Discrete Probability.pdf" → "Discrete Probability").
        Register<DocumentNoteBlock>(document => NoteTitleGenerator.FromLine(System.IO.Path.GetFileNameWithoutExtension(document.FileName)));
        Register<LinkListNoteBlock>(LinkTitle);
        // A table: its first cell with a title, row by row (usually a header).
        Register<TableNoteBlock>(table => table.Cells.Select(TextTitle).FirstOrDefault(title => title is { Length: > 0 }));
    }

    /// <summary>
    /// Lets a block type offer an automatic title (null: none; the next block is asked).
    /// The title should already be short and display-ready (see <see cref="NoteTitleGenerator.FromLine"/>).
    /// </summary>
    public static void Register<TBlock>(Func<TBlock, string?> title) where TBlock : NoteBlock
    {
        lock (Sources) Sources.Add((typeof(TBlock), block => title((TBlock)block)));
    }

    public static string ResolveTitle(NoteDocument note)
    {
        ArgumentNullException.ThrowIfNull(note);
        return note.HasManualTitle ? note.Title : AutomaticTitle(note);
    }

    /// <summary>The automatic title, whatever the note's current title is.</summary>
    public static string AutomaticTitle(NoteDocument note)
    {
        ArgumentNullException.ThrowIfNull(note);
        foreach (var block in note.Blocks)
        {
            if (TitleOf(block) is { } title) return title;
        }

        return note.Blocks.OfType<ImageNoteBlock>().Any() ? NoteTitleGenerator.ImageNoteTitle : NoteTitleGenerator.UntitledTitle;
    }

    private static string? TitleOf(NoteBlock block)
    {
        (Type Block, Func<NoteBlock, string?> Title)[] sources;
        lock (Sources) sources = [.. Sources];
        foreach (var source in sources)
        {
            if (source.Block.IsInstanceOfType(block) && source.Title(block) is { Length: > 0 } title) return title;
        }

        return null;
    }

    /// <summary>
    /// The text block's first meaningful line as the user sees it: prose as written (escapes
    /// resolved), each inline formula as typed, else as its LaTeX.
    /// </summary>
    private static string? TextTitle(TextNoteBlock block)
    {
        if (string.IsNullOrWhiteSpace(block.Text)) return null;
        var line = new StringBuilder();
        foreach (var span in InlineMathText.Parse(block.Text, block.MathInputs, block.MathEscapes))
        {
            if (span is InlineFormulaSpan formula)
            {
                line.Append(FormulaText(formula));
                continue;
            }

            var prose = ((InlineTextSpan)span).Text;
            var start = 0;
            for (var index = 0; index < prose.Length; index++)
            {
                if (prose[index] is not ('\r' or '\n')) continue;
                line.Append(prose, start, index - start);
                if (NoteTitleGenerator.FromLine(line.ToString()) is { } title) return title;
                line.Clear();
                start = index + 1;
            }

            line.Append(prose, start, prose.Length - start);
        }

        return NoteTitleGenerator.FromLine(line.ToString());
    }

    private static string FormulaText(InlineFormulaSpan formula) =>
        formula.Input is { Input: { } original } && !string.IsNullOrWhiteSpace(original) ? original.Trim() : formula.Latex;

    private static string? LinkTitle(LinkListNoteBlock block)
    {
        var link = block.Items.FirstOrDefault();
        if (link is null) return null;
        if (!string.IsNullOrWhiteSpace(link.DisplayName) && !string.Equals(link.DisplayName, link.Url, StringComparison.Ordinal))
            return NoteTitleGenerator.FromLine(link.DisplayName);
        return Uri.TryCreate(link.Url, UriKind.Absolute, out var uri) && uri.Host.Length > 0
            ? uri.Host
            : NoteTitleGenerator.FromLine(link.Url);
    }
}
