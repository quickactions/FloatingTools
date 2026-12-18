using FloatingTools.App.Models;
using FloatingTools.App.Notes.Ai;
using FloatingTools.App.Notes.MathInput;
using FloatingTools.App.Services;

namespace FloatingTools.Tests.Notes.Ai;

/// <summary>
/// The assistant between the Notes AI controls and a provider: what it sends (the selection
/// only), and what it lets back into a note (text read as Notes text, LaTeX only when it
/// draws, failures as short messages).
/// </summary>
public sealed class NoteAiAssistantTests
{
    private static readonly IReadOnlyList<InlineMathSpan> Words = [new InlineTextSpan("some words")];

    // A stand-in renderer: everything draws except what says it does not.
    private static NoteAiAssistant Assistant(FakeNoteAiService service, ApplicationDisplayLanguage language = ApplicationDisplayLanguage.English,
        Func<string, string, string, Task<bool>>? quickChat = null) =>
        new(service, latex => !latex.Contains("BAD", StringComparison.Ordinal), quickChat, language, () => ShorthandMathInterpreter.Default);

    private static NoteAiOutcome Run(NoteAiAssistant assistant, NoteAiAction action, IReadOnlyList<InlineMathSpan>? selection = null,
        string? instruction = null, string? target = null) =>
        assistant.RunAsync(action, selection ?? Words, instruction, target).GetAwaiter().GetResult();

    // ------------------------------------------------------------------ what is sent

    [Fact]
    public void TheRequest_IsTheSelectionAsPortableText_AndNothingElse()
    {
        var service = new FakeNoteAiService().Replies(NoteAiResponseKind.Replacement, "x");
        IReadOnlyList<InlineMathSpan> selection =
            [new InlineTextSpan("ערך "), new InlineFormulaSpan("x^{2}", new InlineMathInput("x^{2}", "איקסבריבוע")), new InlineTextSpan(" כאן")];
        Run(Assistant(service), NoteAiAction.Rewrite, selection);

        var request = Assert.Single(service.Requests);
        Assert.Equal("ערך $x^{2}$ כאן", request.SelectedText);
        Assert.Equal(NoteAiAction.Rewrite, request.Action);
        Assert.Null(request.Instruction);
        Assert.Null(request.TargetLanguage);
        Assert.Equal("English", request.AnswerLanguage);
    }

    [Theory]
    [InlineData("שלום עולם", "en")]
    [InlineData("hello world", "he")]
    [InlineData("שלום עולם, זה API חדש", "en")]      // mostly Hebrew
    [InlineData("the word שלום means hello", "he")]  // mostly English
    [InlineData("המשוואה $E = mc^{2}$ ידועה", "en")]  // formula letters say nothing about the prose
    [InlineData("שלום hello", null)]                  // too mixed to say
    [InlineData("12 + 30 = 42", null)]                // no letters
    public void TranslationTarget_IsTheOtherLanguage_OrUnknown(string text, string? expected) =>
        Assert.Equal(expected, NoteAiAssistant.TranslationTarget(text));

    [Theory]
    [InlineData("he", "Hebrew")]
    [InlineData("en", "English")]
    [InlineData(null, "English")] // Hebrew text, nothing chosen: its other language
    public void Translate_NamesTheTargetLanguage(string? chosen, string expected)
    {
        var service = new FakeNoteAiService().Replies(NoteAiResponseKind.Replacement, "x");
        Run(Assistant(service), NoteAiAction.Translate, [new InlineTextSpan("שלום עולם")], target: chosen);
        Assert.Equal(expected, service.Requests[0].TargetLanguage);
    }

    [Theory]
    [InlineData("Привет всем", "English")] // my language goes to my second language
    [InlineData("hello everyone", "Russian")]
    [InlineData("שלום לכולם", "Russian")]  // anything else into my language
    public void Translate_UsesTheUsersLanguagePair(string text, string expected)
    {
        var service = new FakeNoteAiService().Replies(NoteAiResponseKind.Replacement, "x");
        var assistant = new NoteAiAssistant(service, languages: () => new FloatingTools.App.Services.Languages.LanguagePreferences("ru", "en"));

        Run(assistant, NoteAiAction.Translate, [new InlineTextSpan(text)]);

        Assert.Equal(expected, service.Requests[0].TargetLanguage);
    }

