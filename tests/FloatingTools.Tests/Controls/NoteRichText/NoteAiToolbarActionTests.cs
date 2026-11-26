using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Ai;
using FloatingTools.App.Notes.MathInput;
using FloatingTools.App.Services;
using static FloatingTools.Tests.Controls.NoteRichText.NoteAiToolbarTests;
using static FloatingTools.Tests.Controls.NoteRichText.NoteFormattingToolbarTests;
using Mode = FloatingTools.App.Controls.NoteRichText.NoteFormattingToolbar.ToolbarMode;
using Flyout = FloatingTools.App.Controls.NoteRichText.NoteFormattingToolbar.ToolbarFlyout;

namespace FloatingTools.Tests.Controls.NoteRichText;

/// <summary>
/// What each Notes AI action does with a provider reply (scripted, no network): what is sent,
/// what is previewed, and that the note changes only on Replace or Insert below: once, as one
/// undo step, never for text that changed meanwhile, never in another note.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NoteAiToolbarActionTests
{
    private const string Hebrew = "שלום עולם זה טקסט בעברית\nשורה שנייה";

    private static void Undo(Harness h)
    {
        ApplicationCommands.Undo.Execute(null, h.Editor);
        h.F.Drain();
    }

    private static void Redo(Harness h)
    {
        ApplicationCommands.Redo.Execute(null, h.Editor);
        h.F.Drain();
    }

    private static IReadOnlyList<InlineMathSpan> Saved(Harness h) =>
        InlineMathText.Parse(h.F.First.Text, h.F.First.MathInputs, h.F.First.MathEscapes);

    // ------------------------------------------------------------------ rewrite, correct

    [Theory]
    [InlineData(NoteAiAction.Correct)]
    [InlineData(NoteAiAction.Rewrite)]
    public void AQuickEdit_SendsOnlyTheSelection_PreviewsIt_AndReplaceIsOneUndoStep(NoteAiAction action) => RunAi(h =>
    {
        var toolbar = h.OpenAi(4, 5); // "quick"
        h.Service.Replies(NoteAiResponseKind.Replacement, "swift");
        Press(h.F, action == NoteAiAction.Correct ? toolbar.AiCorrectButton : toolbar.AiRewriteButton);
        h.Finish();

        var request = Assert.Single(h.Service.Requests);
        Assert.Equal(action, request.Action);
        Assert.Equal("quick", request.SelectedText); // never the note, never the line
        Assert.Null(request.Instruction);

        // A preview, and the note untouched until the user says so.
        Assert.Equal(Flyout.AiResult, toolbar.OpenFlyout);
        Assert.Equal("swift", h.ResultText);
        Assert.Equal(Sample, h.Editor.Text);
        Assert.Equal(Visibility.Visible, toolbar.AiReplaceButton.Visibility);
        Assert.Equal(Visibility.Visible, toolbar.AiInsertButton.Visibility);
        Assert.Equal(Visibility.Collapsed, toolbar.AiCopyButton.Visibility);
        Assert.Equal("Cancel", toolbar.AiCloseButton.Content);
        Assert.True(h.Editor.IsKeyboardFocusWithin);
        Assert.Equal((4, 5), (h.Editor.SelectionStart, h.Editor.SelectionLength));

        Press(h.F, toolbar.AiReplaceButton);
        Assert.Equal(Sample.Replace("quick", "swift"), h.Editor.Text);
        Assert.Equal(Sample.Replace("quick", "swift"), h.F.First.Text);
        Assert.True(h.Editor.IsKeyboardFocusWithin);
        Assert.Equal(9, h.Editor.CaretIndex); // after the new text
        Assert.Equal(Mode.Formatting, toolbar.Mode);
        Assert.Null(toolbar.AiOutcome);

        Undo(h);
        Assert.Equal(Sample, h.Editor.Text); // one step back: the original, exactly
        Redo(h);
        Assert.Equal(Sample.Replace("quick", "swift"), h.Editor.Text);
        Undo(h);
        Assert.Equal(Sample, h.F.First.Text);
    });

    [Fact]
    public void Cancel_ClosesTheResult_AndNothingChanges() => RunAi(h =>
    {
        var toolbar = h.OpenAi(4, 5);
        h.Service.Replies(NoteAiResponseKind.Replacement, "swift");
        Press(h.F, toolbar.AiRewriteButton);
        h.Finish();

        Press(h.F, toolbar.AiCloseButton);
        Assert.Equal(Flyout.None, toolbar.OpenFlyout);
        Assert.Equal(Mode.AiActions, toolbar.Mode); // still in AI, for another action
        Assert.Null(toolbar.AiOutcome);
        Assert.Equal(Sample, h.Editor.Text);
        Assert.False(toolbar.ApplyAiResult(replace: true));
        Assert.False(h.Editor.History.CanUndo);
    });

    [Fact]
    public void InsertBelow_KeepsTheSelection_AndAddsTheResultOnANewLine_InOneUndoStep() => RunAi(h =>
    {
        var toolbar = h.OpenAi(4, 5);
        h.Service.Replies(NoteAiResponseKind.Replacement, "swift");
        Press(h.F, toolbar.AiRewriteButton);
        h.Finish();

        Press(h.F, toolbar.AiInsertButton);
        Assert.Equal("The quick brown fox jumps over the lazy dog\nswift\nA second line with more words here", h.Editor.Text);
        Assert.Equal(3, h.Editor.Document.Blocks.Count);
        Assert.True(h.Editor.IsKeyboardFocusWithin);

        Undo(h);
        Assert.Equal(Sample, h.Editor.Text);
    });

    [Fact]
    public void NothingToCorrect_SaysSo_AndOffersNothingToApply() => RunAi(h =>
    {
        var toolbar = h.OpenAi(4, 5);
        h.Service.Replies(NoteAiResponseKind.Replacement, "quick");
        Press(h.F, toolbar.AiCorrectButton);
        h.Finish();

        Assert.IsType<NoteAiOutcome.Notice>(toolbar.AiOutcome);
        Assert.Equal(NoteAiStrings.EnglishStrings.NoChanges, h.ResultText);
        Assert.Equal(Visibility.Collapsed, toolbar.AiReplaceButton.Visibility);
        Assert.Equal(Visibility.Collapsed, toolbar.AiInsertButton.Visibility);
        Assert.Equal(Visibility.Collapsed, toolbar.AiRetryButton.Visibility);
        Assert.Equal(Sample, h.Editor.Text);
    });

    [Fact]
    public void AReplacement_KeepsTheFormattingAroundIt_AndTakesTheFormattingOfWhatItReplaces() => RunAi(h =>
    {
        // "quick" bold, "fox" italic; the bold word is corrected.
        var toolbar = h.Select(4, 5);
        Press(h.F, toolbar.BoldButton);
        toolbar = h.Select(16, 3);
        Press(h.F, toolbar.ItalicButton);
        Assert.Equal("bold[4,9) italic[16,19)", Marks(h.Editor));

        toolbar = h.OpenAi(4, 5);
        h.Service.Replies(NoteAiResponseKind.Replacement, "speedy"); // one letter longer
        Press(h.F, toolbar.AiRewriteButton);
        h.Finish();
        Press(h.F, toolbar.AiReplaceButton);

        Assert.Equal(Sample.Replace("quick", "speedy"), h.Editor.Text);
        Assert.Equal("bold[4,10) italic[17,20)", Marks(h.Editor));
        Undo(h);
        Assert.Equal("bold[4,9) italic[16,19)", Marks(h.Editor));
        Assert.Equal(Sample, h.Editor.Text);
    });

    [Fact]
    public void FormulasInTheSelection_GoOutAsLatex_AndComeBackAsTheSameFormulas() => RunAi(h =>
    {
        // "ערך $x^{2}$ כאן": the whole block is selected; the formula keeps its shorthand input.
        var toolbar = h.OpenAi(0, h.Editor.Text.Length);
        h.Service.Replies(NoteAiResponseKind.Replacement, "הערך של $x^{2}$ נמצא כאן, וגם $\\nosuchcommand{1}$ ו-$5");
        Press(h.F, toolbar.AiRewriteButton);
        h.Finish();
        Assert.Equal("ערך $x^{2}$ כאן", Assert.Single(h.Service.Requests).SelectedText);

        Press(h.F, toolbar.AiReplaceButton);
        var formula = Assert.Single(h.Editor.FormulaElements); // the one that draws; the broken one stayed text
        Assert.Equal("x^{2}", formula.Latex);
        Assert.Equal("איקסבריבוע", formula.Input?.Input);
        Assert.Equal<InlineMathSpan>(
        [
            new InlineTextSpan("הערך של "),
            new InlineFormulaSpan("x^{2}", new InlineMathInput("x^{2}", "איקסבריבוע")),
            new InlineTextSpan(" נמצא כאן, וגם $\\nosuchcommand{1}$ ו-$5"),
        ], Saved(h));
    }, block: new TextNoteBlock { Text = "ערך $x^{2}$ כאן", MathInputs = [new InlineMathInput("x^{2}", "איקסבריבוע")] });

    // ------------------------------------------------------------------ translate

    [Theory]
    [InlineData(Hebrew, 0, 9, "Hebrew", "English")]
    [InlineData(Sample, 4, 15, "English", "Hebrew")]
    public void Translate_GoesToTheOtherLanguageOfThePair(string text, int start, int length, string from, string target) => RunAi(h =>
    {
        var toolbar = h.OpenAi(start, length);
        h.Service.Replies(NoteAiResponseKind.Replacement, target == "English" ? "Hello world" : "מהיר חום שועל");
        Press(h.F, toolbar.AiTranslateButton);
        h.Finish();

        var request = Assert.Single(h.Service.Requests);
        Assert.Equal(NoteAiAction.Translate, request.Action);
        Assert.Equal(target, request.TargetLanguage);
        Assert.NotEqual(from, request.TargetLanguage); // never into its own language
        Assert.Equal(text.Substring(start, length), request.SelectedText);
        Assert.Equal(Flyout.AiResult, toolbar.OpenFlyout);
        // The preview reads in the direction of the translation.
        Assert.Equal(target == "Hebrew" ? FlowDirection.RightToLeft : FlowDirection.LeftToRight, toolbar.AiResultText.FlowDirection);

        Press(h.F, toolbar.AiReplaceButton);
        Assert.Equal(text.Remove(start, length).Insert(start, target == "English" ? "Hello world" : "מהיר חום שועל"), h.Editor.Text);
    }, text: text);

    [Theory]
    [InlineData("he", "Hebrew")]
    [InlineData("en", "English")]
    public void AMixedSelection_AsksWhichLanguage_InTheSameStrip(string choice, string target) => RunAi(h =>
    {
        var toolbar = h.OpenAi(0, h.Editor.Text.Length);
        var strip = toolbar.StripBounds;
        Press(h.F, toolbar.AiTranslateButton);

        Assert.Equal(Mode.AiLanguage, toolbar.Mode);
        Assert.Empty(h.Service.Requests); // nothing is guessed
        Assert.Equal(strip, toolbar.StripBounds);
        Assert.Equal("Hebrew", toolbar.AiHebrewButton.Content);
        Assert.Equal("English", toolbar.AiEnglishButton.Content);

        h.Service.Replies(NoteAiResponseKind.Replacement, "translated");
        Press(h.F, choice == "he" ? toolbar.AiHebrewButton : toolbar.AiEnglishButton);
        h.Finish();
        Assert.Equal(target, Assert.Single(h.Service.Requests).TargetLanguage);
        Assert.Equal(Mode.AiActions, toolbar.Mode);
        Assert.Equal("translated", h.ResultText);
    }, text: "שלום hello עולם world");

    [Fact]
    public void TheLanguageChoice_GoesBackToTheActions() => RunAi(h =>
    {
        var toolbar = h.OpenAi(0, h.Editor.Text.Length);
        Press(h.F, toolbar.AiTranslateButton);
        Press(h.F, toolbar.AiBackButton);
        Assert.Equal(Mode.AiActions, toolbar.Mode);
        Assert.Empty(h.Service.Requests);
    }, text: "שלום hello עולם world");

    // ------------------------------------------------------------------ formula

    [Fact]
    public void Formula_ShowsTheDrawnFormula_AndReplaceMakesANativeEditableFormula() => RunAi(h =>
    {
        var toolbar = h.OpenAi(0, h.Editor.Text.Length);
        h.Service.Replies(NoteAiResponseKind.Formula, "", @"E\left[X^{2}\right] - \left(E\left[X\right]\right)^{2}");
        Press(h.F, toolbar.AiFormulaButton);
        h.Finish();

        Assert.Equal(NoteAiAction.Formula, Assert.Single(h.Service.Requests).Action);
        var choice = Assert.Single((IEnumerable<NoteFormattingToolbarButton>)toolbar.AiFormulaChoices.ItemsSource);
        var drawn = NoteFormattingToolbarActionTests.Child<InlineFormulaElement>(choice)!;
        Assert.True(drawn.Rendered.IsRendered);
        Assert.False(drawn.IsFallback);
        Assert.Equal("variance text", h.Editor.Text); // still the user's words

        Press(h.F, toolbar.AiReplaceButton);
        var formula = Assert.Single(h.Editor.FormulaElements);
        Assert.Equal(@"E\left[X^{2}\right] - \left(E\left[X\right]\right)^{2}", formula.Latex);
        Assert.Equal(MathInputKind.Latex, formula.Span.Kind); // edited as LaTeX in the Formula Inspector
        Assert.True(formula.Rendered.IsRendered);
        Assert.Equal<InlineMathSpan>([new InlineFormulaSpan(formula.Latex)], Saved(h));

        // The Formula Inspector opens on it like on any formula.
        h.Editor.OpenFormulaInspector(formula);
        h.F.Drain();
        Assert.Same(formula, h.Editor.EditingFormula);
        h.Editor.FormulaInspector.Cancel(refocus: true);
        h.F.Drain();

        Undo(h);
        Assert.Equal("variance text", h.Editor.Text);
        Assert.Empty(h.Editor.FormulaElements);
    }, text: "variance text");

    [Fact]
    public void LatexThatDoesNotDraw_IsNeverInserted_AndTheTextStays() => RunAi(h =>
    {
        var toolbar = h.OpenAi(0, h.Editor.Text.Length);
        h.Service.Replies(NoteAiResponseKind.Formula, "", @"\frac{1}{", @"\nosuchcommand{x}");
        Press(h.F, toolbar.AiFormulaButton);
        h.Finish();

        var notice = Assert.IsType<NoteAiOutcome.Notice>(toolbar.AiOutcome);
        Assert.True(notice.IsError);
        Assert.Equal(NoteAiStrings.EnglishStrings.FormulaNotDrawable, h.ResultText);
        Assert.Equal(Visibility.Collapsed, toolbar.AiReplaceButton.Visibility);
        Assert.Equal(Visibility.Collapsed, toolbar.AiInsertButton.Visibility);
        Assert.False(toolbar.ApplyAiResult(replace: true));
        Assert.Equal("half of x", h.Editor.Text);
        Assert.Empty(h.Editor.FormulaElements);
    }, text: "half of x");

    [Fact]
    public void SeveralReadings_AreOfferedDrawn_AndTheChosenOneIsInserted() => RunAi(h =>
    {
        var toolbar = h.OpenAi(0, h.Editor.Text.Length);
        // Three candidates: one of them does not draw and is dropped.
        h.Service.Replies(NoteAiResponseKind.Formula, "", @"\frac{1}{n^{2}}", @"\badcommand", @"\left(\frac{1}{n}\right)^{2}");
        Press(h.F, toolbar.AiFormulaButton);
        h.Finish();

        var formulas = Assert.IsType<NoteAiOutcome.Formulas>(toolbar.AiOutcome);
        Assert.Equal(2, formulas.Alternatives.Count);
        var choices = ((IEnumerable<NoteFormattingToolbarButton>)toolbar.AiFormulaChoices.ItemsSource).ToList();
        Assert.Equal(2, choices.Count);
        Assert.Equal(NoteAiStrings.EnglishStrings.ChooseFormula, h.ResultText);
        Assert.Equal(FormattingButtonState.On, choices[0].State); // the most likely is preselected
        Assert.Equal(FormattingButtonState.Off, choices[1].State);

        Press(h.F, choices[1]);
        Assert.Equal(1, toolbar.ChosenFormula);
        Assert.Equal(FormattingButtonState.On, choices[1].State);
        Assert.Equal(FormattingButtonState.Off, choices[0].State);
        Assert.Equal("one over n squared", h.Editor.Text);

        Press(h.F, toolbar.AiReplaceButton);
        Assert.Equal(@"\left(\frac{1}{n}\right)^{2}", Assert.Single(h.Editor.FormulaElements).Latex);
    }, text: "one over n squared");

    [Fact]
    public void AClarificationQuestion_IsShown_AndChangesNothing() => RunAi(h =>
    {
        var toolbar = h.OpenAi(4, 5);
        h.Service.Replies(NoteAiResponseKind.Clarification, "Which quantity should be squared?");
        Press(h.F, toolbar.AiFormulaButton);
        h.Finish();

        var notice = Assert.IsType<NoteAiOutcome.Notice>(toolbar.AiOutcome);
        Assert.False(notice.IsError);
        Assert.Equal("Which quantity should be squared?", h.ResultText);
        Assert.Equal(Visibility.Collapsed, toolbar.AiReplaceButton.Visibility);
        Assert.Equal(Sample, h.Editor.Text);
    });

    [Fact]
    public void FormulaInsertBelow_KeepsTheWords_AndPutsTheFormulaUnderThem() => RunAi(h =>
    {
        var toolbar = h.OpenAi(0, 5);
        h.Service.Replies(NoteAiResponseKind.Formula, "", @"\sum_{k = 1}^{n} \frac{1}{k}");
        Press(h.F, toolbar.AiFormulaButton);
        h.Finish();
        Press(h.F, toolbar.AiInsertButton);

        Assert.Equal<InlineMathSpan>(
        [
            new InlineTextSpan("words first\n"), new InlineFormulaSpan(@"\sum_{k = 1}^{n} \frac{1}{k}"), new InlineTextSpan("\nsecond line"),
        ], Saved(h));
        Undo(h);
        Assert.Equal("words first\nsecond line", h.Editor.Text);
    }, text: "words first\nsecond line");

    [Fact]
    public void WithoutAi_FormulaStillOffersWhatTheBuiltInShortcutsUnderstand() => RunAi(h =>
    {
        var toolbar = h.OpenAi(0, h.Editor.Text.Length);
        h.Service.Fails(NoteAiFailureKind.NotConfigured);
        Press(h.F, toolbar.AiFormulaButton);
        h.Finish();

        var formulas = Assert.IsType<NoteAiOutcome.Formulas>(toolbar.AiOutcome);
        Assert.True(formulas.Local);
        Assert.Equal(NoteAiStrings.EnglishStrings.ConvertedLocally, toolbar.AiResultNote.Text);
        Press(h.F, toolbar.AiReplaceButton);
        var formula = Assert.Single(h.Editor.FormulaElements);
        Assert.Equal(@"E\left[X^{2}\right]", formula.Latex);
        Assert.Equal("תוחלתאיקסבריבוע", formula.Input?.Input); // a shorthand formula, like a typed one
    }, text: "תוחלת איקס בריבוע");

    // ------------------------------------------------------------------ other: edit or answer

    [Fact]
    public void AQuestion_GetsAnAnswerBesideTheText_AndNeverReplacesIt() => RunAi(h =>
    {
        var toolbar = h.OpenAi(4, 5);
        Press(h.F, toolbar.AiOtherButton);
        toolbar.AiInstruction.Text = "How many letters?";
        h.Service.Replies(NoteAiResponseKind.Answer, "5 letters.");
        Assert.True(toolbar.SendInstruction());
        h.Finish();

        var request = Assert.Single(h.Service.Requests);
        Assert.Equal(NoteAiAction.Custom, request.Action);
        Assert.Equal("How many letters?", request.Instruction);
        Assert.Equal("quick", request.SelectedText);

        Assert.IsType<NoteAiOutcome.Answer>(toolbar.AiOutcome);
        Assert.Equal("5 letters.", h.ResultText);
        Assert.Equal(Mode.AiCustom, toolbar.Mode); // the instruction stays, to refine it
        Assert.Equal("How many letters?", toolbar.AiInstruction.Text);
        Assert.Equal(Visibility.Collapsed, toolbar.AiReplaceButton.Visibility); // an answer is not an edit
        Assert.Equal(Visibility.Visible, toolbar.AiCopyButton.Visibility);
        Assert.Equal(Visibility.Visible, toolbar.AiQuickChatButton.Visibility);
        Assert.Equal("Close", toolbar.AiCloseButton.Content);
        Assert.False(toolbar.ApplyAiResult(replace: true));
        Assert.Equal(Sample, h.Editor.Text);
        Assert.Empty(h.QuickChat); // short: read here

        string? copied = null;
        NoteFormattingToolbar.CopyText = text => { copied = text; return true; };
        Press(h.F, toolbar.AiCopyButton);
        Assert.Equal("5 letters.", copied);
        Assert.Equal(NoteAiStrings.EnglishStrings.Copied, toolbar.AiResultNote.Text);
        Assert.Equal(Sample, h.Editor.Text);
    });

    [Fact]
    public void AnEditInstruction_GivesAReplacementToApply() => RunAi(h =>
    {
        var toolbar = h.OpenAi(4, 5);
        Press(h.F, toolbar.AiOtherButton);
        toolbar.AiInstruction.Text = "Make this formal";
        h.Service.Replies(NoteAiResponseKind.Replacement, "rapid");
        toolbar.SendInstruction();
        h.Finish();

        Assert.IsType<NoteAiOutcome.Edit>(toolbar.AiOutcome);
        Assert.Equal(Visibility.Visible, toolbar.AiReplaceButton.Visibility);
        Press(h.F, toolbar.AiReplaceButton);
        Assert.Equal(Sample.Replace("quick", "rapid"), h.Editor.Text);
        Assert.True(h.Editor.IsKeyboardFocusWithin);
    });

    [Fact]
    public void AnEmptyInstruction_SendsNothing() => RunAi(h =>
    {
        var toolbar = h.OpenAi(4, 5);
        Press(h.F, toolbar.AiOtherButton);
        toolbar.AiInstruction.Text = "   ";
        Assert.False(toolbar.SendInstruction());
        Press(h.F, toolbar.AiSendButton);
        Assert.Empty(h.Service.Requests);
        Assert.Equal(Mode.AiCustom, toolbar.Mode);
    });

    [Fact]
    public void ALongExplanation_OpensInQuickChat_WithTheAnswerAlreadyMade() => RunAi(h =>
    {
        var toolbar = h.OpenAi(4, 5);
        Press(h.F, toolbar.AiOtherButton);
        toolbar.AiInstruction.Text = "Explain this word";
        var explanation = "Step 1: the word is an adjective.\nStep 2: it describes speed.\nStep 3: it comes from Old English.\nStep 4: it is common today.";
        h.Service.Replies(new NoteAiResponse(NoteAiResponseKind.Answer, explanation, [], IsLong: true));
        toolbar.SendInstruction();
        h.Finish();

        var handed = Assert.Single(h.QuickChat);
        Assert.Equal(("Explain this word", "quick", explanation), handed);
        Assert.Single(h.Service.Requests); // one request: the answer is passed on, not asked again
        Assert.Equal(Mode.Formatting, toolbar.Mode);
        Assert.Equal(Flyout.None, toolbar.OpenFlyout);
        Assert.Equal(Sample, h.Editor.Text);
    });

    [Fact]
    public void WhenQuickChatCannotTakeIt_TheLongAnswerIsShownHere() => RunAi(h =>
    {
        h.QuickChatAccepts = false; // generating its own response right now
        var toolbar = h.OpenAi(4, 5);
        Press(h.F, toolbar.AiOtherButton);
        toolbar.AiInstruction.Text = "Explain";
        var explanation = string.Join("\n", Enumerable.Range(1, 12).Select(step => $"{step}. A step of the explanation."));
        h.Service.Replies(new NoteAiResponse(NoteAiResponseKind.Answer, explanation, [], IsLong: true));
        toolbar.SendInstruction();
        h.Finish();

        Assert.Equal(Flyout.AiResult, toolbar.OpenFlyout);
        Assert.Equal(explanation, h.ResultText);
        Assert.Equal(NoteAiStrings.EnglishStrings.QuickChatBusy, toolbar.AiResultNote.Text);
        // A long answer scrolls inside its surface; the surface stays inside the page.
        Assert.True(toolbar.FlyoutBounds.Bottom <= h.F.Scroll.ViewportHeight);
        Assert.True(toolbar.FlyoutBounds.Top >= 0);
    });

    [Fact]
    public void AShortAnswer_CanBeContinuedInQuickChat_OnRequest() => RunAi(h =>
    {
        var toolbar = h.OpenAi(4, 5);
        Press(h.F, toolbar.AiOtherButton);
        toolbar.AiInstruction.Text = "Synonym?";
        h.Service.Replies(NoteAiResponseKind.Answer, "fast");
        toolbar.SendInstruction();
        h.Finish();
        Assert.Empty(h.QuickChat);

        h.Wait(toolbar.OpenAiAnswerInQuickChatAsync());
        Assert.Equal(("Synonym?", "quick", "fast"), Assert.Single(h.QuickChat));
        Assert.Single(h.Service.Requests);
        Assert.Equal(Mode.Formatting, toolbar.Mode);
    });

    [Fact]
    public void WithoutQuickChat_ThereIsNoQuickChatAction_AndLongAnswersAreShownHere() => RunAi(h =>
    {
        var toolbar = h.OpenAi(4, 5);
        Press(h.F, toolbar.AiOtherButton);
        toolbar.AiInstruction.Text = "Explain";
        h.Service.Replies(new NoteAiResponse(NoteAiResponseKind.Answer, new string('a', 900), [], IsLong: true));
        toolbar.SendInstruction();
        h.Finish();

        Assert.Equal(Flyout.AiResult, toolbar.OpenFlyout);
        Assert.Equal(Visibility.Collapsed, toolbar.AiQuickChatButton.Visibility);
    }, quickChat: false);

    [Fact]
    public void AnAnswer_CanBeInsertedBelow_ButNeverOverTheText() => RunAi(h =>
    {
        var toolbar = h.OpenAi(4, 5);
        Press(h.F, toolbar.AiOtherButton);
        toolbar.AiInstruction.Text = "Summarize";
        h.Service.Replies(NoteAiResponseKind.Answer, "A fox jumps.");
        toolbar.SendInstruction();
        h.Finish();

        Press(h.F, toolbar.AiInsertButton);
        Assert.Equal("The quick brown fox jumps over the lazy dog\nA fox jumps.\nA second line with more words here", h.Editor.Text);
        Undo(h);
        Assert.Equal(Sample, h.Editor.Text);
    });

    // ------------------------------------------------------------------ failures

    [Theory]
    [InlineData(NoteAiFailureKind.NotConfigured)]
    [InlineData(NoteAiFailureKind.Unauthorized)]
    [InlineData(NoteAiFailureKind.RateLimited)]
    [InlineData(NoteAiFailureKind.Timeout)]
    [InlineData(NoteAiFailureKind.Offline)]
    [InlineData(NoteAiFailureKind.ProviderUnavailable)]
    [InlineData(NoteAiFailureKind.InvalidResponse)]
    [InlineData(NoteAiFailureKind.Incomplete)]
    public void AProviderFailure_IsAShortMessage_TheTextStays_AndRetryAsksAgain(NoteAiFailureKind kind) => RunAi(h =>
    {
        var toolbar = h.OpenAi(4, 5);
        h.Service.Fails(kind);
        Press(h.F, toolbar.AiRewriteButton);
        h.Finish();

        var notice = Assert.IsType<NoteAiOutcome.Notice>(toolbar.AiOutcome);
        Assert.True(notice.IsError);
        Assert.Equal(NoteAiStrings.EnglishStrings.Failure(kind), h.ResultText);
        Assert.DoesNotContain("quick", h.ResultText); // a message, never the user's text or a key
        Assert.Equal(Visibility.Collapsed, toolbar.AiReplaceButton.Visibility);
        Assert.Equal(Visibility.Visible, toolbar.AiRetryButton.Visibility);
        Assert.Equal(Sample, h.Editor.Text);
        Assert.Equal(Mode.AiActions, toolbar.Mode);
        Assert.True(h.Editor.IsKeyboardFocusWithin);

        h.Service.Replies(NoteAiResponseKind.Replacement, "swift");
        Press(h.F, toolbar.AiRetryButton);
        h.Finish();
        Assert.Equal(2, h.Service.Requests.Count);
        Assert.Equal("swift", h.ResultText);
    });

    [Fact]
    public void AProviderThatThrowsAnything_NeverCrashesNotes() => RunAi(h =>
    {
        var toolbar = h.OpenAi(4, 5);
        h.Service.Handler = (_, _) => throw new InvalidOperationException("boom");
        Press(h.F, toolbar.AiRewriteButton);
        h.Finish();

        Assert.True(Assert.IsType<NoteAiOutcome.Notice>(toolbar.AiOutcome).IsError);
        Assert.Equal(Sample, h.Editor.Text);
    });

    [Fact]
    public void AReplyOfTheWrongKind_IsRefused() => RunAi(h =>
    {
        // Rewrite must give text to put in place: an "answer" is not that.
        var toolbar = h.OpenAi(4, 5);
        h.Service.Replies(NoteAiResponseKind.Answer, "I think it is fine.");
        Press(h.F, toolbar.AiRewriteButton);
        h.Finish();

        Assert.True(Assert.IsType<NoteAiOutcome.Notice>(toolbar.AiOutcome).IsError);
        Assert.Equal(Visibility.Collapsed, toolbar.AiReplaceButton.Visibility);
    });

    // ------------------------------------------------------------------ processing, cancellation, duplicates

    [Fact]
    public void WhileARequestRuns_NotesStaysUsable_AndASecondRequestCannotStart() => RunAi(h =>
    {
        var toolbar = h.OpenAi(4, 5);
        var pending = h.Service.Holds();
        Press(h.F, toolbar.AiRewriteButton);

        Assert.True(toolbar.IsAiBusy);
        Assert.True(toolbar.AiProgress.IsIndeterminate);
        Assert.Equal("Working…", toolbar.AiBusyLabel.Text);
        Assert.Equal("Cancel", toolbar.AiBackButton.ToolTip);
        Assert.Equal(Visibility.Collapsed, toolbar.AiActions.Visibility); // nothing to press twice
        toolbar.RunAiAction(NoteAiAction.Correct);
        toolbar.RunAiAction(NoteAiAction.Rewrite);
        Assert.Single(h.Service.Requests);
        Assert.True(h.Editor.IsKeyboardFocusWithin); // the UI thread is free: the text has the keyboard
        Assert.Equal((4, 5), (h.Editor.SelectionStart, h.Editor.SelectionLength));

        pending.SetResult(new NoteAiResponse(NoteAiResponseKind.Replacement, "swift", []));
        h.Finish();
        Assert.False(toolbar.IsAiBusy);
        Assert.False(toolbar.AiProgress.IsIndeterminate);
        Assert.Equal("swift", h.ResultText);
    });

    [Fact]
    public void Back_CancelsTheRequest_AndALateReplyIsIgnored() => RunAi(h =>
    {
        var toolbar = h.OpenAi(4, 5);
        var pending = h.Service.Holds();
        Press(h.F, toolbar.AiRewriteButton);
        Assert.True(toolbar.IsAiBusy);

        Press(h.F, toolbar.AiBackButton);
        Assert.True(h.Service.Tokens[0].IsCancellationRequested);
        Assert.Equal(Mode.AiActions, toolbar.Mode);
        Assert.True(h.Editor.IsKeyboardFocusWithin);

        pending.TrySetResult(new NoteAiResponse(NoteAiResponseKind.Replacement, "late", []));
        h.Finish();
        Assert.Equal(Flyout.None, toolbar.OpenFlyout);
        Assert.Null(toolbar.AiOutcome);
        Assert.Equal(Sample, h.Editor.Text);
    });

    [Fact]
    public void ReplaceTwice_AppliesOnce() => RunAi(h =>
    {
        var toolbar = h.OpenAi(4, 5);
        h.Service.Replies(NoteAiResponseKind.Replacement, "swift");
        Press(h.F, toolbar.AiRewriteButton);
        h.Finish();

        Assert.True(toolbar.ApplyAiResult(replace: true));
        Assert.False(toolbar.ApplyAiResult(replace: true));
        Assert.False(toolbar.ApplyAiResult(replace: false));
        h.F.Drain();
        Assert.Equal(Sample.Replace("quick", "swift"), h.Editor.Text);
        Undo(h);
        Assert.Equal(Sample, h.Editor.Text);
        Assert.False(h.Editor.History.CanUndo);
    });

    // ------------------------------------------------------------------ stale selections

    [Fact]
    public void ANewSelection_EndsTheAiSession_AndCancelsItsRequest() => RunAi(h =>
    {
        var toolbar = h.OpenAi(4, 5);
        var pending = h.Service.Holds();
        Press(h.F, toolbar.AiRewriteButton);

        h.Editor.Select(16, 3); // "fox"
        h.F.Drain();
        Assert.True(h.Service.Tokens[0].IsCancellationRequested);
        Assert.Equal(Mode.Formatting, toolbar.Mode); // the toolbar is the new selection's
        Assert.True(toolbar.IsShown);

        pending.TrySetResult(new NoteAiResponse(NoteAiResponseKind.Replacement, "late", []));
        h.Finish();
        Assert.Null(toolbar.AiOutcome);
        Assert.Equal(Sample, h.Editor.Text);
    });

    [Fact]
    public void TextEditedWhileAResultIsShown_IsNeverOverwritten() => RunAi(h =>
    {
        var toolbar = h.OpenAi(4, 5);
        h.Service.Replies(NoteAiResponseKind.Replacement, "swift");
        Press(h.F, toolbar.AiRewriteButton);
        h.Finish();
        Assert.Equal(Flyout.AiResult, toolbar.OpenFlyout);

        // The text changes under the result (typing over the selection).
        h.F.Type(h.Editor, "Z");
        Assert.Equal(Sample.Replace("quick", "Z"), h.Editor.Text);
        Assert.False(toolbar.ApplyAiResult(replace: true));
        Assert.Null(toolbar.AiOutcome);
        Assert.Equal(Sample.Replace("quick", "Z"), h.Editor.Text);
    });

    [Fact]
    public void TextChangedFromOutside_WhileTheRequestRuns_DiscardsTheReply() => RunAi(h =>
    {
        var toolbar = h.OpenAi(4, 5);
        var pending = h.Service.Holds();
        Press(h.F, toolbar.AiRewriteButton);

        h.F.First.Text = "Entirely different text now"; // another part of the app wrote the block
        h.F.Drain();
        pending.TrySetResult(new NoteAiResponse(NoteAiResponseKind.Replacement, "swift", []));
        h.Finish();

        Assert.Equal("Entirely different text now", h.F.First.Text);
        Assert.Null(toolbar.AiOutcome);
        Assert.False(toolbar.ApplyAiResult(replace: true));
        Assert.Equal("Entirely different text now", h.F.First.Text);
    });

    [Fact]
    public void SwitchingNotes_WhileTheRequestRuns_ChangesNeitherNote() => RunAi(h =>
    {
        var toolbar = h.OpenAi(4, 5);
        var first = h.F.Vm.ActiveNote!;
        var pending = h.Service.Holds();
        Press(h.F, toolbar.AiRewriteButton);

        h.F.Vm.NewNoteCommand.Execute(null);
        h.F.Drain();
        Assert.NotSame(first, h.F.Vm.ActiveNote);
        pending.TrySetResult(new NoteAiResponse(NoteAiResponseKind.Replacement, "swift", []));
        h.Finish();

        Assert.Equal(Sample, first.Blocks.OfType<TextNoteBlock>().First().Text);
        Assert.All(h.F.Vm.ActiveNote!.Blocks.OfType<TextNoteBlock>(), block => Assert.DoesNotContain("swift", block.Text));
        Assert.False(toolbar.ApplyAiResult(replace: true));
        Assert.Null(toolbar.AiOutcome);
    });

    [Fact]
    public void ClosingTheApp_CancelsTheRequest() => RunAi(h =>
    {
        var toolbar = h.OpenAi(4, 5);
        h.Service.Holds();
        Press(h.F, toolbar.AiRewriteButton);

        h.F.Vm.PrepareForExitAsync().GetAwaiter().GetResult(); // the view model owns no assistant here
        h.Assistant.Shutdown();
        h.Finish();
        Assert.True(h.Service.Tokens[0].IsCancellationRequested);
        Assert.Equal(Sample, h.F.First.Text);
    });

    [Fact]
    public void ASecondResult_IsShownWhole_NotAtTheSizeOfTheOneBefore() => RunAi(h =>
    {
        // A one-line result first, then two formulas: the surface grows to its new content.
        var toolbar = h.OpenAi(4, 5);
        h.Service.Replies(NoteAiResponseKind.Replacement, "swift");
        Press(h.F, toolbar.AiCorrectButton);
        h.Finish();
        var small = toolbar.FlyoutBounds.Height;
        Press(h.F, toolbar.AiCloseButton);

        h.Service.Replies(NoteAiResponseKind.Formula, "", @"\frac{1}{n^{2}}", @"\left(\frac{1}{n}\right)^{2}");
        Press(h.F, toolbar.AiFormulaButton);
        h.Finish();
        Assert.True(toolbar.FlyoutBounds.Height > small + 40, $"{small} -> {toolbar.FlyoutBounds.Height}");
        Assert.Equal(toolbar.AiResultScroll.ExtentHeight, toolbar.AiResultScroll.ViewportHeight, 1); // nothing hidden behind a scroll bar
        foreach (var choice in (IEnumerable<NoteFormattingToolbarButton>)toolbar.AiFormulaChoices.ItemsSource)
        {
            var box = choice.TransformToVisual(toolbar.Flyout).TransformBounds(new Rect(choice.RenderSize));
            Assert.True(box.Top >= 0 && box.Bottom <= toolbar.Flyout.ActualHeight, $"{box} in {toolbar.Flyout.ActualHeight}");
        }

        // And back to a short one: the surface shrinks again.
        Press(h.F, toolbar.AiCloseButton);
        h.Service.Replies(NoteAiResponseKind.Replacement, "swift");
        Press(h.F, toolbar.AiCorrectButton);
        h.Finish();
        Assert.Equal(small, toolbar.FlyoutBounds.Height, 1);
    });

    // ------------------------------------------------------------------ limits

    [Fact]
    public void AnOverlongSelection_IsRefusedBeforeAnythingIsSent() => RunAi(h =>
    {
        var toolbar = h.OpenAi(0, h.Editor.Text.Length);
        Press(h.F, toolbar.AiRewriteButton);
        h.Finish();

        Assert.Empty(h.Service.Requests);
        Assert.Equal(NoteAiStrings.EnglishStrings.SelectionTooLong, h.ResultText);
        Assert.Equal(Visibility.Collapsed, toolbar.AiRetryButton.Visibility);
    }, text: string.Join(" ", Enumerable.Repeat("word", NoteAiAssistant.MaximumSelectionLength / 4)));
}
