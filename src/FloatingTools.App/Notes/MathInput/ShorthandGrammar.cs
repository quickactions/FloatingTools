using System.Text;

namespace FloatingTools.App.Notes.MathInput;

internal enum ShorthandTokenKind { Number, Letter, Concept, Symbol }

internal readonly record struct ShorthandToken(ShorthandTokenKind Kind, string Text, MathConcept? Concept = null)
{
    public bool IsSymbol(string symbol) => Kind == ShorthandTokenKind.Symbol && Text == symbol;
    public bool IsConcept(MathConceptRole role) => Kind == ShorthandTokenKind.Concept && Concept!.Role == role;
}

/// <summary>
/// Splits a normalized token into numbers, Latin letters, vocabulary forms and symbols.
/// Hebrew must be fully covered by vocabulary forms (so ordinary Hebrew words fail);
/// Latin runs take the longest English form at each position, else one letter.
/// </summary>
internal static class ShorthandLexer
{
    private static readonly string[] Symbols = ["<=", ">=", "!=", "(", ")", ",", "^", "_", "!", "/", "*", "·", "×", "+", "-", "=", "<", ">", "≤", "≥", "≠"];

    public static List<ShorthandToken>? Tokenize(string text, MathVocabulary vocabulary)
    {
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
                if (!HebrewRun(text[index..end], vocabulary, tokens)) return null;
                index = end;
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
                tokens.Add(new ShorthandToken(ShorthandTokenKind.Concept, run.Substring(index, length), concept));
                index += length;
                matched = true;
                break;
            }

            if (matched) continue;
            tokens.Add(new ShorthandToken(ShorthandTokenKind.Letter, run[index].ToString()));
            index++;
        }
    }

    private static bool HebrewRun(string run, MathVocabulary vocabulary, List<ShorthandToken> tokens)
    {
        for (var index = 0; index < run.Length;)
        {
            var matched = false;
            for (var length = Math.Min(vocabulary.LongestHebrew, run.Length - index); length >= 1; length--)
            {
                if (vocabulary.FindHebrew(run.Substring(index, length)) is not { } concept) continue;
                tokens.Add(new ShorthandToken(ShorthandTokenKind.Concept, run.Substring(index, length), concept));
                index += length;
                matched = true;
                break;
            }

            if (!matched) return false; // leftover Hebrew: an ordinary word, not math
        }

        return true;
    }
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

/// <summary>
/// Recursive descent over the tokens. Precedence, loosest first: relation (=, ∈, ⊆; never
/// chained), set operations (∪ or ∩; the same one may repeat, mixing needs parentheses),
/// + −, ·, fraction/binomial (never chained), juxtaposition (only the approved shapes),
/// power (never chained), postfix, primary. Every rule records whether it is a structural
/// High construct or a Medium one; anything else makes the whole input not understood.
/// </summary>
internal sealed class ShorthandParser(List<ShorthandToken> tokens)
{
    private int _position;
    private int _groupDepth;

    public bool UsedStructure { get; private set; }
    public bool UsedMedium { get; private set; }

    public MathNode? ParseAll()
    {
        try
        {
            var node = Relation();
            return _position == tokens.Count ? node : null;
        }
        catch (ShorthandSyntaxException)
        {
            return null;
        }
    }

    private ShorthandToken? Peek(int offset = 0) =>
        _position + offset < tokens.Count ? tokens[_position + offset] : null;

    private ShorthandToken Take() => _position < tokens.Count ? tokens[_position++] : throw new ShorthandSyntaxException();

    private void Expect(string symbol)
    {
        if (Peek() is not { } token || !token.IsSymbol(symbol)) throw new ShorthandSyntaxException();
        _position++;
    }

    private static readonly Dictionary<string, string> RelationSymbols = new()
    {
        ["="] = "=", ["<"] = "<", [">"] = ">", ["<="] = @"\le", [">="] = @"\ge", ["!="] = @"\ne", ["≤"] = @"\le", ["≥"] = @"\ge", ["≠"] = @"\ne"
    };

    private MathNode Relation()
    {
        var left = SetExpression();
        if (RelationOperator(Peek()) is not { } relation) return left;
        _position++;
        var right = SetExpression();
        if (RelationOperator(Peek()) is not null) throw new ShorthandSyntaxException(); // a = b = c
        return new BinaryNode(relation, left, right);
    }

    private string? RelationOperator(ShorthandToken? token)
    {
        if (token is not { } current) return null;
        if (current.Kind == ShorthandTokenKind.Symbol && RelationSymbols.TryGetValue(current.Text, out var symbol)) return symbol;
        if (!current.IsConcept(MathConceptRole.Relation) || IsFunctionForm(_position)) return null;
        if (current.Concept!.Id != "equals") UsedStructure = true;
        return current.Concept.Latex;
    }

    private MathNode SetExpression()
    {
        var left = Sum();
        string? operation = null;
        while (Peek() is { } token && token.IsConcept(MathConceptRole.Infix) && token.Concept!.Precedence == MathVocabulary.SetPrecedence)
        {
            if (operation is not null && operation != token.Concept.Latex) throw new ShorthandSyntaxException(); // ∪ with ∩
            operation = token.Concept.Latex;
            _position++;
            left = new BinaryNode(operation, left, Sum());
            UsedStructure = true;
        }

        return left;
    }

