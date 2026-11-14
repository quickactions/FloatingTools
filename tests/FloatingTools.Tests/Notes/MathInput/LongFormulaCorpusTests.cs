using System.Diagnostics;
using System.IO;
using FloatingTools.App.Notes.MathInput;
using Xunit.Abstractions;

namespace FloatingTools.Tests.Notes.MathInput;

/// <summary>
/// Long formulas typed as one word: Σ/Π with bounds, lim, ∫, probability (P, E, Var, Cov,
/// distributions), connector words ("של", "ל", "ה"), number words, Hebrew letter names,
/// forgiving typos, and the user's alias file.
/// </summary>
public sealed class LongFormulaCorpusTests(ITestOutputHelper output)
{
    private const MathConfidence H = MathConfidence.High;
    private const MathConfidence M = MathConfidence.Medium;
    private const MathConfidence L = MathConfidence.Low;

    /// <summary>Understood inputs. Shared with the WpfMath render validation.</summary>
    public static readonly (string Input, string Latex, MathConfidence Confidence)[] Understood =
    [
        // Σ and Π with bounds; "של" starts the body, which then may be a whole sum
        ("תורK=0עדאןשלקיי", @"\sum_{K = 0}^{n} k", H),
        ("סכוםk=1עדאןשלאחדחלקיקיי", @"\sum_{k = 1}^{n} \frac{1}{k}", H),
        ("סכוםמk=1עדאינסוףשל1חלקיkבריבוע", @"\sum_{k = 1}^{\infty} \frac{1}{k^{2}}", H),
        ("טורמk=0עדאינסוףשלאיקסבחזקתkחלקיkעצרת", @"\sum_{k = 0}^{\infty} \frac{x^{k}}{k!}", H),
        ("סכוםאי=1עדאןשלאיקסאיועוד1", @"\sum_{i = 1}^{n} \left(x_{i} + 1\right)", H),
        ("סכוםאיקסאי", @"\sum x_{i}", H),
        ("סכוםשל(k+1)", @"\sum \left(k + 1\right)", H),
        ("מכפלהאי=1עדאןשלאיקסאי", @"\prod_{i = 1}^{n} x_{i}", H),
        ("sumfromiequals1ton", @"\sum_{i = 1}^{n}", H),
        ("sumfromk=1tonofk", @"\sum_{k = 1}^{n} k", H),
        ("productfromi=1ton(x_i)", @"\prod_{i = 1}^{n} \left(x_{i}\right)", M),
        ("טורK=0עדאןשלאןבוחרקייכפול1חלקיאןבריבוע", @"\sum_{K = 0}^{n} \binom{n}{k} \cdot \frac{1}{n^{2}}", H),
        // The whole example from the course: P(X=i) = Σ …
        ("הסתברותשלאיקסשווהלאישווהלטורK=0עדאןשלאןבוחרקייכפול1חלקיאןבריבוע",
            @"P\left(X = i\right) = \sum_{K = 0}^{n} \binom{n}{k} \cdot \frac{1}{n^{2}}", H),

        // lim and ∫
        ("גבולאןשואףלאינסוף(1פלוס1חלקיאן)בחזקתאן", @"\lim_{n \to \infty} \left(1 + \frac{1}{n}\right)^{n}", H),
        ("גבולאןשואףלאינסוףשלאחדפלוסאחדחלקיאן", @"\lim_{n \to \infty} \left(1 + \frac{1}{n}\right)", H),
        ("גבולאיקסשואףל0שלסינוס(איקס)חלקיאיקס", @"\lim_{x \to 0} \frac{\sin\left(x\right)}{x}", H),
        ("limxto0ofsin(x)overx", @"\lim_{x \to 0} \frac{\sin\left(x\right)}{x}", H),
        ("אינטגרלמאפסעדאינסוףשלאיבחזקתמינוסאיקסדאיקס", @"\int_{0}^{\infty} e^{-x} \, dx", H),
        ("אינטגרלמ0עד1שלאיקסבריבועדאיקס", @"\int_{0}^{1} x^{2} \, dx", H),
        ("אינטגרלאיקסדאיקס", @"\int x \, dx", H),
        ("intxdx", @"\int x \, dx", H),
        ("intfrom0to1ofx^2dx", @"\int_{0}^{1} x^{2} \, dx", H),

        // Probability: P, E, Var, Cov; random variables print in capitals
        ("הסתברותשלאיקסשוווהלאיי", @"P\left(X = i\right)", H),
        ("הסתברותשלאיקסשווהקיי", @"P\left(X = k\right)", H),
        ("פיאיקסקטןשווה3", @"P\left(X \le 3\right)", H),
        ("פיאיקסשווה1בתנאיוואישווה2", @"P\left(X = 1 \mid Y = 2\right)", H),
        ("פיAבתנאיB=פיAחיתוךBחלקיפיB", @"P\left(A \mid B\right) = \frac{P\left(A \cap B\right)}{P\left(B\right)}", H),
        ("פיAאיחודBשווהפיAפלוספיBמינוספיAחיתוךB", @"P\left(A \cup B\right) = P\left(A\right) + P\left(B\right) - P\left(A \cap B\right)", H),
        ("פיAחיתוךBשווהפיAכפולפיB", @"P\left(A \cap B\right) = P\left(A\right) \cdot P\left(B\right)", H),
        ("פיAשווה0.3", @"P\left(A\right) = 0.3", H),
        ("P(A|B)", @"P\left(A \mid B\right)", H),
        ("P(AבתנאיB)", @"P\left(A \mid B\right)", H),
        ("P(X=k)=nchoosek*p^k*(1-p)^(n-k)", @"P\left(X = k\right) = \binom{n}{k} \cdot p^{k} \cdot \left(1 - p\right)^{n - k}", H),
        ("תוחלתאיקסשווהסכוםאיקסאיכפולפיאיקסאי", @"E\left[X\right] = \sum x_{i} \cdot P\left(x_{i}\right)", H),
        ("שונותאיקסשווהתוחלתאיקסבריבועמינוסתוחלתאיקסכולובריבוע",
            @"\mathrm{Var}\left(X\right) = E\left[X^{2}\right] - \left(E\left[X\right]\right)^{2}", H),
        ("תוחלתאיקסשווהמיו", @"E\left[X\right] = \mu", H),
        ("תוחלתלאיקס", @"E\left[X\right]", H),
        ("תוחלתשל2איקס", @"E\left[2X\right]", H),
        ("תוחלת(2איקספלוס3)", @"E\left[2X + 3\right]", H),
        ("שונותאיקסשווהסיגמהבריבוע", @"\mathrm{Var}\left(X\right) = \sigma^{2}", H),
        ("E[X^2]", @"E\left[X^{2}\right]", H),
        ("E(X)", @"E\left[X\right]", H),
        ("Var(X)", @"\mathrm{Var}\left(X\right)", H),
        ("cov(X,Y)", @"\mathrm{Cov}\left(X, Y\right)", H),
        ("שונותמשותפת(איקס,וואי)", @"\mathrm{Cov}\left(X, Y\right)", H),

        // Distributions
        ("איקסמתפלגנורמליעםתוחלתמיוושונותסיגמהבריבוע", @"X \sim N\left(\mu, \sigma^{2}\right)", H),
        ("איקסמתפלגפואסוןעםלמדא", @"X \sim \mathrm{Poi}\left(\lambda\right)", H),
        ("Xמתפלגבינומי(10,0.5)", @"X \sim \mathrm{Bin}\left(10, 0.5\right)", H),
        ("Xמתפלגאחיד(a,b)", @"X \sim U\left(a, b\right)", H),
        ("Xמתפלגפואסון", @"X \sim \mathrm{Poi}", H),
        ("X~N(0,1)", @"X \sim N\left(0, 1\right)", H),
        ("X~Bin(n,p)", @"X \sim \mathrm{Bin}\left(n, p\right)", H),
        ("Xמתפלגגיאומטרי(p)", @"X \sim \mathrm{Geo}\left(p\right)", H),
        ("Xמתפלגמעריכי(למדא)", @"X \sim \mathrm{Exp}\left(\lambda\right)", H),
        ("Xמתפלגברנולי(p)", @"X \sim \mathrm{Ber}\left(p\right)", H),
        ("נורמלי", "N", M), ("פואסון", @"\mathrm{Poi}", M), ("אחיד", "U", M),

        // More number words, relations and differentials
        ("ארבעחלקיחמש", @"\frac{4}{5}", H), ("ששאיקס", "6x", H), ("שבעבחירהשמונה", @"\binom{7}{8}", H), ("תשעבריבוע", "9^{2}", H),
        ("עשרעצרת", "10!", H), ("טיבריבוע", "t^{2}", H), ("איקסלאשווה0", @"x \ne 0", L), ("איקסקטן5", "x < 5", L),
        ("איקסגדול5", "x > 5", L), ("איקסגדולשווה0", @"x \ge 0", L),
        ("intydy", @"\int y \, dy", H), ("אינטגרלטידטי", @"\int t \, dt", H), ("intudu", @"\int u \, du", H), ("intzdz", @"\int z \, dz", H),

        // Words and signs, number words, letter names, accents, sets
        ("3איקספלוס5שווה7", "3x + 5 = 7", H), ("xsquaredplus2", "x^{2} + 2", H), ("שלושאיקס", "3x", H),
        ("אחדחלקישתיים", @"\frac{1}{2}", H), ("אןעצרת", "n!", H), ("אןבוחרקיי", @"\binom{n}{k}", H),
        ("איקסשווהשורששלאן", @"x = \sqrt{n}", H), ("איבחזקתאיקס", "e^{x}", H), ("e^-x", "e^{-x}", H), ("x^-1", "x^{-1}", H),
        ("ממוצעאיקס", @"\bar{x}", H), ("פיהאט", @"\hat{p}", H), ("Aמשלים", "A^{c}", H), ("AהפרשB", @"A \setminus B", H),
        ("xbar", @"\bar{x}", M), ("phat", @"\hat{p}", M),
        ("איקסקטןשווה5", @"x \le 5", L), ("איקסבערך3.14", @"x \approx 3.14", L), ("איקספלוסמינוס1", @"x \pm 1", L),
        ("אןכפולפי", @"n \cdot p", L), ("-x", "-x", L), ("שלושה", "3", L), ("פי", "p", L), ("אן", "n", L), ("קיי", "k", L),
        ("מו", @"\mu", M), ("רו", @"\rho", M), ("אפסילון", @"\epsilon", M), ("טאו", @"\tau", M), ("אומגה", @"\omega", M), ("phi", @"\phi", M),
    ];

