using System.Text;
using FloatingTools.App.Models;

namespace FloatingTools.App.Notes.MathInput;

/// <summary>A piece of a text block: prose, or one inline formula.</summary>
public abstract record InlineMathSpan;

public sealed record InlineTextSpan(string Text) : InlineMathSpan;

/// <summary>
/// An inline formula: canonical LaTeX, plus the user's original input when that was not
/// the LaTeX itself. The same logical formula whether shown rendered or as its source.
/// </summary>
public sealed record InlineFormulaSpan(string Latex, InlineMathInput? Input = null) : InlineMathSpan
{
    /// <summary>What a source-mode editor shows: the friendly input, or the LaTeX typed.</summary>
    public string EditableSource => Input?.Input ?? Latex;

    public MathInputKind Kind => Input is null ? MathInputKind.Latex : MathInputKind.Shorthand;

    public static InlineFormulaSpan From(MathInterpretation interpretation) => interpretation.Kind == MathInputKind.Latex
        || interpretation.OriginalInput == interpretation.Latex
            ? new InlineFormulaSpan(interpretation.Latex)
            : new InlineFormulaSpan(interpretation.Latex, new InlineMathInput(interpretation.Latex, interpretation.OriginalInput));
}

/// <summary>
/// A text block's saved form: <see cref="TextNoteBlock.Text"/>, its inputs, and whether the
/// text uses escape semantics (<see cref="TextNoteBlock.MathEscapes"/>).
/// </summary>
public sealed record InlineMathContent(string Text, IReadOnlyList<InlineMathInput> Inputs, bool Escapes = false)
{
    public bool Equals(InlineMathContent? other) =>
        other is not null && Text == other.Text && Escapes == other.Escapes && Inputs.SequenceEqual(other.Inputs);

    public override int GetHashCode() => HashCode.Combine(Text, Inputs.Count, Escapes);
}

/// <summary>
/// The inline-math syntax inside <see cref="TextNoteBlock.Text"/>, independent of any editor.
///
/// Formulas are <c>$latex$</c> (Pandoc rules: no space just inside the delimiters, the
/// closing <c>$</c> not followed by a digit) or <c>\(latex\)</c>, never across a line.
/// Anything malformed stays prose; no text is ever dropped.
///
/// Two readings, so old plain text never changes meaning:
/// <list type="bullet">
/// <item><b>Literal</b> (the default, and all text written before inline math): no escapes
/// exist. Every character is itself; a delimiter (<c>$</c> or <c>\(</c>) directly after a
/// backslash, or a <c>$</c> directly after another <c>$</c>, never opens a formula, and <c>\(</c>
/// opens one only if a <c>\)</c> closes it on the same line. <c>\$</c>, <c>\\$</c>, <c>\\(</c>,
/// <c>C:\path</c> and regexes read exactly as typed.</item>
/// <item><b>Escaped</b> (<see cref="TextNoteBlock.MathEscapes"/>, written only when the literal
/// form cannot represent the content: prose that itself looks like <c>$x$</c>, or prose ending in
/// a backslash right before a formula): in a backslash
/// run directly before <c>$</c> or <c>(</c>, each pair is one literal backslash and an odd
/// leftover escapes the <c>$</c> or begins a <c>\(</c> formula.</item>
/// </list>
/// <see cref="Serialize"/> prefers the literal form and verifies it by parsing it back.
/// </summary>
public static class InlineMathText
{
    /// <summary>Spans in order; shorthand inputs are attached by LaTeX, in order.</summary>
    public static IReadOnlyList<InlineMathSpan> Parse(string text, IReadOnlyList<InlineMathInput>? inputs = null, bool escapes = false)
    {
        ArgumentNullException.ThrowIfNull(text);
        var spans = new List<InlineMathSpan>();
        var prose = new StringBuilder();
        var matcher = new InputMatcher(inputs);

        void Flush()
        {
            if (prose.Length == 0) return;
            spans.Add(new InlineTextSpan(prose.ToString()));
            prose.Clear();
        }

        void AddFormula(string latex)
        {
            Flush();
            var input = matcher.Next(latex);
            spans.Add(new InlineFormulaSpan(latex, input is { Kind: InlineMathInput.LatexKind } ? null : input));
        }

        for (var index = 0; index < text.Length;)
        {
            var character = text[index];
            if (!escapes)
            {
                if (character == '\\' && index + 1 < text.Length && text[index + 1] == '('
                    && (index == 0 || text[index - 1] != '\\')
                    && TryReadParenthesisFormula(text, index, out var literalEnd, out var literalLatex))
                {
                    AddFormula(literalLatex);
                    index = literalEnd;
                    continue;
                }

                if (character == '$' && (index == 0 || text[index - 1] is not ('\\' or '$'))
                    && TryReadDollarFormula(text, index, out var literalDollarEnd, out var literalDollarLatex))
                {
                    AddFormula(literalDollarLatex);
                    index = literalDollarEnd;
                    continue;
                }

                prose.Append(character);
                index++;
                continue;
            }

            if (character == '\\')
            {
                var run = BackslashRun(text, index);
                var next = index + run < text.Length ? text[index + run] : '\0';
                if (next == '$')
                {
                    prose.Append('\\', run / 2);
                    if (run % 2 == 1)
                    {
                        prose.Append('$'); // escaped dollar
                        index += run + 1;
                    }
                    else
                    {
                        index += run; // the '$' may open a formula
                    }

                    continue;
                }

                if (next == '(')
                {
                    if (run % 2 == 1 && TryReadParenthesisFormula(text, index + run - 1, out var parenthesisEnd, out var latex))
                    {
                        prose.Append('\\', run / 2);
                        AddFormula(latex);
                        index = parenthesisEnd;
                        continue;
                    }

                    // Even runs are escaped backslashes; an odd run that opens nothing is
                    // kept exactly as written.
                    prose.Append('\\', run % 2 == 0 ? run / 2 : run).Append('(');
                    index += run + 1;
                    continue;
                }

                prose.Append('\\', run);
                index += run;
                continue;
            }

            if (character == '$' && TryReadDollarFormula(text, index, out var dollarEnd, out var dollarLatex))
            {
                AddFormula(dollarLatex);
                index = dollarEnd;
                continue;
            }

            prose.Append(character);
            index++;
        }

        Flush();
        return spans;
    }

