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
/// Serialized content and where each coalesced span sits in it. <see cref="Offsets"/>[i]
/// holds, for a text span, the saved offset before each character and after the last
/// (length + 1 entries); for a formula, its start and end.
/// </summary>
public sealed record InlineMathLayout(
    InlineMathContent Content,
    IReadOnlyList<InlineMathSpan> Spans,
    IReadOnlyList<int[]> Offsets);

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
    public static IReadOnlyList<InlineMathSpan> Parse(string text, IReadOnlyList<InlineMathInput>? inputs = null, bool escapes = false) =>
        Read(text, inputs, escapes, offsets: null);

    /// <summary>
    /// <see cref="Parse"/> plus where each span is in <paramref name="text"/> itself, in the
    /// shape of <see cref="Layout"/>: offsets of the stored text, whether or not it is the
    /// form <see cref="Serialize"/> would write. The content is the text as given.
    /// </summary>
    public static InlineMathLayout Locate(string text, IReadOnlyList<InlineMathInput>? inputs = null, bool escapes = false)
    {
        var offsets = new List<int[]>();
        var spans = Read(text, inputs, escapes, offsets);
        return new InlineMathLayout(new InlineMathContent(text, inputs?.ToList() ?? [], escapes), spans, offsets);
    }

    private static List<InlineMathSpan> Read(string text, IReadOnlyList<InlineMathInput>? inputs, bool escapes, List<int[]>? offsets)
    {
        ArgumentNullException.ThrowIfNull(text);
        var spans = new List<InlineMathSpan>();
        var prose = new StringBuilder();
        var sources = new List<int>(); // the stored offset of each prose character
        var matcher = new InputMatcher(inputs);

        // Characters read from text[source], text[source + step], ….
        void Append(char character, int count, int source, int step)
        {
            prose.Append(character, count);
            for (var position = 0; position < count; position++) sources.Add(source + position * step);
        }

        void Flush(int end)
        {
            if (prose.Length == 0) return;
            spans.Add(new InlineTextSpan(prose.ToString()));
            offsets?.Add([.. sources, end]);
            prose.Clear();
            sources.Clear();
        }

        void AddFormula(string latex, int start, int end)
        {
            Flush(start);
            var input = matcher.Next(latex);
            spans.Add(new InlineFormulaSpan(latex, input is { Kind: InlineMathInput.LatexKind } ? null : input));
            offsets?.Add([start, end]);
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
                    AddFormula(literalLatex, index, literalEnd);
                    index = literalEnd;
                    continue;
                }

                if (character == '$' && (index == 0 || text[index - 1] is not ('\\' or '$'))
                    && TryReadDollarFormula(text, index, out var literalDollarEnd, out var literalDollarLatex))
                {
                    AddFormula(literalDollarLatex, index, literalDollarEnd);
                    index = literalDollarEnd;
                    continue;
                }

                Append(character, 1, index, 1);
                index++;
                continue;
            }

            if (character == '\\')
            {
                var run = BackslashRun(text, index);
                var next = index + run < text.Length ? text[index + run] : '\0';
                if (next == '$')
                {
                    Append('\\', run / 2, index, 2);
                    if (run % 2 == 1)
                    {
                        Append('$', 1, index + run - 1, 1); // escaped dollar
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
                        Append('\\', run / 2, index, 2);
                        AddFormula(latex, index + run - 1, parenthesisEnd);
                        index = parenthesisEnd;
                        continue;
                    }

                    // Even runs are escaped backslashes; an odd run that opens nothing is
                    // kept exactly as written.
                    if (run % 2 == 0) Append('\\', run / 2, index, 2);
                    else Append('\\', run, index, 1);
                    Append('(', 1, index + run, 1);
                    index += run + 1;
                    continue;
                }

                Append('\\', run, index, 1);
                index += run;
                continue;
            }

            if (character == '$' && TryReadDollarFormula(text, index, out var dollarEnd, out var dollarLatex))
            {
                AddFormula(dollarLatex, index, dollarEnd);
                index = dollarEnd;
                continue;
            }

            Append(character, 1, index, 1);
            index++;
        }

        Flush(text.Length);
        return spans;
    }

    /// <summary>
    /// The saved text for <paramref name="spans"/>: parsing it gives the same spans back.
    /// Delimiters are chosen per formula (<c>\(…\)</c> after another formula, before a
    /// digit, or when the LaTeX cannot sit between dollars).
    /// </summary>
    public static InlineMathContent Serialize(IEnumerable<InlineMathSpan> spans, bool forceEscapes = false) =>
        Layout(spans, forceEscapes).Content;

    /// <summary>
    /// <see cref="Serialize"/> plus where each span landed in the saved text: for a text span,
    /// the saved offset before each of its characters and after the last; for a formula,
    /// its delimited range. Editors map their positions through this, never the reverse.
    /// </summary>
    public static InlineMathLayout Layout(IEnumerable<InlineMathSpan> spans, bool forceEscapes = false)
    {
        ArgumentNullException.ThrowIfNull(spans);
        var list = Coalesce(spans);
        // Matching is by LaTeX in order: a LaTeX-typed formula before an identical one with
        // an input holds its place, so it cannot take that input.
        var holdsPlace = new bool[list.Count];
        var laterWithInput = new HashSet<string>(StringComparer.Ordinal);
        for (var index = list.Count - 1; index >= 0; index--)
        {
            if (list[index] is not InlineFormulaSpan formula) continue;
            if (formula.Input is not null) laterWithInput.Add(formula.Latex);
            else holdsPlace[index] = laterWithInput.Contains(formula.Latex);
        }

        var inputs = new List<InlineMathInput>();
        for (var index = 0; index < list.Count; index++)
        {
            if (list[index] is not InlineFormulaSpan formula) continue;
            if (formula.Input is { } input) inputs.Add(input with { Latex = formula.Latex });
            else if (holdsPlace[index]) inputs.Add(new InlineMathInput(formula.Latex, formula.Latex, InlineMathInput.LatexKind));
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
                var literalOffsets = new List<int[]>(list.Count);
                for (var index = 0; index < list.Count; index++)
                {
                    var start = literal.Length;
                    if (list[index] is InlineTextSpan text)
                    {
                        literal.Append(text.Text);
                        literalOffsets.Add(Enumerable.Range(start, text.Text.Length + 1).ToArray());
                    }
                    else
                    {
                        literal.Append(FormulaText(((InlineFormulaSpan)list[index]).Latex, allParentheses || UsesParentheses(list, index)));
                        literalOffsets.Add([start, literal.Length]);
                    }
                }

                if (Parse(literal.ToString(), inputs).SequenceEqual(list))
                    return new InlineMathLayout(new InlineMathContent(literal.ToString(), inputs), list, literalOffsets);
            }
        }

        var output = new StringBuilder();
        var offsets = new List<int[]>(list.Count);
        for (var index = 0; index < list.Count; index++)
        {
            var next = index + 1 < list.Count ? list[index + 1] : null;
            switch (list[index])
            {
                case InlineTextSpan text:
                    var map = new int[text.Text.Length + 1];
                    WriteProse(output, text.Text, next as InlineFormulaSpan, FormulaOpener(next, index + 1, list), map);
                    offsets.Add(map);
                    break;
                case InlineFormulaSpan formula:
                    var start = output.Length;
                    output.Append(FormulaText(formula.Latex, UsesParentheses(list, index)));
                    offsets.Add([start, output.Length]);
                    break;
            }
        }

        return new InlineMathLayout(new InlineMathContent(output.ToString(), inputs, Escapes: true), list, offsets);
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
        var escapes = first.MathEscapes;
        if (first.MathEscapes != second.MathEscapes)
        {
            if (first.MathEscapes) secondText = Serialize(Parse(secondText, second.MathInputs), forceEscapes: true).Text;
            else firstText = Serialize(Parse(firstText, first.MathInputs), forceEscapes: true).Text;
            escapes = true;
        }

        var text = firstText + secondText;
        var inputs = JoinInputs(first.MathInputs, second.MathInputs);
        var joined = Coalesce(Parse(first.Text, first.MathInputs, first.MathEscapes)
            .Concat(Parse(second.Text, second.MathInputs, second.MathEscapes)));
        if (!Parse(text, inputs, escapes).SequenceEqual(joined))
        {
            // Concatenating changed the meaning at the seam ("\" + "$x$", "$" + "$x$") or
            // moved an input to an earlier identical formula: write the joined spans instead.
            var content = Serialize(joined);
            (text, inputs, escapes) = (content.Text, content.Inputs.Count > 0 ? content.Inputs.ToList() : null, content.Escapes);
        }

        // Math metadata first: a rich text editor reloads when Text changes.
        first.MathInputs = inputs;
        first.MathEscapes = escapes;
        first.Text = text;
    }

    /// <summary>
    /// Splits a block's saved text into text[..<paramref name="beforeEnd"/>] and
    /// text[<paramref name="afterStart"/>..] without changing what either part means. Each part
    /// keeps its stored characters when they parse back to the same spans; otherwise (the cut
    /// separated "$a$" from a "$b$" that only stayed prose beside it, or split an escape) the
    /// part is written from its spans. Inputs follow their formulas. A cut inside a formula's
    /// source (only the plain TextBox editor can place one) splits the characters as typed.
    /// </summary>
    public static (InlineMathContent Before, InlineMathContent After) Split(
        string text, IReadOnlyList<InlineMathInput>? inputs, bool escapes, int beforeEnd, int afterStart)
    {
        var rawBefore = text[..beforeEnd];
        var rawAfter = text[afterStart..];
        var located = Locate(text, inputs, escapes);
        var before = Slice(located, 0, beforeEnd);
        var after = Slice(located, afterStart, text.Length);
        if (before is null || after is null)
        {
            var (beforeInputs, afterInputs) = SplitInputs(rawBefore, rawAfter, inputs, escapes);
            return (new(rawBefore, beforeInputs ?? [], escapes), new(rawAfter, afterInputs ?? [], escapes));
        }

        return (Part(rawBefore, before), Part(rawAfter, after));

        InlineMathContent Part(string raw, List<InlineMathSpan> spans)
        {
            var written = Serialize(spans);
            return Parse(raw, written.Inputs, escapes).SequenceEqual(Coalesce(spans))
                ? new InlineMathContent(raw, written.Inputs, escapes)
                : written;
        }
    }

    // The spans within [from, to) of located text; null when a bound cuts a formula or an escape.
    private static List<InlineMathSpan>? Slice(InlineMathLayout located, int from, int to)
    {
        var spans = new List<InlineMathSpan>();
        for (var index = 0; index < located.Spans.Count; index++)
        {
            var offsets = located.Offsets[index];
            if (located.Spans[index] is InlineFormulaSpan formula)
            {
                if (from > offsets[0] && from < offsets[1] || to > offsets[0] && to < offsets[1]) return null;
                if (offsets[0] >= from && offsets[1] <= to) spans.Add(formula);
                continue;
            }

            var prose = ((InlineTextSpan)located.Spans[index]).Text;
            var builder = new StringBuilder();
            for (var position = 0; position < prose.Length; position++)
            {
                var (start, end) = (offsets[position], offsets[position + 1]);
                if (from > start && from < end || to > start && to < end) return null;
                if (start >= from && end <= to) builder.Append(prose[position]);
            }

            if (builder.Length > 0) spans.Add(new InlineTextSpan(builder.ToString()));
        }

        return spans;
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

    // map[k] receives the output offset before prose character k (and map[^1] the end).
    private static void WriteProse(StringBuilder output, string text, InlineFormulaSpan? nextFormula, char? nextOpener, int[] map)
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
                for (var position = 0; position < run; position++) map[index + position] = output.Length + position * (doubled ? 2 : 1);
                output.Append('\\', doubled ? run * 2 : run);
                index += run;
                continue;
            }

            map[index] = output.Length;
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

        map[text.Length] = output.Length;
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