    private MathNode Sum()
    {
        var left = Product();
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
        : token.IsConcept(MathConceptRole.Arithmetic) && token.Concept!.Id is "plus" or "minus" ? token.Concept.Latex
        : null;

    private MathNode Product()
    {
        var left = FractionTerm();
        while (Peek() is { } token && (token.IsSymbol("*") || token.IsSymbol("·") || token.IsSymbol("×")
                   || token.IsConcept(MathConceptRole.Arithmetic) && token.Concept!.Id == "times"))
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

        throw new ShorthandSyntaxException();
    }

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
                     or MathConceptRole.Function or MathConceptRole.Function2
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

    private MathNode Power()
    {
        var value = Postfix();
        if (Peek() is not { } token || !(token.IsSymbol("^") || token.IsConcept(MathConceptRole.Infix) && token.Concept!.Precedence == MathVocabulary.PowerPrecedence))
            return value;
        _position++;
        var exponent = Operand();
        if (Peek() is { } next && (next.IsSymbol("^") || next.IsConcept(MathConceptRole.Infix) && next.Concept!.Precedence == MathVocabulary.PowerPrecedence))
            throw new ShorthandSyntaxException(); // x^2^3
        UsedStructure = true;
        return new PowerNode(value, exponent);
    }

    private MathNode Postfix()
    {
        var value = Primary();
        if (Peek() is { } underscore && underscore.IsSymbol("_"))
        {
            _position++;
            value = new SubscriptNode(value, Operand());
            UsedMedium = true;
        }

        if (Peek() is not { } token) return value;
        if (token.IsSymbol("!"))
        {
            _position++;
            UsedMedium = true;
            return new FactorialNode(value);
        }

        if (!token.IsConcept(MathConceptRole.Postfix)) return value;
        _position++;
        UsedStructure = true;
        return token.Concept!.Id switch
        {
            "square" => new PowerNode(value, new NumberNode("2")),
            "cube" => new PowerNode(value, new NumberNode("3")),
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
            case ShorthandTokenKind.Symbol when token.Text == "(":
                _position--;
                return Group();
            default:
                throw new ShorthandSyntaxException();
        }
    }

    private GroupNode Group()
    {
        Expect("(");
        _groupDepth++;
        var inner = Relation();
        _groupDepth--;
        Expect(")");
        return new GroupNode(inner);
    }

    private List<MathNode> Arguments()
    {
        Expect("(");
        _groupDepth++;
        var arguments = new List<MathNode> { Relation() };
        while (Peek() is { } comma && comma.IsSymbol(","))
        {
            _position++;
            arguments.Add(Relation());
        }

        _groupDepth--;
        Expect(")");
        return arguments;
    }

    private MathNode Primary()
    {
        if (Peek() is not { } token) throw new ShorthandSyntaxException();
        if (token.Kind != ShorthandTokenKind.Concept || token.Concept!.Role is MathConceptRole.Variable or MathConceptRole.Constant)
            return token.IsSymbol("(") ? Group() : Operand();

        var concept = token.Concept!;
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

            default:
                throw new ShorthandSyntaxException();
        }
    }
}

internal sealed class ShorthandSyntaxException : Exception;

/// <summary>
/// Canonical LaTeX: braces always, \left…\right for printed groups and |x|, \cdot for
/// products, spaces around binary operators, and only commands verified with WpfMath 2.1.0.
/// </summary>
internal static class MathLatexPrinter
{
    public static string Print(MathNode node) => node switch
    {
        NumberNode number => number.Text,
        VariableNode variable => variable.Latex,
        ConstantNode constant => constant.Latex,
        GroupNode group => @"\left(" + Print(group.Inner) + @"\right)",
        PowerNode power => Base(power.Base) + "^{" + Bare(power.Exponent) + "}",
        SubscriptNode subscript => Base(subscript.Base) + "_{" + Bare(subscript.Index) + "}",
        FactorialNode factorial => Base(factorial.Value) + "!",
        RootNode { Degree: null } root => @"\sqrt{" + Bare(root.Value) + "}",
        RootNode root => @"\sqrt[" + Bare(root.Degree!) + "]{" + Bare(root.Value) + "}",
        AbsoluteNode absolute => @"\left|" + Bare(absolute.Value) + @"\right|",
        FractionNode fraction => @"\frac{" + Bare(fraction.Numerator) + "}{" + Bare(fraction.Denominator) + "}",
        BinomialNode binomial => @"\binom{" + Bare(binomial.Top) + "}{" + Bare(binomial.Bottom) + "}",
        FunctionNode { BareNumber: true } function => function.Command + " " + Print(function.Argument),
        FunctionNode function => function.Command + @"\left(" + Bare(function.Argument) + @"\right)",
        CoefficientNode coefficient => coefficient.Number.Text + Print(coefficient.Term),
        DotNode dot => Print(dot.Left) + @" \cdot " + Print(dot.Right),
        BinaryNode binary => Print(binary.Left) + " " + binary.Operator + " " + Print(binary.Right),
        _ => throw new InvalidOperationException(node.GetType().Name)
    };

    // Delimiting arguments ({…}, \sqrt{…}) already group: parentheses typed for grouping
    // are not printed there.
    private static string Bare(MathNode node) => node is GroupNode group ? Print(group.Inner) : Print(node);

    // A power, subscript or factorial base that is not atomic is parenthesised.
    private static string Base(MathNode node) => node is NumberNode or VariableNode or ConstantNode or GroupNode
        or FunctionNode { BareNumber: false } or RootNode or AbsoluteNode
        ? Print(node)
        : @"\left(" + Print(node) + @"\right)";
}
