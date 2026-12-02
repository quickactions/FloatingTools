using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows.Media.Imaging;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Persistence;
using FloatingTools.App.Notes;
using FloatingTools.App.Notes.Formatting;
using FloatingTools.App.Notes.MathInput;

namespace FloatingTools.App.Services;

public static class NoteMarkdownExporter
{
    private static readonly UTF8Encoding Utf8WithoutBom = new(false);
    private static readonly HashSet<char> MarkdownPunctuation =
        ['\\', '`', '*', '_', '{', '}', '[', ']', '<', '>', '#', '+', '-', '!', '|', '~'];

    public static bool HasImageBlocks(NoteDocument note)
    {
        ArgumentNullException.ThrowIfNull(note);
        return note.Blocks.OfType<ImageNoteBlock>().Any();
    }

    /// <summary>
    /// The note's content as Markdown: no title is added (the note's title names the file;
    /// <paramref name="includeTitle"/> writes it as a first "#" heading). A line that is all
    /// bold at a heading size (what Markdown import makes of "#", "##" and "###", relative to
    /// <paramref name="defaultPoints"/>, the Notes default size) is written back as that heading.
    /// </summary>
    public static NoteExportResult Create(NoteDocument note, string markdownFileNameStem, double? defaultPoints = null, bool includeTitle = false)
    {
        ArgumentNullException.ThrowIfNull(note);
        var stem = SafeZipFileName(markdownFileNameStem);
        var options = new Options(defaultPoints ?? NoteTextDefaults.BuiltIn.Points, includeTitle);
        return HasImageBlocks(note)
            ? CreateZip(note, stem, options)
            : new NoteExportResult(Utf8WithoutBom.GetBytes(CreateMarkdown(note, null, options)), false);
    }

    private sealed record Options(double DefaultPoints, bool IncludeTitle);