    [Fact]
    public void LanguageButtons_NameTheUsersLanguages()
    {
        var russianEnglish = new NoteAiAssistant(new FakeNoteAiService(),
            languages: () => new FloatingTools.App.Services.Languages.LanguagePreferences("ru", "en"));
        var hebrewInterface = Assistant(new FakeNoteAiService(), ApplicationDisplayLanguage.Hebrew);

        Assert.Equal("Русский", russianEnglish.DisplayName(russianEnglish.Languages.Primary));
        Assert.Equal(NoteAiStrings.EnglishStrings.English, russianEnglish.DisplayName(russianEnglish.Languages.Secondary));
        Assert.Equal(("he", "en"), (hebrewInterface.Languages.Primary, hebrewInterface.Languages.Secondary)); // default pair
        Assert.Equal("en", russianEnglish.TranslationTargetFor("Привет всем"));
    }

    [Fact]
    public void AnswersAreAskedForInTheInterfaceLanguage()
    {
        var service = new FakeNoteAiService().Replies(NoteAiResponseKind.Answer, "כן");
        Run(Assistant(service, ApplicationDisplayLanguage.Hebrew), NoteAiAction.Custom, instruction: "  נכון?  ");
        Assert.Equal("Hebrew", service.Requests[0].AnswerLanguage);
        Assert.Equal("נכון?", service.Requests[0].Instruction);
    }

    [Fact]
    public void LimitsAreCheckedBeforeAnythingIsSent()
    {
        var service = new FakeNoteAiService();
        var assistant = Assistant(service);
        var strings = NoteAiStrings.EnglishStrings;

        Assert.Equal(strings.SelectionTooLong, Notice(Run(assistant, NoteAiAction.Rewrite, [new InlineTextSpan(new string('a', NoteAiAssistant.MaximumSelectionLength + 1))])).Text);
        Assert.Equal(strings.NothingSelected, Notice(Run(assistant, NoteAiAction.Rewrite, [new InlineTextSpan("  \n ")])).Text);
        Assert.Equal(strings.NothingSelected, Notice(Run(assistant, NoteAiAction.Custom, instruction: " ")).Text);
        Assert.Equal(strings.InstructionTooLong, Notice(Run(assistant, NoteAiAction.Custom, instruction: new string('q', NoteAiAssistant.MaximumInstructionLength + 1))).Text);
        Assert.Empty(service.Requests);
        // Exactly at the limit is fine.
        service.Replies(NoteAiResponseKind.Replacement, "x");
        Run(assistant, NoteAiAction.Rewrite, [new InlineTextSpan(new string('a', NoteAiAssistant.MaximumSelectionLength))]);
        Assert.Single(service.Requests);
    }

    private static NoteAiOutcome.Notice Notice(NoteAiOutcome outcome) => Assert.IsType<NoteAiOutcome.Notice>(outcome);

    // ------------------------------------------------------------------ replacement text

    [Theory]
    [InlineData("  quick ", "swift", "  swift ")]            // the selection's own outer spaces
    [InlineData("quick", "  swift\n", "swift")]              // never the provider's
    [InlineData("a\r\nb", "c\nd", "c\r\nd")]                 // the selection's line-break style
    [InlineData("a\nb", "c\r\nd", "c\nd")]
    public void AReplacement_FitsWhereTheSelectionWas(string selected, string reply, string expected) =>
        Assert.Equal(expected, NoteAiAssistant.FitToSelection(reply, selected));

    [Fact]
    public void ReplacementText_IsReadAsNotesText_FormulasOnlyWhereTheyDraw()
    {
        var service = new FakeNoteAiService().Replies(NoteAiResponseKind.Replacement, "costs $5 and $y^{2}$ and $BAD{1}$ and $x^{2}$ end");
        IReadOnlyList<InlineMathSpan> selection = [new InlineTextSpan("was "), new InlineFormulaSpan("x^{2}", new InlineMathInput("x^{2}", "xבריבוע"))];
        var edit = Assert.IsType<NoteAiOutcome.Edit>(Run(Assistant(service), NoteAiAction.Rewrite, selection));

        Assert.Equal<InlineMathSpan>(
        [
            new InlineTextSpan("costs $5 and "),
            new InlineFormulaSpan("y^{2}"),                                            // new, and it draws
            new InlineTextSpan(" and $BAD{1}$ and "),                                  // does not draw: stays the text it was
            new InlineFormulaSpan("x^{2}", new InlineMathInput("x^{2}", "xבריבוע")),   // the selection's own formula, input kept
            new InlineTextSpan(" end"),
        ], edit.Spans);
    }

