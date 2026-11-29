namespace FloatingTools.App.Notes.MathInput;

internal enum ShorthandTokenKind { Number, Letter, Concept, Symbol }

internal readonly record struct ShorthandToken(ShorthandTokenKind Kind, string Text, MathConcept? Concept = null, bool IsHebrew = false)
{
    public bool IsSymbol(string symbol) => Kind == ShorthandTokenKind.Symbol && Text == symbol;
    public bool IsConcept(MathConceptRole role) => Kind == ShorthandTokenKind.Concept && Concept!.Role == role;
    public bool IsConcept(string id) => Kind == ShorthandTokenKind.Concept && Concept!.Id == id;
    public bool IsConnector => IsConcept(MathConceptRole.Connector);
}

/// <summary>
/// Splits a normalized token into numbers, Latin letters, vocabulary forms and symbols.
/// Hebrew must be fully covered by vocabulary forms (so ordinary Hebrew words fail): each
/// Hebrew run is segmented with the fewest words, preferring real words to connectors
/// ("של", "ל", "ה"). Latin runs take the longest English form at each position, else one letter.
/// With <c>fuzzy</c>, a long Hebrew word may also match with one typo (a swapped, missing,
/// doubled or similar letter: ת/ט, ס/ש, ק/כ, א/ע).
/// </summary>
internal static class ShorthandLexer
{
    private static readonly string[] Symbols =
        ["<=", ">=", "!=", "->", "→", "(", ")", "[", "]", "{", "}", ",", "^", "_", "!", "/", "*", "·", "×", "+", "-", "=", "<", ">", "≤", "≥", "≠", "~", "≈", "±", "|"];

    private const int WordCost = 10;
    private const int ConnectorCost = 4;
    private const int TypoCost = 25;

    public static List<ShorthandToken>? Tokenize(string text, MathVocabulary vocabulary, bool fuzzy, out bool usedFuzzy)
    {
        usedFuzzy = false;
        var tokens = new List<ShorthandToken>();
        for (var index = 0; index < text.Length;)
        {
            var character = text[index];
            if (char.IsAsciiDigit(character))
            {
                var end = index;
                while (end < text.Length && char.IsAsciiDigit(text[end])) end++;
                if (end + 1 < text.Length && text[end] == '.' && char.IsAsciiDigit(text[end + 1]))
                {
                    end++;
                    while (end < text.Length && char.IsAsciiDigit(text[end])) end++;
                }

                tokens.Add(new ShorthandToken(ShorthandTokenKind.Number, text[index..end]));
                index = end;
                continue;
            }

            if (char.IsAsciiLetter(character))
            {
                var end = index;
                while (end < text.Length && char.IsAsciiLetter(text[end])) end++;
                LatinRun(text[index..end], vocabulary, tokens);
                index = end;
                continue;
            }

            if (MathVocabulary.IsHebrewLetter(character))
            {
                var end = index;
                while (end < text.Length && MathVocabulary.IsHebrewLetter(text[end])) end++;
                if (!HebrewRun(text[index..end], vocabulary, tokens, fuzzy, ref usedFuzzy)) return null;
                index = end;
                continue;
            }

            if (character == '∫')
            {
                tokens.Add(Token("∫", vocabulary.Concept("integral"), isHebrew: false));
                index++;
                continue;
            }

            var symbol = Symbols.FirstOrDefault(candidate => string.CompareOrdinal(text, index, candidate, 0, candidate.Length) == 0);
            if (symbol is null) return null; // spaces, ':', '@', '$', '#', '.', '\' and the like
            tokens.Add(new ShorthandToken(ShorthandTokenKind.Symbol, symbol));
            index += symbol.Length;
        }

        return tokens;
    }

    private static void LatinRun(string run, MathVocabulary vocabulary, List<ShorthandToken> tokens)
    {
        for (var index = 0; index < run.Length;)
        {
            var matched = false;
            for (var length = Math.Min(vocabulary.LongestEnglish, run.Length - index); length >= 2; length--)
            {
                if (vocabulary.FindEnglish(run.Substring(index, length)) is not { } concept) continue;
                tokens.Add(Token(run.Substring(index, length), concept, isHebrew: false));
                index += length;
                matched = true;
                break;
            }

            if (matched) continue;
            tokens.Add(new ShorthandToken(ShorthandTokenKind.Letter, run[index].ToString()));
            index++;
        }
    }

    private static ShorthandToken Token(string text, MathConcept concept, bool isHebrew) =>
        concept.Role == MathConceptRole.Number
            ? new ShorthandToken(ShorthandTokenKind.Number, concept.Latex, concept, isHebrew)
            : new ShorthandToken(ShorthandTokenKind.Concept, text, concept, isHebrew);

    /// <summary>The cheapest full segmentation of a Hebrew run (dynamic programming from the end).</summary>
    private static bool HebrewRun(string run, MathVocabulary vocabulary, List<ShorthandToken> tokens, bool fuzzy, ref bool usedFuzzy)
    {
        var key = MathVocabulary.HebrewKey(run);
        var length = run.Length;
        var cost = new int[length + 1];
        var step = new (int End, MathConcept Concept, bool Typo)[length];
        Array.Fill(cost, int.MaxValue);
        cost[length] = 0;
        for (var start = length - 1; start >= 0; start--)
        {
            for (var size = 1; size <= Math.Min(vocabulary.LongestHebrew, length - start); size++)
            {
                if (cost[start + size] == int.MaxValue || vocabulary.FindHebrewKey(key.AsSpan(start, size)) is not { } concept) continue;
                Consider(start, start + size, concept, typo: 0);
            }

            if (!fuzzy) continue;
            foreach (var (form, concept) in vocabulary.FuzzyHebrew)
            {
                for (var size = form.Length - 1; size <= form.Length + 1; size++)
                {
                    if (start + size > length || cost[start + size] == int.MaxValue) continue;
                    if (EditCost(key.AsSpan(start, size), form) is > 0 and var edit) Consider(start, start + size, concept, typo: edit);
                }
            }
        }

        if (cost[0] == int.MaxValue) return false; // leftover Hebrew: an ordinary word, not math
        for (var position = 0; position < length;)
        {
            var (end, concept, typo) = step[position];
            usedFuzzy |= typo;
            tokens.Add(Token(run[position..end], concept, isHebrew: true));
            position = end;
        }

        return true;

        void Consider(int start, int end, MathConcept concept, int typo)
        {
            var total = cost[end] + WordCost
                        + (concept.Role is MathConceptRole.Connector or MathConceptRole.Keyword ? ConnectorCost : 0)
                        + typo * TypoCost;
            if (total >= cost[start]) return;
            cost[start] = total;
            step[start] = (end, concept, typo > 0);
        }
    }

