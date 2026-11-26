using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using FloatingTools.App.Controls;
using FloatingTools.App.Notes.MathInput;

namespace FloatingTools.Tests.Notes.MathInput;

/// <summary>
/// The formula shortcuts guide promises only what the converter does: every example converts
/// while typing (High) and draws, and every "nothing happens" example really stays text.
/// </summary>
public sealed class FormulaGuideTests
{
    public static TheoryData<string> Examples() => new(FormulaGuide.Sections.SelectMany(section => section.Examples));

    public static TheoryData<string> LeftAlone() => new(FormulaGuide.LeftAlone);

    [Theory]
    [MemberData(nameof(Examples))]
    public void EveryExample_ConvertsWhileTyping(string typed)
    {
        var result = ShorthandMathInterpreter.Default.InterpretWord(typed);
        Assert.NotNull(result);
        Assert.Equal(MathConfidence.High, result!.Interpretation.Confidence);
        Assert.Equal((0, typed.Length), (result.Start, result.Length)); // the whole example, nothing left as text
    }

    [Theory]
    [MemberData(nameof(LeftAlone))]
    public void EveryLeftAloneExample_StaysText(string typed) =>
        Assert.NotEqual(MathConfidence.High, ShorthandMathInterpreter.Default.InterpretWord(typed)?.Interpretation.Confidence);

    [Fact]
    public void TheGuide_CoversWhatItSaysItCovers()
    {
        var titles = FormulaGuide.Sections.Select(section => section.Title).ToList();
        foreach (var topic in new[] { "שברים", "סכומים", "אינטגרלים", "הסתברות", "תוחלת", "התפלגויות", "ארוך" })
            Assert.Contains(titles, title => title.Contains(topic, StringComparison.Ordinal));
        Assert.Contains("Backspace", string.Join(" ", FormulaGuide.Undo));
        Assert.Contains("math-aliases.json", FormulaGuide.Aliases);
        Assert.Contains("AI", FormulaGuide.Ai);
    }

    [Fact]
    public void TheGuidePanel_DrawsEveryExample_AndIsBuiltOnlyWhenShown() => WpfTestApplication.Run(() =>
    {
        var panel = new FormulaGuidePanel();
        Assert.Null(panel.Child); // nothing built for a Settings page that never opens it
        panel.EnsureBuilt();
        Assert.Equal(FormulaGuide.Sections.Sum(section => section.Examples.Count), panel.Examples.Count);
        Assert.All(panel.Examples, example =>
        {
            Assert.True(example.Formula.Rendered.IsRendered, example.Typed);
            Assert.False(example.Formula.IsFallback, example.Typed);
        });
        Assert.Equal(FlowDirection.RightToLeft, panel.FlowDirection);
    });

    [Fact]
    public void TheNotesSettingsPage_OpensAndClosesTheGuide() => WpfTestApplication.Run(() =>
    {
        using var f = new FloatingTools.Tests.Controls.NoteRichText.NotesRichEditorViewTests.Fixture(
            [new FloatingTools.App.Models.TextNoteBlock { Text = "x" }], rich: null, 360);
        f.Vm.OpenSettingsCommand.Execute(null);
        f.Drain();
        var button = (Button)f.View.FindName("FormulaGuideButton");
        var guide = (FormulaGuidePanel)f.View.FindName("FormulaGuide");
        Assert.True(button.IsVisible);
        Assert.False(guide.IsVisible);

        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        f.Drain();
        Assert.True(guide.IsVisible);
        Assert.NotEmpty(guide.Examples);
        Assert.True(guide.ActualWidth <= 360, $"{guide.ActualWidth}"); // no sideways scrolling in a narrow panel
        Assert.Equal("Hide formula shortcuts", button.Content);

        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        f.Drain();
        Assert.False(guide.IsVisible);
    });
}
