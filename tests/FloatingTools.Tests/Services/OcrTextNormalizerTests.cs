using FloatingTools.App.Models;
using FloatingTools.App.Services;

namespace FloatingTools.Tests.Services;

public sealed class OcrTextNormalizerTests
{
    [Fact]
    public void Normalize_ConvertsVisualLineBreaksToSpaces()
    {
        var result = OcrTextNormalizer.Normalize(
            "\r\n  \r\nI DON'T KNOW  \r\nWHAT HE WANTS.\r\n\r\n");

        Assert.Equal("I DON'T KNOW WHAT HE WANTS.", result);
    }

    [Fact]
    public void Normalize_CollapsesMixedRepeatedWhitespace()
    {
        var result = OcrTextNormalizer.Normalize(
            "  HEADMISTRESS\t\tPEARL,\r\nI'VE   TRIED\nMY BEST  ");

        Assert.Equal("HEADMISTRESS PEARL, I'VE TRIED MY BEST", result);
    }

    [Fact]
    public void Normalize_PreservesPunctuationExactly()
    {
        var result = OcrTextNormalizer.Normalize(
            "WHAT?\nI DON'T KNOW—REALLY!\n(YES), SHE SAID.");

        Assert.Equal("WHAT? I DON'T KNOW—REALLY! (YES), SHE SAID.", result);
    }

    [Theory]
    [InlineData("hello ¢ world", "hello world")]
    [InlineData("hello¢world", "hello world")]
    [InlineData("¢ Debug: 1,688 passed, 1 skipped", "Debug: 1,688 passed, 1 skipped")]
    // © and ™ are legitimate notation, not recognition noise (kept since the relaxed policy).
    [InlineData("©2026 Example™", "©2026 Example™")]
    // A lone bar between capital words is the word I read as "|" (comic lettering).
    [InlineData("SHADOW, | WILL DEFINITELY KILL YOU!", "SHADOW, I WILL DEFINITELY KILL YOU!")]
    [InlineData("Ctrl + Shift + S / Alt+F4", "Ctrl + Shift + S / Alt+F4")]
    [InlineData("x = 5", "x = 5")]
    [InlineData("50% off, $5, ₪20, 12:30", "50% off, $5, ₪20, 12:30")]
    public void Normalize_RemovesDisallowedCharactersWithoutJoiningWords(
        string input,
        string expected)
    {
        Assert.Equal(expected, OcrTextNormalizer.Normalize(input));
    }

    [Fact]
    public void Normalize_PreservesEveryAllowedPunctuationCharacter()
    {
        const string punctuation = ". , ? ! : ; … ' \" ‘ ’ “ ” ׳ ״ ־ - – — ( ) [ ] / % + & @ # = $ € £ ₪";

        Assert.Equal(punctuation, OcrTextNormalizer.Normalize(punctuation));
    }

    [Fact]
    public void Normalize_PreservesHebrewPunctuationAndCombiningMarks()
    {
        const string text = "שָׁלוֹם, צה״ל וכו׳ מַקָּף־עִבְרִי";

        Assert.Equal(text, OcrTextNormalizer.Normalize(text));
    }

    [Theory]
    [InlineData("hello 😀 world", "hello world")]
    [InlineData("hello😀world", "hello world")]
    [InlineData("left 🛑 right", "left right")]
    // Bullets, degree, legal and typographic marks and arrows are content; a lone cent sign,
    // geometric shapes and emoji are decoration the recognizer emits for icons.
    [InlineData("• ¢ ° © ® ™ § ¶ † → ◇ 😀", "• ° © ® ™ § ¶ † →")]
    [InlineData("☑ Done ✔ ■ Box │ ─ ①", "Done Box ①")]
    public void Normalize_RemovesDisallowedSymbolsByUnicodeRune(
        string input,
        string expected)
    {
        Assert.Equal(expected, OcrTextNormalizer.Normalize(input));
    }

    [Fact]
    public void Normalize_PreservesTechnicalPunctuation()
    {
        // The earlier allow-list removed all of these; they are code and notation.
        const string text = "one\\two_three<four>five{six}seven|eight~nine^ten`";

        Assert.Equal(text, OcrTextNormalizer.Normalize(text));
    }

