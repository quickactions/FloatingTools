using System.Text;
using FloatingTools.App.Notes.MathInput;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Languages;

namespace FloatingTools.App.Notes.Ai;

/// <summary>What the Notes AI controls show after a request: always something safe to show or apply.</summary>
public abstract record NoteAiOutcome
{
    /// <summary>Content to take the selection's place (or go below it), ready for the editor.</summary>
    public sealed record Edit(IReadOnlyList<InlineMathSpan> Spans) : NoteAiOutcome;

    /// <summary>
    /// One formula, or several readings to choose from: each draws with the Notes renderer.
    /// <paramref name="Local"/>: made by the built-in shortcuts because AI was unavailable.
    /// </summary>
    public sealed record Formulas(IReadOnlyList<InlineFormulaSpan> Alternatives, bool Local = false) : NoteAiOutcome;

    /// <summary>An answer to read: never applied to the note by itself.</summary>
    public sealed record Answer(string Text, bool IsLong) : NoteAiOutcome;

    /// <summary>A clarification question, a "nothing to change" note, or a failure (<paramref name="IsError"/>).</summary>
    public sealed record Notice(string Text, bool IsError, NoteAiFailureKind? Failure = null) : NoteAiOutcome
    {
        /// <summary>Why the request failed (the provider's exception), so Notes can offer the setting that fixes it.</summary>
        public Exception? Cause { get; init; }
    }
}

/// <summary>
/// Notes AI behind its controls: turns a selection and an action into a provider request,
/// and a provider reply into an outcome the note can trust. Provider text is never inserted
/// as it comes: replacement text is read as plain Notes text (formulas only where they draw),
/// AI LaTeX is kept only when the Notes renderer draws it, failures become short messages.
/// It sends the selection only, never the note.
/// </summary>
public sealed class NoteAiAssistant
{
    public const int MaximumSelectionLength = 8000;
    public const int MaximumInstructionLength = 600;
    public const int MaximumFormulaAlternatives = 3;

    private readonly INoteAiService _service;
    private readonly Func<string, bool> _isRenderableLatex;
    private readonly Func<string, string, string, Task<bool>>? _openInQuickChat;
    private readonly Func<IMathInputInterpreter> _localInterpreter;
    private readonly Func<LanguagePreferences> _languages;
    private readonly CancellationTokenSource _lifetime = new();