    [Fact]
    public void AnUnchangedOrEmptyReply_IsNotAnEdit()
    {
        var strings = NoteAiStrings.EnglishStrings;
        var same = new FakeNoteAiService().Replies(NoteAiResponseKind.Replacement, " some words\n");
        var notice = Notice(Run(Assistant(same), NoteAiAction.Correct));
        Assert.Equal(strings.NoChanges, notice.Text);
        Assert.False(notice.IsError);

        var empty = new FakeNoteAiService().Replies(NoteAiResponseKind.Replacement, "  ");
        notice = Notice(Run(Assistant(empty), NoteAiAction.Rewrite));
        Assert.Equal(strings.EmptyReply, notice.Text);
        Assert.True(notice.IsError);
    }

    [Theory]
    [InlineData(NoteAiAction.Rewrite, NoteAiResponseKind.Answer)]
    [InlineData(NoteAiAction.Correct, NoteAiResponseKind.Formula)]
    [InlineData(NoteAiAction.Translate, NoteAiResponseKind.Answer)]
    [InlineData(NoteAiAction.Formula, NoteAiResponseKind.Replacement)]
    [InlineData(NoteAiAction.Formula, NoteAiResponseKind.Answer)]
    public void AFixedAction_AcceptsOnlyItsOwnKindOfReply(NoteAiAction action, NoteAiResponseKind kind)
    {
        var service = new FakeNoteAiService().Replies(kind, "something", "x^{2}");
        var notice = Notice(Run(Assistant(service), action));
        Assert.True(notice.IsError);
        Assert.Equal(NoteAiFailureKind.InvalidResponse, notice.Failure);
    }

    [Theory]
    [InlineData(NoteAiResponseKind.Replacement, typeof(NoteAiOutcome.Edit))]
    [InlineData(NoteAiResponseKind.Formula, typeof(NoteAiOutcome.Formulas))]
    [InlineData(NoteAiResponseKind.Answer, typeof(NoteAiOutcome.Answer))]
    [InlineData(NoteAiResponseKind.Clarification, typeof(NoteAiOutcome.Notice))]
    public void ACustomInstruction_MayGiveAnyKind_AsTheProviderReadIt(NoteAiResponseKind kind, Type expected)
    {
        var service = new FakeNoteAiService().Replies(kind, "something else", "x^{2}");
        Assert.IsType(expected, Run(Assistant(service), NoteAiAction.Custom, instruction: "do it"));
    }

    // ------------------------------------------------------------------ formulas

    [Theory]
    [InlineData(@"\frac{1}{2}", @"\frac{1}{2}")]
    [InlineData(@"  $\frac{1}{2}$ ", @"\frac{1}{2}")]
    [InlineData(@"$$\frac{1}{2}$$", @"\frac{1}{2}")]
    [InlineData(@"\(\frac{1}{2}\)", @"\frac{1}{2}")]
    [InlineData(@"\[ x^{2} \]", "x^{2}")]
    [InlineData("x^{2} +\n y", "x^{2} +  y")]
    [InlineData("$", "$")] // not a wrapper: left for validation to refuse
    public void ProviderLatex_IsReducedToTheFormulaItself(string candidate, string expected) =>
        Assert.Equal(expected, NoteAiAssistant.CleanLatex(candidate));

    [Fact]
    public void OnlyLatexThatDrawsIsKept_WithoutRepeats_AtMostThree()
    {
        var assistant = Assistant(new FakeNoteAiService());
        var valid = assistant.ValidFormulas(["x^{2}", "$x^{2}$", "BAD", "", "  ", "y", "z", "w"]);
        Assert.Equal(["x^{2}", "y", "z"], valid.Select(formula => formula.Latex));
        Assert.All(valid, formula => Assert.Null(formula.Input)); // plain LaTeX formulas: edited as LaTeX
    }

    [Fact]
    public void AFormulaReply_WithNothingDrawable_IsAnError_NotAFormula()
    {
        var strings = NoteAiStrings.EnglishStrings;
        var broken = new FakeNoteAiService().Replies(NoteAiResponseKind.Formula, "", "BAD", "also BAD");
        Assert.Equal(strings.FormulaNotDrawable, Notice(Run(Assistant(broken), NoteAiAction.Formula)).Text);
        var none = new FakeNoteAiService().Replies(NoteAiResponseKind.Formula, "");
        Assert.Equal(strings.FormulaNotUnderstood, Notice(Run(Assistant(none), NoteAiAction.Formula)).Text);
        var unsure = new FakeNoteAiService().Replies(NoteAiResponseKind.Clarification, "");
        Assert.Equal(strings.FormulaNotUnderstood, Notice(Run(Assistant(unsure), NoteAiAction.Formula)).Text);
    }

