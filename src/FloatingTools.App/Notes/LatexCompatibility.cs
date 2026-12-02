using System.Globalization;
using System.Text;

namespace FloatingTools.App.Notes;

/// <summary>
/// N8A: the LaTeX Notes hands WpfMath 2.1.0 for a formula written with common commands it does
/// not know — same mathematical meaning, only presentation spelled the way WpfMath draws it.
/// Rendering only: a formula's own source is never changed (it is saved, shown in the Formula
/// Inspector, copied and exported exactly as written). Notes and Quick Chat answers share it.
///
/// The spellings form a small, closed set of kinds, each an exact presentation equivalent; a
/// command outside them is passed through and, when WpfMath cannot draw it, the formula is
/// shown as its source:
///
/// - fraction and coefficient styles: <c>\dfrac</c>, <c>\tfrac</c>, <c>\cfrac</c> → <c>\frac</c>;
///   <c>\dbinom</c>, <c>\tbinom</c> → <c>\binom</c>;
/// - spacing, from the spaces WpfMath has: <c>\quad</c>, <c>\qquad</c> → <c>\;\;\;\,</c> (18 mu,
///   one em) and twice that; the control space <c>\ </c> and the tie <c>~</c> (interword spaces)
///   → <c>\;</c>; <c>\&gt;</c> and <c>\medspace</c> → <c>\:</c>; <c>\thinspace</c> → <c>\,</c>;
///   <c>\thickspace</c> → <c>\;</c>; <c>\enspace</c> → <c>\;\;\,</c>; <c>\negthinspace</c> → <c>\!</c>;
/// - delimiter spellings: <c>\lvert</c>, <c>\rvert</c> → <c>|</c>; <c>\lVert</c>, <c>\rVert</c> →
///   <c>\|</c>; <c>\big</c> … <c>\Bigg</c> (and their l/r/m forms) are left out: they only enlarge
///   the delimiter after them, which stays (<c>\big.</c>, an empty delimiter, goes with them);
/// - named symbols: <c>\dots</c>, <c>\dotsc</c>, <c>\dotso</c> → <c>\ldots</c>; <c>\dotsb</c>,
///   <c>\dotsm</c> → <c>\cdots</c>; <c>\implies</c>, <c>\impliedby</c>, <c>\iff</c> → the double
///   arrow between thick spaces; <c>\notin</c> → <c>\not\in</c>; <c>\varnothing</c> → <c>\emptyset</c>;
/// - operator names: <c>\operatorname{…}</c> and <c>\operatorname*{…}</c> → <c>\mathrm{…}</c>;
/// - switches that change nothing WpfMath draws: <c>\displaystyle</c>, <c>\textstyle</c>,
///   <c>\limits</c>, <c>\nolimits</c>, <c>\nonumber</c>, <c>\notag</c> are left out;
/// - right-to-left text inside <c>\text{…}</c> is given in visual order: WpfMath lays every
///   character out left to right, so Hebrew would otherwise read backwards.
///
/// The scanner reads LaTeX tokens, so a line break <c>\\</c> before letters, an escaped
/// <c>\~</c>, or a longer command (<c>\dfracx</c>) is never touched.
/// </summary>
public static class LatexCompatibility
{
    private const string Quad = @"\;\;\;\,";

    private static readonly Dictionary<string, string> Replacements = new(StringComparer.Ordinal)
    {
        // Fraction and coefficient styles.
        ["dfrac"] = @"\frac",
        ["tfrac"] = @"\frac",
        ["cfrac"] = @"\frac",
        ["dbinom"] = @"\binom",
        ["tbinom"] = @"\binom",
        // Spacing.
        ["quad"] = Quad,
        ["qquad"] = Quad + Quad,
        ["enspace"] = @"\;\;\,",
        ["thinspace"] = @"\,",
        ["medspace"] = @"\:",
        ["thickspace"] = @"\;",
        ["negthinspace"] = @"\!",
        // Delimiter spellings.
        ["lvert"] = "|",
        ["rvert"] = "|",
        ["lVert"] = @"\|",
        ["rVert"] = @"\|",
        // Named symbols.
        ["dots"] = @"\ldots",
        ["dotsc"] = @"\ldots",
        ["dotso"] = @"\ldots",
        ["dotsb"] = @"\cdots",
        ["dotsm"] = @"\cdots",
        ["implies"] = @"\;\Rightarrow\;",
        ["impliedby"] = @"\;\Leftarrow\;",
        ["iff"] = @"\;\Leftrightarrow\;",
        ["notin"] = @"\not\in",
        ["varnothing"] = @"\emptyset",
        // Switches that change nothing WpfMath draws.
        ["displaystyle"] = string.Empty,
        ["textstyle"] = string.Empty,
        ["limits"] = string.Empty,
        ["nolimits"] = string.Empty,
        ["nonumber"] = string.Empty,
        ["notag"] = string.Empty,
    };