    /// <summary>One substitution, adjacent swap, insertion or deletion at most.</summary>
    internal static bool WithinOneEdit(ReadOnlySpan<char> typed, string form) => EditCost(typed, form) >= 0;

    // Letters Hebrew typists confuse: same sound or same shape.
    private static readonly string[] SimilarLetters = ["תט", "סש", "קכ", "חכ", "אע", "בו", "הא"];

    /// <summary>
    /// 0 for the form itself; 1 for a likely typo (similar letters, swapped letters, a doubled or
    /// undoubled letter); 2 for any other single edit; -1 for more. The cheaper reading wins:
    /// "תוכלת" is "תוחלת" (ח/כ), not "מוכלת".
    /// </summary>
    internal static int EditCost(ReadOnlySpan<char> typed, string form)
    {
        if (Math.Abs(typed.Length - form.Length) > 1) return -1;
        var prefix = 0;
        while (prefix < typed.Length && prefix < form.Length && typed[prefix] == form[prefix]) prefix++;
        if (prefix == typed.Length && prefix == form.Length) return 0;
        var typedRest = typed[prefix..];
        var formRest = form.AsSpan(prefix);
        if (typed.Length == form.Length)
        {
            if (typedRest[1..].SequenceEqual(formRest[1..])) return Similar(typedRest[0], formRest[0]) ? 1 : 2; // substitution
            return typedRest.Length >= 2 && typedRest[0] == formRest[1] && typedRest[1] == formRest[0]
                   && typedRest[2..].SequenceEqual(formRest[2..]) ? 1 : -1;                                 // swapped letters
        }

        if (typed.Length > form.Length)
        {
            if (!typedRest[1..].SequenceEqual(formRest)) return -1; // an extra letter: likely when doubled
            return prefix > 0 && typed[prefix - 1] == typedRest[0] || typedRest.Length > 1 && typedRest[1] == typedRest[0] ? 1 : 2;
        }

        if (!typedRest.SequenceEqual(formRest[1..])) return -1;     // a missing letter: likely when it was doubled
        return prefix > 0 && form[prefix - 1] == formRest[0] || formRest.Length > 1 && formRest[1] == formRest[0] ? 1 : 2;
    }

    private static bool Similar(char typed, char intended) =>
        SimilarLetters.Any(pair => pair[0] == typed && pair[1] == intended || pair[1] == typed && pair[0] == intended);
}

internal abstract record MathNode;
internal sealed record NumberNode(string Text) : MathNode;
internal sealed record VariableNode(string Latex, bool IsHebrewName) : MathNode;
internal sealed record ConstantNode(string Latex) : MathNode;
internal sealed record GroupNode(MathNode Inner) : MathNode;
internal sealed record PowerNode(MathNode Base, MathNode Exponent) : MathNode;
internal sealed record SubscriptNode(MathNode Base, MathNode Index) : MathNode;
internal sealed record FactorialNode(MathNode Value) : MathNode;
internal sealed record RootNode(MathNode Value, MathNode? Degree, bool FromPrefix) : MathNode;
internal sealed record AbsoluteNode(MathNode Value) : MathNode;
internal sealed record FractionNode(MathNode Numerator, MathNode Denominator) : MathNode;
internal sealed record BinomialNode(MathNode Top, MathNode Bottom) : MathNode;
internal sealed record FunctionNode(string Command, MathNode Argument, bool BareNumber) : MathNode;
internal sealed record CoefficientNode(NumberNode Number, MathNode Term) : MathNode;
internal sealed record DotNode(MathNode Left, MathNode Right) : MathNode;
internal sealed record BinaryNode(string Operator, MathNode Left, MathNode Right) : MathNode;
internal sealed record NegativeNode(MathNode Value) : MathNode;
internal sealed record AccentNode(string Command, MathNode Value) : MathNode;
internal sealed record BigOperatorNode(string Command, MathNode? Lower, MathNode? Upper, MathNode? Body) : MathNode;
internal sealed record LimitNode(MathNode Variable, MathNode Target, MathNode Body) : MathNode;
internal sealed record IntegralNode(MathNode? Lower, MathNode? Upper, MathNode? Body, string? Differential) : MathNode;
/// <summary>f(x) inside an integral: a one-letter function applied to its argument.</summary>
internal sealed record AppliedNode(string Name, MathNode Argument) : MathNode;
/// <summary>Factors written side by side inside an integral (x e^x, 2π).</summary>
internal sealed record ImplicitProductNode(IReadOnlyList<MathNode> Factors) : MathNode;
internal sealed record StatisticNode(string Id, IReadOnlyList<MathNode> Arguments) : MathNode;
internal sealed record DistributionNode(string Name, IReadOnlyList<MathNode>? Parameters) : MathNode;

/// <summary>
/// Recursive descent over the tokens. Precedence, loosest first: relation (=, ∈, ⊆, ∼; never
/// chained), set operations (∪, ∩ or ∖; the same one may repeat, mixing needs parentheses),
/// + − ±, ·, fraction/binomial (never chained), juxtaposition (only the approved shapes),
/// power (never chained), postfix, primary. Σ, Π, lim, ∫, P, E, Var, Cov and distributions
/// are primaries that read their own bounds and arguments. Connectors ("של", "ל", "ה") are
/// skipped, except that "של" ends the bounds of Σ/Π/lim/∫ and starts their body. Every rule
/// records whether it is a structural High construct or a Medium one; anything else makes
/// the whole input not understood.
/// </summary>
internal sealed class ShorthandParser(List<ShorthandToken> tokens)
{
    private int _position;
    private int _groupDepth;
    private int _stopAtOf;
    private int _afterSim;
    // Inside an integral (its bounds and body) the input is unmistakably math, so a few readings
    // that stay text elsewhere are allowed there: sin x, f(x), x e^x, 2π, and פי as π in a bound.
    private int _integral;
    private int _integralBounds;

    public bool UsedStructure { get; private set; }
    public bool UsedMedium { get; private set; }