    [Fact]
    public void RealNotesRendering_DecidesWhatDraws()
    {
        // The default validator is the Notes inline renderer itself (WpfMath): no second renderer.
        var assistant = new NoteAiAssistant(new FakeNoteAiService());
        WpfTestApplication.Run(() =>
        {
            var valid = assistant.ValidFormulas([@"E\left[X^{2}\right] - \left(E\left[X\right]\right)^{2}", @"\mathbb{R}^{n}", @"\frac{1}{", @"\sum_{k = 1}^{n} \frac{1}{k}"]);
            Assert.Equal([@"E\left[X^{2}\right] - \left(E\left[X\right]\right)^{2}", @"\sum_{k = 1}^{n} \frac{1}{k}"], valid.Select(formula => formula.Latex));
        });
    }

    [Theory]
    [InlineData(NoteAiFailureKind.NotConfigured, true)]
    [InlineData(NoteAiFailureKind.Offline, true)]
    [InlineData(NoteAiFailureKind.Timeout, true)]
    [InlineData(NoteAiFailureKind.ProviderUnavailable, true)]
    [InlineData(NoteAiFailureKind.Unauthorized, false)]   // a wrong key should be seen, not hidden
    [InlineData(NoteAiFailureKind.RateLimited, false)]
    [InlineData(NoteAiFailureKind.InvalidResponse, false)]
    public void WhenAiIsUnavailable_FormulaFallsBackToTheBuiltInShortcuts(NoteAiFailureKind failure, bool local)
    {
        var service = new FakeNoteAiService().Fails(failure);
        var outcome = Run(Assistant(service), NoteAiAction.Formula, [new InlineTextSpan("שונות איקס שווה תוחלת איקס בריבוע")]);
        if (!local)
        {
            Assert.Equal(failure, Notice(outcome).Failure);
            return;
        }

        var formulas = Assert.IsType<NoteAiOutcome.Formulas>(outcome);
        Assert.True(formulas.Local);
        var formula = Assert.Single(formulas.Alternatives);
        Assert.Equal(@"\mathrm{Var}\left(X\right) = E\left[X^{2}\right]", formula.Latex);
        Assert.Equal("שונותאיקסשווהתוחלתאיקסבריבוע", formula.Input?.Input);
    }

    [Fact]
    public void TheLocalFallback_IsOnlyForFormula_AndOnlyWhenItUnderstands()
    {
        var service = new FakeNoteAiService().Fails(NoteAiFailureKind.Offline);
        var assistant = Assistant(service);
        Assert.Equal(NoteAiFailureKind.Offline, Notice(Run(assistant, NoteAiAction.Formula, [new InlineTextSpan("סתם משפט רגיל")])).Failure);
        Assert.Equal(NoteAiFailureKind.Offline, Notice(Run(assistant, NoteAiAction.Rewrite, [new InlineTextSpan("איקס בריבוע")])).Failure);
    }

    // ------------------------------------------------------------------ answers

    [Theory]
    [InlineData("P(A∩B) = 0.2", false, false)]
    [InlineData("P(A∩B) = 0.2", true, false)]                    // the provider's word alone is not enough
    [InlineData("Yes. It follows from the definition of conditional probability, since both events are independent here.", false, false)]
    [InlineData("First we note the events are independent.\nThen P(A∩B) = P(A)·P(B).\nSo it is 0.5 × 0.4.\nWhich gives 0.2.", true, true)]
    [InlineData("First we note the events are independent.\nThen P(A∩B) = P(A)·P(B).\nSo it is 0.5 × 0.4.\nWhich gives 0.2.", false, false)]
    [InlineData("1. Expand the square.\n2. Take expectations.\n3. Collect the terms.", false, true)]   // steps
    [InlineData("- one\n- two\n- three", false, true)]
    [InlineData("A first paragraph.\n\nA second paragraph.\n\nA third paragraph.", false, true)]       // several paragraphs
    public void AnAnswerIsLong_ByItsShape_NotOnlyItsLength(string answer, bool providerSaysLong, bool expected) =>
        Assert.Equal(expected, NoteAiAssistant.IsLongAnswer(answer, providerSaysLong));

