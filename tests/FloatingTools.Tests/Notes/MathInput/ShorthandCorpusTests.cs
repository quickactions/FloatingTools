using FloatingTools.App.Notes.MathInput;

namespace FloatingTools.Tests.Notes.MathInput;

/// <summary>The F2-A shorthand corpus: every case is input → canonical LaTeX + confidence, or rejected.</summary>
public sealed class ShorthandCorpusTests
{
    private const MathConfidence H = MathConfidence.High;
    private const MathConfidence M = MathConfidence.Medium;
    private const MathConfidence L = MathConfidence.Low;

    /// <summary>Understood inputs. Shared with the WpfMath render validation.</summary>
    public static readonly (string Input, string Latex, MathConfidence Confidence)[] Understood =
    [
        // Hebrew variable names
        ("איקס", "x", L), ("וואי", "y", L), ("ווי", "y", L), ("וויי", "y", L),
        ("דאבליו", "w", L), ("דבליו", "w", L), ("זאד", "z", L), ("זד", "z", L), ("זי", "z", L),
        // Hebrew powers
        ("איקסבריבוע", "x^{2}", H), ("xבריבוע", "x^{2}", H), ("וויבריבוע", "y^{2}", H), ("דאבליובריבוע", "w^{2}", H),
        ("זאדבריבוע", "z^{2}", H), ("xבשלישית", "x^{3}", H), ("איקסבשלישית", "x^{3}", H),
        ("xבחזקת3", "x^{3}", H), ("איקסבחזקת3", "x^{3}", H), ("xבחזקתn", "x^{n}", H), ("xבחזקת(n+1)", "x^{n + 1}", H),
        ("2בחזקת10", "2^{10}", H), ("(a+b)בריבוע", @"\left(a + b\right)^{2}", H), ("Xבריבוע", "X^{2}", H),
        // Hebrew roots
        ("שורש9", @"\sqrt{9}", H), ("שורש(9)", @"\sqrt{9}", H), ("שורשווי", @"\sqrt{y}", H), ("שורשאיקס", @"\sqrt{x}", H),
        ("שורש(9x)", @"\sqrt{9x}", H), ("שורש(3,8)", @"\sqrt[3]{8}", H), ("שורש(x+1)", @"\sqrt{x + 1}", H), ("שורש2.25", @"\sqrt{2.25}", H),
        // Coefficient + Hebrew variable
        ("7איקס", "7x", H), ("6ווי", "6y", H), ("3דאבליו", "3w", H), ("2זאד", "2z", H), ("2.5איקס", "2.5x", H),
        ("7איקסבריבוע", "7x^{2}", H), ("6ווייבשלישית", "6y^{3}", H), ("10זדבחזקת4", "10z^{4}", H),
        // Value + prefix root (the narrow approved product)
        ("xשורש9", @"x \cdot \sqrt{9}", H), ("איקסשורש9", @"x \cdot \sqrt{9}", H), ("2שורש5", @"2 \cdot \sqrt{5}", H),
        ("2איקסשורש9", @"2x \cdot \sqrt{9}", H), ("xsqrt9", @"x \cdot \sqrt{9}", H), ("פאישורש2", @"\pi \cdot \sqrt{2}", H),
        ("(x+1)שורש2", @"\left(x + 1\right) \cdot \sqrt{2}", H), ("וויsqrt(x)", @"y \cdot \sqrt{x}", H),
        // Hebrew fractions and binomials
        ("1חלקי2", @"\frac{1}{2}", H), ("איקסחלקי2", @"\frac{x}{2}", H), ("(x+1)חלקי2", @"\frac{x + 1}{2}", H),
        ("4בחירה2", @"\binom{4}{2}", H), ("4מעל2", @"\binom{4}{2}", H), ("4בחירהאיקס", @"\binom{4}{x}", H), ("nבחירהk", @"\binom{n}{k}", H),
        // Hebrew factorial and absolute value
        ("5עצרת", "5!", H), ("איקסעצרת", "x!", H), ("(n+1)עצרת", @"\left(n + 1\right)!", H),
        ("ערךמוחלטx", @"\left|x\right|", H), ("ערךמוחלטאיקס", @"\left|x\right|", H), ("ערךמוחלט(x-1)", @"\left|x - 1\right|", H),
        // Hebrew functions and words
        ("סינוס(x)", @"\sin\left(x\right)", H), ("קוסינוס(איקס)", @"\cos\left(x\right)", H), ("טנגנס(x)", @"\tan\left(x\right)", H),
        ("לוג(8)", @"\log\left(8\right)", H), ("סינוס30", @"\sin 30", M),
        ("xבריבועועוד1", "x^{2} + 1", H), ("2ועוד3", "2 + 3", L), ("איקסשווה5", "x = 5", L), ("2כפולאיקס", @"2 \cdot x", L),
        ("5פחות2", "5 - 2", L), ("פאי", @"\pi", M), ("אינסוף", @"\infty", M),
        // Niqqud, direction marks and maqaf are ignored for interpretation only
        ("4בְּחִירָה2", @"\binom{4}{2}", H), ("שׁוֹרֶשׁ" + "9", @"\sqrt{9}", H),("\u200F4בחירה2\u200E", @"\binom{4}{2}", H),
        ("\u061Cאיקסבריבוע", "x^{2}", H), ("x־1", "x - 1", L),

        // English powers
        ("xsquared", "x^{2}", H), ("Xsquared", "X^{2}", H), ("xSquared", "x^{2}", H), ("xcubed", "x^{3}", H),
        ("xpow3", "x^{3}", H), ("xpower3", "x^{3}", H), ("xPOW3", "x^{3}", H), ("x^2", "x^{2}", H), ("2^10", "2^{10}", H),
        ("x^2+y^2=z^2", "x^{2} + y^{2} = z^{2}", H), ("(x+1)^2", @"\left(x + 1\right)^{2}", H), ("e^(x+1)", "e^{x + 1}", H),
        // English roots
        ("sqrt9", @"\sqrt{9}", H), ("sqrt(9)", @"\sqrt{9}", H), ("SQRT9", @"\sqrt{9}", H), ("Sqrt9", @"\sqrt{9}", H),
        ("sqrtx", @"\sqrt{x}", H), ("sqrt(9x)", @"\sqrt{9x}", H), ("root(3,8)", @"\sqrt[3]{8}", H), ("sqrt(x^2+1)", @"\sqrt{x^{2} + 1}", H),
        // English fractions and binomials
        ("1over2", @"\frac{1}{2}", H), ("frac(1,2)", @"\frac{1}{2}", H), ("xover2", @"\frac{x}{2}", H), ("frac(x+1,2)", @"\frac{x + 1}{2}", H),
        ("4choose2", @"\binom{4}{2}", H), ("choose(4,2)", @"\binom{4}{2}", H), ("nchoosek", @"\binom{n}{k}", H), ("4Choose2", @"\binom{4}{2}", H),
        // English factorial, absolute value, functions
        ("5factorial", "5!", H), ("nfactorial", "n!", H), ("absx", @"\left|x\right|", H), ("abs(x)", @"\left|x\right|", H),
        ("absolutex", @"\left|x\right|", H), ("abs(x-1)", @"\left|x - 1\right|", H),
        ("sin(x)", @"\sin\left(x\right)", H), ("cos(x)", @"\cos\left(x\right)", H), ("tan(x)", @"\tan\left(x\right)", H),
        ("log(8)", @"\log\left(8\right)", H), ("ln(x)", @"\ln\left(x\right)", H), ("exp(x)", @"\exp\left(x\right)", H),
        ("sin(2x)", @"\sin\left(2x\right)", H), ("Sin(x)", @"\sin\left(x\right)", H), ("sin(x)^2", @"\sin\left(x\right)^{2}", H),

        // Medium: valid math that ordinary text also uses
        ("1/2", @"\frac{1}{2}", M), ("4/2", @"\frac{4}{2}", M), ("24/7", @"\frac{24}{7}", M), ("x/y", @"\frac{x}{y}", M),
        ("4C2", @"\binom{4}{2}", M), ("5!", "5!", M), ("n!", "n!", M), ("x_1", "x_{1}", M), ("a_n", "a_{n}", M),
        ("sin30", @"\sin 30", M), ("log8", @"\log 8", M), ("7x", "7x", M), ("2x", "2x", M), ("2a", "2a", M),
        ("2B", "2B", M), ("3D", "3D", M), ("4G", "4G", M), ("7x^2", "7x^{2}", M), ("2xsqrt9", @"2x \cdot \sqrt{9}", M),
        ("alpha", @"\alpha", M), ("pi", @"\pi", M), ("Lambda", @"\lambda", M), ("emptyset", @"\emptyset", M), ("infinity", @"\infty", M),
        ("beta", @"\beta", M), ("gamma", @"\gamma", M), ("delta", @"\delta", M), ("theta", @"\theta", M), ("sigma", @"\sigma", M),
        ("אלפא", @"\alpha", M), ("בטא", @"\beta", M), ("גמא", @"\gamma", M), ("דלתא", @"\delta", M), ("תטא", @"\theta", M),
        ("למדא", @"\lambda", M), ("סיגמא", @"\sigma", M), ("תטאבריבוע", @"\theta^{2}", H), ("sin(theta)", @"\sin\left(\theta\right)", H),
        ("2^pi", @"2^{\pi}", H), ("xבחזקתאינסוף", @"x^{\infty}", H),

        // Low: trivial math, explicit requests only
        ("x", "x", L), ("X", "X", L), ("12", "12", L), ("3.14", "3.14", L), ("x=5", "x = 5", L), ("a=b", "a = b", L),
        ("a-b", "a - b", L), ("2+3", "2 + 3", L), ("a<b", "a < b", L), ("x<=1", @"x \le 1", L), ("x!=y", @"x \ne y", L),
        ("x≥0", @"x \ge 0", L), ("2*3", @"2 \cdot 3", L), ("(x)", @"\left(x\right)", L),

        // Sets
        ("AאיחודB", @"A \cup B", H), ("AunionB", @"A \cup B", H), ("AUnionB", @"A \cup B", H), ("AחיתוךB", @"A \cap B", H),
        ("AintersectionB", @"A \cap B", H), ("AintersectB", @"A \cap B", H), ("AאיחודBאיחודC", @"A \cup B \cup C", H),
        ("(AאיחודB)חיתוךC", @"\left(A \cup B\right) \cap C", H), ("(AunionB)intersectC", @"\left(A \cup B\right) \cap C", H),
        ("xשייךA", @"x \in A", H), ("xשייכתA", @"x \in A", H), ("איקסשייךA", @"x \in A", H),
        ("xשייך(AאיחודB)", @"x \in \left(A \cup B\right)", H), ("member(x,A)", @"x \in A", H), ("in(x,A)", @"x \in A", M),
        ("AמוכלB", @"A \subseteq B", H), ("AמוכלתB", @"A \subseteq B", H), ("AsubsetB", @"A \subseteq B", H),
        ("AsubseteqB", @"A \subseteq B", H), ("subset(A,B)", @"A \subseteq B", H), ("subseteq(A,B)", @"A \subseteq B", H),
        ("AאיחודBמוכלC", @"A \cup B \subseteq C", H), ("Aחיתוךקבוצהריקה", @"A \cap \emptyset", H), ("קבוצהריקה", @"\emptyset", M),
        ("גודל(A)", @"\left|A\right|", H), ("עוצמה(A)", @"\left|A\right|", H), ("cardinality(A)", @"\left|A\right|", H),
        ("גודל(AאיחודB)", @"\left|A \cup B\right|", H),
    ];