    public MathNode? ParseAll()
    {
        try
        {
            var node = Relation();
            SkipConnectors();
            return _position == tokens.Count ? node : null;
        }
        catch (ShorthandSyntaxException)
        {
            return null;
        }
    }

    // ------------------------------------------------------------------ tokens

    /// <summary>Connectors are glue; while bounds are read, "של" is a stop instead.</summary>
    private void SkipConnectors()
    {
        while (_position < tokens.Count && tokens[_position].IsConnector && !(_stopAtOf > 0 && tokens[_position].IsConcept("of")))
            _position++;
    }

    private ShorthandToken? Peek()
    {
        SkipConnectors();
        return _position < tokens.Count ? tokens[_position] : null;
    }

    private ShorthandToken Take() => Peek() is { } token ? tokens[_position++] : throw new ShorthandSyntaxException();

    private void Expect(string symbol)
    {
        if (Peek() is not { } token || !token.IsSymbol(symbol)) throw new ShorthandSyntaxException();
        _position++;
    }

    private bool PeekKeyword(string id) => Peek() is { } token && token.IsConcept(id);

    /// <summary>The next word, ignoring "ל"/"ה" but not "של".</summary>
    private int NextWordIndex(int from)
    {
        while (from < tokens.Count && tokens[from].IsConcept("prefix")) from++;
        return from;
    }

    /// <summary>Consumes an "של" / "of" that starts a body.</summary>
    private bool TakeOf()
    {
        var index = NextWordIndex(_position);
        if (index >= tokens.Count || !tokens[index].IsConcept("of")) return false;
        _position = index + 1;
        return true;
    }

    /// <summary>Whether a body-starting "של" follows before the next relation (so the bound may be a whole sum).</summary>
    private bool OfAhead()
    {
        var depth = 0;
        for (var index = _position; index < tokens.Count; index++)
        {
            var token = tokens[index];
            if (token.IsSymbol("(") || token.IsSymbol("[")) depth++;
            else if (token.IsSymbol(")") || token.IsSymbol("]")) depth--;
            else if (depth == 0 && token.IsConcept("of")) return true;
            else if (depth == 0 && (token.IsConcept(MathConceptRole.Relation) || token.Kind == ShorthandTokenKind.Symbol && RelationSymbols.ContainsKey(token.Text)))
                return false;
        }

        return false;
    }

    // ------------------------------------------------------------------ relations and operators

    private static readonly Dictionary<string, string> RelationSymbols = new()
    {
        ["="] = "=", ["<"] = "<", [">"] = ">", ["<="] = @"\le", [">="] = @"\ge", ["!="] = @"\ne", ["≤"] = @"\le", ["≥"] = @"\ge", ["≠"] = @"\ne",
        ["≈"] = @"\approx", ["~"] = @"\sim"
    };

    private MathNode Relation()
    {
        var left = SetExpression();
        if (RelationOperator(Peek()) is not { } relation) return left;
        _position++;
        var distribution = relation == @"\sim";
        if (distribution) _afterSim++;
        MathNode right;
        try
        {
            right = SetExpression();
        }
        finally
        {
            if (distribution) _afterSim--;
        }

        if (RelationOperator(Peek()) is not null) throw new ShorthandSyntaxException(); // a = b = c
        return new BinaryNode(relation, left, right);
    }

    private string? RelationOperator(ShorthandToken? token)
    {
        if (token is not { } current) return null;
        if (current.Kind == ShorthandTokenKind.Symbol && RelationSymbols.TryGetValue(current.Text, out var symbol))
        {
            if (symbol == @"\sim") UsedStructure = true;
            return symbol;
        }

        if (!current.IsConcept(MathConceptRole.Relation) || IsFunctionForm(_position)) return null;
        if (current.Concept!.IsStructural) UsedStructure = true;
        return current.Concept.Latex;
    }

    private MathNode SetExpression()
    {
        var left = Sum();
        string? operation = null;
        while (Peek() is { } token && IsSetOperator(token))
        {
            if (operation is not null && operation != token.Concept!.Latex) throw new ShorthandSyntaxException(); // ∪ with ∩
            operation = token.Concept!.Latex;
            _position++;
            left = new BinaryNode(operation, left, Sum());
            UsedStructure = true;
        }

        return left;
    }

    private static bool IsSetOperator(ShorthandToken token) =>
        token.IsConcept(MathConceptRole.Infix) && token.Concept!.Precedence == MathVocabulary.SetPrecedence;

    private static bool IsMinus(ShorthandToken token) => token.IsSymbol("-") || token.IsConcept("minus");

    private MathNode Sum()
    {
        MathNode left;
        if (Peek() is { } sign && IsMinus(sign))
        {
            _position++;
            left = new NegativeNode(Product());
        }
        else
        {
            left = Product();
        }

        while (Peek() is { } token && SumOperator(token) is { } operation)
        {
            _position++;
            left = new BinaryNode(operation, left, Product());
        }

        return left;
    }

    private static string? SumOperator(ShorthandToken token) =>
        token.IsSymbol("+") ? "+"
        : token.IsSymbol("-") ? "-"
        : token.IsSymbol("±") ? @"\pm"
        : token.IsConcept(MathConceptRole.Arithmetic) && token.Concept!.Id is "plus" or "minus" or "plusMinus" ? token.Concept.Latex
        : null;

    private MathNode Product()
    {
        var left = FractionTerm();
        while (Peek() is { } token && (token.IsSymbol("*") || token.IsSymbol("·") || token.IsSymbol("×") || token.IsConcept("times")))
        {
            _position++;
            left = new BinaryNode(@"\cdot", left, FractionTerm());
        }

        return left;
    }

    private MathNode FractionTerm()
    {
        var left = Juxtaposition();
        if (FractionOperator(out var slash) is not { } concept) return left;
        _position++;
        var right = Juxtaposition();
        if (FractionOperator(out _) is not null) throw new ShorthandSyntaxException(); // 1/2/3
        if (slash) UsedMedium = true;
        else UsedStructure = true;
        return concept == "binomial" ? new BinomialNode(left, right) : new FractionNode(left, right);
    }

    private string? FractionOperator(out bool slash)
    {
        slash = false;
        if (Peek() is not { } token) return null;
        if (token.IsSymbol("/"))
        {
            slash = true;
            return "fraction";
        }

        return token.IsConcept(MathConceptRole.Infix) && token.Concept!.Precedence == MathVocabulary.FractionPrecedence && !IsFunctionForm(_position)
            ? token.Concept.Id
            : null;
    }

