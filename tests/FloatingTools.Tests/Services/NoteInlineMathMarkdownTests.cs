using System.Text;
using FloatingTools.App.Models;
using FloatingTools.App.Services;

namespace FloatingTools.Tests.Services;

/// <summary>Inline formulas in Markdown: prose is escaped, formula LaTeX is not.</summary>
public sealed class NoteInlineMathMarkdownTests
{
    private static string Markdown(string text, List<InlineMathInput>? inputs = null)
    {
        var note = new NoteDocument { Title = "Inline", Blocks = [new TextNoteBlock { Text = text, MathInputs = inputs }] };
        var markdown = Encoding.UTF8.GetString(NoteMarkdownExporter.Create(note, "Inline").Content).Replace("\r\n", "\n");
        return markdown[(markdown.IndexOf("\n\n", StringComparison.Ordinal) + 2)..].TrimEnd('\n');
    }

    [Fact]
    public void FormulaLatex_IsNotEscapedButTheProseAroundItIs()
    {
        var markdown = Markdown(@"a_b $\frac{a}{b}$ and *c* $x_{1}^{2}$ \(\sqrt{9}\)");
        Assert.Equal(@"a\_b $\frac{a}{b}$ and \*c\* $x_{1}^{2}$ $\sqrt{9}$", markdown);
        Assert.DoesNotContain(@"\\frac", markdown);
        Assert.DoesNotContain(@"\{", markdown);
    }

    [Fact]
    public void ShorthandOriginals_AreNotExported()
    {
        var markdown = Markdown(@"נחשב $\binom{4}{2}$ ואז", [new(@"\binom{4}{2}", "4בחירה2")]);
        Assert.Equal(@"נחשב $\binom{4}{2}$ ואז", markdown);
        Assert.DoesNotContain("4בחירה2", markdown);
    }

    [Fact]
    public void PricesBesideFormulas_StayPricesAndDelimitersStayUnambiguous()
    {
        // A literal backslash before a dollar stays literal (it is not an escape in plain text).
        Assert.Equal(@"from \\\$5 to $x$ and 20\$", Markdown(@"from \$5 to $x$ and 20$"));
        Assert.Equal(@"$a$\(b\) and \(c\)2", Markdown(@"$a$\(b\) and \(c\)2"));
    }

    [Fact]
    public void TextWithoutFormulas_ExportsExactlyAsBefore()
    {
        // Unchanged from before inline math: prose escaping only, no extra '$' escaping.
        Assert.Equal(@"costs $20 and $30 \\ path\_x", Markdown(@"costs $20 and $30 \ path_x"));
    }
}