    /// <summary>Never understood: prose, codes, identifiers, ambiguity, unsupported syntax.</summary>
    public static readonly string[] Rejected =
    [
        // Generic adjacency is not multiplication
        "x2", "ab", "H2O", "A4", "CO2", "MP3", "x2y", "abc", "2xy", "xy", "COVID19",
        // Identifiers, versions, codes
        "my_var", "v2.1", "e-mail", "iPhone", "3D-printer", "COVID-19", "x86", "A3B", "R2D2",
        // Function-name collisions
        "cost", "sine", "logo", "lime", "tank", "cosine", "sinx", "lnx", "expose", "since", "login", "explain", "tangent",
        // English prose
        "Hello!", "hello", "HELLO", "the", "dog", "pin", "win", "info", "min", "max", "pie", "spin", "alphabet", "piano",
        "union", "intersect", "subset", "reunion", "unions", "subsets", "intersection", "member", "membership", "choose",
        "chooses", "over", "overflow", "absolutely", "squared", "cubed", "factorial", "power", "powers", "fraction", "sqrt",
        // Malformed or unsupported shapes
        "1חלקי2חלקי3", "x^2^3", "sqrt16x", "xשורש9שורש4", "2פאי", "1/2/3", "x^", "^2", "(x", "x)", "()", "4choose", "choose2",
        "AאיחודBחיתוךC", "x=y=z", "sin()", "frac(1)", "root(8)", "member(x)", "abs(x,y)", "x__1", "x!!", "5עצרת!",
        // Times, dates, prices, URLs, emails, paths, tags, emoticons
        "12:30", "$20", "20$", "https://example.com", "www.example.com", "user@mail.com", @"C:\Users\file", "/home/user",
        "#tag", "^_^", ":-)", "<3", "1.2.3", "50%",
        // Hebrew prose
        "שורשים", "בריבוע", "שלום", "מחשב", "איחוד", "חיתוך", "שייך", "מוכלת", "בחירות", "חלקים", "מעלות", "שורשי", "גודל",
        "זיכרון", "ווילון", "זאב", "דבש", "עצרתי", "ערךמוחלט", "קבוצה", "ריקה", "נחשב", "ואז",
        // Spaced phrases are a later, explicit-only grammar
        "4 בחירה 2", "שורש של 9", "x squared", "A union B", "A איחוד B", "a b", "", " ", "x ",
    ];

