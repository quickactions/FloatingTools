namespace FloatingTools.App.Notes.MathInput;

/// <summary>How a concept takes part in shorthand.</summary>
public enum MathConceptRole
{
    /// <summary>A variable: a Hebrew spoken name of a Latin letter.</summary>
    Variable,

    /// <summary>A constant value (π, ∞, Greek letters, ∅).</summary>
    Constant,

    /// <summary>A number word (אחד, שתיים…): a number, exactly like its digits.</summary>
    Number,

    /// <summary>Before one value: √, |x|, x̄, e^.</summary>
    Prefix,

    /// <summary>After one value: squared, cubed, factorial, complement, x̂.</summary>
    Postfix,

    /// <summary>Between two values: power, fraction, binomial, union, intersection, set difference.</summary>
    Infix,

    /// <summary>Between two values, lowest precedence and never chained: ∈, ⊆, =, &lt;, ∼.</summary>
    Relation,

    /// <summary>Arithmetic between values: +, −, ·, ±.</summary>
    Arithmetic,

    /// <summary>A named function with one parenthesised argument: sin(x), |A| as size(A).</summary>
    Function,

    /// <summary>A named function with two parenthesised arguments: frac(1,2), member(x,A).</summary>
    Function2,

    /// <summary>Σ and Π: optional bounds (k=1 עד n, from … to …), then a body.</summary>
    BigOperator,

    /// <summary>lim: a variable, "tends to", a target, then a body.</summary>
    Limit,

    /// <summary>∫: optional bounds, a body, an optional differential.</summary>
    Integral,

    /// <summary>The differential that closes an integral: dx, dt.</summary>
    Differential,

    /// <summary>P, E, Var, Cov: an argument in parentheses, or a compact one written right after.</summary>
    Statistic,

    /// <summary>A distribution: N, Bin, Poi…, with parameters in parentheses or after "עם".</summary>
    Distribution,

    /// <summary>"של", "ל", "ה", "of": glue between words, ignored by the grammar.</summary>
    Connector,

    /// <summary>A word with a meaning only inside a construct: עד, מ, שואף, בתנאי, עם, ו, כולו.</summary>
    Keyword
}