    private static NoteExportResult CreateZip(NoteDocument note, string stem, Options options)
    {
        using var output = new MemoryStream();
        var images = new List<ExportedImage>();
        var hadImageError = false;
        var markdown = CreateMarkdown(note, image =>
        {
            var number = images.Count + 1;
            if (TryReadImage(image, number, out var exported))
            {
                images.Add(exported);
                return new ImageMarkdown(number, exported.EntryPath, IsAvailable: true);
            }

            hadImageError = true;
            images.Add(new ExportedImage(number, string.Empty, []));
            return new ImageMarkdown(number, string.Empty, IsAvailable: false);
        }, options);

        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true, Utf8WithoutBom))
        {
            WriteEntry(archive, $"{stem}.md", Utf8WithoutBom.GetBytes(markdown));
            foreach (var image in images.Where(candidate => candidate.Bytes.Length > 0))
            {
                WriteEntry(archive, image.EntryPath, image.Bytes);
            }
        }

        return new NoteExportResult(output.ToArray(), hadImageError);
    }

    private static string CreateMarkdown(
        NoteDocument note,
        Func<ImageNoteBlock, ImageMarkdown>? exportImage,
        Options options)
    {
        var sections = new List<string>();
        if (options.IncludeTitle) sections.Add($"# {EscapeInline(GetTitle(note).Replace('\r', ' ').Replace('\n', ' '))}");
        var imageNumber = 0;
        foreach (var block in note.Blocks)
        {
            switch (block)
            {
                case TextNoteBlock text:
                    var formatting = TextBlockFormatting.Resolve(text, out _);
                    sections.Add(formatting.Marks.Any(IsMarkdownMark)
                        ? FormattedTextBlock(text, formatting, options.DefaultPoints)
                        : EscapeTextBlock(text.Text, text.MathEscapes));
                    break;

                case ImageNoteBlock image:
                    imageNumber++;
                    var result = exportImage?.Invoke(image)
                        ?? new ImageMarkdown(imageNumber, string.Empty, IsAvailable: false);
                    var label = EscapeInline(ImageTitlePolicy.GetDisplayTitle(note, image).Replace('\r', ' ').Replace('\n', ' '));
                    sections.Add(result.IsAvailable
                        ? $"[{label}]{Environment.NewLine}![{label}]({result.EntryPath})"
                        : $"[{label}]{Environment.NewLine}> **Image unavailable:** Image {imageNumber}");
                    break;

                // Display math with the source exactly as written; never rasterized.
                case FormulaNoteBlock formula when !string.IsNullOrWhiteSpace(formula.Source):
                    sections.Add($"$${Environment.NewLine}{formula.Source}{Environment.NewLine}$$");
                    break;

                case LinkListNoteBlock links:
                    sections.Add(string.Join(Environment.NewLine,
                        links.Items.Select(item =>
                            $"- [{EscapeLinkLabel(item.VisibleName)}]({EscapeLinkDestination(item.Url)})")));
                    break;

                case UnknownNoteBlock:
                    sections.Add($"> *{NotesCompatibility.ExportPlaceholder}*");
                    break;

                // N9: the document's name only; the file is not exported and no path is written.
                case DocumentNoteBlock document:
                    sections.Add(EscapeInline(NoteDocumentExport.Placeholder(document).Replace('\r', ' ').Replace('\n', ' ')));
                    break;

                case TableNoteBlock table when table.Rows.Count > 0:
                    sections.Add(TableMarkdown(table, options.DefaultPoints));
                    break;
            }
        }

        return string.Join($"{Environment.NewLine}{Environment.NewLine}", sections)
            + Environment.NewLine;
    }

    /// <summary>
    /// A table as a standard (GitHub-flavored) pipe table. Markdown tables always have a header
    /// row: a table without one gets an empty header, so no cell is turned into a heading. A
    /// cell is written like a paragraph (bold, italic, links, $formulas$), on one line: its own
    /// line breaks become &lt;br&gt; (the one HTML element pipe tables are commonly read with)
    /// and "|" is escaped.
    /// </summary>
    private static string TableMarkdown(TableNoteBlock table, double defaultPoints)
    {
        var columns = table.ColumnCount;
        var rows = table.Rows.Select(row => Enumerable.Range(0, columns)
            .Select(column => column < row.Cells.Count ? CellMarkdown(row.Cells[column], defaultPoints) : string.Empty)
            .ToList()).ToList();
        var header = table.HasHeaderRow ? rows[0] : Enumerable.Repeat(string.Empty, columns).ToList();
        var body = table.HasHeaderRow ? rows.Skip(1) : rows;
        var lines = new List<string>
        {
            Row(header),
            "|" + string.Concat(Enumerable.Repeat(" --- |", columns))
        };
        lines.AddRange(body.Select(Row));
        return string.Join(Environment.NewLine, lines);

        static string Row(List<string> cells) => "| " + string.Join(" | ", cells) + " |";
    }

    private static string CellMarkdown(TextNoteBlock cell, double defaultPoints)
    {
        if (cell.Text.Length == 0) return string.Empty;
        var formatting = TextBlockFormatting.Resolve(cell, out _);
        var markdown = formatting.Marks.Any(IsMarkdownMark)
            ? FormattedTextBlock(cell, formatting, defaultPoints)
            : EscapeTextBlock(cell.Text, cell.MathEscapes);
        var lines = markdown.Replace("\r\n", "\n").Split('\n')
            .Select(line => line.TrimEnd().TrimStart('#', ' ')) // no heading markers inside a cell
            .Where(line => line.Length > 0);
        return EscapeBarePipes(string.Join("<br>", lines));
    }

    // Prose already writes "|" as "\|"; a bare one (in a $formula$, e.g. |A|) would end the cell.
    private static string EscapeBarePipes(string cell)
    {
        var result = new StringBuilder(cell.Length + 4);
        for (var index = 0; index < cell.Length; index++)
        {
            if (cell[index] == '|' && (index == 0 || cell[index - 1] != '\\')) result.Append('\\');
            result.Append(cell[index]);
        }

        return result.ToString();
    }

    private static string EscapeTextBlock(string text, bool escapes)
    {
        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        var lines = normalized.Split('\n');
        var result = new StringBuilder();
        for (var index = 0; index < lines.Length; index++)
        {
            var line = EscapeProseLine(lines[index], escapes);
            result.Append(line);
            if (index == lines.Length - 1)
            {
                continue;
            }

            if (lines[index].Length > 0 && lines[index + 1].Length > 0)
            {
                result.Append("  ");
            }

            result.Append(Environment.NewLine);
        }

        return result.ToString();
    }

    // N5: standard Markdown for what it can say (bold **…**, italic *…*, links [label](url));
    // font size, font family and paragraph alignment have no standard Markdown, so they
    // degrade to the plain, readable text (no HTML, no private syntax).
    private static bool IsMarkdownMark(NoteTextMark mark) =>
        mark.Type is NoteMarkKind.Bold or NoteMarkKind.Italic or NoteMarkKind.Link;

    private static string FormattedTextBlock(TextNoteBlock block, TextFormatting formatting, double defaultPoints)
    {
        var spans = InlineMathText.Parse(block.Text, block.MathInputs, block.MathEscapes);
        var lines = new List<List<(InlineMathSpan Span, int Unit)>> { new() };
        var unit = 0;
        foreach (var span in spans)
        {
            if (span is InlineFormulaSpan)
            {
                lines[^1].Add((span, unit++));
                continue;
            }

            var text = ((InlineTextSpan)span).Text;
            var start = 0;
            for (var index = 0; index <= text.Length; index++)
            {
                var atBreak = index < text.Length && text[index] is '\r' or '\n';
                if (!atBreak && index < text.Length) continue;
                if (index > start) lines[^1].Add((new InlineTextSpan(text[start..index]), unit + start));
                if (!atBreak) break;
                if (text[index] == '\r' && index + 1 < text.Length && text[index + 1] == '\n') index++;
                lines.Add([]);
                start = index + 1;
            }

            unit += text.Length;
        }

        var result = new StringBuilder();
        for (var index = 0; index < lines.Count; index++)
        {
            result.Append(FormattedLine(lines[index], formatting, defaultPoints));
            if (index == lines.Count - 1) continue;
            if (lines[index].Count > 0 && lines[index + 1].Count > 0) result.Append("  ");
            result.Append(Environment.NewLine);
        }

        return result.ToString();
    }

    // Emphasis and links as a stack (a link outermost, then bold, then italic), so overlapping
    // ranges become properly nested Markdown. Whitespace never opens emphasis and is moved
    // outside a delimiter ("**a** b", never "**a **b"), which Markdown would not read as bold.
    private static string FormattedLine(List<(InlineMathSpan Span, int Unit)> pieces, TextFormatting formatting, double defaultPoints)
    {
        var lineSpans = pieces.Select(piece => piece.Span).ToList();
        var heading = HeadingLevel(pieces, formatting, defaultPoints);
        var escapeDollar = lineSpans.Any(span => span is InlineFormulaSpan);
        var output = new StringBuilder();
        var open = new List<(char Kind, string? Url)>();

        void Close()
        {
            var (kind, url) = open[^1];
            open.RemoveAt(open.Count - 1);
            var trailing = 0;
            while (trailing < output.Length && output[output.Length - 1 - trailing] is ' ' or '\t') trailing++;
            var whitespace = output.ToString(output.Length - trailing, trailing);
            output.Length -= trailing;
            output.Append(kind switch { 'L' => $"]({EscapeLinkDestination(url!)})", 'B' => "**", _ => "*" });
            output.Append(whitespace);
        }

        void Emit(string text, CharacterStyle style, bool whitespace)
        {
            if (heading > 0) style = style with { Bold = false }; // a heading is bold itself
            var desired = new List<(char Kind, string? Url)>();
            if (style.Link is { } link) desired.Add(('L', link));
            if (style.Bold) desired.Add(('B', null));
            if (style.Italic) desired.Add(('I', null));
            if (whitespace)
            {
                // Whitespace only continues what is open; it never opens anything.
                var keep = 0;
                while (keep < open.Count && keep < desired.Count && open[keep] == desired[keep]) keep++;
                desired = desired.Take(keep).ToList();
            }

            var shared = 0;
            while (shared < open.Count && shared < desired.Count && open[shared] == desired[shared]) shared++;
            while (open.Count > shared) Close();
            if (desired.Count > shared)
            {
                var lead = 0;
                while (lead < text.Length && text[lead] is ' ' or '\t') lead++;
                output.Append(text, 0, lead);
                text = text[lead..];
                foreach (var mark in desired.Skip(shared))
                {
                    output.Append(mark.Kind switch { 'L' => "[", 'B' => "**", _ => "*" });
                    open.Add(mark);
                }
            }

            output.Append(text);
        }

        for (var index = 0; index < pieces.Count; index++)
        {
            var (span, unit) = pieces[index];
            if (span is InlineFormulaSpan)
            {
                Emit(InlineMathText.WriteFormula(lineSpans, index), formatting.StyleAt(unit), whitespace: false);
                continue;
            }

            var text = ((InlineTextSpan)span).Text;
            foreach (var run in formatting.Runs(unit, unit + text.Length))
            {
                var piece = text.Substring(run.Start - unit, run.Length);
                Emit(EscapeCharacters(piece, escapeDollar), run.Style, string.IsNullOrWhiteSpace(piece));
            }
        }

        while (open.Count > 0) Close();
        return heading > 0 ? new string('#', heading) + " " + output.ToString().TrimStart() : EscapeOrderedListMarker(output.ToString());
    }

    // A line all bold at one heading size (and nothing else, no link): Markdown's heading of that level.
    private static int HeadingLevel(List<(InlineMathSpan Span, int Unit)> pieces, TextFormatting formatting, double defaultPoints)
    {
        double? size = null;
        var any = false;
        foreach (var (span, unit) in pieces)
        {
            IEnumerable<CharacterStyle> styles = span is InlineTextSpan text
                ? formatting.Runs(unit, unit + text.Text.Length)
                    .Where(run => !string.IsNullOrWhiteSpace(text.Text.Substring(run.Start - unit, run.Length))).Select(run => run.Style)
                : [formatting.StyleAt(unit)];
            foreach (var style in styles)
            {
                if (!style.Bold || style.Points is not { } points || style.Link is not null
                    || size is { } seen && Math.Abs(seen - points) > 0.01) return 0;
                size = points;
                any = true;
            }
        }

        if (!any) return 0;
        for (var level = NoteHeadingStyle.MinimumLevel; level <= 3; level++)
            if (NoteHeadingStyle.PointsFor(level, defaultPoints) is { } heading && Math.Abs(heading - size!.Value) < 0.01) return level;
        return 0;
    }

    // A text line is prose and inline formulas: prose is escaped (including '$', so a price
    // never reads as math); formula LaTeX is written as-is between math delimiters.
    private static string EscapeProseLine(string line, bool escapes)
    {
        var spans = InlineMathText.Parse(line, null, escapes);
        if (spans.All(span => span is InlineTextSpan)) return EscapeInline(line); // unchanged for text without formulas

        var result = new StringBuilder(line.Length + 8);
        for (var index = 0; index < spans.Count; index++)
        {
            result.Append(spans[index] switch
            {
                InlineTextSpan text => EscapeCharacters(text.Text, escapeDollar: true),
                InlineFormulaSpan => InlineMathText.WriteFormula(spans, index),
                _ => string.Empty
            });
        }

        return EscapeOrderedListMarker(result.ToString());
    }

    private static string EscapeInline(string value) => EscapeOrderedListMarker(EscapeCharacters(value, escapeDollar: false));

    private static string EscapeCharacters(string value, bool escapeDollar)
    {
        var result = new StringBuilder(value.Length);
        foreach (var character in value)
        {
            if (MarkdownPunctuation.Contains(character) || escapeDollar && character == '$')
            {
                result.Append('\\');
            }

            result.Append(character);
        }

        return result.ToString();
    }

    private static string EscapeOrderedListMarker(string line)
    {
        var index = 0;
        while (index < line.Length && char.IsWhiteSpace(line[index])) index++;
        while (index < line.Length && char.IsDigit(line[index])) index++;
        if (index == 0 || index >= line.Length || line[index] is not ('.' or ')')) return line;
        if (index + 1 >= line.Length || !char.IsWhiteSpace(line[index + 1])) return line;
        return line.Insert(index, "\\");
    }

    private static string EscapeLinkLabel(string value) => value
        .Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("[", "\\[", StringComparison.Ordinal)
        .Replace("]", "\\]", StringComparison.Ordinal);

    private static string EscapeLinkDestination(string value) => value
        .Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("(", "\\(", StringComparison.Ordinal)
        .Replace(")", "\\)", StringComparison.Ordinal)
        .Replace(" ", "%20", StringComparison.Ordinal);

    private static bool TryReadImage(ImageNoteBlock image, int number, out ExportedImage exported)
    {
        exported = null!;
        if (string.IsNullOrWhiteSpace(image.AssetPath) || !File.Exists(image.AssetPath)) return false;
        try
        {
            var bytes = File.ReadAllBytes(image.AssetPath);
            using var stream = new MemoryStream(bytes, writable: false);
            var decoder = BitmapDecoder.Create(
                stream,
                BitmapCreateOptions.PreservePixelFormat,
                BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count == 0) return false;

            string extension;
            if (decoder is PngBitmapDecoder)
            {
                extension = ".png";
            }
            else if (decoder is JpegBitmapDecoder)
            {
                var sourceExtension = Path.GetExtension(image.AssetPath).ToLowerInvariant();
                extension = sourceExtension == ".jpeg" ? ".jpeg" : ".jpg";
            }
            else if (decoder is BmpBitmapDecoder)
            {
                extension = ".png";
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(decoder.Frames[0]);
                using var converted = new MemoryStream();
                encoder.Save(converted);
                bytes = converted.ToArray();
            }
            else
            {
                return false;
            }

            exported = new ExportedImage(number, $"images/image-{number:000}{extension}", bytes);
            return true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidDataException
            or NotSupportedException
            or InvalidOperationException)
        {
            return false;
        }
    }

    private static void WriteEntry(ZipArchive archive, string path, byte[] content)
    {
        var entry = archive.CreateEntry(path, CompressionLevel.Optimal);
        using var stream = entry.Open();
        stream.Write(content);
    }

    private static string SafeZipFileName(string value)
    {
        var safe = Path.GetFileName(value).Trim().TrimEnd('.');
        return string.IsNullOrWhiteSpace(safe) ? "Untitled note" : safe;
    }

    private static string GetTitle(NoteDocument note) =>
        string.IsNullOrWhiteSpace(note.Title) ? "Untitled note" : note.Title.Trim();

    private sealed record ImageMarkdown(int Number, string EntryPath, bool IsAvailable);
    private sealed record ExportedImage(int Number, string EntryPath, byte[] Bytes);
}