    public static TheoryData<string, string, MathConfidence> UnderstoodCases()
    {
        var data = new TheoryData<string, string, MathConfidence>();
        foreach (var (input, latex, confidence) in Understood) data.Add(input, latex, confidence);
        return data;
    }

    public static TheoryData<string> RejectedCases() => new(Rejected);

    [Theory]
    [MemberData(nameof(UnderstoodCases))]
    public void UnderstoodInput_HasItsCanonicalLatexConfidenceAndExactOriginal(string input, string latex, MathConfidence confidence)
    {
        var result = ShorthandMathInterpreter.Default.Interpret(input);

        Assert.NotNull(result);
        Assert.Equal(latex, result!.Latex);
        Assert.Equal(confidence, result.Confidence);
        Assert.Equal(input, result.OriginalInput); // never normalized or rewritten
        Assert.Equal(MathInputKind.Shorthand, result.Kind);
    }

    [Theory]
    [MemberData(nameof(RejectedCases))]
    public void ProseCodesAndAmbiguity_AreNotUnderstood(string input) =>
        Assert.Null(ShorthandMathInterpreter.Default.Interpret(input));

    [Fact]
    public void Corpus_IsBroad() => Assert.InRange(Understood.Length + Rejected.Length, 300, 450);

    /// <summary>The F2-A false-positive list: none of these may ever be safe for typing.</summary>
    [Theory]
    [InlineData("x")] [InlineData("12")] [InlineData("a-b")] [InlineData("x=5")] [InlineData("a=b")] [InlineData("1/2")]
    [InlineData("4/2")] [InlineData("24/7")] [InlineData("12:30")] [InlineData("4C2")] [InlineData("A4")] [InlineData("CO2")]
    [InlineData("H2O")] [InlineData("MP3")] [InlineData("3D")] [InlineData("4G")] [InlineData("2B")] [InlineData("x2")]
    [InlineData("2x")] [InlineData("7x")] [InlineData("my_var")] [InlineData("x_1")] [InlineData("v2.1")] [InlineData("cost")]
    [InlineData("sine")] [InlineData("logo")] [InlineData("lime")] [InlineData("tank")] [InlineData("sin30")] [InlineData("Hello!")]
    [InlineData("5!")] [InlineData("n!")] [InlineData("$20")] [InlineData("20$")] [InlineData("https://example.com")]
    [InlineData("user@mail.com")] [InlineData(@"C:\notes\a.txt")] [InlineData("#tags")] [InlineData("^_^")] [InlineData("alpha")]
    [InlineData("pi")] [InlineData("שורשים")] [InlineData("בריבוע")] [InlineData("4 בחירה 2")] [InlineData("שורש של 9")]
    [InlineData("union")] [InlineData("intersect")] [InlineData("subset")] [InlineData("emptyset")] [InlineData("קבוצהריקה")]
    public void FalsePositiveList_IsNeverHighConfidence(string input) =>
        Assert.NotEqual(MathConfidence.High, ShorthandMathInterpreter.Default.Interpret(input)?.Confidence);