    /// <summary>Only the approved juxtapositions; everything else (x2, ab, H2O) is rejected.</summary>
    private MathNode Juxtaposition()
    {
        var items = new List<MathNode> { Power() };
        while (Peek() is not null && StartsPrimary(_position)) items.Add(Power());
        if (items.Count == 1) return items[0];

        // 4C2: the calculator binomial.
        if (items is [NumberNode top, VariableNode { Latex: "C", IsHebrewName: false }, NumberNode bottom])
        {
            UsedMedium = true;
            return new BinomialNode(top, bottom);
        }

        MathNode value;
        var rest = items.Skip(1).ToList();
        if (items[0] is NumberNode number && rest.Count > 0 && Head(rest[0]) is VariableNode variable)
        {
            // 7איקס is High: the spoken variable name signals math. 7x is valid but also
            // ordinary text (2B, 4G), so it is Medium outside an explicit group.
            if (variable.IsHebrewName) UsedStructure = true;
            else if (_groupDepth == 0) UsedMedium = true;
            value = new CoefficientNode(number, rest[0]);
            rest.RemoveAt(0);
        }
        else
        {
            value = items[0];
        }

        if (rest.Count == 0) return value;
        // Approved narrow rule: a simple value then a known prefix operator is a product
        // (x√9). Not general implicit multiplication.
        if (rest is [RootNode { FromPrefix: true } root] && IsSimpleValue(value))
        {
            UsedStructure = true;
            return new DotNode(value, root);
        }

        if (_integral > 0 && IsFactor(value) && rest.All(IsFactor))
        {
            UsedStructure = true;
            return new ImplicitProductNode([value, .. rest]);
        }

        throw new ShorthandSyntaxException();
    }

    private static bool IsFactor(MathNode node) =>
        node is NumberNode or VariableNode or ConstantNode or GroupNode or PowerNode or SubscriptNode or RootNode
            or AbsoluteNode or FunctionNode or AppliedNode or CoefficientNode or AccentNode;

    private static bool IsSimpleValue(MathNode node) =>
        node is NumberNode or VariableNode or ConstantNode or GroupNode
        || node is CoefficientNode { Term: VariableNode };

    private static MathNode Head(MathNode node) => node switch
    {
        PowerNode power => Head(power.Base),
        SubscriptNode subscript => Head(subscript.Base),
        FactorialNode factorial => Head(factorial.Value),
        _ => node
    };

    private bool StartsPrimary(int index)
    {
        var token = tokens[index];
        return token.Kind switch
        {
            ShorthandTokenKind.Number or ShorthandTokenKind.Letter => true,
            ShorthandTokenKind.Symbol => token.Text == "(",
            _ => token.Concept!.Role is MathConceptRole.Variable or MathConceptRole.Constant or MathConceptRole.Prefix
                     or MathConceptRole.Function or MathConceptRole.Function2 or MathConceptRole.BigOperator
                     or MathConceptRole.Limit or MathConceptRole.Integral or MathConceptRole.Statistic or MathConceptRole.Distribution
                 || IsFunctionForm(index)
        };
    }

    /// <summary>choose(4,2), subset(A,B): an infix/relation word used as a two-argument function.</summary>
    private bool IsFunctionForm(int index)
    {
        if (index + 1 >= tokens.Count || tokens[index].Concept is not { HasFunctionForm: true } || !tokens[index + 1].IsSymbol("(")) return false;
        var depth = 0;
        for (var position = index + 1; position < tokens.Count; position++)
        {
            if (tokens[position].IsSymbol("(")) depth++;
            else if (tokens[position].IsSymbol(")") && --depth == 0) return false;
            else if (depth == 1 && tokens[position].IsSymbol(",")) return true;
        }

        return false;
    }

    private static bool IsPowerOperator(ShorthandToken token) =>
        token.IsSymbol("^") || token.IsConcept(MathConceptRole.Infix) && token.Concept!.Precedence == MathVocabulary.PowerPrecedence;

    private MathNode Power() => ApplyPower(Postfix());

    private MathNode ApplyPower(MathNode value)
    {
        if (Peek() is not { } token || !IsPowerOperator(token)) return value;
        _position++;
        var exponent = Operand();
        if (Peek() is { } next && IsPowerOperator(next)) throw new ShorthandSyntaxException(); // x^2^3
        UsedStructure = true;
        return new PowerNode(value, exponent);
    }

    private MathNode Postfix() => ApplySuffix(ApplySubscript(Primary()));

    /// <summary>x_1 (Medium), and a Hebrew index name right after a variable: איקסאי = x_i.</summary>
    private MathNode ApplySubscript(MathNode value)
    {
        if (value is VariableNode && Peek() is { IsHebrew: true } index && index.IsConcept(MathConceptRole.Variable)
            && index.Concept!.Id is "i" or "k" or "n")
        {
            _position++;
            UsedStructure = true;
            return new SubscriptNode(value, new VariableNode(index.Concept.Latex, true));
        }

        if (Peek() is { } underscore && underscore.IsSymbol("_"))
        {
            _position++;
            UsedMedium = true;
            return new SubscriptNode(value, Operand());
        }

        return value;
    }

    private MathNode ApplySuffix(MathNode value)
    {
        if (Peek() is not { } token) return value;
        if (token.IsSymbol("!"))
        {
            _position++;
            UsedMedium = true;
            return new FactorialNode(value);
        }

        if (!token.IsConcept(MathConceptRole.Postfix)) return value;
        _position++;
        var concept = token.Concept!;
        if (concept.Confidence == MathConfidence.Medium) UsedMedium = true;
        else UsedStructure = true;
        return concept.Id switch
        {
            "square" => new PowerNode(value, new NumberNode("2")),
            "cube" => new PowerNode(value, new NumberNode("3")),
            "complement" => new PowerNode(value, new VariableNode("c", false)),
            "hat" or "hatEnglish" or "barEnglish" => value is VariableNode or ConstantNode
                ? new AccentNode(concept.Latex, value)
                : throw new ShorthandSyntaxException(),
            _ => new FactorialNode(value)
        };
    }

