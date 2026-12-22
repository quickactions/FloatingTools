using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using FloatingTools.App.Controls;
using FloatingTools.App.Notes;
using FloatingTools.App.Notes.MathInput;
using FloatingTools.App.Services;

namespace FloatingTools.Tests.Notes.MathInput;

/// <summary>
/// The formula shortcuts guide promises only what the converter does, in both of its
/// languages: every example converts while typing (High) and draws, and every "nothing
/// happens" example really stays text. The switch shows either language without touching the
/// app's language; Hebrew reads right to left, English left to right.
/// </summary>
public sealed class FormulaGuideTests
{
    public static TheoryData<string, string> Examples()
    {
        var data = new TheoryData<string, string>();
        foreach (var guide in FormulaGuide.All)
        foreach (var typed in guide.Sections.SelectMany(section => section.Examples))
            data.Add(guide.Language.ToString(), typed);
        return data;
    }

    public static TheoryData<string, string> LeftAlone()
    {
        var data = new TheoryData<string, string>();
        foreach (var guide in FormulaGuide.All)
        foreach (var typed in guide.LeftAlone)
            data.Add(guide.Language.ToString(), typed);
        return data;
    }

    [Theory]
    [MemberData(nameof(Examples))]
    public void EveryExample_ConvertsWhileTyping_AndDraws(string language, string typed) => WpfTestApplication.Run(() =>
    {
        var result = ShorthandMathInterpreter.Default.InterpretWord(typed);
        Assert.NotNull(result);
        Assert.Equal(MathConfidence.High, result!.Interpretation.Confidence);
        Assert.Equal((0, typed.Length), (result.Start, result.Length)); // the whole example, nothing left as text
        Assert.True(InlineFormulaRendering.Render(result.Interpretation.Latex, 14).IsRendered, $"{language}: {result.Interpretation.Latex}");
    });

    [Theory]
    [MemberData(nameof(LeftAlone))]
    public void EveryLeftAloneExample_StaysText(string language, string typed) =>
        Assert.True(ShorthandMathInterpreter.Default.InterpretWord(typed)?.Interpretation.Confidence != MathConfidence.High, $"{language}: {typed}");

    // Inputs the rules mention in passing are held to what they say too.
    [Theory]
    [InlineData("intsinxdx", @"\int \sin x \, dx")]
    [InlineData("sumfromk=1tonofk", @"\sum_{k = 1}^{n} k")]
    [InlineData("var(X)", @"\mathrm{Var}\left(X\right)")]
    [InlineData("E[X]", @"E\left[X\right]")]
    [InlineData("הסתברותאיקסשווהקיי", @"P\left(X = k\right)")]
    [InlineData("הסתברותשלאיקסשווהלקיי", @"P\left(X = k\right)")]
    [InlineData("4בחר2", null)] // only with the alias the guide describes
    public void WhatTheRulesMention_IsWhatHappens(string typed, string? latex) =>
        Assert.Equal(latex, ShorthandMathInterpreter.Default.InterpretWord(typed) is { Interpretation.Confidence: MathConfidence.High } word ? word.Interpretation.Latex : null);

    [Fact]
    public void BothGuides_CoverTheSameTopics()
    {
        Assert.Equal(FormulaGuide.Hebrew.Sections.Count, FormulaGuide.English.Sections.Count);
        foreach (var topic in new[] { "שברים", "סכומים", "אינטגרלים", "הסתברות", "תוחלת", "התפלגויות", "ארוך" })
            Assert.Contains(FormulaGuide.Hebrew.Sections, section => section.Title.Contains(topic, StringComparison.Ordinal));
        foreach (var topic in new[] { "Fractions", "Sums", "Integrals", "Probability", "Expectation", "Distributions", "long" })
            Assert.Contains(FormulaGuide.English.Sections, section => section.Title.Contains(topic, StringComparison.Ordinal));
        foreach (var guide in FormulaGuide.All)
        {
            Assert.Contains("Backspace", string.Join(" ", guide.Undo));
            Assert.Contains("math-aliases.json", guide.Aliases);
            Assert.Contains("AI", guide.Ai);
            Assert.True(guide.Sections.Single(section => section.Title is "אינטגרלים" or "Integrals").Examples.Count >= 5);
        }

        Assert.True(FormulaGuide.Hebrew.IsRightToLeft);
        Assert.False(FormulaGuide.English.IsRightToLeft);
        Assert.Same(FormulaGuide.Hebrew, FormulaGuide.For(ApplicationDisplayLanguage.Hebrew));
        Assert.Same(FormulaGuide.English, FormulaGuide.For(ApplicationDisplayLanguage.English));
    }

    [Fact]
    public void TheEnglishGuide_SaysWhereOnlyHebrewWordsExist() =>
        Assert.Contains(FormulaGuide.English.Rules, rule => rule.Contains("only as Hebrew words", StringComparison.Ordinal));