    [Fact]
    public void LengthAloneAlsoCounts()
    {
        Assert.True(NoteAiAssistant.IsLongAnswer(new string('a', 701), providerSaysLong: false));
        Assert.False(NoteAiAssistant.IsLongAnswer(new string('a', 300), providerSaysLong: false));
        Assert.True(NoteAiAssistant.IsLongAnswer(new string('a', 300), providerSaysLong: true));
        Assert.True(NoteAiAssistant.IsLongAnswer(string.Join("\n", Enumerable.Repeat("line", 9)), providerSaysLong: false));
    }

    [Fact]
    public void AnAnswer_IsNeverAnEdit()
    {
        var service = new FakeNoteAiService().Replies(NoteAiResponseKind.Answer, "  It means fast.  ");
        var answer = Assert.IsType<NoteAiOutcome.Answer>(Run(Assistant(service), NoteAiAction.Custom, instruction: "what does it mean?"));
        Assert.Equal("It means fast.", answer.Text);
        Assert.False(answer.IsLong);
    }

    // ------------------------------------------------------------------ Quick Chat

    [Fact]
    public async Task QuickChat_GetsTheQuestionTheSelectionAndTheAnswer_AndAFailureIsJustFalse()
    {
        (string, string, string)? handed = null;
        var assistant = Assistant(new FakeNoteAiService(), quickChat: (question, selection, answer) =>
        {
            handed = (question, selection, answer);
            return Task.FromResult(true);
        });
        Assert.True(assistant.CanOpenInQuickChat);
        Assert.True(await assistant.OpenInQuickChatAsync("why?", "x = 1", "because"));
        Assert.Equal(("why?", "x = 1", "because"), handed);
        Assert.Equal("why?\n\nx = 1", NoteAiAssistant.QuickChatQuestion(" why? ", " x = 1\n"));

        var busy = Assistant(new FakeNoteAiService(), quickChat: (_, _, _) => throw new InvalidOperationException("Quick Chat already has an active operation."));
        Assert.False(await busy.OpenInQuickChatAsync("q", "s", "a"));
        var none = Assistant(new FakeNoteAiService());
        Assert.False(none.CanOpenInQuickChat);
        Assert.False(await none.OpenInQuickChatAsync("q", "s", "a"));
    }

    // ------------------------------------------------------------------ failures and cancellation

    [Fact]
    public void EveryFailure_HasItsOwnShortMessage_InBothLanguages()
    {
        foreach (var strings in new[] { NoteAiStrings.EnglishStrings, NoteAiStrings.HebrewStrings })
        {
            var messages = Enum.GetValues<NoteAiFailureKind>().Select(strings.Failure).ToList();
            Assert.All(messages, message => Assert.InRange(message.Length, 10, 90));
            Assert.Equal(10, messages.Distinct().Count()); // Incomplete reads as an unusable reply
        }

        // Notes AI may be routed to any provider: the key messages name none, and point to Settings.
        Assert.Contains("API", NoteAiStrings.HebrewStrings.NotConfigured);
        Assert.Contains("בהגדרות", NoteAiStrings.HebrewStrings.NotConfigured);
        Assert.Contains("Settings", NoteAiStrings.EnglishStrings.NotConfigured);
        Assert.DoesNotContain("OpenAI", NoteAiStrings.EnglishStrings.NotConfigured);
        Assert.DoesNotContain("OpenAI", NoteAiStrings.HebrewStrings.Unauthorized);
        Assert.Equal(["נסח", "תקן", "תרגם", "נוסחה", "אחר"],
            new[] { NoteAiAction.Rewrite, NoteAiAction.Correct, NoteAiAction.Translate, NoteAiAction.Formula, NoteAiAction.Custom }.Select(NoteAiStrings.HebrewStrings.Label));
    }

    [Fact]
    public async Task Cancellation_IsNotAnError_AndShutdownCancelsWhatIsInFlight()
    {
        var service = new FakeNoteAiService();
        service.Holds();
        var assistant = Assistant(service);
        using var cancel = new CancellationTokenSource();
        var first = assistant.RunAsync(NoteAiAction.Rewrite, Words, cancellationToken: cancel.Token);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);

        service.Holds();
        var second = assistant.RunAsync(NoteAiAction.Rewrite, Words);
        assistant.Shutdown();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
        assistant.Shutdown(); // twice is fine
    }

    [Fact]
    public void AProviderBug_BecomesAMessage()
    {
        var service = new FakeNoteAiService { Handler = (_, _) => throw new NullReferenceException() };
        var notice = Notice(Run(Assistant(service), NoteAiAction.Rewrite));
        Assert.True(notice.IsError);
        Assert.Equal(NoteAiStrings.EnglishStrings.InvalidResponse, notice.Text);
    }
}