    /// <summary>A simple value or a parenthesised group: what an operator may take without parentheses.</summary>
    private MathNode Operand()
    {
        var token = Take();
        switch (token.Kind)
        {
            case ShorthandTokenKind.Number:
                return new NumberNode(token.Text);
            case ShorthandTokenKind.Letter:
                return new VariableNode(token.Text, false);
            case ShorthandTokenKind.Concept when token.Concept!.Role == MathConceptRole.Variable:
                return new VariableNode(token.Concept.Latex, true);
            case ShorthandTokenKind.Concept when token.Concept!.Role == MathConceptRole.Constant:
                return new ConstantNode(token.Concept.Latex);
            case ShorthandTokenKind.Concept when IsHebrewP(token):
                return _integralBounds > 0 ? new ConstantNode(@"\pi") : new VariableNode("p", false);
            case ShorthandTokenKind.Symbol when token.Text == "{" && _integral > 0:
            {
                _groupDepth++;
                var inner = Relation();
                _groupDepth--;
                Expect("}");
                return new GroupNode(inner);
            }
            case ShorthandTokenKind.Symbol when token.Text == "(":
                _position--;
                return Group();
            case var _ when IsMinus(token):
                return new NegativeNode(Operand());
            default:
                throw new ShorthandSyntaxException();
        }
    }

    // "פי" without an argument is the variable p (np, p²).
    private static bool IsHebrewP(ShorthandToken token) =>
        token.IsConcept("probability") && token.IsHebrew && MathVocabulary.HebrewKey(token.Text) == "פי";

    private GroupNode Group()
    {
        Expect("(");
        _groupDepth++;
        var inner = Relation();
        _groupDepth--;
        Expect(")");
        return new GroupNode(inner);
    }

    private List<MathNode> Arguments(Func<MathNode>? argument = null, string open = "(", string close = ")")
    {
        argument ??= Relation;
        Expect(open);
        _groupDepth++;
        var stop = _stopAtOf;
        _stopAtOf = 0; // inside brackets "של" is glue again
        var arguments = new List<MathNode> { argument() };
        while (Peek() is { } comma && comma.IsSymbol(","))
        {
            _position++;
            arguments.Add(argument());
        }

        _stopAtOf = stop;
        _groupDepth--;
        Expect(close);
        return arguments;
    }

    private MathNode Primary()
    {
        if (Peek() is not { } token) throw new ShorthandSyntaxException();

        // P(…), E[…] and E(…) written with Latin letters; N(0,1) right after ∼.
        if (token.Kind == ShorthandTokenKind.Letter && _position + 1 < tokens.Count)
        {
            var next = tokens[_position + 1];
            if (token.Text == "P" && next.IsSymbol("(") || token.Text == "E" && (next.IsSymbol("(") || next.IsSymbol("[")))
            {
                _position++;
                return Statistic(MathVocabulary.Default.Concept(token.Text == "P" ? "probability" : "expectation"), token);
            }

            if (_integral > 0 && next.IsSymbol("("))
            {
                _position++;
                var arguments = Arguments();
                if (arguments.Count != 1) throw new ShorthandSyntaxException();
                UsedStructure = true;
                return new AppliedNode(token.Text, arguments[0]);
            }

            if (_afterSim > 0 && char.IsAsciiLetterUpper(token.Text[0]) && next.IsSymbol("("))
            {
                _position++;
                UsedStructure = true;
                return new DistributionNode(token.Text, Arguments());
            }
        }

        if (token.Kind != ShorthandTokenKind.Concept || token.Concept!.Role is MathConceptRole.Variable or MathConceptRole.Constant || IsMinus(token))
            return token.IsSymbol("(") ? Group() : Operand();

        var concept = token.Concept!;
        // X∼Exp(λ): after ∼, "Exp" is the exponential distribution, not the function exp.
        if (_afterSim > 0 && concept.Id == "exp" && _position + 1 < tokens.Count && tokens[_position + 1].IsSymbol("("))
        {
            _position++;
            return Distribution(MathVocabulary.Default.Concept("exponential"));
        }

        if (IsFunctionForm(_position))
        {
            _position++;
            var pair = Arguments();
            if (pair.Count != 2) throw new ShorthandSyntaxException();
            UsedStructure = true;
            return concept.Id == "binomial" ? new BinomialNode(pair[0], pair[1]) : new BinaryNode(concept.Latex, pair[0], pair[1]);
        }

        _position++;
        switch (concept.Role)
        {
            case MathConceptRole.Prefix when concept.Id == "mean":
                UsedStructure = true;
                return new AccentNode(concept.Latex, Operand());

            case MathConceptRole.Prefix when concept.Id == "ePower":
                UsedStructure = true;
                return new PowerNode(new VariableNode("e", false), Operand());

            case MathConceptRole.Prefix:
            {
                UsedStructure = true;
                if (Peek() is { } open && open.IsSymbol("("))
                {
                    var arguments = Arguments();
                    return (concept.Id, arguments.Count) switch
                    {
                        ("sqrt", 1) => new RootNode(arguments[0], null, true),
                        ("sqrt", 2) => new RootNode(arguments[1], arguments[0], true),
                        ("abs", 1) => new AbsoluteNode(arguments[0]),
                        _ => throw new ShorthandSyntaxException()
                    };
                }

                var operand = Operand();
                return concept.Id == "sqrt" ? new RootNode(operand, null, true) : new AbsoluteNode(operand);
            }

            case MathConceptRole.Function:
            {
                if (Peek() is { } open && open.IsSymbol("("))
                {
                    var arguments = Arguments();
                    if (arguments.Count != 1) throw new ShorthandSyntaxException();
                    UsedStructure = true;
                    return concept.Id == "cardinality"
                        ? new AbsoluteNode(arguments[0])
                        : new FunctionNode(concept.Latex, arguments[0], false);
                }

                // Inside an integral, sin x and ln x take a bare variable (sinxdx). A power right
                // after it (sinx^2: sin(x²) or (sin x)²?) is left for the user to parenthesise.
                if (_integral > 0 && concept.AllowsBareNumber && Peek() is { } bare
                    && (bare.Kind == ShorthandTokenKind.Letter || bare.IsConcept(MathConceptRole.Variable)))
                {
                    var argument = Operand();
                    if (Peek() is { } power && IsPowerOperator(power)) throw new ShorthandSyntaxException();
                    UsedStructure = true;
                    return new FunctionNode(concept.Latex, argument, true);
                }

                // sin30: a real reading, but "cost", "sine" and "logo" must stay words.
                if (!concept.AllowsBareNumber || Peek() is not { Kind: ShorthandTokenKind.Number } number) throw new ShorthandSyntaxException();
                _position++;
                UsedMedium = true;
                return new FunctionNode(concept.Latex, new NumberNode(number.Text), true);
            }

            case MathConceptRole.Function2:
            {
                var arguments = Arguments();
                if (arguments.Count != 2) throw new ShorthandSyntaxException();
                if (concept.Confidence == MathConfidence.Medium) UsedMedium = true;
                else UsedStructure = true;
                return concept.Id switch
                {
                    "frac" => new FractionNode(arguments[0], arguments[1]),
                    "root" => new RootNode(arguments[1], arguments[0], false),
                    _ => new BinaryNode(concept.Latex, arguments[0], arguments[1])
                };
            }

            case MathConceptRole.BigOperator:
                return BigOperator(concept, token.IsHebrew);
            case MathConceptRole.Limit:
                return Limit();
            case MathConceptRole.Integral:
                return Integral(token.IsHebrew);
            case MathConceptRole.Statistic:
                return Statistic(concept, token);
            case MathConceptRole.Distribution:
                return Distribution(concept);
            default:
                throw new ShorthandSyntaxException();
        }
    }

