using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows.Media;
using FloatingTools.App.Notes;
using FloatingTools.App.Notes.MathInput;
using Xunit.Abstractions;

namespace FloatingTools.Tests.Notes.MathInput;

/// <summary>Every LaTeX form shorthand can produce renders through the existing WpfMath renderer.</summary>
public sealed class MathRenderValidationTests(ITestOutputHelper output)
{
    // Commands the shorthand printer may emit; each verified with WpfMath 2.1.0.
    private static readonly HashSet<string> VerifiedCommands =
    [
        @"\frac", @"\binom", @"\sqrt", @"\left", @"\right", @"\cdot", @"\sin", @"\cos", @"\tan", @"\log", @"\ln", @"\exp",
        @"\cup", @"\cap", @"\in", @"\subseteq", @"\emptyset", @"\pi", @"\infty", @"\alpha", @"\beta", @"\gamma", @"\delta",
        @"\theta", @"\lambda", @"\sigma", @"\le", @"\ge", @"\ne",
        // Long formulas: \mathrm only for Var, Cov and distribution names (\operatorname fails).
        @"\sum", @"\prod", @"\lim", @"\to", @"\int", @"\mathrm", @"\mid", @"\sim", @"\pm", @"\approx", @"\setminus",
        @"\bar", @"\hat", @"\mu", @"\rho", @"\epsilon", @"\tau", @"\omega", @"\phi",
    ];

    private static readonly (string Input, string Latex, MathConfidence Confidence)[] AllUnderstood =
        [.. ShorthandCorpusTests.Understood, .. LongFormulaCorpusTests.Understood];

    // Valid LaTeX that WpfMath 2.1.0 cannot render: never produced by shorthand.
    private static readonly string[] KnownUnsupported =
    [
        @"\choose", @"\tfrac", @"\dfrac", @"\lvert", @"\rvert", @"\operatorname", @"\mathbb", @"\mathbf", @"\notin",
        @"\overrightarrow", @"\iint", @"\bmod", @"\degree", @"\varnothing", @"\subsetneq", @"\nsubseteq",
    ];

    public static TheoryData<string, string> GeneratedForms()
    {
        var data = new TheoryData<string, string>();
        foreach (var (input, latex, _) in AllUnderstood) data.Add(input, latex);
        return data;
    }

    [Theory]
    [MemberData(nameof(GeneratedForms))]
    public void GeneratedLatex_RendersThroughWpfMathFormulaRenderer(string input, string latex) => WpfTestApplication.Run(() =>
    {
        var interpreted = ShorthandMathInterpreter.Default.Interpret(input)!.Latex;
        Assert.Equal(latex, interpreted);
        var result = FormulaRendering.Default.Render(interpreted, "latex", Brushes.Black);
        Assert.True(result.IsRendered, $"{input} → {interpreted}: {result.Detail}");
    });

    [Fact]
    public void GeneratedLatex_UsesOnlyVerifiedCommands()
    {
        var used = AllUnderstood
            .SelectMany(item => Regex.Matches(item.Latex, @"\\[A-Za-z]+").Select(match => match.Value))
            .ToHashSet();
        Assert.Subset(VerifiedCommands, used);
        foreach (var unsupported in KnownUnsupported)
            Assert.DoesNotContain(unsupported, used);
        output.WriteLine("commands used: " + string.Join(" ", used.Order()));
    }

    [Fact]
    public void EveryVocabularyConceptAppearsInARenderedForm()
    {
        // A concept whose output is never exercised could hide an unverified command.
        var interpreted = AllUnderstood.Select(item => item.Input).ToList();
        foreach (var concept in MathVocabulary.Default.Concepts)
        {
            // Glue words print nothing of their own.
            if (concept.Role is MathConceptRole.Connector or MathConceptRole.Keyword) continue;
            var forms = concept.Hebrew.Concat(concept.English).ToList();
            Assert.True(forms.Any(form => interpreted.Any(input => input.Contains(form, StringComparison.OrdinalIgnoreCase))),
                $"no corpus case uses concept '{concept.Id}'");
        }
    }

    [Fact]
    public void ThousandsOfTokens_InterpretInstantly()
    {
        string[] tokens =
        [
            "4בחירה2", "sqrt9", "xבריבוע", "7איקס", "שלום", "cost", "x^2+y^2=z^2", "(AאיחודB)חיתוךC", "H2O",
            "https://example.com", "6ווייבשלישית", "ערךמוחלט(x-1)", "alphabet", "frac(x+1,2)", "1/2",
        ];
        foreach (var token in tokens) ShorthandMathInterpreter.Default.Interpret(token); // warm up
        var watch = Stopwatch.StartNew();
        const int count = 20_000;
        for (var index = 0; index < count; index++) ShorthandMathInterpreter.Default.Interpret(tokens[index % tokens.Length]);
        watch.Stop();
        var perToken = watch.Elapsed.TotalMicroseconds / count;
        output.WriteLine($"{count} tokens in {watch.Elapsed.TotalMilliseconds:F0} ms: {perToken:F1} µs per token");
        // Measured alone well under 50 µs; the bound only catches a pathological regression.
        Assert.True(perToken < 1000, $"{perToken:F1} µs per token");
    }
}