    /// <summary>
    /// The saved text for <paramref name="spans"/>: parsing it gives the same spans back.
    /// Delimiters are chosen per formula (<c>\(…\)</c> after another formula, before a
    /// digit, or when the LaTeX cannot sit between dollars).
    /// </summary>
    public static InlineMathContent Serialize(IEnumerable<InlineMathSpan> spans, bool forceEscapes = false)
    {
        ArgumentNullException.ThrowIfNull(spans);
        var list = Coalesce(spans);
        var inputs = new List<InlineMathInput>();
        for (var index = 0; index < list.Count; index++)
        {
            if (list[index] is not InlineFormulaSpan formula) continue;
            if (formula.Input is { } input) inputs.Add(input with { Latex = formula.Latex });
            // Matching is by LaTeX in order: a LaTeX-typed formula before an identical
            // one with an input holds its place, so it cannot take that input.
            else if (list.Skip(index + 1).OfType<InlineFormulaSpan>().Any(later => later.Latex == formula.Latex && later.Input is not null))
                inputs.Add(new InlineMathInput(formula.Latex, formula.Latex, InlineMathInput.LatexKind));
        }

        if (!forceEscapes)
        {
            // Plain text first: prose is written exactly as it is. Delimiters are chosen per
            // formula, then all as \(…\) if that is what it takes; each candidate is verified
            // by parsing it back.
            foreach (var allParentheses in new[] { false, true })
            {
                if (allParentheses && !list.OfType<InlineFormulaSpan>().All(formula => IsParenthesisSafe(formula.Latex))) break;
                var literal = new StringBuilder();
                for (var index = 0; index < list.Count; index++)
                {
                    literal.Append(list[index] switch
                    {
                        InlineTextSpan text => text.Text,
                        InlineFormulaSpan formula => FormulaText(formula.Latex, allParentheses || UsesParentheses(list, index)),
                        _ => string.Empty
                    });
                }

                if (Parse(literal.ToString(), inputs).SequenceEqual(list))
                    return new InlineMathContent(literal.ToString(), inputs);
            }
        }

        var output = new StringBuilder();
        for (var index = 0; index < list.Count; index++)
        {
            var next = index + 1 < list.Count ? list[index + 1] : null;
            switch (list[index])
            {
                case InlineTextSpan text:
                    WriteProse(output, text.Text, next as InlineFormulaSpan, FormulaOpener(next, index + 1, list));
                    break;
                case InlineFormulaSpan formula:
                    output.Append(FormulaText(formula.Latex, UsesParentheses(list, index)));
                    break;
            }
        }

        return new InlineMathContent(output.ToString(), inputs, Escapes: true);
    }