/// <summary>
/// One mathematical concept. Its LaTeX output is fixed here, never supplied by an alias,
/// so a custom alias can only add another name for an existing concept.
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

    /// <summary>Relations that are unmistakably math (∈, ⊆, ∼); =, &lt;, ≈ are ordinary arithmetic.</summary>
    public bool IsStructural { get; init; }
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
        new("n", MathConceptRole.Variable, "n", ["אן"], []),
        new("k", MathConceptRole.Variable, "k", ["קיי", "קי"], []),
        new("i", MathConceptRole.Variable, "i", ["אי", "איי"], []),
        new("t", MathConceptRole.Variable, "t", ["טי"], []),

        new("pi", MathConceptRole.Constant, @"\pi", ["פאי"], ["pi"]),
        new("infinity", MathConceptRole.Constant, @"\infty", ["אינסוף"], ["infinity", "inf"]),
        new("alpha", MathConceptRole.Constant, @"\alpha", ["אלפא"], ["alpha"]),
        new("beta", MathConceptRole.Constant, @"\beta", ["בטא"], ["beta"]),
        new("gamma", MathConceptRole.Constant, @"\gamma", ["גמא", "גאמה"], ["gamma"]),
        new("delta", MathConceptRole.Constant, @"\delta", ["דלתא"], ["delta"]),
        new("epsilon", MathConceptRole.Constant, @"\epsilon", ["אפסילון"], ["epsilon"]),
        new("theta", MathConceptRole.Constant, @"\theta", ["תטא"], ["theta"]),
        new("lambda", MathConceptRole.Constant, @"\lambda", ["למדא", "למבדא"], ["lambda"]),
        new("mu", MathConceptRole.Constant, @"\mu", ["מיו", "מו"], ["mu"]),
        new("rho", MathConceptRole.Constant, @"\rho", ["רו"], ["rho"]),
        new("sigma", MathConceptRole.Constant, @"\sigma", ["סיגמא", "סיגמה"], ["sigma"]),
        new("tau", MathConceptRole.Constant, @"\tau", ["טאו"], ["tau"]),
        new("phi", MathConceptRole.Constant, @"\phi", [], ["phi"]),
        new("omega", MathConceptRole.Constant, @"\omega", ["אומגה"], ["omega"]),
        new("emptyset", MathConceptRole.Constant, @"\emptyset", ["קבוצהריקה"], ["emptyset"]),

        new("zero", MathConceptRole.Number, "0", ["אפס"], []),
        new("one", MathConceptRole.Number, "1", ["אחד", "אחת"], []),
        new("two", MathConceptRole.Number, "2", ["שתיים", "שניים", "שתי", "שני"], []),
        new("three", MathConceptRole.Number, "3", ["שלוש", "שלושה"], []),
        new("four", MathConceptRole.Number, "4", ["ארבע", "ארבעה"], []),
        new("five", MathConceptRole.Number, "5", ["חמש", "חמישה"], []),
        new("six", MathConceptRole.Number, "6", ["שש", "שישה"], []),
        new("seven", MathConceptRole.Number, "7", ["שבע", "שבעה"], []),
        new("eight", MathConceptRole.Number, "8", ["שמונה"], []),
        new("nine", MathConceptRole.Number, "9", ["תשע", "תשעה"], []),
        new("ten", MathConceptRole.Number, "10", ["עשר", "עשרה"], []),

        new("square", MathConceptRole.Postfix, "^{2}", ["בריבוע"], ["squared"]),
        new("cube", MathConceptRole.Postfix, "^{3}", ["בשלישית"], ["cubed"]),
        new("factorial", MathConceptRole.Postfix, "!", ["עצרת"], ["factorial"]),
        new("complement", MathConceptRole.Postfix, "^{c}", ["משלים"], ["complement"]),
        new("hat", MathConceptRole.Postfix, @"\hat", ["האט"], []),
        // "what", "rebar": the English accents are explicit-only.
        new("hatEnglish", MathConceptRole.Postfix, @"\hat", [], ["hat"], MathConfidence.Medium),
        new("barEnglish", MathConceptRole.Postfix, @"\bar", [], ["bar"], MathConfidence.Medium),

        new("sqrt", MathConceptRole.Prefix, @"\sqrt", ["שורש"], ["sqrt"]) { FollowsValueAsProduct = true },
        new("abs", MathConceptRole.Prefix, "abs", ["ערךמוחלט"], ["abs", "absolute"]),
        new("mean", MathConceptRole.Prefix, @"\bar", ["ממוצע"], []),
        new("ePower", MathConceptRole.Prefix, "e^", ["איבחזקת"], []),

        new("power", MathConceptRole.Infix, "^", ["בחזקת"], ["pow", "power"], Precedence: PowerPrecedence),
        new("fraction", MathConceptRole.Infix, @"\frac", ["חלקי"], ["over"], Precedence: FractionPrecedence),
        new("binomial", MathConceptRole.Infix, @"\binom", ["בחירה", "מעל", "בוחר", "בוחרת"], ["choose"], Precedence: FractionPrecedence) { HasFunctionForm = true },
        new("union", MathConceptRole.Infix, @"\cup", ["איחוד"], ["union"], Precedence: SetPrecedence),
        new("intersection", MathConceptRole.Infix, @"\cap", ["חיתוך"], ["intersection", "intersect"], Precedence: SetPrecedence),
        new("difference", MathConceptRole.Infix, @"\setminus", ["הפרש"], ["setminus"], Precedence: SetPrecedence),

        new("member", MathConceptRole.Relation, @"\in", ["שייך", "שייכת"], []) { IsStructural = true },
        new("subset", MathConceptRole.Relation, @"\subseteq", ["מוכל", "מוכלת"], ["subset", "subseteq"]) { HasFunctionForm = true, IsStructural = true },
        new("distributed", MathConceptRole.Relation, @"\sim", ["מתפלג", "מתפלגת"], ["sim", "distributed"]) { IsStructural = true },
        new("equals", MathConceptRole.Relation, "=", ["שווה", "שווים", "שוות"], ["equals"]),
        new("notEquals", MathConceptRole.Relation, @"\ne", ["לאשווה", "שונהמ"], ["neq"]),
        new("less", MathConceptRole.Relation, "<", ["קטןמ", "קטן"], []),
        new("greater", MathConceptRole.Relation, ">", ["גדולמ", "גדול"], []),
        new("lessOrEqual", MathConceptRole.Relation, @"\le", ["קטןשווה", "קטןאושווה", "קטןאושווהל"], ["leq"]),
        new("greaterOrEqual", MathConceptRole.Relation, @"\ge", ["גדולשווה", "גדולאושווה", "גדולאושווהל"], ["geq"]),
        new("approximately", MathConceptRole.Relation, @"\approx", ["בערך"], ["approx"]),

        new("plus", MathConceptRole.Arithmetic, "+", ["ועוד", "פלוס"], ["plus"]),
        new("minus", MathConceptRole.Arithmetic, "-", ["פחות", "מינוס"], ["minus"]),
        new("times", MathConceptRole.Arithmetic, @"\cdot", ["כפול"], ["times"]),
        new("plusMinus", MathConceptRole.Arithmetic, @"\pm", ["פלוסמינוס"], ["plusminus"]),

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

        new("sum", MathConceptRole.BigOperator, @"\sum", ["סכום", "טור", "תור"], ["sum"]),
        new("product", MathConceptRole.BigOperator, @"\prod", ["מכפלה", "מכפלת"], ["prod", "product"]),
        new("limit", MathConceptRole.Limit, @"\lim", ["גבול"], ["lim", "limit"]),
        new("integral", MathConceptRole.Integral, @"\int", ["אינטגרל"], ["int", "integral"]),
        new("dx", MathConceptRole.Differential, "dx", ["דאיקס"], ["dx"]),
        new("dy", MathConceptRole.Differential, "dy", ["דוואי", "דווי"], ["dy"]),
        new("dt", MathConceptRole.Differential, "dt", ["דטי"], ["dt"]),
        new("du", MathConceptRole.Differential, "du", [], ["du"]),
        new("dz", MathConceptRole.Differential, "dz", [], ["dz"]),

        // "פי" alone (np, p²) is the variable p; with an argument it is P(…).
        new("probability", MathConceptRole.Statistic, "P", ["הסתברות", "פי"], ["prob", "probability"]),
        new("expectation", MathConceptRole.Statistic, "E", ["תוחלת", "תוחלט"], ["expectation"]),
        new("variance", MathConceptRole.Statistic, @"\mathrm{Var}", ["שונות"], ["var", "variance"]),
        new("covariance", MathConceptRole.Statistic, @"\mathrm{Cov}", ["שונותמשותפת", "קווריאנס"], ["cov", "covariance"]),

        new("normal", MathConceptRole.Distribution, "N", ["נורמלי", "נורמלית"], ["normal"]),
        new("binomialDistribution", MathConceptRole.Distribution, @"\mathrm{Bin}", ["בינומי", "בינומית"], ["binomial", "bin"]),
        new("poisson", MathConceptRole.Distribution, @"\mathrm{Poi}", ["פואסון"], ["poisson", "poi"]),
        new("geometric", MathConceptRole.Distribution, @"\mathrm{Geo}", ["גיאומטרי", "גיאומטרית", "גאומטרי", "גאומטרית"], ["geometric", "geo"]),
        new("exponential", MathConceptRole.Distribution, @"\mathrm{Exp}", ["מעריכי", "מעריכית"], ["exponential"]),
        new("uniform", MathConceptRole.Distribution, "U", ["אחיד", "אחידה"], ["uniform"]),
        new("bernoulli", MathConceptRole.Distribution, @"\mathrm{Ber}", ["ברנולי"], ["bernoulli", "ber"]),

        new("of", MathConceptRole.Connector, "", ["של"], ["of"]),
        new("prefix", MathConceptRole.Connector, "", ["ל", "ה"], []),
        new("from", MathConceptRole.Keyword, "", ["מ"], ["from"]),
        new("upTo", MathConceptRole.Keyword, "", ["עד"], ["to"]),
        new("tendsTo", MathConceptRole.Keyword, @"\to", ["שואף", "שואףל", "שואפת", "שואפתל"], ["tends"]),
        new("given", MathConceptRole.Keyword, @"\mid", ["בתנאי", "בהינתן"], ["given"]),
        new("with", MathConceptRole.Keyword, "", ["עם"], ["with"]),
        new("and", MathConceptRole.Keyword, "", ["ו"], ["and"]),
        new("whole", MathConceptRole.Keyword, "", ["כולו", "כולה"], []),
    ];

    private readonly Dictionary<string, MathConcept> _byHebrew = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MathConcept> _byEnglish = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, MathConcept>.AlternateLookup<ReadOnlySpan<char>> _hebrewKeys;

    private MathVocabulary(IEnumerable<MathConcept> concepts)
    {
        Concepts = concepts.ToList();
        foreach (var concept in Concepts)
        {
            foreach (var form in concept.Hebrew) _byHebrew.Add(HebrewKey(form), concept);
            foreach (var form in concept.English) _byEnglish.Add(form, concept);
        }

        _hebrewKeys = _byHebrew.GetAlternateLookup<ReadOnlySpan<char>>();
        LongestHebrew = _byHebrew.Keys.DefaultIfEmpty(string.Empty).Max(form => form.Length);
        LongestEnglish = _byEnglish.Keys.DefaultIfEmpty(string.Empty).Max(form => form.Length);
        FuzzyHebrew = _byHebrew.Where(pair => pair.Key.Length >= FuzzyMinimumLength && pair.Value.Role is not (MathConceptRole.Connector or MathConceptRole.Keyword))
            .Select(pair => (pair.Key, pair.Value)).ToList();
    }

    /// <summary>Only words this long are matched with a typo: shorter ones are too close to prose.</summary>
    internal const int FuzzyMinimumLength = 5;

    public static MathVocabulary Default { get; } = new(DefaultConcepts);

    public IReadOnlyList<MathConcept> Concepts { get; }
    internal int LongestHebrew { get; }
    internal int LongestEnglish { get; }
    internal IReadOnlyList<(string Key, MathConcept Concept)> FuzzyHebrew { get; }

    /// <summary>A Hebrew form, typed with or without final letters (אן, אנ).</summary>
    public MathConcept? FindHebrew(string form) => _byHebrew.GetValueOrDefault(HebrewKey(form));
    internal MathConcept? FindHebrewKey(ReadOnlySpan<char> key) => _hebrewKeys.TryGetValue(key, out var concept) ? concept : null;
    public MathConcept? FindEnglish(string form) => _byEnglish.GetValueOrDefault(form);
    public MathConcept Concept(string id) => Concepts.First(concept => concept.Id == id);

    /// <summary>The lookup key of Hebrew text: final letters read as their ordinary forms. Same length.</summary>
    internal static string HebrewKey(string text) => string.Create(text.Length, text, static (span, source) =>
    {
        for (var index = 0; index < source.Length; index++)
        {
            span[index] = source[index] switch
            {
                'ך' => 'כ',
                'ם' => 'מ',
                'ן' => 'נ',
                'ף' => 'פ',
                'ץ' => 'צ',
                var other => other
            };
        }
    });

    /// <summary>
    /// A vocabulary with extra names for existing concepts (the custom-alias file). An alias
    /// is a word of one script only, at least two letters long, and never a name the
    /// vocabulary already has; it cannot carry its own LaTeX.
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
                || concepts.Values.Any(other => other.Hebrew.Any(form => HebrewKey(form) == HebrewKey(alias))
                                                || other.English.Contains(alias, StringComparer.OrdinalIgnoreCase)))
                throw new ArgumentException($"'{alias}' already names a math concept.", nameof(aliases));
            concepts[conceptId] = hebrew
                ? concept with { Hebrew = [.. concept.Hebrew, alias] }
                : concept with { English = [.. concept.English, alias] };
        }

        return new MathVocabulary(Concepts.Select(concept => concepts[concept.Id]));
    }

    public static bool IsHebrewLetter(char character) => character is >= 'א' and <= 'ת';
}