    // ------------------------------------------------------------------ Σ Π lim ∫

    /// <summary>
    /// Σ / Π [מ…|k=1] [עד n] [של] body. After "של" the body is a whole sum (printed in
    /// parentheses when it has + or −); without it, one product. English "sum"/"product"
    /// need bounds, "of" or a parenthesised body ("sumo", "products" stay words).
    /// </summary>
    private MathNode BigOperator(MathConcept concept, bool hebrew)
    {
        var (lower, upper, bounded) = Bounds(allowAssignment: true);
        MathNode? body = null;
        var explicitBody = TakeOf();
        if (explicitBody) body = Sum();
        else if (Peek() is not null && StartsPrimary(_position)) body = Product();
        if (!bounded && body is null) throw new ShorthandSyntaxException();
        if (!hebrew && !bounded && !explicitBody && body is not GroupNode) throw new ShorthandSyntaxException();
        UsedStructure = true;
        return new BigOperatorNode(concept.Latex, lower, upper, body);
    }

    private (MathNode? Lower, MathNode? Upper, bool Bounded) Bounds(bool allowAssignment, bool bareLower = false)
    {
        MathNode? lower = null, upper = null;
        var bounded = false;
        _stopAtOf++;
        try
        {
            if (PeekKeyword("from"))
            {
                _position++;
                lower = Bound();
                bounded = true;
            }
            else if (allowAssignment && StartsAssignment())
            {
                lower = Bound();
                bounded = true;
            }
            else if (bareLower && BareLowerBoundAhead())
            {
                lower = Power();
                bounded = true;
            }

            if (PeekKeyword("upTo"))
            {
                _position++;
                upper = OfAhead() ? Sum() : Power();
                bounded = true;
            }
        }
        finally
        {
            _stopAtOf--;
        }

        return (lower, upper, bounded);
    }

    // ∫0עד1, int0to1: a simple value right before "עד"/"to" is the lower bound.
    private bool BareLowerBoundAhead()
    {
        if (Peek() is null) return false;
        var index = _position;
        if (IsMinus(tokens[index])) index++;
        if (index >= tokens.Count) return false;
        var value = tokens[index];
        var simple = value.Kind is ShorthandTokenKind.Number or ShorthandTokenKind.Letter
            || value.IsConcept(MathConceptRole.Variable) || value.IsConcept(MathConceptRole.Constant) || IsHebrewP(value);
        var next = NextWordIndex(index + 1);
        return simple && next < tokens.Count && tokens[next].IsConcept("upTo");
    }

    // ∫_a^b, ∫^b_a: limits written as in LaTeX, each a value or a {group}.
    private (MathNode? Lower, MathNode? Upper, bool Bounded)? ScriptBounds()
    {
        if (Peek() is not { } first || !(first.IsSymbol("_") || first.IsSymbol("^"))) return null;
        MathNode? lower = null, upper = null;
        for (var script = 0; script < 2 && Peek() is { } token && (token.IsSymbol("_") || token.IsSymbol("^")); script++)
        {
            _position++;
            if (token.IsSymbol("_")) lower = lower is null ? Operand() : throw new ShorthandSyntaxException();
            else upper = upper is null ? Operand() : throw new ShorthandSyntaxException();
        }

        return (lower, upper, true);
    }

    // k=1: a variable, then "=" or "שווה".
    private bool StartsAssignment()
    {
        if (Peek() is not { } token || !(token.Kind == ShorthandTokenKind.Letter || token.IsConcept(MathConceptRole.Variable))) return false;
        var next = NextWordIndex(_position + 1);
        return next < tokens.Count && (tokens[next].IsSymbol("=") || tokens[next].IsConcept("equals"));
    }

    private MathNode Bound()
    {
        var left = Sum();
        if (Peek() is not { } token || !(token.IsSymbol("=") || token.IsConcept("equals"))) return left;
        _position++;
        return new BinaryNode("=", left, Sum());
    }

    /// <summary>lim: a variable, שואף ל / → / to, a target, then [של] a body.</summary>
    private MathNode Limit()
    {
        var variable = Operand();
        if (!(PeekKeyword("tendsTo") || PeekKeyword("upTo") || Peek() is { } arrow && (arrow.IsSymbol("->") || arrow.IsSymbol("→"))))
            throw new ShorthandSyntaxException();
        _position++;
        MathNode target;
        _stopAtOf++;
        try
        {
            target = OfAhead() ? Sum() : Power();
        }
        finally
        {
            _stopAtOf--;
        }

        MathNode body;
        if (TakeOf()) body = Sum();
        else if (Peek() is not null && StartsPrimary(_position)) body = Product();
        else throw new ShorthandSyntaxException();
        UsedStructure = true;
        return new LimitNode(variable, target, body);
    }

    /// <summary>
    /// ∫ [מ a | a] [עד b] [של] body [dx], or with written limits ∫_a^b (either order, braces
    /// allowed). English "int" needs bounds, "of" or a differential. An integral with a
    /// differential or bounds is unmistakably math, so the Medium readings inside it (2x, 1/x)
    /// do not lower its confidence.
    /// </summary>
    private MathNode Integral(bool hebrew)
    {
        var medium = UsedMedium;
        _integral++;
        try
        {
            var node = IntegralParts(hebrew);
            if (node is IntegralNode { Differential: not null } or IntegralNode { Lower: not null } or IntegralNode { Upper: not null })
                UsedMedium = medium;
            return node;
        }
        finally
        {
            _integral--;
        }
    }

