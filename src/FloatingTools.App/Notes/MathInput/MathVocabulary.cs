namespace FloatingTools.App.Notes.MathInput;

/// <summary>How a concept takes part in shorthand.</summary>
public enum MathConceptRole
{
    /// <summary>A variable: a Hebrew spoken name of a Latin letter.</summary>
    Variable,

    /// <summary>A constant value (π, ∞, Greek letters, ∅).</summary>
    Constant,

    /// <summary>Before one value: √, |x|.</summary>
    Prefix,

    /// <summary>After one value: squared, cubed, factorial.</summary>
    Postfix,

    /// <summary>Between two values: power, fraction, binomial, union, intersection.</summary>
    Infix,

    /// <summary>Between two values, lowest precedence and never chained: ∈, ⊆, =.</summary>
    Relation,

    /// <summary>Arithmetic between values: +, −, ·.</summary>
    Arithmetic,

    /// <summary>A named function with one parenthesised argument: sin(x), |A| as size(A).</summary>
    Function,

    /// <summary>A named function with two parenthesised arguments: frac(1,2), member(x,A).</summary>
    Function2
}

/// <summary>
/// One mathematical concept. Its LaTeX output is fixed here, never supplied by an alias,
/// so a future custom alias can only add another name for an existing concept.
/// </summary>
public sealed record MathConcept(
    string Id,
    MathConceptRole Role,
    string Latex,
    IReadOnlyList<string> Hebrew,
    IReadOnlyList<string> English,
    MathConfidence Confidence = MathConfidence.High,
    int Precedence = 0)
{
    /// <summary>Infix concepts that also accept a function form, as choose(4,2).</summary>
    public bool HasFunctionForm { get; init; }

    /// <summary>Prefix concepts allowed right after a simple value as multiplication (x√9).</summary>
    public bool FollowsValueAsProduct { get; init; }

    /// <summary>Functions that also accept a bare number (sin30): always Medium.</summary>
    public bool AllowsBareNumber { get; init; }
}

/// <summary>
/// The single shorthand vocabulary: every Hebrew and English form maps to a concept.
/// The lexer matches forms; the parser and printer work only with concepts.
/// </summary>
public sealed class MathVocabulary
{
    // Infix precedence: higher binds tighter.
    public const int PowerPrecedence = 3;
    public const int FractionPrecedence = 2;
    public const int SetPrecedence = 1;

    private static readonly MathConcept[] DefaultConcepts =
    [
        // Hebrew spoken names of variables behave as ordinary simple values.
        new("x", MathConceptRole.Variable, "x", ["איקס"], []),
        new("y", MathConceptRole.Variable, "y", ["וואי", "ווי", "וויי"], []),
        new("w", MathConceptRole.Variable, "w", ["דאבליו", "דבליו"], []),
        new("z", MathConceptRole.Variable, "z", ["זאד", "זד", "זי"], []),

        new("pi", MathConceptRole.Constant, @"\pi", ["פאי"], ["pi"]),
        new("infinity", MathConceptRole.Constant, @"\infty", ["אינסוף"], ["infinity"]),
        new("alpha", MathConceptRole.Constant, @"\alpha", ["אלפא"], ["alpha"]),
        new("beta", MathConceptRole.Constant, @"\beta", ["בטא"], ["beta"]),
        new("gamma", MathConceptRole.Constant, @"\gamma", ["גמא"], ["gamma"]),
        new("delta", MathConceptRole.Constant, @"\delta", ["דלתא"], ["delta"]),
        new("theta", MathConceptRole.Constant, @"\theta", ["תטא"], ["theta"]),
        new("lambda", MathConceptRole.Constant, @"\lambda", ["למדא"], ["lambda"]),
        new("sigma", MathConceptRole.Constant, @"\sigma", ["סיגמא"], ["sigma"]),
        new("emptyset", MathConceptRole.Constant, @"\emptyset", ["קבוצהריקה"], ["emptyset"]),

        new("square", MathConceptRole.Postfix, "^{2}", ["בריבוע"], ["squared"]),
        new("cube", MathConceptRole.Postfix, "^{3}", ["בשלישית"], ["cubed"]),
        new("factorial", MathConceptRole.Postfix, "!", ["עצרת"], ["factorial"]),

        new("sqrt", MathConceptRole.Prefix, @"\sqrt", ["שורש"], ["sqrt"]) { FollowsValueAsProduct = true },
        new("abs", MathConceptRole.Prefix, "abs", ["ערךמוחלט"], ["abs", "absolute"]),

        new("power", MathConceptRole.Infix, "^", ["בחזקת"], ["pow", "power"], Precedence: PowerPrecedence),
        new("fraction", MathConceptRole.Infix, @"\frac", ["חלקי"], ["over"], Precedence: FractionPrecedence),
        new("binomial", MathConceptRole.Infix, @"\binom", ["בחירה", "מעל"], ["choose"], Precedence: FractionPrecedence) { HasFunctionForm = true },
        new("union", MathConceptRole.Infix, @"\cup", ["איחוד"], ["union"], Precedence: SetPrecedence),
        new("intersection", MathConceptRole.Infix, @"\cap", ["חיתוך"], ["intersection", "intersect"], Precedence: SetPrecedence),

        new("member", MathConceptRole.Relation, @"\in", ["שייך", "שייכת"], []),
        new("subset", MathConceptRole.Relation, @"\subseteq", ["מוכל", "מוכלת"], ["subset", "subseteq"]) { HasFunctionForm = true },
        new("equals", MathConceptRole.Relation, "=", ["שווה"], []),

        new("plus", MathConceptRole.Arithmetic, "+", ["ועוד"], []),
        new("minus", MathConceptRole.Arithmetic, "-", ["פחות"], []),
        new("times", MathConceptRole.Arithmetic, @"\cdot", ["כפול"], []),

        new("sin", MathConceptRole.Function, @"\sin", ["סינוס"], ["sin"]) { AllowsBareNumber = true },
        new("cos", MathConceptRole.Function, @"\cos", ["קוסינוס"], ["cos"]) { AllowsBareNumber = true },
        new("tan", MathConceptRole.Function, @"\tan", ["טנגנס"], ["tan"]) { AllowsBareNumber = true },
        new("log", MathConceptRole.Function, @"\log", ["לוג"], ["log"]) { AllowsBareNumber = true },
        new("ln", MathConceptRole.Function, @"\ln", [], ["ln"]) { AllowsBareNumber = true },
        new("exp", MathConceptRole.Function, @"\exp", [], ["exp"]),
        new("cardinality", MathConceptRole.Function, "abs", ["גודל", "עוצמה"], ["cardinality"]),

        new("frac", MathConceptRole.Function2, @"\frac", [], ["frac"]),
        new("root", MathConceptRole.Function2, @"\sqrt", [], ["root"]),
        new("memberOf", MathConceptRole.Function2, @"\in", [], ["member"]),
        // "in" is a common English fragment: only its full function form, and only Medium.
        new("in", MathConceptRole.Function2, @"\in", [], ["in"], MathConfidence.Medium),
    ];

