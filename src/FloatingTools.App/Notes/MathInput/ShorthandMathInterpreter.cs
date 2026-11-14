using System.Text;

namespace FloatingTools.App.Notes.MathInput;

/// <summary>A typed word's math part: prose prefix and suffix stay text around it.</summary>
public sealed record MathWordInterpretation(int Start, int Length, MathInterpretation Interpretation);

/// <summary>
/// Hebrew and English shorthand → canonical LaTeX, through <see cref="MathVocabulary"/>.
/// Synchronous, offline and deterministic; an input is understood only when the whole
/// of it parses, so ordinary words, codes and identifiers are rejected.
/// </summary>
public sealed class ShorthandMathInterpreter(MathVocabulary? vocabulary = null) : IMathInputInterpreter
{
    /// <summary>Long formulas typed as one word (Σ with bounds, P(…)=…) fit comfortably.</summary>
    public const int MaximumLength = 400;

    /// <summary>A word read with a typo is High only when it is this long: short ones may be prose.</summary>
    public const int TypoMinimumLength = 8;

    // One-letter Hebrew prefixes ("and", "the", "in", "to", "from", "that", "as").
    private const string HebrewPrefixLetters = "ובהכלמש";
    private const string TrailingPunctuation = ".,;:!?";

    private readonly MathVocabulary _vocabulary = vocabulary ?? MathVocabulary.Default;

    public static ShorthandMathInterpreter Default { get; } = new();

    public MathInterpretation? Interpret(string input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var normalized = Normalize(input);
        if (normalized.Length is 0 or > MaximumLength) return null;
        // Exact words first; only when Hebrew is left over, words with one typo.
        if ((Parse(normalized, fuzzy: false) ?? Parse(normalized, fuzzy: true)) is not { } parsed) return null;
        var (node, parser, typos) = parsed;
        var confidence = node is ConstantNode
            ? MathConfidence.Medium // alpha, pi, ∅ alone: plausible prose
            : parser.UsedMedium ? MathConfidence.Medium
            : parser.UsedStructure ? MathConfidence.High
            : MathConfidence.Low;
        if (typos && confidence == MathConfidence.High && normalized.Length < TypoMinimumLength) confidence = MathConfidence.Medium;
        return new MathInterpretation(MathLatexPrinter.Print(node), input, MathInputKind.Shorthand, confidence);
    }

    private (MathNode Node, ShorthandParser Parser, bool Typos)? Parse(string normalized, bool fuzzy)
    {
        if (ShorthandLexer.Tokenize(normalized, _vocabulary, fuzzy, out var typos) is not { Count: > 0 } tokens) return null;
        if (fuzzy && !typos) return null; // nothing new to read
        // Glue never starts a formula ("לשורש9": the "ל" stays prose) and never ends one.
        if (tokens[0].Concept?.Role is MathConceptRole.Connector or MathConceptRole.Keyword || tokens[^1].IsConnector) return null;
        var parser = new ShorthandParser(tokens);
        return parser.ParseAll() is { } node ? (node, parser, typos) : null;
    }

    /// <summary>
    /// The math inside a typed word: trailing punctuation, an unmatched closing parenthesis
    /// and a Hebrew prefix ("ל-", or a bare "ו"/"ב"… when only that makes it math) stay prose.
    /// Positions refer to the original word, whose text is never rewritten.
    /// </summary>
    public MathWordInterpretation? InterpretWord(string word)
    {
        ArgumentNullException.ThrowIfNull(word);
        var hyphenated = HyphenatedPrefixLength(word);
        var peeled = Peel(word, hyphenated);
        foreach (var (start, end) in new[] { (hyphenated, word.Length), peeled }.Distinct())
        {
            if (end <= start) continue;
            if (Interpret(word[start..end]) is { } whole) return new MathWordInterpretation(start, end - start, whole);
            // A bare prefix letter ("ושורש9") only when the rest is unmistakably math.
            var position = start;
            for (var letters = 0; letters < 3 && position < end && HebrewPrefixLetters.Contains(word[position]); letters++)
            {
                position++;
                while (position < end && IsIgnorableMark(word[position])) position++;
                if (position < end && Interpret(word[position..end]) is { Confidence: MathConfidence.High } stripped)
                    return new MathWordInterpretation(position, end - position, stripped);
            }
        }

        return null;
    }