    private IntegralNode IntegralParts(bool hebrew)
    {
        MathNode? lower, upper;
        bool bounded;
        _integralBounds++;
        try
        {
            (lower, upper, bounded) = ScriptBounds() ?? Bounds(allowAssignment: false, bareLower: true);
        }
        finally
        {
            _integralBounds--;
        }

        var explicitBody = TakeOf();
        var body = Peek() is not null && StartsPrimary(_position) || Peek() is { } sign && IsMinus(sign) ? Sum() : null;
        string? differential = null;
        if (Peek() is { } token && token.IsConcept(MathConceptRole.Differential))
        {
            _position++;
            differential = token.Concept!.Latex;
        }

        if (body is null && differential is null) throw new ShorthandSyntaxException();
        if (!hebrew && !bounded && !explicitBody && differential is null) throw new ShorthandSyntaxException();
        UsedStructure = true;
        return new IntegralNode(lower, upper, body, differential);
    }

    // ------------------------------------------------------------------ P E Var Cov, distributions

    /// <summary>
    /// P, E, Var, Cov. In parentheses (E also in brackets) the argument is anything, and
    /// P(…) may hold "בתנאי"/"|". Hebrew may also write it compactly right after the word:
    /// E and Var take one value with its powers ("תוחלתאיקסבריבוע" = E[X²]; "כולו" closes it
    /// first: "תוחלתאיקסכולובריבוע" = (E[X])²); P takes an event with at most one relation and
    /// a condition, and no arithmetic (so P(A)+P(B) and P(A∩B)/P(B) read as written).
    /// English names need parentheses ("vary", "cove" stay words).
    /// </summary>
    private MathNode Statistic(MathConcept concept, ShorthandToken word)
    {
        var id = concept.Id;
        if (Peek() is { } open && (open.IsSymbol("(") || id == "expectation" && open.IsSymbol("[")))
        {
            var arguments = open.IsSymbol("[")
                ? Arguments(Relation, "[", "]")
                : Arguments(id == "probability" ? FullEvent : Relation);
            if (arguments.Count != (id == "covariance" ? 2 : 1)) throw new ShorthandSyntaxException();
            UsedStructure = true;
            return new StatisticNode(id, arguments);
        }

        if (!word.IsHebrew) throw new ShorthandSyntaxException();
        var starts = Peek() is not null && StartsPrimary(_position);
        switch (id)
        {
            case "probability":
                if (!starts)
                    return !IsHebrewP(word) ? throw new ShorthandSyntaxException()
                        : _integralBounds > 0 ? new ConstantNode(@"\pi") : new VariableNode("p", false);
                UsedStructure = true;
                return new StatisticNode(id, [CompactEvent()]);

            case "covariance":
            {
                if (!starts) throw new ShorthandSyntaxException();
                var first = Power();
                if (Peek() is not { } and || !(and.IsSymbol(",") || and.IsConcept("and"))) throw new ShorthandSyntaxException();
                _position++;
                UsedStructure = true;
                return new StatisticNode(id, [first, Power()]);
            }

            default:
            {
                if (!starts) throw new ShorthandSyntaxException();
                var argument = ApplySubscript(Primary());
                // תוחלתשל2איקס: a coefficient belongs to its variable, E[2X].
                if (argument is NumberNode number && Peek() is { } variable
                    && (variable.Kind == ShorthandTokenKind.Letter || variable.IsConcept(MathConceptRole.Variable)))
                    argument = new CoefficientNode(number, ApplySubscript(Primary()));
                if (PeekKeyword("whole")) _position++;
                else argument = ApplyPower(ApplySuffix(argument));
                UsedStructure = true;
                return new StatisticNode(id, [argument]);
            }
        }
    }

    /// <summary>Inside P(…): an event, optionally "| condition".</summary>
    private MathNode FullEvent()
    {
        var main = Relation();
        if (Peek() is not { } given || !IsGiven(given)) return main;
        _position++;
        return new BinaryNode(@"\mid", main, Relation());
    }

    /// <summary>P written compactly: A∩B, X=k, A|B, X=1|Y=2 — one relation per side, no arithmetic.</summary>
    private MathNode CompactEvent()
    {
        var main = EventSide();
        var hadRelation = false;
        if (RelationAllowedIn(main) && RelationOperator(Peek()) is { } relation)
        {
            _position++;
            main = new BinaryNode(relation, main, Power());
            hadRelation = true;
        }

        if (Peek() is not { } given || !IsGiven(given)) return main;
        _position++;
        var condition = EventSide();
        if (hadRelation && RelationOperator(Peek()) is { } conditionRelation)
        {
            _position++;
            condition = new BinaryNode(conditionRelation, condition, Power());
        }

        return new BinaryNode(@"\mid", main, condition);
    }

    private MathNode EventSide()
    {
        var left = Power();
        string? operation = null;
        while (Peek() is { } token && IsSetOperator(token))
        {
            if (operation is not null && operation != token.Concept!.Latex) throw new ShorthandSyntaxException();
            operation = token.Concept!.Latex;
            _position++;
            left = new BinaryNode(operation, left, Power());
            UsedStructure = true;
        }

        return left;
    }

    // An event named A–E is compared outside P: P(A)=0.3, not P(A=0.3). A random variable (X, איקס) is compared inside.
    private static bool RelationAllowedIn(MathNode side) =>
        side is not VariableNode { IsHebrewName: false, Latex: [>= 'A' and <= 'E'] }
        && side is not BinaryNode { Operator: @"\cup" or @"\cap" or @"\setminus" };

    private static bool IsGiven(ShorthandToken token) => token.IsSymbol("|") || token.IsConcept("given");