    /// <summary>
    /// The delimited text of the formula at <paramref name="index"/> (used by exports, whose
    /// prose has its own escaping): the same delimiter choice as <see cref="Serialize"/>.
    /// </summary>
    public static string WriteFormula(IReadOnlyList<InlineMathSpan> spans, int index)
    {
        var list = spans.ToList();
        return FormulaText(((InlineFormulaSpan)list[index]).Latex, UsesParentheses(list, index));
    }

    /// <summary>True when the text contains at least one inline formula.</summary>
    public static bool ContainsFormula(string text, bool escapes = false) => Parse(text, null, escapes).Any(span => span is InlineFormulaSpan);

    /// <summary>
    /// The inputs that belong to each part of a block split at a text offset: the first
    /// part takes the inputs its formulas match, the second the remaining ones it matches.
    /// </summary>
    public static (List<InlineMathInput>? Before, List<InlineMathInput>? After) SplitInputs(
        string before,
        string after,
        IReadOnlyList<InlineMathInput>? inputs,
        bool escapes = false)
    {
        if (inputs is not { Count: > 0 }) return (null, null);
        var first = new InputMatcher(inputs);
        var beforeInputs = MatchedInputs(before, first, escapes);
        var rest = inputs.Skip(first.Consumed).ToList();
        var afterInputs = MatchedInputs(after, new InputMatcher(rest), escapes);
        return (beforeInputs.Count > 0 ? beforeInputs : null, afterInputs.Count > 0 ? afterInputs : null);
    }

    /// <summary>
    /// Appends <paramref name="second"/> to <paramref name="first"/> (adjacent text blocks merging).
    /// Plain text is simply concatenated; only when exactly one side uses escapes is the other
    /// rewritten with escapes first, so neither side changes meaning.
    /// </summary>
    public static void Join(TextNoteBlock first, TextNoteBlock second)
    {
        var firstText = first.Text;
        var secondText = second.Text;
        if (first.MathEscapes != second.MathEscapes)
        {
            if (first.MathEscapes) secondText = Serialize(Parse(secondText, second.MathInputs), forceEscapes: true).Text;
            else firstText = Serialize(Parse(firstText, first.MathInputs), forceEscapes: true).Text;
            first.MathEscapes = true;
        }

        first.MathInputs = JoinInputs(first.MathInputs, second.MathInputs);
        first.Text = firstText + secondText;
    }

    /// <summary>Joined blocks keep both lists in order.</summary>
    public static List<InlineMathInput>? JoinInputs(IReadOnlyList<InlineMathInput>? first, IReadOnlyList<InlineMathInput>? second)
    {
        var joined = (first ?? []).Concat(second ?? []).ToList();
        return joined.Count > 0 ? joined : null;
    }

    private static List<InlineMathInput> MatchedInputs(string text, InputMatcher matcher, bool escapes)
    {
        var matched = new List<InlineMathInput>();
        foreach (var span in Parse(text, null, escapes))
        {
            if (span is InlineFormulaSpan formula && matcher.Next(formula.Latex) is { } input) matched.Add(input);
        }

        return matched;
    }

    // ------------------------------------------------------------------ reading

    private static int BackslashRun(string text, int index)
    {
        var end = index;
        while (end < text.Length && text[end] == '\\') end++;
        return end - index;
    }

    private static int BackslashesBefore(string text, int index)
    {
        var count = 0;
        for (var position = index - 1; position >= 0 && text[position] == '\\'; position--) count++;
        return count;
    }

    private static bool TryReadDollarFormula(string text, int open, out int end, out string latex)
    {
        end = open;
        latex = string.Empty;
        if (open + 1 >= text.Length || char.IsWhiteSpace(text[open + 1]) || text[open + 1] == '$') return false;
        // "$$" is display math elsewhere, never inline: an unescaped '$' just before the
        // opener (as in "$$x$$" or "$a$$b$") means this is not an inline formula.
        if (open > 0 && text[open - 1] == '$' && BackslashesBefore(text, open - 1) % 2 == 0) return false;
        for (var index = open + 2; index < text.Length && text[index] != '\n'; index++)
        {
            if (text[index] != '$' || BackslashesBefore(text, index) % 2 == 1) continue;
            // The first unescaped '$' must close: after a non-space, not before a digit
            // (Pandoc) and not before another '$'. Otherwise this is prose ("$5 and $10").
            if (char.IsWhiteSpace(text[index - 1])) return false;
            if (index + 1 < text.Length && (char.IsAsciiDigit(text[index + 1]) || text[index + 1] == '$')) return false;
            latex = text[(open + 1)..index];
            end = index + 1;
            return true;
        }

        return false;
    }