    // Control symbols (a backslash and one non-letter) WpfMath does not know: both are spaces.
    private static readonly Dictionary<char, string> ControlSymbols = new()
    {
        [' '] = @"\;", // the control space: an interword space
        ['>'] = @"\:", // a medium space
    };

    private static readonly HashSet<string> DelimiterSizes = BuildDelimiterSizes();

    /// <summary>The LaTeX to give WpfMath for <paramref name="latex"/> (itself, when nothing applies).</summary>
    public static string ForRendering(string latex)
    {
        ArgumentNullException.ThrowIfNull(latex);
        if (!latex.Contains('\\') && !latex.Contains('~')) return latex;
        StringBuilder? output = null;
        var copied = 0; // latex[..copied] is in output (or unchanged so far)
        var index = 0;
        while (index < latex.Length)
        {
            if (latex[index] == '~')
            {
                // A tie: an interword space that does not break.
                output ??= new StringBuilder(latex.Length + 16);
                output.Append(latex, copied, index - copied).Append(@"\;");
                copied = ++index;
                continue;
            }

            if (latex[index] != '\\' || index + 1 >= latex.Length)
            {
                index++;
                continue;
            }

            if (!char.IsAsciiLetter(latex[index + 1]))
            {
                // A control symbol (\, \{ \\ …): one token, replaced only when WpfMath lacks it.
                if (ControlSymbols.TryGetValue(latex[index + 1], out var symbol))
                {
                    output ??= new StringBuilder(latex.Length + 16);
                    output.Append(latex, copied, index - copied).Append(symbol);
                    copied = index + 2;
                }

                index += 2;
                continue;
            }

            var end = index + 1;
            while (end < latex.Length && char.IsAsciiLetter(latex[end])) end++;
            var name = latex[(index + 1)..end];
            string? replacement = null;
            var next = end;
            if (Replacements.TryGetValue(name, out var known))
            {
                replacement = known;
            }
            else if (DelimiterSizes.Contains(name))
            {
                replacement = string.Empty;
                var delimiter = end;
                while (delimiter < latex.Length && latex[delimiter] == ' ') delimiter++;
                if (delimiter < latex.Length && latex[delimiter] == '.') next = delimiter + 1;
            }
            else if (name == "operatorname")
            {
                // \operatorname{name} and \operatorname*{name}: an upright name.
                replacement = @"\mathrm";
                if (next < latex.Length && latex[next] == '*') next++;
            }
            else if (name == "text" && TextArgument(latex, end) is { } argument && ContainsRightToLeft(latex, argument.Start, argument.End))
            {
                replacement = @"\text{" + VisualOrder(latex[argument.Start..argument.End]) + "}";
                next = argument.End + 1;
            }

            if (replacement is not null)
            {
                output ??= new StringBuilder(latex.Length + 16);
                output.Append(latex, copied, index - copied).Append(replacement);
                copied = next;
            }

            index = next;
        }

        if (output is null) return latex;
        output.Append(latex, copied, latex.Length - copied);
        return output.ToString();
    }