    [Theory]
    [InlineData(@"C:\Users\Example\Documents\report_v2.txt")]
    [InlineData(@"\\server\share\file.txt")]
    [InlineData("~/.config/app/settings.json")]
    [InlineData("if (x <= 10 && y != 0) { total += x; }")]
    [InlineData("var list = new List<int> { 1, 2, 3 };")]
    [InlineData("def area(r): return 3.14159 * r ** 2")]
    [InlineData("print(f\"{name}: {value:.2f}\")")]
    [InlineData("s.Split('|');")]
    [InlineData("grep error log.txt | sort | uniq -c")]
    [InlineData("P(A|B) = P(B|A) · P(A) / P(B)")]
    [InlineData("E[X] = 1.5, Var(X) = σ² = 0.25")]
    [InlineData("x^2 + y^2 = r^2, a_n → 0")]
    [InlineData("α + β ≥ γ, x ≠ 0, ∑ x_i ≤ ∞")]
    [InlineData("∫ f(x) dx ≈ 5 ± 0.1, √2 ∼ 1.41")]
    [InlineData("∀ε > 0 ∃δ > 0: |x − a| < δ ⇒ |f(x) − L| < ε")]
    [InlineData("A ∩ B ⊂ A ∪ B, ∅ ∈ P(A)")]
    [InlineData("T = 21.5 °C (70.7 °F), 5 ℃")]
    [InlineData("a -> b => c <- d ← e ↔ f")]
    [InlineData("50% off: $5, €3, £2, ¥100, ₪20, 50¢")]
    [InlineData("Speed: 3×10⁸ m/s, area 5 m², ½ cup, 10 µm")]
    [InlineData("Shortcut: Ctrl+Shift+S, Alt+F4, ⌘K")]
    [InlineData("Section § 4 ¶ 2, © 2026 Example™, No. 5 № 6")]
    [InlineData("email: someone@example.com #tag ~user")]
    public void Normalize_PreservesTechnicalContent(string text)
    {
        Assert.Equal(text, OcrTextNormalizer.Normalize(text));
    }

    [Theory]
    [InlineData("C: \\Users\\Example", "C:\\Users\\Example")]
    [InlineData("Open D: \\Data\\x.csv now", "Open D:\\Data\\x.csv now")]
    public void Normalize_RepairsTheSpaceRecognizedAfterADriveColon(string input, string expected)
    {
        Assert.Equal(expected, OcrTextNormalizer.Normalize(input));
    }

    [Theory]
    [InlineData("| WILL GO", "I WILL GO")]
    [InlineData("YES, | KNOW!", "YES, I KNOW!")]
    [InlineData("a | b", "a | b")]
    [InlineData("cat x | sort", "cat x | sort")]
    [InlineData("| Name | Value |", "| Name | Value |")]
    [InlineData("Total | 42", "Total | 42")]
    public void Normalize_ReadsALoneBarAsIOnlyInCapitalProse(string input, string expected)
    {
        Assert.Equal(expected, OcrTextNormalizer.Normalize(input));
    }

    [Fact]
    public void Normalize_KeepsTheLineStructureOfCode()
    {
        const string code = "def area(r):\nreturn 3.14 * r ** 2\nif (x <= 10) {\ntotal += x;\n}";

        Assert.Equal(code, OcrTextNormalizer.Normalize(code));
    }

    [Fact]
    public void Normalize_KeepsParagraphBreaksAndJoinsWrappedProse()
    {
        var result = OcrTextNormalizer.Normalize(
            "The first paragraph wraps\nonto a second line.\n\nThe second paragraph\nalso wraps.");

        Assert.Equal(
            "The first paragraph wraps onto a second line.\n\nThe second paragraph also wraps.",
            result);
    }

    [Fact]
    public void Normalize_KeepsListItemsOnTheirOwnLines()
    {
        var result = OcrTextNormalizer.Normalize("Shopping:\n• milk\n• bread\n1. first\n2. second");

        Assert.Equal("Shopping:\n• milk\n• bread\n1. first\n2. second", result);
    }

    [Fact]
    public void Normalize_KeepsMixedHebrewAndEnglishTechnicalTextInLogicalOrder()
    {
        const string text = "הקובץ C:\\Temp\\data_v2.csv נשמר ב־12:30 (גודל: 5 MB)";

        Assert.Equal(text, OcrTextNormalizer.Normalize(text));
    }

    [Theory]
    [InlineData("hello\u200Bworld", "hello world")]
    [InlineData("soft\u00ADhyphen", "soft hyphen")]
    [InlineData("private \uE713 use", "private use")]
    [InlineData("bad \uFFFD char", "bad char")]
    public void Normalize_RemovesControlFormatAndPrivateUseCharacters(string input, string expected)
    {
        Assert.Equal(expected, OcrTextNormalizer.Normalize(input));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \r\n \n")]
    public void Normalize_EmptyContentReturnsEmpty(string? input)
    {
        Assert.Empty(OcrTextNormalizer.Normalize(input));
    }

    [Fact]
    public void ScreenSelection_CreateNormalizesDirectionAndClampsToMonitor()
    {
        var bounds = new PixelRect(-1920, 0, 0, 1080);

        var selection = ScreenSelectionCalculator.Create(
            new PixelPoint(-100, 900),
            new PixelPoint(-2000, -20),
            bounds);

        Assert.Equal(new PixelRect(-1920, 0, -100, 900), selection);
    }

    [Fact]
    public void ScreenSelection_TinySelectionCancels()
    {
        var selection = ScreenSelectionCalculator.Create(
            new PixelPoint(10, 10),
            new PixelPoint(12, 13),
            new PixelRect(0, 0, 1920, 1080));

        Assert.Null(selection);
    }

    [Fact]
    public void CapturedImage_DisposeClearsAndInvalidatesImageBytes()
    {
        var bytes = new byte[] { 1, 2, 3 };
        var image = new CapturedScreenImage(bytes);

        image.Dispose();

        Assert.Equal(new byte[] { 0, 0, 0 }, bytes);
        Assert.Throws<ObjectDisposedException>(() => _ = image.Data);
    }
}