    private static bool TryReadParenthesisFormula(string text, int open, out int end, out string latex)
    {
        end = open;
        latex = string.Empty;
        var lineEnd = text.IndexOf('\n', open);
        var close = text.IndexOf("\\)", open + 2, StringComparison.Ordinal);
        if (close < 0 || lineEnd >= 0 && close > lineEnd) return false;
        latex = text[(open + 2)..close];
        if (string.IsNullOrWhiteSpace(latex)) return false;
        end = close + 2;
        return true;
    }

    // ------------------------------------------------------------------ writing

    private static List<InlineMathSpan> Coalesce(IEnumerable<InlineMathSpan> spans)
    {
        var list = new List<InlineMathSpan>();
        foreach (var span in spans)
        {
            if (span is InlineTextSpan { Text.Length: 0 }) continue;
            if (span is InlineTextSpan text && list.Count > 0 && list[^1] is InlineTextSpan previous)
                list[^1] = new InlineTextSpan(previous.Text + text.Text);
            else list.Add(span);
        }

        return list;
    }

    private static bool UsesParentheses(List<InlineMathSpan> list, int index)
    {
        var latex = ((InlineFormulaSpan)list[index]).Latex;
        var dollarSafe = IsDollarSafe(latex);
        var parenthesisSafe = IsParenthesisSafe(latex);
        if (!parenthesisSafe) return false;
        if (!dollarSafe) return true;
        // "$a$$b$" reads as display math elsewhere; a closing $ before a digit is not a closer.
        if (index > 0 && list[index - 1] is InlineFormulaSpan) return true;
        return index + 1 < list.Count && list[index + 1] is InlineTextSpan { Text: [var first, ..] } && char.IsAsciiDigit(first);
    }

    private static char? FormulaOpener(InlineMathSpan? next, int index, List<InlineMathSpan> list) =>
        next is InlineFormulaSpan ? (UsesParentheses(list, index) ? '\\' : '$') : null;

    private static string FormulaText(string latex, bool parentheses) =>
        parentheses ? "\\(" + latex + "\\)" : "$" + latex + "$";

    private static bool IsDollarSafe(string latex)
    {
        if (latex.Length == 0 || char.IsWhiteSpace(latex[0]) || char.IsWhiteSpace(latex[^1]) || latex[0] == '$') return false;
        if (latex.Contains('\n') || BackslashesBefore(latex, latex.Length) % 2 == 1) return false;
        for (var index = 0; index < latex.Length; index++)
        {
            if (latex[index] == '$' && BackslashesBefore(latex, index) % 2 == 0) return false;
        }

        return true;
    }

    private static bool IsParenthesisSafe(string latex) =>
        !string.IsNullOrWhiteSpace(latex) && !latex.Contains('\n') && !latex.Contains("\\)", StringComparison.Ordinal);

    private static void WriteProse(StringBuilder output, string text, InlineFormulaSpan? nextFormula, char? nextOpener)
    {
        for (var index = 0; index < text.Length;)
        {
            var character = text[index];
            if (character == '\\')
            {
                var run = BackslashRun(text, index);
                var after = index + run < text.Length ? text[index + run] : (char?)null;
                // A run touching '$', '(' or a following formula is written doubled, so it
                // reads back as these literal backslashes and nothing else.
                var doubled = after is '$' or '(' || after is null && nextFormula is not null;
                output.Append('\\', doubled ? run * 2 : run);
                index += run;
                continue;
            }

            if (character == '$')
            {
                // A dollar is escaped whenever it could open a formula, or touches the '$'
                // that closed the previous one.
                var following = index + 1 < text.Length ? text[index + 1] : nextOpener;
                var afterDollar = output.Length > 0 && output[^1] == '$';
                output.Append(afterDollar || following is { } next && !char.IsWhiteSpace(next) ? "\\$" : "$");
                index++;
                continue;
            }

            output.Append(character);
            index++;
        }
    }

    /// <summary>Attaches each saved input to the next formula with the same LaTeX.</summary>
    private sealed class InputMatcher(IReadOnlyList<InlineMathInput>? inputs)
    {
        public int Consumed { get; private set; }

        public InlineMathInput? Next(string latex)
        {
            if (inputs is null) return null;
            for (var index = Consumed; index < inputs.Count; index++)
            {
                if (!string.Equals(inputs[index].Latex, latex, StringComparison.Ordinal)) continue;
                Consumed = index + 1;
                return inputs[index];
            }

            return null;
        }
    }
}