    [Theory]
    [InlineData("ל-sqrt9.", 2, "sqrt9", @"\sqrt{9}")]
    [InlineData("ל־4בחירה2", 2, "4בחירה2", @"\binom{4}{2}")]
    [InlineData("xבריבוע,", 0, "xבריבוע", "x^{2}")]
    [InlineData("4בחירה2)", 0, "4בחירה2", @"\binom{4}{2}")]
    [InlineData("(4בחירה2", 1, "4בחירה2", @"\binom{4}{2}")]
    [InlineData("sqrt(9)).", 0, "sqrt(9)", @"\sqrt{9}")]
    [InlineData("ושורש9", 1, "שורש9", @"\sqrt{9}")]
    [InlineData("וְשורש9", 2, "שורש9", @"\sqrt{9}")]
    [InlineData("כ-7איקס", 2, "7איקס", "7x")]
    [InlineData("5עצרת!", 0, "5עצרת", "5!")]
    [InlineData("5!", 0, "5!", "5!")]
    [InlineData("וויבריבוע", 0, "וויבריבוע", "y^{2}")] // "ו" is a prefix letter, but the whole word is math first
    public void TypedWord_KeepsItsProsePrefixAndPunctuationOutside(string word, int start, string core, string latex)
    {
        var match = ShorthandMathInterpreter.Default.InterpretWord(word);
        Assert.NotNull(match);
        Assert.Equal(start, match!.Start);
        Assert.Equal(core, word.Substring(match.Start, match.Length));
        Assert.Equal(latex, match.Interpretation.Latex);
        Assert.Equal(core, match.Interpretation.OriginalInput);
    }