    private static HashSet<string> BuildDelimiterSizes()
    {
        var sizes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var size in new[] { "big", "Big", "bigg", "Bigg" })
            foreach (var role in new[] { "", "l", "r", "m" })
                sizes.Add(size + role);
        return sizes;
    }

    // The braces of \text's argument, when it is plain text (no commands or groups inside it):
    // only then is its reading order known.
    private static (int Start, int End)? TextArgument(string latex, int after)
    {
        var open = after;
        while (open < latex.Length && latex[open] == ' ') open++;
        if (open >= latex.Length || latex[open] != '{') return null;
        for (var index = open + 1; index < latex.Length; index++)
        {
            switch (latex[index])
            {
                case '}': return (open + 1, index);
                case '{' or '\\' or '$': return null;
            }
        }

        return null;
    }

    private static bool ContainsRightToLeft(string text, int start, int end)
    {
        for (var index = start; index < end; index++)
            if (IsRightToLeft(text[index])) return true;
        return false;
    }

    private static bool IsRightToLeft(char character) =>
        character is >= '֐' and <= 'ࣿ' or >= 'יִ' and <= '﷿' or >= 'ﹰ' and <= '﻿';

    // ------------------------------------------------------------------ visual order

    private enum BidiClass { Left, Right, Number, Neutral }

    /// <summary>
    /// <paramref name="text"/> in the order its characters appear left to right, by a small
    /// form of the Unicode bidirectional algorithm (no explicit embeddings): its direction is
    /// its first strong letter's; numbers keep their own order; neutrals between two runs of
    /// one direction take it, others the text's direction; brackets in right-to-left runs are
    /// mirrored. Characters stay whole (a letter with its marks, a surrogate pair).
    /// </summary>
    public static string VisualOrder(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var elements = new List<string>();
        var enumerator = StringInfo.GetTextElementEnumerator(text);
        while (enumerator.MoveNext()) elements.Add(enumerator.GetTextElement());
        if (elements.Count == 0) return text;

        var classes = elements.Select(Classify).ToArray();
        var first = classes.FirstOrDefault(kind => kind is BidiClass.Left or BidiClass.Right, BidiClass.Left);
        var baseLevel = first == BidiClass.Right ? 1 : 0;
        var baseClass = baseLevel == 1 ? BidiClass.Right : BidiClass.Left;

        // W7: a number after a left-to-right letter (or at the start of left-to-right text) is left-to-right.
        var strong = baseClass;
        for (var index = 0; index < classes.Length; index++)
        {
            if (classes[index] is BidiClass.Left or BidiClass.Right) strong = classes[index];
            else if (classes[index] == BidiClass.Number && strong == BidiClass.Left) classes[index] = BidiClass.Left;
        }

        // N1/N2: neutrals between two of one direction (a number counting as right-to-left) take it.
        for (var index = 0; index < classes.Length;)
        {
            if (classes[index] != BidiClass.Neutral)
            {
                index++;
                continue;
            }

            var end = index;
            while (end < classes.Length && classes[end] == BidiClass.Neutral) end++;
            var before = index == 0 ? baseClass : Direction(classes[index - 1]);
            var after = end == classes.Length ? baseClass : Direction(classes[end]);
            var resolved = before == after ? before : baseClass;
            for (var neutral = index; neutral < end; neutral++) classes[neutral] = resolved;
            index = end;
        }

        // I1/I2: embedding levels.
        var levels = classes.Select(kind => baseLevel == 0
            ? kind switch { BidiClass.Right => 1, BidiClass.Number => 2, _ => 0 }
            : kind switch { BidiClass.Right => 1, _ => 2 }).ToArray();
        // L1: trailing white space at the text's own level.
        for (var index = elements.Count - 1; index >= 0 && string.IsNullOrWhiteSpace(elements[index]); index--) levels[index] = baseLevel;

        // L2: from the highest level down to the lowest odd one, reverse every run at that level or above.
        var order = Enumerable.Range(0, elements.Count).ToArray();
        var lowestOdd = levels.Append(baseLevel).Where(level => level % 2 == 1).DefaultIfEmpty(int.MaxValue).Min();
        for (var level = levels.Max(); level >= lowestOdd && level > 0; level--)
        {
            for (var index = 0; index < order.Length;)
            {
                if (levels[order[index]] < level)
                {
                    index++;
                    continue;
                }

                var end = index;
                while (end < order.Length && levels[order[end]] >= level) end++;
                Array.Reverse(order, index, end - index);
                index = end;
            }
        }

        var visual = new StringBuilder(text.Length);
        foreach (var position in order)
            visual.Append(levels[position] % 2 == 1 ? Mirror(elements[position]) : elements[position]);
        return visual.ToString();
    }

    private static BidiClass Direction(BidiClass kind) => kind == BidiClass.Number ? BidiClass.Right : kind;

    private static BidiClass Classify(string element)
    {
        var character = element[0];
        if (IsRightToLeft(character)) return BidiClass.Right;
        if (char.IsAsciiDigit(character)) return BidiClass.Number;
        return char.IsLetter(element, 0) ? BidiClass.Left : BidiClass.Neutral;
    }

    private static string Mirror(string element) => element switch
    {
        "(" => ")", ")" => "(", "[" => "]", "]" => "[", "<" => ">", ">" => "<", "«" => "»", "»" => "«",
        _ => element
    };
}
