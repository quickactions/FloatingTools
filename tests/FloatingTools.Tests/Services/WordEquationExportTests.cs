using System.Collections.ObjectModel;
using System.IO;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.MathInput;
using FloatingTools.App.Services;
using FloatingTools.App.Services.NoteWord;
using FloatingTools.Tests.Notes.MathInput;
using DW = DocumentFormat.OpenXml.Drawing.Wordprocessing;
using M = DocumentFormat.OpenXml.Math;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace FloatingTools.Tests.Services;

/// <summary>
/// Formulas in Word exports are Word equations (editable): inline formulas in their line, in
/// reading order with the prose around them, and formula blocks as display equations. LaTeX
/// Word's equations cannot represent is a picture of the formula (its LaTeX the alt text), and
/// LaTeX that cannot even be drawn is its source text: never a wrong equation, never lost.
/// </summary>
public sealed class WordEquationExportTests
{
    private static NoteDocument Note(params NoteBlock[] blocks) =>
        new() { Id = Guid.NewGuid(), Title = "Equations", HasManualTitle = true, Blocks = new ObservableCollection<NoteBlock>(blocks) };

    private static (WordprocessingDocument Document, List<W.Paragraph> Paragraphs) Export(NoteDocument note, out NoteExportResult result)
    {
        result = NoteWordExporter.Create(note);
        var document = WordprocessingDocument.Open(new MemoryStream(result.Content), false);
        var errors = new OpenXmlValidator().Validate(document).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors.Select(error => $"{error.Description} at {error.Path?.XPath}")));
        return (document, document.MainDocumentPart!.Document!.Body!.Elements<W.Paragraph>().ToList());
    }

    // Every formula the shorthand converter makes (the guide's examples and the integral corpus) becomes an equation.
    private static List<string> AllConverterLatex() =>
        FormulaGuide.All.SelectMany(guide => guide.Sections).SelectMany(section => section.Examples)
            .Select(typed => ShorthandMathInterpreter.Default.Interpret(typed)!.Latex)
            .Concat(IntegralShorthandTests.Integrals().Select(row => (string)row[1]))
            .Distinct().ToList();

    public static TheoryData<string> ConverterLatex()
    {
        var data = new TheoryData<string>();
        foreach (var item in AllConverterLatex()) data.Add(item);
        return data;
    }

    [Theory]
    [MemberData(nameof(ConverterLatex))]
    public void EveryFormulaTheConverterMakes_IsAValidWordEquation(string latex) => WpfTestApplication.Run(() =>
    {
        Assert.NotNull(LatexOfficeMath.Convert(latex));
        var (document, paragraphs) = Export(Note(new TextNoteBlock { Text = $"see ${latex}$ here" }, new FormulaNoteBlock { Source = latex }), out _);
        using (document)
        {
            Assert.Equal(2, paragraphs.SelectMany(paragraph => paragraph.Descendants<M.OfficeMath>()).Count());
            Assert.Empty(document.MainDocumentPart!.ImageParts);
        }
    });

    // Formulas as Notes AI writes them (its prompt's command list and conventions) are Word equations too.
    [Theory]
    [InlineData(@"P\left(A \mid B\right) = \frac{P\left(A \cap B\right)}{P\left(B\right)}")]
    [InlineData(@"E\left[X\right] = \sum_{k=0}^{n} k \cdot P\left(X = k\right)")]
    [InlineData(@"\mathrm{Var}\left(X\right) = E\left[X^{2}\right] - \left(E\left[X\right]\right)^{2}")]
    [InlineData(@"X \sim \mathrm{Bin}\left(n, p\right)")]
    [InlineData(@"x \not\in A")]
    [InlineData(@"\left|x - \mu\right| \le 2\sigma")]
    [InlineData(@"\lim_{n \to \infty} \left(1 + \frac{1}{n}\right)^{n} = e")]
    [InlineData(@"\bar{x} = \frac{1}{n} \sum_{i=1}^{n} x_{i}")]
    [InlineData(@"\hat{p} \pm 1.96 \sqrt{\frac{\hat{p}\left(1-\hat{p}\right)}{n}}")]
    [InlineData(@"A \setminus B \subseteq A \cup B")]
    [InlineData(@"a_{1}, a_{2}, \ldots, a_{n} \cdots")]
    [InlineData(@"\sin^{2} x + \cos^{2} x = 1")]
    [InlineData(@"\text{if } x \ne 0 \text{ then } \tan x \ge 0")]
    [InlineData(@"\log_{2} n \approx \ln n \times \exp\left(1\right)")]
    [InlineData(@"\binom{n}{k} p^{k} \left(1-p\right)^{n-k}")]
    [InlineData(@"\prod_{i=1}^{n} x_{i} \cdot \int_{a}^{b} f\left(x\right) \, dx")]
    [InlineData(@"\alpha + \beta \gamma \delta \lambda \mu \sigma^{2} \pi \theta \Omega")]
    public void FormulasAsNotesAiWritesThem_AreWordEquations(string latex) => WpfTestApplication.Run(() =>
    {
        Assert.NotNull(LatexOfficeMath.Convert(latex));
        var (document, paragraphs) = Export(Note(new TextNoteBlock { Text = $"${latex}$" }, new FormulaNoteBlock { Source = latex }), out _);
        using (document)
        {
            Assert.Equal(2, paragraphs.SelectMany(paragraph => paragraph.Descendants<M.OfficeMath>()).Count());
            Assert.Empty(document.MainDocumentPart!.ImageParts);
        }

        Assert.Contains("∉", LatexOfficeMath.Convert(@"x \not\in A")!.InnerText);
    });

    [Fact]
    public void AnEmptyNote_ExportsToEveryFormat() => WpfTestApplication.Run(() =>
    {
        var empty = Note();
        var (document, paragraphs) = Export(empty, out var word);
        using (document) Assert.Empty(paragraphs);
        Assert.Equal(Environment.NewLine, System.Text.Encoding.UTF8.GetString(NoteMarkdownExporter.Create(empty, "Empty").Content));
        Assert.NotEmpty(NotePdfExporter.Create(empty, FloatingTools.App.Notes.Formatting.NoteTextDefaults.BuiltIn).Content);
        Assert.False(word.HasMissingOrUnreadableImages);
    });

    [Fact]
    public void Structures_AreWordsOwn() => WpfTestApplication.Run(() =>
    {
        M.OfficeMath Of(string latex) => Assert.IsType<M.OfficeMath>(LatexOfficeMath.Convert(latex));
        Assert.Single(Of(@"\frac{a}{b}").Descendants<M.Fraction>());
        Assert.Single(Of(@"\sqrt{x}").Descendants<M.Radical>());
        Assert.Single(Of(@"\sqrt[3]{x}").Descendants<M.Degree>().Where(degree => degree.HasChildren));
        var sum = Assert.Single(Of(@"\sum_{k = 1}^{n} k^{2} = 5").Descendants<M.Nary>());
        Assert.Equal("∑", sum.NaryProperties!.GetFirstChild<M.AccentChar>()!.Val!.Value);
        Assert.DoesNotContain("=", sum.Base!.InnerText); // the relation is outside the operand
        var integral = Assert.Single(Of(@"\int_{0}^{1} x^{2} \, dx").Descendants<M.Nary>());
        Assert.Equal("∫", integral.NaryProperties!.GetFirstChild<M.AccentChar>()!.Val!.Value);
        Assert.Contains("dx", integral.Base!.InnerText);
        Assert.Single(Of(@"\lim_{x \to 0} \frac{\sin\left(x\right)}{x}").Descendants<M.LimitLower>());
        var delimiter = Assert.Single(Of(@"\left(a + b\right)^{2}").Descendants<M.Delimiter>());
        Assert.Equal("(", delimiter.DelimiterProperties!.GetFirstChild<M.BeginChar>()!.Val!.Value);
        var binomial = Of(@"\binom{n}{k}");
        Assert.Single(binomial.Descendants<M.Delimiter>());
        Assert.Equal(M.FractionTypeValues.NoBar, binomial.Descendants<M.FractionType>().Single().Val!.Value);
        Assert.Contains("Var", Of(@"\mathrm{Var}\left(X\right) = \sigma^{2}").InnerText);
        Assert.Contains("σ", Of(@"\sigma^{2}").InnerText);
        Assert.Contains("∈", Of(@"x \in A").InnerText);
        Assert.Contains("∼", Of(@"X \sim N\left(0, 1\right)").InnerText);
        Assert.Equal("ההסתברות", Of(@"\text{ההסתברות}").Descendants<M.Text>().Single().Text); // Hebrew text stays in reading order
        Assert.Single(Of(@"\bar{x}").Descendants<M.Bar>());
        Assert.Single(Of(@"\hat{p}").Descendants<M.Accent>());
    });

    [Theory]
    [InlineData(@"\begin{matrix} a & b \end{matrix}")]
    [InlineData(@"a \\ b")]
    [InlineData(@"\color{red}{x}")]
    [InlineData(@"\nosuchcommand{x}")]
    [InlineData(@"\frac{a}{b")]
    [InlineData(@"x}")]
    [InlineData(@"\left( x")]
    [InlineData("")]
    public void WhatWordsEquationsCannotRepresentHere_IsNotConverted(string latex) =>
        Assert.Null(LatexOfficeMath.Convert(latex));

    [Fact]
    public void InlineFormulas_SitInTheirLine_InReadingOrder() => WpfTestApplication.Run(() =>
    {
        var (document, paragraphs) = Export(Note(new TextNoteBlock { Text = @"The area is $\frac{a b}{2}$ cm, then $x^{2}$." }), out _);
        using (document)
        {
            var paragraph = Assert.Single(paragraphs);
            var parts = paragraph.ChildElements.Where(element => element is W.Run or M.OfficeMath).ToList();
            Assert.Collection(parts,
                part => Assert.Equal("The area is ", part.InnerText),
                part => Assert.Single(Assert.IsType<M.OfficeMath>(part).Descendants<M.Fraction>()),
                part => Assert.Equal(" cm, then ", part.InnerText),
                part => Assert.Single(Assert.IsType<M.OfficeMath>(part).Descendants<M.Superscript>()),
                part => Assert.Equal(".", part.InnerText));
            Assert.DoesNotContain("$", paragraph.InnerText); // no raw LaTeX in the document
            Assert.DoesNotContain(@"\frac", paragraph.InnerText);
        }
    });

    [Fact]
    public void AHebrewLineWithAFormula_KeepsItsDirection_AndTheFormulaItsOwn() => WpfTestApplication.Run(() =>
    {
        var (document, paragraphs) = Export(Note(new TextNoteBlock { Text = @"השטח הוא $\frac{1}{2}$ מטר" }), out _);
        using (document)
        {
            var paragraph = Assert.Single(paragraphs);
            // Right-to-left prose as the exporter always wrote it (rtl runs), the equation left to right.
            Assert.All(paragraph.Elements<W.Run>(), run => Assert.NotEmpty(run.Descendants<W.RightToLeftText>()));
            Assert.Single(paragraph.Descendants<M.OfficeMath>());
            Assert.Equal("השטח הוא ", paragraph.Elements<W.Run>().First().InnerText);
            Assert.Equal(" מטר", paragraph.Elements<W.Run>().Last().InnerText);
        }
    });

    [Fact]
    public void FormattingAroundAFormula_IsKept() => WpfTestApplication.Run(() =>
    {
        var block = new TextNoteBlock { Text = "bold $x$ end" };
        block.Formatting = FloatingTools.App.Notes.Formatting.NoteTextFormatting.From(FloatingTools.App.Notes.Formatting.TextFormatting.Create(
            [FloatingTools.App.Notes.Formatting.NoteTextMark.Bold(0, 4)], [], FloatingTools.App.Notes.Formatting.TextUnits.FromBlock(block)), block.Text, false);
        var (document, paragraphs) = Export(Note(block), out _);
        using (document)
        {
            var paragraph = Assert.Single(paragraphs);
            Assert.NotNull(paragraph.Elements<W.Run>().First().RunProperties?.Bold);
            Assert.Single(paragraph.Descendants<M.OfficeMath>());
        }
    });

    [Fact]
    public void AnInlineFormulaWordCannotRepresent_IsAPictureAtTheLineSize_WithItsLatexAsAltText() => WpfTestApplication.Run(() =>
    {
        var (document, paragraphs) = Export(Note(new TextNoteBlock { Text = @"see $\color{red}{x^2}$ here" }), out var result);
        using (document)
        {
            Assert.False(result.HasMissingOrUnreadableImages);
            var paragraph = Assert.Single(paragraphs);
            Assert.Empty(paragraph.Descendants<M.OfficeMath>());
            var properties = Assert.Single(paragraph.Descendants<DW.DocProperties>());
            Assert.Equal(@"\color{red}{x^2}", properties.Description!.Value);
            var extent = Assert.Single(paragraph.Descendants<DW.Extent>());
            Assert.InRange(extent.Cy!.Value / 9525d, 8, 60); // about a line high, not a display picture
        }
    });

    [Fact]
    public void AnInlineFormulaThatCannotBeDrawn_IsItsSourceText() => WpfTestApplication.Run(() =>
    {
        var (document, paragraphs) = Export(Note(new TextNoteBlock { Text = @"see $\frac{a}{\nosuchcommand$ here" }), out _);
        using (document)
        {
            var paragraph = Assert.Single(paragraphs);
            Assert.Contains(@"\nosuchcommand", paragraph.InnerText);
        }
    });

    [Fact]
    public void ANoteOfManyFormulas_IsOneValidDocument() => WpfTestApplication.Run(() =>
    {
        var latex = AllConverterLatex();
        var blocks = latex.Select(item => (NoteBlock)new TextNoteBlock { Text = $"שורה ${item}$ line" }).Concat(latex.Select(item => new FormulaNoteBlock { Source = item })).ToArray();
        var (document, paragraphs) = Export(Note(blocks), out _);
        using (document)
            Assert.Equal(latex.Count * 2, paragraphs.SelectMany(paragraph => paragraph.Descendants<M.OfficeMath>()).Count());
    });
}