    /// <summary>A distribution: name, then (params) or "עם" params separated by "ו" or ",".</summary>
    private MathNode Distribution(MathConcept concept)
    {
        List<MathNode>? parameters = null;
        if (Peek() is { } open && open.IsSymbol("("))
        {
            parameters = Arguments();
        }
        else if (PeekKeyword("with"))
        {
            _position++;
            parameters = [];
            while (true)
            {
                // "עם תוחלת μ ושונות σ²": the parameter's name is a label.
                if (Peek() is { } label && (label.IsConcept("expectation") || label.IsConcept("variance"))
                    && NextWordIndex(_position + 1) is var next && next < tokens.Count && StartsPrimary(next))
                    _position++;
                parameters.Add(Power());
                if (Peek() is not { } separator || !(separator.IsSymbol(",") || separator.IsConcept("and"))) break;
                _position++;
            }
        }

        if (parameters is null && _afterSim == 0) UsedMedium = true; // a lone "נורמלי" is a word
        else UsedStructure = true;
        return new DistributionNode(concept.Latex, parameters);
    }
}

internal sealed class ShorthandSyntaxException : Exception;

/// <summary>
/// Canonical LaTeX: braces always, \left…\right for printed groups and |x|, \cdot for
/// products, spaces around binary operators, and only commands verified with WpfMath 2.1.0.
/// Inside P, E, Var, Cov and before ∼, the spoken variables איקס/וואי/זד/דאבליו are random
/// variables and print in capitals (X ∼ N, P(X=k)); with an index (x_i) they stay values.
/// </summary>
internal static class MathLatexPrinter
{
    public static string Print(MathNode node) => Print(node, false);

    private static string Print(MathNode node, bool random) => node switch
    {
        NumberNode number => number.Text,
        VariableNode { IsHebrewName: true, Latex: "x" or "y" or "z" or "w" } variable when random => variable.Latex.ToUpperInvariant(),
        VariableNode variable => variable.Latex,
        ConstantNode constant => constant.Latex,
        GroupNode group => @"\left(" + Print(group.Inner, random) + @"\right)",
        PowerNode power => Base(power.Base, random) + "^{" + Bare(power.Exponent, random) + "}",
        SubscriptNode subscript => Base(subscript.Base, false) + "_{" + Bare(subscript.Index, false) + "}",
        FactorialNode factorial => Base(factorial.Value, random) + "!",
        RootNode { Degree: null } root => @"\sqrt{" + Bare(root.Value, random) + "}",
        RootNode root => @"\sqrt[" + Bare(root.Degree!, random) + "]{" + Bare(root.Value, random) + "}",
        AbsoluteNode absolute => @"\left|" + Bare(absolute.Value, random) + @"\right|",
        FractionNode fraction => @"\frac{" + Bare(fraction.Numerator, random) + "}{" + Bare(fraction.Denominator, random) + "}",
        BinomialNode binomial => @"\binom{" + Bare(binomial.Top, random) + "}{" + Bare(binomial.Bottom, random) + "}",
        FunctionNode { BareNumber: true } function => function.Command + " " + Print(function.Argument, random),
        AppliedNode applied => applied.Name + @"\left(" + Bare(applied.Argument, random) + @"\right)",
        ImplicitProductNode product => string.Join(" ", product.Factors.Select(factor => Print(factor, random))),
        FunctionNode function => function.Command + @"\left(" + Bare(function.Argument, random) + @"\right)",
        CoefficientNode coefficient => coefficient.Number.Text + Print(coefficient.Term, random),
        DotNode dot => Print(dot.Left, random) + @" \cdot " + Print(dot.Right, random),
        BinaryNode { Operator: @"\sim" } distributed => Print(distributed.Left, true) + @" \sim " + Print(distributed.Right, random),
        BinaryNode binary => Print(binary.Left, random) + " " + binary.Operator + " " + Print(binary.Right, random),
        NegativeNode negative => "-" + (negative.Value is BinaryNode { Operator: "+" or "-" or @"\pm" }
            ? @"\left(" + Print(negative.Value, random) + @"\right)"
            : Print(negative.Value, random)),
        AccentNode accent => accent.Command + "{" + Bare(accent.Value, random) + "}",
        BigOperatorNode big => big.Command + Limits(big.Lower, big.Upper) + (big.Body is null ? "" : " " + Body(big.Body, random)),
        LimitNode limit => @"\lim_{" + Print(limit.Variable, false) + @" \to " + Print(limit.Target, false) + "} " + Body(limit.Body, random),
        IntegralNode integral => @"\int" + Limits(integral.Lower, integral.Upper)
                                 + (integral.Body is null ? "" : " " + Print(integral.Body, random))
                                 + (integral.Differential is null ? "" : @" \, " + integral.Differential),
        StatisticNode { Id: "expectation" } statistic => @"E\left[" + Bare(statistic.Arguments[0], true) + @"\right]",
        StatisticNode { Id: "probability" } statistic => @"P\left(" + Bare(statistic.Arguments[0], true) + @"\right)",
        StatisticNode { Id: "variance" } statistic => @"\mathrm{Var}\left(" + Bare(statistic.Arguments[0], true) + @"\right)",
        StatisticNode statistic => @"\mathrm{Cov}\left(" + string.Join(", ", statistic.Arguments.Select(argument => Bare(argument, true))) + @"\right)",
        DistributionNode { Parameters: null } distribution => distribution.Name,
        DistributionNode distribution => distribution.Name + @"\left(" + string.Join(", ", distribution.Parameters.Select(parameter => Bare(parameter, random))) + @"\right)",
        _ => throw new InvalidOperationException(node.GetType().Name)
    };

    private static string Limits(MathNode? lower, MathNode? upper) =>
        (lower is null ? "" : "_{" + Bare(lower, false) + "}") + (upper is null ? "" : "^{" + Bare(upper, false) + "}");

    // The body of Σ, Π or lim that is itself a sum is parenthesised: \sum (k + 1).
    private static string Body(MathNode body, bool random) => body is BinaryNode { Operator: "+" or "-" or @"\pm" }
        ? @"\left(" + Print(body, random) + @"\right)"
        : Print(body, random);

    // Delimiting arguments ({…}, \sqrt{…}) already group: parentheses typed for grouping
    // are not printed there.
    private static string Bare(MathNode node, bool random) => node is GroupNode group ? Print(group.Inner, random) : Print(node, random);

    // A power, subscript or factorial base that is not atomic is parenthesised.
    private static string Base(MathNode node, bool random) => node is NumberNode or VariableNode or ConstantNode or GroupNode
        or FunctionNode { BareNumber: false } or RootNode or AbsoluteNode or AccentNode or AppliedNode
        ? Print(node, random)
        : @"\left(" + Print(node, random) + @"\right)";
}