    private readonly Dictionary<string, MathConcept> _byHebrew = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MathConcept> _byEnglish = new(StringComparer.OrdinalIgnoreCase);

    private MathVocabulary(IEnumerable<MathConcept> concepts)
    {
        Concepts = concepts.ToList();
        foreach (var concept in Concepts)
        {
            foreach (var form in concept.Hebrew) _byHebrew.Add(form, concept);
            foreach (var form in concept.English) _byEnglish.Add(form, concept);
        }

        LongestHebrew = _byHebrew.Keys.DefaultIfEmpty(string.Empty).Max(form => form.Length);
        LongestEnglish = _byEnglish.Keys.DefaultIfEmpty(string.Empty).Max(form => form.Length);
    }

    public static MathVocabulary Default { get; } = new(DefaultConcepts);

    public IReadOnlyList<MathConcept> Concepts { get; }
    internal int LongestHebrew { get; }
    internal int LongestEnglish { get; }

    public MathConcept? FindHebrew(string form) => _byHebrew.GetValueOrDefault(form);
    public MathConcept? FindEnglish(string form) => _byEnglish.GetValueOrDefault(form);
    public MathConcept Concept(string id) => Concepts.First(concept => concept.Id == id);

    /// <summary>
    /// A vocabulary with extra names for existing concepts (the future custom-alias
    /// feature). An alias is a word of one script only, at least two letters long, and
    /// never a name the vocabulary already has; it cannot carry its own LaTeX.
    /// </summary>
    public MathVocabulary WithAliases(IEnumerable<(string ConceptId, string Alias)> aliases)
    {
        var concepts = Concepts.ToDictionary(concept => concept.Id);
        foreach (var (conceptId, alias) in aliases)
        {
            if (!concepts.TryGetValue(conceptId, out var concept))
                throw new ArgumentException($"Unknown math concept '{conceptId}'.", nameof(aliases));
            var hebrew = alias.Length >= 2 && alias.All(IsHebrewLetter);
            var english = alias.Length >= 2 && alias.All(char.IsAsciiLetter);
            if (!hebrew && !english)
                throw new ArgumentException($"'{alias}' must be two or more letters of one script.", nameof(aliases));
            if (FindHebrew(alias) is not null || FindEnglish(alias) is not null
                || concepts.Values.Any(other => other.Hebrew.Contains(alias) || other.English.Contains(alias, StringComparer.OrdinalIgnoreCase)))
                throw new ArgumentException($"'{alias}' already names a math concept.", nameof(aliases));
            concepts[conceptId] = hebrew
                ? concept with { Hebrew = [.. concept.Hebrew, alias] }
                : concept with { English = [.. concept.English, alias] };
        }

        return new MathVocabulary(Concepts.Select(concept => concepts[concept.Id]));
    }

    public static bool IsHebrewLetter(char character) => character is >= 'א' and <= 'ת';
}