    [Theory]
    [InlineData(ApplicationDisplayLanguage.Hebrew)]
    [InlineData(ApplicationDisplayLanguage.English)]
    public void ThePanel_DrawsEveryExample_AndIsBuiltOnlyWhenShown(ApplicationDisplayLanguage language) => WpfTestApplication.Run(() =>
    {
        var panel = new FormulaGuidePanel { GuideLanguage = language };
        Assert.Null(panel.Child); // nothing built for a Settings page that never opens it
        panel.EnsureBuilt();
        var guide = FormulaGuide.For(language);
        Assert.Equal(guide.Sections.Sum(section => section.Examples.Count), panel.Examples.Count);
        Assert.All(panel.Examples, example =>
        {
            Assert.True(example.Formula.Rendered.IsRendered, example.Typed);
            Assert.False(example.Formula.IsFallback, example.Typed);
            Assert.Equal(FlowDirection.LeftToRight, example.Formula.FlowDirection); // formulas keep their reading direction
        });
        Assert.Equal(guide.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight, panel.FlowDirection);
        Assert.Equal(guide.Title, panel.TitleText.Text);
    });

    [Fact]
    public void TheSwitch_ChangesEverythingInTheGuide_AndKeepsTheBuiltLanguages() => WpfTestApplication.Run(() =>
    {
        var panel = new FormulaGuidePanel { GuideLanguage = ApplicationDisplayLanguage.Hebrew };
        var window = new Window { Content = panel, Width = 380, Height = 600, Left = -10000, Top = -10000, ShowInTaskbar = false, ShowActivated = false };
        window.Show();
        try
        {
            panel.EnsureBuilt();
            var hebrewText = AllText(panel);
            Assert.Contains("אינטגרלים", hebrewText);
            Assert.Equal(FlowDirection.RightToLeft, panel.FlowDirection);
            var hebrewExamples = panel.Examples;

            Invoke(panel.EnglishButton);
            Assert.Equal(ApplicationDisplayLanguage.English, panel.GuideLanguage);
            Assert.Equal(FlowDirection.LeftToRight, panel.FlowDirection);
            var englishText = AllText(panel);
            Assert.Contains("Integrals", englishText);
            Assert.Contains("When nothing happens on purpose", englishText);
            Assert.DoesNotContain("אינטגרלים", englishText); // headings, descriptions and notes all change
            Assert.Equal("Formula shortcuts", panel.TitleText.Text);
            Assert.Contains(panel.Examples, example => example.Typed == "intfrom0to1ofx^2dx");

            Invoke(panel.HebrewButton);
            Assert.Equal(FlowDirection.RightToLeft, panel.FlowDirection);
            Assert.Same(hebrewExamples, panel.Examples); // built once, kept while the guide is open
            Assert.Equal("קיצורי נוסחאות", panel.TitleText.Text);
        }
        finally
        {
            window.Close();
        }
    });

    [Theory]
    [InlineData(ApplicationDisplayLanguage.Hebrew, "קיצורי נוסחאות")]
    [InlineData(ApplicationDisplayLanguage.English, "Formula shortcuts")]
    public void TheNotesSettingsPage_OpensTheGuideInTheAppLanguage(ApplicationDisplayLanguage appLanguage, string title) => WpfTestApplication.Run(() =>
    {
        using var f = new FloatingTools.Tests.Controls.NoteRichText.NotesRichEditorViewTests.Fixture(
            [new FloatingTools.App.Models.TextNoteBlock { Text = "x" }], rich: null, 360);
        f.Vm.ApplicationLanguage = appLanguage;
        f.Vm.OpenSettingsCommand.Execute(null);
        f.Drain();
        var button = (Button)f.View.FindName("FormulaGuideButton");
        var guide = (FormulaGuidePanel)f.View.FindName("FormulaGuide");
        Assert.True(button.IsVisible);
        Assert.False(guide.IsVisible);

        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        f.Drain();
        Assert.True(guide.IsVisible);
        Assert.Equal(title, guide.TitleText.Text);
        Assert.NotEmpty(guide.Examples);
        Assert.True(guide.ActualWidth <= 360, $"{guide.ActualWidth}"); // no sideways scrolling in a narrow panel
        // The button's words are the Notes interface's, in the app language.
        Assert.Equal(FloatingTools.App.Notes.NotesStrings.For(appLanguage).HideFormulaShortcuts, button.Content);

        // The guide's own switch changes the guide only, never the app's language.
        Invoke(appLanguage == ApplicationDisplayLanguage.Hebrew ? guide.EnglishButton : guide.HebrewButton);
        f.Drain();
        Assert.NotEqual(appLanguage, guide.GuideLanguage);
        Assert.Equal(appLanguage, f.Vm.ApplicationLanguage);
        Assert.True(guide.ActualWidth <= 360, $"{guide.ActualWidth}");

        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        f.Drain();
        Assert.False(guide.IsVisible);
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); // reopened: the app's language again
        f.Drain();
        Assert.Equal(appLanguage, guide.GuideLanguage);
    });

    [Fact]
    public void AnExponentialDistribution_IsNotTheExpFunction() =>
        Assert.Equal(@"X \sim \mathrm{Exp}\left(\lambda\right)", ShorthandMathInterpreter.Default.Interpret("X~Exp(lambda)")?.Latex);

    // As UI Automation (and a click) does; the peer queues the click, so let it run.
    private static void Invoke(Button button)
    {
        ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)!).Invoke();
        button.Dispatcher.Invoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () => { });
    }

    private static string AllText(DependencyObject root)
    {
        var parts = new List<string>();
        void Walk(DependencyObject node)
        {
            if (node is TextBlock block) parts.Add(block.Text.Length > 0 ? block.Text : string.Concat(block.Inlines.OfType<System.Windows.Documents.Run>().Select(run => run.Text)));
            foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>()) Walk(child);
        }

        Walk(root);
        return string.Join("\n", parts);
    }
}
