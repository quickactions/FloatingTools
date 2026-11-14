using System.Globalization;
using System.IO;
using System.Text;
using PdfSharp.Pdf;

namespace FloatingTools.Tests.Services.Pdf.Reader;

/// <summary>A page of a hand-written fixture PDF: its MediaBox, /Rotate, lines of text and optional busy vector art.</summary>
internal sealed record FixturePage(double Width = 612, double Height = 792, int Rotate = 0, string[]? Lines = null, int Rectangles = 0);

/// <summary>
/// Deterministic PDFs generated at test time — no binary fixtures are committed. The writer
/// here is independent of the Notes exporter (plain PDF 1.4, Helvetica, a correct xref
/// table); PDFsharp makes the encrypted one.
/// </summary>
internal static class PdfFixtures
{
    public static byte[] Pages(params FixturePage[] pages)
    {
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "", // pages, below
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>"
        };
        var kids = new List<string>();
        foreach (var page in pages)
        {
            var content = Content(page);
            objects.Add($"<< /Length {Encoding.Latin1.GetByteCount(content)} >>\nstream\n{content}\nendstream");
            var contentId = objects.Count;
            var rotate = page.Rotate != 0 ? $" /Rotate {page.Rotate}" : string.Empty;
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {N(page.Width)} {N(page.Height)}]{rotate} /Resources << /Font << /F1 3 0 R >> >> /Contents {contentId} 0 R >>");
            kids.Add($"{objects.Count} 0 R");
        }

        objects[1] = $"<< /Type /Pages /Kids [{string.Join(' ', kids)}] /Count {pages.Length} >>";
        return Write(objects);
    }

    /// <summary>Pages of numbered text: "Page N", then lines that include <paramref name="marker"/> on the listed pages.</summary>
    public static byte[] NumberedPages(int count, string marker = "needle", params int[] markerPages) =>
        Pages([.. Enumerable.Range(0, count).Select(index => new FixturePage(Lines:
        [
            $"Page {index + 1}",
            "The quick brown fox jumps over the lazy dog.",
            markerPages.Contains(index) ? $"Here is the {marker} on page {index + 1}." : "Nothing special here."
        ]))]);

    public static byte[] Write(IReadOnlyList<string> objects)
    {
        var builder = new StringBuilder("%PDF-1.4\n%âãÏÓ\n");
        var offsets = new List<int>();
        for (var index = 0; index < objects.Count; index++)
        {
            offsets.Add(Encoding.Latin1.GetByteCount(builder.ToString()));
            builder.Append(CultureInfo.InvariantCulture, $"{index + 1} 0 obj\n{objects[index]}\nendobj\n");
        }

        var xref = Encoding.Latin1.GetByteCount(builder.ToString());
        builder.Append(CultureInfo.InvariantCulture, $"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets) builder.Append(CultureInfo.InvariantCulture, $"{offset:D10} 00000 n \n");
        builder.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.Latin1.GetBytes(builder.ToString());
    }

    private static string Content(FixturePage page)
    {
        var builder = new StringBuilder();
        if (page.Rectangles > 0)
        {
            // Busy vector art: many small filled squares (slow enough to cancel mid-render).
            var random = new Random(7);
            for (var index = 0; index < page.Rectangles; index++)
            {
                builder.Append(CultureInfo.InvariantCulture,
                    $"{random.NextDouble():0.##} {random.NextDouble():0.##} {random.NextDouble():0.##} rg {N(random.NextDouble() * page.Width)} {N(random.NextDouble() * page.Height)} 6 6 re f\n");
            }
        }

        var lines = page.Lines ?? [];
        if (lines.Length > 0)
        {
            builder.Append(CultureInfo.InvariantCulture, $"0 g BT /F1 18 Tf 72 {N(page.Height - 90)} Td 24 TL\n");
            foreach (var line in lines) builder.Append('(').Append(Escape(line)).Append(") Tj T*\n");
            builder.Append("ET\n");
        }

        return builder.ToString();
    }

    private static string Escape(string text) => text.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)");

    private static string N(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>A valid PDF whose content needs a password to open (PDFsharp, standard security).</summary>
    public static byte[] PasswordProtected()
    {
        using var document = new PdfDocument();
        document.AddPage();
        document.SecuritySettings.UserPassword = "user-secret";
        document.SecuritySettings.OwnerPassword = "owner-secret";
        using var stream = new MemoryStream();
        document.Save(stream, false);
        return stream.ToArray();
    }

    /// <summary>Bytes that start like a PDF but are not one.</summary>
    public static byte[] Corrupt() => Encoding.ASCII.GetBytes("%PDF-1.7\n1 0 obj << /Type /Catalog /Pages 9 0 R >> garbage without an xref or a page tree\n%%EOF");

    /// <summary>A real PDF cut off half-way (a partial download).</summary>
    public static byte[] Truncated() => Pages(new FixturePage(Lines: ["A truncated file"]))[..120];
}

/// <summary>A temp folder for one test's files, deleted afterwards.</summary>
internal sealed class PdfTempFolder : IDisposable
{
    public PdfTempFolder() => Directory.CreateDirectory(Root);

    public string Root { get; } = Path.Combine(Path.GetTempPath(), $"ft-pdf-reader-{Guid.NewGuid():N}");

    public string Write(string name, byte[] bytes)
    {
        var path = Path.Combine(Root, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    public void Dispose()
    {
        for (var attempt = 0; attempt < 5 && Directory.Exists(Root); attempt++)
        {
            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch (IOException)
            {
                Thread.Sleep(100);
            }
        }
    }
}