    /// <param name="isRenderableLatex">The Notes formula renderer's verdict on a LaTeX string.</param>
    /// <param name="openInQuickChat">Hands (question, selected text, answer) to Quick Chat; false when it could not.</param>
    public NoteAiAssistant(
        INoteAiService service,
        Func<string, bool>? isRenderableLatex = null,
        Func<string, string, string, Task<bool>>? openInQuickChat = null,
        ApplicationDisplayLanguage language = ApplicationDisplayLanguage.English,
        Func<IMathInputInterpreter>? localInterpreter = null,
        Func<LanguagePreferences>? languages = null)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _isRenderableLatex = isRenderableLatex ?? (latex => InlineFormulaRendering.Render(latex, 14).IsRendered);
        _openInQuickChat = openInQuickChat;
        _localInterpreter = localInterpreter ?? (() => MathAliasFile.Interpreter);
        _languages = languages ?? (() => LanguagePreferences.Default);
        Language = language;
    }

    /// <summary>The display language of the AI controls (follows the app language).</summary>
    public ApplicationDisplayLanguage Language { get; set; }

    public NoteAiStrings Strings => NoteAiStrings.For(Language);

    public bool CanOpenInQuickChat => _openInQuickChat is not null;

    /// <summary>The way from a failure to the setting that fixes it (the app provides it; absent in tests).</summary>
    public INoteAiSettingsRoute? SettingsRoute { get; set; }

    /// <summary>The Settings button's description for a notice, or null when Settings can't fix it.</summary>
    public string? SettingsFor(NoteAiOutcome.Notice notice) =>
        notice is { IsError: true, Cause: { } cause } && SettingsRoute is { } route ? route.Describe(cause, Strings.IsRightToLeft) : null;

    /// <summary>The selection as a provider (and Quick Chat) reads it: prose, formulas as <c>$latex$</c>.</summary>
    public static string PortableText(IEnumerable<InlineMathSpan> spans)
    {
        var builder = new StringBuilder();
        foreach (var span in spans)
        {
            if (span is InlineFormulaSpan formula) builder.Append('$').Append(formula.Latex).Append('$');
            else builder.Append(((InlineTextSpan)span).Text);
        }

        return builder.ToString();
    }

    /// <summary>
    /// The language Translate turns <paramref name="text"/> into: Hebrew text goes to English and
    /// English text to Hebrew (the app's language pair). Null when the text is too mixed to say
    /// (the user then chooses), so nothing is ever "translated" into its own language by a guess.
    /// </summary>
    public static string? TranslationTarget(string text) => LanguagePreferences.Default.ResolvePairTarget(text);

    /// <summary>
    /// The language Translate turns <paramref name="text"/> into with the user's languages:
    /// text in my language goes to my second language, anything else into my language. Null
    /// when the text is too mixed to say (the user then picks one of the two buttons).
    /// </summary>
    public string? TranslationTargetFor(string text) => Languages.ResolvePairTarget(text);

    /// <summary>The user's two languages, as Translate offers them (my language first).</summary>
    public LanguagePreferences Languages => _languages();

    /// <summary>A language's name in the controls' language (Hebrew and English are named in Hebrew in the Hebrew interface).</summary>
    public string DisplayName(string code)
    {
        var strings = Strings;
        return code switch
        {
            "he" => strings.Hebrew,
            "en" => strings.English,
            _ => SupportedLanguages.NativeName(code)
        };
    }

    private static string LanguageName(string? code) => SupportedLanguages.EnglishName(code ?? "en");

    /// <summary>Runs one action on the selection. Never throws except for cancellation.</summary>
    /// <param name="targetLanguage">For Translate: "he" or "en".</param>
    public async Task<NoteAiOutcome> RunAsync(
        NoteAiAction action,
        IReadOnlyList<InlineMathSpan> selection,
        string? instruction = null,
        string? targetLanguage = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(selection);
        var strings = Strings;
        var text = PortableText(selection);
        if (string.IsNullOrWhiteSpace(text)) return new NoteAiOutcome.Notice(strings.NothingSelected, IsError: true);
        if (text.Length > MaximumSelectionLength) return new NoteAiOutcome.Notice(strings.SelectionTooLong, IsError: true);
        if (action == NoteAiAction.Custom)
        {
            if (string.IsNullOrWhiteSpace(instruction)) return new NoteAiOutcome.Notice(strings.NothingSelected, IsError: true);
            if (instruction.Length > MaximumInstructionLength) return new NoteAiOutcome.Notice(strings.InstructionTooLong, IsError: true);
        }

        var request = new NoteAiRequest(
            action,
            text,
            action == NoteAiAction.Custom ? instruction!.Trim() : null,
            action == NoteAiAction.Translate ? LanguageName(targetLanguage ?? TranslationTargetFor(text)) : null,
            strings.AnswerLanguage);

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        NoteAiResponse response;
        try
        {
            response = await _service.RunAsync(request, linked.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (NoteAiException exception)
        {
            // Without AI, the Formula action still offers what the built-in shortcuts understand.
            if (action == NoteAiAction.Formula && IsUnavailable(exception.Kind) && LocalFormula(text) is { } local)
                return new NoteAiOutcome.Formulas([local], Local: true);
            return new NoteAiOutcome.Notice(strings.Failure(exception), IsError: true, exception.Kind) { Cause = exception };
        }
        catch (Exception)
        {
            // A provider implementation's own fault must never reach the note or crash the app.
            return new NoteAiOutcome.Notice(strings.InvalidResponse, IsError: true, NoteAiFailureKind.InvalidResponse);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return Interpret(action, selection, text, response, strings);
    }

    private NoteAiOutcome Interpret(
        NoteAiAction action,
        IReadOnlyList<InlineMathSpan> selection,
        string selectedText,
        NoteAiResponse response,
        NoteAiStrings strings)
    {
        // A fixed action accepts only its own kind of reply: Rewrite never becomes an answer.
        var expected = action switch
        {
            NoteAiAction.Formula => NoteAiResponseKind.Formula,
            NoteAiAction.Custom => response.Kind,
            _ => NoteAiResponseKind.Replacement,
        };
        if (response.Kind == NoteAiResponseKind.Clarification)
        {
            return string.IsNullOrWhiteSpace(response.Text)
                ? new NoteAiOutcome.Notice(action == NoteAiAction.Formula ? strings.FormulaNotUnderstood : strings.EmptyReply, IsError: true)
                : new NoteAiOutcome.Notice(response.Text.Trim(), IsError: false);
        }

        if (response.Kind != expected)
            return new NoteAiOutcome.Notice(strings.InvalidResponse, IsError: true, NoteAiFailureKind.InvalidResponse);

        switch (response.Kind)
        {
            case NoteAiResponseKind.Formula:
            {
                var formulas = ValidFormulas(response.Formulas);
                if (formulas.Count > 0) return new NoteAiOutcome.Formulas(formulas);
                return new NoteAiOutcome.Notice(
                    response.Formulas.Count == 0 ? strings.FormulaNotUnderstood : strings.FormulaNotDrawable, IsError: true);
            }

            case NoteAiResponseKind.Answer:
            {
                var answer = response.Text.Trim();
                return answer.Length == 0
                    ? new NoteAiOutcome.Notice(strings.EmptyReply, IsError: true)
                    : new NoteAiOutcome.Answer(answer, IsLongAnswer(answer, response.IsLong));
            }

            default:
            {
                var replacement = FitToSelection(response.Text, selectedText);
                if (replacement.Trim().Length == 0) return new NoteAiOutcome.Notice(strings.EmptyReply, IsError: true);
                if (string.Equals(replacement, selectedText, StringComparison.Ordinal))
                    return new NoteAiOutcome.Notice(strings.NoChanges, IsError: false);
                return new NoteAiOutcome.Edit(ReadReplacement(replacement, selection));
            }
        }
    }

    private static bool IsUnavailable(NoteAiFailureKind kind) => kind is NoteAiFailureKind.NotConfigured
        or NoteAiFailureKind.Offline or NoteAiFailureKind.Timeout or NoteAiFailureKind.ProviderUnavailable
        or NoteAiFailureKind.Blocked or NoteAiFailureKind.ModelUnavailable or NoteAiFailureKind.Rejected;

    // ------------------------------------------------------------------ replacement text

    /// <summary>
    /// The reply as it should sit where the selection was: the selection's own outer whitespace
    /// and line-break style, whatever the provider did with them.
    /// </summary>
    internal static string FitToSelection(string reply, string selectedText)
    {
        var body = reply.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Trim();
        if (selectedText.Contains("\r\n", StringComparison.Ordinal)) body = body.Replace("\n", "\r\n", StringComparison.Ordinal);
        var leading = selectedText[..(selectedText.Length - selectedText.TrimStart().Length)];
        var trailing = selectedText.TrimEnd().Length == selectedText.Length ? string.Empty : selectedText[selectedText.TrimEnd().Length..];
        return leading + body + trailing;
    }

    /// <summary>
    /// Replacement text as Notes content, read as pasted plain text is: <c>$...$</c> becomes a
    /// formula only when it draws (a formula of the selection keeps its original input);
    /// anything else stays literal text.
    /// </summary>
    internal IReadOnlyList<InlineMathSpan> ReadReplacement(string text, IReadOnlyList<InlineMathSpan> selection)
    {
        var originals = selection.OfType<InlineFormulaSpan>().ToList();
        var spans = new List<InlineMathSpan>();
        foreach (var span in InlineMathText.Parse(text))
        {
            if (span is InlineFormulaSpan formula)
            {
                var original = originals.FirstOrDefault(candidate => candidate.Latex == formula.Latex);
                if (original is not null) originals.Remove(original);
                if (original is not null || _isRenderableLatex(formula.Latex))
                {
                    spans.Add(original ?? new InlineFormulaSpan(formula.Latex));
                    continue;
                }

                AddText(spans, "$" + formula.Latex + "$");
                continue;
            }

            AddText(spans, ((InlineTextSpan)span).Text);
        }

        return spans;

        static void AddText(List<InlineMathSpan> spans, string text)
        {
            if (text.Length == 0) return;
            if (spans.Count > 0 && spans[^1] is InlineTextSpan previous) spans[^1] = new InlineTextSpan(previous.Text + text);
            else spans.Add(new InlineTextSpan(text));
        }
    }

    // ------------------------------------------------------------------ formulas

    /// <summary>The AI's LaTeX readings that Notes can draw and store, without repeats.</summary>
    internal IReadOnlyList<InlineFormulaSpan> ValidFormulas(IReadOnlyList<string> candidates)
    {
        var valid = new List<InlineFormulaSpan>();
        foreach (var candidate in candidates)
        {
            if (valid.Count == MaximumFormulaAlternatives) break;
            var latex = CleanLatex(candidate);
            if (latex.Length == 0 || valid.Any(existing => existing.Latex == latex)) continue;
            if (!IsStorableInline(latex) || !_isRenderableLatex(latex)) continue;
            valid.Add(new InlineFormulaSpan(latex));
        }

        return valid;
    }

    /// <summary>LaTeX as a provider may wrap it, reduced to the formula itself on one line.</summary>
    internal static string CleanLatex(string candidate)
    {
        var latex = candidate.Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal).Trim();
        foreach (var (open, close) in new[] { ("$$", "$$"), ("\\[", "\\]"), ("\\(", "\\)"), ("$", "$") })
        {
            if (latex.Length >= open.Length + close.Length && latex.StartsWith(open, StringComparison.Ordinal)
                && latex.EndsWith(close, StringComparison.Ordinal))
            {
                latex = latex[open.Length..^close.Length].Trim();
                break;
            }
        }

        return latex;
    }

    // A formula the saved text can hold: written out and read back, it is the same one formula.
    private static bool IsStorableInline(string latex)
    {
        var saved = InlineMathText.Serialize([new InlineFormulaSpan(latex)]);
        return InlineMathText.Parse(saved.Text, saved.Inputs, saved.Escapes) is [InlineFormulaSpan { } read] && read.Latex == latex;
    }

    private InlineFormulaSpan? LocalFormula(string selectedText)
    {
        var compact = string.Concat(selectedText.Where(character => !char.IsWhiteSpace(character)));
        try
        {
            return _localInterpreter().Interpret(compact) is { } interpretation && _isRenderableLatex(interpretation.Latex)
                ? InlineFormulaSpan.From(interpretation)
                : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    // ------------------------------------------------------------------ answers

    /// <summary>
    /// A long answer is read in Quick Chat, a short one beside the text. Length alone does not
    /// decide: an answer in steps or several paragraphs is long even when brief, and the
    /// provider's own view counts only together with some real size.
    /// </summary>
    internal static bool IsLongAnswer(string answer, bool providerSaysLong)
    {
        var lines = answer.Split('\n').Select(line => line.Trim()).ToList();
        var filled = lines.Count(line => line.Length > 0);
        var paragraphs = 1;
        for (var index = 1; index < lines.Count - 1; index++)
            if (lines[index].Length == 0 && lines[index - 1].Length > 0) paragraphs++;
        var steps = lines.Count(line => line.Length > 2
            && (line[0] is '-' or '•' or '*' || char.IsDigit(line[0]) && line.TrimStart('0', '1', '2', '3', '4', '5', '6', '7', '8', '9') is ['.' or ')', ..]));
        if (answer.Length > 700 || filled > 8 || paragraphs >= 3 || steps >= 3) return true;
        return providerSaysLong && (answer.Length > 220 || filled > 3);
    }

    /// <summary>The question as it reads in Quick Chat: what was asked, then the text it was asked about.</summary>
    public static string QuickChatQuestion(string question, string selectedText) =>
        question.Trim() + "\n\n" + selectedText.Trim();

    /// <summary>Continues in Quick Chat with the answer already made (no second request).</summary>
    public async Task<bool> OpenInQuickChatAsync(string question, string selectedText, string answer)
    {
        if (_openInQuickChat is null) return false;
        try
        {
            return await _openInQuickChat(question, selectedText, answer).ConfigureAwait(true);
        }
        catch (Exception)
        {
            return false; // Quick Chat busy or unavailable: the answer stays where it is shown
        }
    }

    /// <summary>The app is closing: every request in flight is cancelled.</summary>
    public void Shutdown()
    {
        try
        {
            _lifetime.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }
}