    // Trailing punctuation and parentheses that do not belong to the math stay prose.
    private static (int Start, int End) Peel(string word, int start)
    {
        var end = word.Length;
        while (true)
        {
            var before = (start, end);
            while (end > start && TrailingPunctuation.Contains(word[end - 1])) end--;
            if (end > start && word[end - 1] == ')' && Count(word, start, end, ')') > Count(word, start, end, '(')) end--;
            if (end > start && word[start] == '(' && Count(word, start, end, '(') > Count(word, start, end, ')')) start++;
            if ((start, end) == before) return (start, end);
        }
    }

    private static int Count(string text, int start, int end, char character)
    {
        var count = 0;
        for (var index = start; index < end; index++) if (text[index] == character) count++;
        return count;
    }

    private static int HyphenatedPrefixLength(string word)
    {
        var index = 0;
        var letters = 0;
        while (index < word.Length && letters < 4)
        {
            if (IsIgnorableMark(word[index])) { index++; continue; }
            if (!MathVocabulary.IsHebrewLetter(word[index])) break;
            letters++;
            index++;
        }

        return letters is > 0 and <= 3 && index < word.Length - 1 && word[index] is '-' or '־' ? index + 1 : 0;
    }

    /// <summary>
    /// Interpretation-only normalization: NFC, niqqud and cantillation removed, LRM/RLM/ALM
    /// removed, maqaf and the minus sign read as '-', a Hebrew letter typed three or more
    /// times in a row read twice (שוווה). The original input is kept as typed.
    /// </summary>
    public static string Normalize(string input)
    {
        var builder = new StringBuilder(input.Length);
        foreach (var character in input.Normalize(NormalizationForm.FormC))
        {
            if (IsIgnorableMark(character)) continue;
            if (MathVocabulary.IsHebrewLetter(character) && builder.Length >= 2
                && builder[^1] == character && builder[^2] == character) continue;
            builder.Append(character is '־' or '−' ? '-' : character);
        }

        return builder.ToString();
    }

    private static bool IsIgnorableMark(char character) =>
        character is >= '֑' and <= 'ׇ' and not '־' or '‎' or '‏' or '؜';
}

/// <summary>The result of committing a formula's source-mode draft.</summary>
public abstract record InlineFormulaCommit
{
    /// <summary>Render the new formula.</summary>
    public sealed record Updated(InlineFormulaSpan Formula) : InlineFormulaCommit;

    /// <summary>The draft is the current source: render as before.</summary>
    public sealed record Unchanged : InlineFormulaCommit;

    /// <summary>An empty draft removes the formula.</summary>
    public sealed record Removed : InlineFormulaCommit;

    /// <summary>Not understood: stay in source mode with the draft exactly as typed.</summary>
    public sealed record Invalid(string Draft) : InlineFormulaCommit;
}

/// <summary>
/// Source/Rendered toggling for an inline formula (the future double-click, Enter and
/// click-away commit). The draft is read in the formula's own language: shorthand stays
/// shorthand, LaTeX stays LaTeX; nothing is guessed.
/// </summary>
public static class InlineFormulaSourceEdit
{
    public static InlineFormulaCommit Commit(
        InlineFormulaSpan current,
        string draft,
        IMathInputInterpreter interpreter,
        Func<string, bool> isRenderableLatex)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(draft);
        var source = draft.Trim();
        if (source.Length == 0) return new InlineFormulaCommit.Removed();
        if (source == current.EditableSource) return new InlineFormulaCommit.Unchanged();
        if (current.Kind == MathInputKind.Latex)
        {
            return isRenderableLatex(source)
                ? new InlineFormulaCommit.Updated(new InlineFormulaSpan(source))
                : new InlineFormulaCommit.Invalid(draft);
        }

        // An explicit edit accepts any confidence; only "not understood" stays in source mode.
        return interpreter.Interpret(source) is { } interpretation
            ? new InlineFormulaCommit.Updated(InlineFormulaSpan.From(interpretation))
            : new InlineFormulaCommit.Invalid(draft);
    }
}