    [Theory]
    [InlineData("שלום.")] [InlineData("ל-שלום")] [InlineData("והלכנו")] [InlineData("(hello)")] [InlineData("cost,")]
    public void TypedProseWords_AreNotMath(string word) => Assert.Null(ShorthandMathInterpreter.Default.InterpretWord(word));

    [Fact]
    public void Normalization_AffectsInterpretationOnly()
    {
        const string typed = "\u200F7אִיקְס\u200E";
        var result = ShorthandMathInterpreter.Default.Interpret(typed)!;
        Assert.Equal("7x", result.Latex);
        Assert.Equal(typed, result.OriginalInput);
        Assert.Equal("7איקס", ShorthandMathInterpreter.Normalize(typed));
    }

    [Fact]
    public void VariableCaseIsMeaningful_VocabularyCaseIsNot()
    {
        Assert.Equal("X^{2}", ShorthandMathInterpreter.Default.Interpret("XSQUARED")!.Latex);
        Assert.Equal("x^{2}", ShorthandMathInterpreter.Default.Interpret("xSQUARED")!.Latex);
    }

    [Fact]
    public void CustomAliases_AddNamesForExistingConceptsOnly()
    {
        var vocabulary = MathVocabulary.Default.WithAliases([("binomial", "בחר"), ("square", "sq")]);
        var interpreter = new ShorthandMathInterpreter(vocabulary);

        Assert.Equal(@"\binom{4}{2}", interpreter.Interpret("4בחר2")!.Latex);
        Assert.Equal("x^{2}", interpreter.Interpret("xsq")!.Latex);
        Assert.Null(ShorthandMathInterpreter.Default.Interpret("4בחר2")); // the default is unchanged

        Assert.Throws<ArgumentException>(() => MathVocabulary.Default.WithAliases([("no-such-concept", "שם")]));
        Assert.Throws<ArgumentException>(() => MathVocabulary.Default.WithAliases([("binomial", "x")]));        // too short
        Assert.Throws<ArgumentException>(() => MathVocabulary.Default.WithAliases([("binomial", "sqrt")]));     // taken
        Assert.Throws<ArgumentException>(() => MathVocabulary.Default.WithAliases([("binomial", @"\frac")]));   // no LaTeX
        Assert.Throws<ArgumentException>(() => MathVocabulary.Default.WithAliases([("binomial", "בחרx")]));     // mixed scripts
    }

    [Fact]
    public void Vocabulary_IsTheOnlySourceOfWords()
    {
        // Every Hebrew/English form resolves to exactly one concept with a fixed LaTeX output.
        var forms = MathVocabulary.Default.Concepts.SelectMany(concept => concept.Hebrew.Concat(concept.English)).ToList();
        Assert.Equal(forms.Count, forms.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(MathVocabulary.Default.Concepts.Where(concept => concept.Role == MathConceptRole.Variable),
            concept => Assert.Matches("^[a-z]$", concept.Latex));
    }
}