    /// <summary>Ordinary words (some close to the new vocabulary) and shapes that must stay text.</summary>
    public static readonly string[] Rejected =
    [
        "שלום", "אינו", "קיים", "לאן", "מאי", "איבר", "השווה", "בערך", "גדול", "קטן", "שונות", "תוחלת", "סכום", "גבול", "מכפלה", "טור", "תור",
        "עד", "של", "שלו", "שלה", "ומה", "האם", "אמא", "איך", "מאיפה", "הסכום", "המכפלה", "שנים", "שבעים", "מתפלג", "האט", "ממוצע", "משלים",
        "הפרש", "הסתברות", "הסתברויות", "הסתברותההצלחה", "גבולות", "אינטגרל", "סטייתתקן", "כולו", "עם", "בתנאי", "שואף", "סכומים",
        "sumo", "products", "summer", "vary", "various", "cove", "integer", "ints", "limits", "into", "photo", "offer", "hand", "simple", "mud",
        "סכוםסכום", "גבולגבול", "אןפי", "int_0^1",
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
    public void LongFormula_HasItsCanonicalLatexAndConfidence(string input, string latex, MathConfidence confidence)
    {
        var result = ShorthandMathInterpreter.Default.Interpret(input);

        Assert.NotNull(result);
        Assert.Equal(latex, result!.Latex);
        Assert.Equal(confidence, result.Confidence);
        Assert.Equal(input, result.OriginalInput);
    }

    [Theory]
    [MemberData(nameof(RejectedCases))]
    public void OrdinaryWords_NeverConvertWhileTyping(string input)
    {
        var result = ShorthandMathInterpreter.Default.Interpret(input);
        Assert.NotEqual(MathConfidence.High, result?.Confidence);
        Assert.NotEqual(MathConfidence.High, ShorthandMathInterpreter.Default.InterpretWord(input)?.Interpretation.Confidence);
    }

    // ------------------------------------------------------------------ typed words

    [Theory]
    [InlineData("ההסתברותשלאיקסשווהקיי", 1, @"P\left(X = k\right)")]   // the article stays prose: "ה" + the formula
    [InlineData("לשורש9", 1, @"\sqrt{9}")]
    [InlineData("והסכוםk=1עדn", 2, @"\sum_{k = 1}^{n}")]           // "ו" and "ה" both stay prose
    [InlineData("כ-תוחלתאיקס", 2, @"E\left[X\right]")]
    public void TypedWord_KeepsALeadingPrefixOutsideTheFormula(string word, int start, string latex)
    {
        var match = ShorthandMathInterpreter.Default.InterpretWord(word);
        Assert.NotNull(match);
        Assert.Equal(start, match!.Start);
        Assert.Equal(latex, match.Interpretation.Latex);
        Assert.Equal(MathConfidence.High, match.Interpretation.Confidence);
    }

    [Fact]
    public void ConnectorsAreOptional_WithOrWithoutThemTheFormulaIsTheSame()
    {
        var withConnectors = ShorthandMathInterpreter.Default.Interpret("הסתברותשלאיקסשווהלקיי")!.Latex;
        Assert.Equal(withConnectors, ShorthandMathInterpreter.Default.Interpret("הסתברותאיקסשווהקיי")!.Latex);
        Assert.Equal(ShorthandMathInterpreter.Default.Interpret("שורש9")!.Latex, ShorthandMathInterpreter.Default.Interpret("שורששל9")!.Latex);
    }

    [Fact]
    public void FinalLettersAreOptional()
    {
        Assert.Equal(@"\binom{n}{k}", ShorthandMathInterpreter.Default.Interpret("אנבוחרקיי")!.Latex);
        Assert.Equal(@"\binom{n}{k}", ShorthandMathInterpreter.Default.Interpret("אןבוחרקיי")!.Latex);
    }

    [Fact]
    public void SquaredAppliesToTheLastTermUnlessParenthesised()
    {
        Assert.Equal(@"\frac{1}{n^{2}}", ShorthandMathInterpreter.Default.Interpret("1חלקיאןבריבוע")!.Latex);
        Assert.Equal(@"\left(\frac{1}{n}\right)^{2}", ShorthandMathInterpreter.Default.Interpret("(1חלקיאן)בריבוע")!.Latex);
    }

    // ------------------------------------------------------------------ typos

    [Theory]
    [InlineData("תוחלטאיקס", @"E\left[X\right]")]                       // a curated misspelling
    [InlineData("איקסשוווה5ועודשורש2", @"x = 5 + \sqrt{2}")]          // a letter typed three times
    [InlineData("סכוםk=1עדאןשלאיקסבריבעו", @"\sum_{k = 1}^{n} x^{2}")]   // swapped letters
    [InlineData("איקסבריבועפלוססינסו(איקס)", @"x^{2} + \sin\left(x\right)")]
    [InlineData("שונותאיקסשווהתוכלתאיקסבריבוע", @"\mathrm{Var}\left(X\right) = E\left[X^{2}\right]")]  // ח/כ
    [InlineData("איקסמטפלגנורמלי(0,1)", @"X \sim N\left(0, 1\right)")]   // ת/ט
    [InlineData("הסתבררותשלאיקסשווהקיי", @"P\left(X = k\right)")]       // a doubled letter
    [InlineData("אינטגרלמ0עד1שלאיקסדאקס", @"\int_{0}^{1} x \, dx")]    // a missing letter
    public void LongFormulasForgiveOneTypoPerWord(string input, string latex)
    {
        var result = ShorthandMathInterpreter.Default.Interpret(input);
        Assert.NotNull(result);
        Assert.Equal(latex, result!.Latex);
        Assert.Equal(MathConfidence.High, result.Confidence);
    }

    [Theory]
    [InlineData("בריבעו")]       // a typo of a lone operator is still not a formula
    [InlineData("שונתו")]
    [InlineData("סינסו9")]       // too short to trust a typo while typing
    public void ShortOrIncompleteTypos_DoNotConvertWhileTyping(string input) =>
        Assert.NotEqual(MathConfidence.High, ShorthandMathInterpreter.Default.Interpret(input)?.Confidence);

    [Theory]
    [InlineData("סינוס", "סינסו", true)]
    [InlineData("תוחלת", "תוחלט", true)]
    [InlineData("תוחלת", "תוחללת", true)]
    [InlineData("תוחלת", "תחלת", true)]
    [InlineData("תוחלת", "תוחלת", true)]
    [InlineData("תוחלת", "תוטלט", false)]
    [InlineData("תוחלת", "תו", false)]
    public void OneEdit_IsSubstitutionSwapInsertionOrDeletion(string form, string typed, bool expected) =>
        Assert.Equal(expected, ShorthandLexer.WithinOneEdit(typed, form));

    // ------------------------------------------------------------------ vocabulary

    [Fact]
    public void EveryHebrewFormStillReadsAsItsOwnWord()
    {
        // The segmenter must never prefer pieces over a whole word ("איחוד" ≠ "אי"+"חוד").
        foreach (var concept in MathVocabulary.Default.Concepts)
        {
            foreach (var form in concept.Hebrew)
            {
                var tokens = ShorthandLexer.Tokenize(form, MathVocabulary.Default, fuzzy: false, out _)!;
                Assert.True(tokens.Count == 1, $"'{form}' splits into {string.Join(" + ", tokens.Select(token => token.Text))}");
            }
        }
    }

    [Fact]
    public void LongFormulas_InterpretQuickly()
    {
        string[] inputs = [.. Understood.Select(item => item.Input), .. Rejected];
        foreach (var input in inputs) ShorthandMathInterpreter.Default.Interpret(input); // warm up
        var watch = Stopwatch.StartNew();
        const int rounds = 50;
        for (var round = 0; round < rounds; round++)
            foreach (var input in inputs) ShorthandMathInterpreter.Default.Interpret(input);
        watch.Stop();
        var perInput = watch.Elapsed.TotalMicroseconds / (rounds * inputs.Length);
        output.WriteLine($"{rounds * inputs.Length} inputs: {perInput:F1} µs each");
        Assert.True(perInput < 2000, $"{perInput:F1} µs per input");
    }

    // ------------------------------------------------------------------ the alias file

    [Fact]
    public void AliasFile_AddsNamesAndSkipsBadEntries()
    {
        const string json = """
            // comments are fine
            {
              "formatVersion": 1,
              "aliases": {
                "binomial": ["בחר", "x", "sqrt"],
                "sum": ["סיכום"],
                "nothing": ["שם"],
                "square": "בריבוא",
              }
            }
            """;
        var load = MathAliasFile.Load(json, MathVocabulary.Default);
        var interpreter = new ShorthandMathInterpreter(load.Vocabulary);

        Assert.Equal(@"\binom{4}{2}", interpreter.Interpret("4בחר2")!.Latex);
        Assert.Equal(@"\sum_{k = 1}^{n} k", interpreter.Interpret("סיכוםk=1עדnשלk")!.Latex);
        Assert.Equal(4, load.Problems.Count); // "x" too short, "sqrt" taken, unknown id, not a list
        Assert.Contains(load.Problems, problem => problem.Contains("nothing", StringComparison.Ordinal));
        Assert.Null(ShorthandMathInterpreter.Default.Interpret("4בחר2")); // the default is unchanged
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[1, 2]")]
    [InlineData("{\"aliases\": 5}")]
    public void DamagedAliasFile_KeepsTheBuiltInNames(string json)
    {
        var load = MathAliasFile.Load(json, MathVocabulary.Default);
        Assert.Same(MathVocabulary.Default, load.Vocabulary);
        Assert.NotEmpty(load.Problems);
    }

    [Fact]
    public void AliasTemplate_ListsEveryConceptAndLoadsCleanly()
    {
        var template = MathAliasFile.Template(MathVocabulary.Default);
        foreach (var concept in MathVocabulary.Default.Concepts) Assert.Contains($"\"{concept.Id}\": []", template);
        var load = MathAliasFile.Load(template, MathVocabulary.Default);
        Assert.Empty(load.Problems);
        Assert.Same(MathVocabulary.Default, load.Vocabulary);
    }

    [Fact]
    public void AliasFile_IsCreatedOnFirstUseAndAChangeIsPickedUp()
    {
        var folder = Path.Combine(Path.GetTempPath(), "FloatingTools.Tests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(folder, MathAliasFile.FileName);
        try
        {
            MathAliasFile.Configure(path);
            Assert.Null(MathAliasFile.Interpreter.Interpret("4בחר2"));
            Assert.True(File.Exists(path), "the template is written on first use");
            Assert.Empty(MathAliasFile.Load(File.ReadAllText(path), MathVocabulary.Default).Problems);

            File.WriteAllText(path, """{"aliases": {"binomial": ["בחר"]}}""");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
            MathAliasFile.Configure(path); // as at startup: reads it now
            Assert.Equal(@"\binom{4}{2}", MathAliasFile.Interpreter.Interpret("4בחר2")!.Latex);
        }
        finally
        {
            MathAliasFile.Configure(null);
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }

        Assert.Null(MathAliasFile.Interpreter.Interpret("4בחר2")); // unconfigured: built-in names only
    }
}
