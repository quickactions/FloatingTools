using FloatingTools.App.Services;

namespace FloatingTools.App.Notes.MathInput;

/// <summary>One group of the formula shortcuts guide: a title and what to type.</summary>
public sealed record FormulaGuideSection(string Title, IReadOnlyList<string> Examples);

/// <summary>
/// The formula shortcuts guide in one language: what the automatic converter turns into a
/// formula when a word is followed by a space. Every example is typed text only: the formula
/// shown next to it is produced by the converter itself, so the guide cannot promise something
/// the converter does not do (tests hold every example, in both languages, to that). The
/// English guide shows English and symbol input where the converter has it, and says where a
/// reading exists only as a Hebrew word, instead of inventing English syntax for it.
/// </summary>
public sealed record FormulaGuideContent(
    ApplicationDisplayLanguage Language,
    string Title,
    string Intro,
    IReadOnlyList<FormulaGuideSection> Sections,
    string RulesTitle,
    IReadOnlyList<string> Rules,
    string UndoTitle,
    IReadOnlyList<string> Undo,
    string NothingTitle,
    string NothingIntro,
    IReadOnlyList<string> LeftAlone,
    IReadOnlyList<string> NothingRules,
    string AliasesTitle,
    string Aliases,
    string AiTitle,
    string Ai,
    string SwitchHebrew,
    string SwitchEnglish,
    string SwitchLabel)
{
    public bool IsRightToLeft => Language == ApplicationDisplayLanguage.Hebrew;
}

public static class FormulaGuide
{
    public static FormulaGuideContent Hebrew { get; } = new(
        ApplicationDisplayLanguage.Hebrew,
        Title: "קיצורי נוסחאות",
        Intro: "כותבים את הנוסחה כמילה אחת, בלי רווחים, ולוחצים רווח: היא הופכת לנוסחה. "
            + "אפשר לערבב עברית, אנגלית, מספרים וסימנים (= + - ( ) ^).",
        Sections:
        [
            new("שברים, חזקות ושורשים", ["1חלקי2", "איקסבריבוע", "xבחזקת3", "שורש9", "(a+b)בריבוע", "1חלקיאןבריבוע"]),
            new("עצרת ובחירה", ["אןעצרת", "אןבוחרקיי", "4בחירה2"]),
            new("סכומים, מכפלות וגבולות",
            [
                "סכוםk=1עדאןשלאחדחלקיקיי", "מכפלהאי=1עדאןשלאיקסאי", "גבולאיקסשואףל0שלסינוס(איקס)חלקיאיקס",
            ]),
            new("אינטגרלים",
            [
                "אינטגרלמ0עד1שלאיקסבריבועדאיקס", "אינטגרלמאפסעדאינסוףשלאיבחזקתמינוסאיקסדאיקס", "אינטגרלמ0עדפישלsinxdx",
                "אינטגרלsinxdx", "אינטגרלמ0עד1שלxe^xdx", "אינטגרלמaעדbשלf(x)dx",
            ]),
            new("הסתברות", ["הסתברותשלאיקסשווהקיי", "פיAבתנאיB", "פיAאיחודB", "פיAחיתוךBשווהפיAכפולפיB"]),
            new("תוחלת ושונות",
            [
                "תוחלתאיקס", "תוחלתאיקסבריבוע", "תוחלתאיקסכולובריבוע", "שונותאיקסשווהסיגמהבריבוע", "שונותמשותפת(איקס,וואי)",
            ]),
            new("התפלגויות",
            [
                "איקסמתפלגנורמליעםתוחלתמיוושונותסיגמהבריבוע", "Xמתפלגבינומי(10,0.5)", "איקסמתפלגפואסוןעםלמדא",
            ]),
            new("קבוצות", ["AאיחודB", "AחיתוךB", "xשייךA", "Aמשלים"]),
            new("ביטוי ארוך בלי רווחים", ["שונותאיקסשווהתוחלתאיקסבריבועמינוסתוחלתאיקסכולובריבוע"]),
            new("באנגלית", ["xsquared", "1over2", "nchoosek", "sqrt(x+1)", "sumfromk=1tonofk", "intfrom0to1ofx^2dx"]),
        ],
        RulesTitle: "כללים",
        Rules:
        [
            "המילים \"של\", \"ל\" ו-\"ה\" הן רשות: הסתברותאיקסשווהקיי והסתברותשלאיקסשווהלקיי נותנות אותה נוסחה. \"של\" מתחיל את מה שבתוך סכום, גבול או אינטגרל.",
            "שמות אותיות: איקס, וואי, זד, אן, קיי, אי, טי. אותיות יווניות: אלפא, בטא, גמא, דלתא, למדא, מיו, סיגמא, פאי. מספרים במילים: מאפס עד עשר.",
            "\"בריבוע\" חל על האיבר האחרון בלבד; לביטוי שלם משתמשים בסוגריים. \"כולו\" סוגר תוחלת או שונות לפני החזקה.",
            "\"פי\" עם משהו אחריו הוא P(…); לבדו הוא p. בגבולות של אינטגרל \"פי\" הוא π (מ0עדפי, עד2פי).",
            "באינטגרל: \"מ…עד…\" נותנים את הגבולות, ודאיקס (או dx, dt) סוגר אותו. בתוכו sinx ו-lnx נכתבים בלי סוגריים, ו-f(x) או xe^x נקראים כמו שנכתבו.",
            "שגיאת כתיב אחת במילה ארוכה נסלחת (תוכלת ← תוחלת), ואין הבדל בין אות סופית לרגילה.",
        ],
        UndoTitle: "ביטול ועריכה",
        Undo:
        [
            "Backspace מיד אחרי ההמרה, או Ctrl+Z, מחזירים את הטקסט שהוקלד. אותה מילה לא תומר שוב באותו מקום.",
            "לחיצה כפולה על נוסחה פותחת אותה לעריכה. \"Convert to text\" בתפריט הלחיצה הימנית מחזיר אותה לטקסט.",
            "LaTeX עובד תמיד: כותבים $x^2$ וסוגרים בדולר.",
        ],
        NothingTitle: "מתי בכוונה לא קורה כלום",
        NothingIntro: "ההמרה האוטומטית פועלת רק כשברור שמדובר במתמטיקה, כדי לא לקלקל טקסט רגיל. אלה נשארים טקסט:",
        LeftAlone: ["שלום", "סכום", "תוחלת", "1/2", "7x", "5!", "x=5", "x_1", "sin30", "np"],
        NothingRules:
        [
            "מילה רגילה, או מילה מתמטית לבדה בלי מה שהיא פועלת עליו.",
            "כתיב שגם טקסט רגיל משתמש בו (שבר עם קו נטוי, 7x, 5!) וכפל בלי סימן (np, ab). בתוך אינטגרל הם כן נקראים.",
            "ביטוי שכתוב עם רווחים: ההמרה בודקת רק את המילה שלפני הרווח.",
            "סימני חזקה מוקלדים (x²): כותבים x^2.",
        ],
        AliasesTitle: "שמות משלך",
        Aliases: "אפשר להוסיף שמות למילים המתמטיות בקובץ math-aliases.json שבתיקייה %LocalAppData%\\FloatingTools "
            + "(ההוראות בראש הקובץ). למשל \"binomial\": [\"בחר\"] הופך את 4בחר2 ל-4 מעל 2.",
        AiTitle: "מתי להשתמש ב-AI ← נוסחה",
        Ai: "כשכותבים בניסוח חופשי, עם רווחים, או כשההמרה האוטומטית לא מבינה: מסמנים את הטקסט, לוחצים AI בסרגל העיצוב "
            + "ואז \"נוסחה\". למשל: \"תוחלת איקס בריבוע פחות תוחלת איקס כולה בריבוע\". זה דורש מפתח OpenAI וחיבור לרשת; "
            + "ההמרה האוטומטית עובדת תמיד, גם בלי רשת.",
        SwitchHebrew: "עברית",
        SwitchEnglish: "English",
        SwitchLabel: "שפת המדריך");

    public static FormulaGuideContent English { get; } = new(
        ApplicationDisplayLanguage.English,
        Title: "Formula shortcuts",
        Intro: "Type the formula as one word, without spaces, then press Space: it becomes a formula. "
            + "You can mix English, Hebrew, numbers and symbols (= + - ( ) ^).",
        Sections:
        [
            new("Fractions, powers and roots", ["1over2", "xsquared", "x^3", "sqrt(x+1)", "root(3,x)", "(a+b)^2", "frac(1,n^2)"]),
            new("Factorial and choose", ["nfactorial", "nchoosek", "choose(4,2)"]),
            new("Sums, products and limits", ["sumfromk=1tonof1overk", "prodfromi=1tonofi", "limxto0ofsin(x)overx", "limntoinfof1overn"]),
            new("Integrals", ["intfrom0to1ofx^2dx", "int0to1x^2dx", "int_0^1x^2dx", "intsin(x)dx", "intfrom0toinfofe^-xdx", "intfromatobf(x)dx"]),
            new("Probability", ["P(X=k)", "P(A|B)", "P(AgivenB)", "P(AintersectB)=P(A)*P(B)"]),
            new("Expectation and variance", ["E[X]", "E[X^2]", "var(X)=sigma^2", "cov(X,Y)"]),
            new("Distributions", ["X~N(0,1)", "X~N(mu,sigma^2)", "X~Bin(10,0.5)", "X~Poi(lambda)"]),
            new("Sets", ["AunionB", "AintersectB", "member(x,A)", "Acomplement", "subset(A,B)"]),
            new("A long expression without spaces", ["var(X)=E[X^2]-(E[X])^2"]),
            new("In Hebrew", ["איקסבריבוע", "אינטגרלמ0עד1שלאיקסבריבועדאיקס"]),
        ],
        RulesTitle: "Rules",
        Rules:
        [
            "\"of\" starts the body of a sum, limit or integral: sumfromk=1tonofk. \"from\" and \"to\" give the bounds; an integral also takes int0to1… and int_0^1….",
            "Words: squared, cubed, over, choose, factorial, sqrt(…), root(n,x), abs(…), union, intersect, complement, given, inf or infinity. Greek letters: alpha, beta, gamma, delta, lambda, mu, sigma, pi.",
            "In English, P, E, var and cov need parentheses (E also takes brackets): var(X), E[X].",
            "Inside an integral, sin x and ln x may go without parentheses (intsinxdx), and f(x) or x e^x are read as written.",
            "Some readings exist only as Hebrew words (בריבוע on a whole term, כולו, מתפלג with named parameters). In English, write the symbols instead: (E[X])^2, X~N(mu,sigma^2).",
        ],
        UndoTitle: "Undo and editing",
        Undo:
        [
            "Backspace right after a conversion, or Ctrl+Z, brings back what you typed. The same word is not converted again in that place.",
            "Double-click a formula to edit it. \"Convert to text\" in its right-click menu turns it back into text.",
            "LaTeX always works: type $x^2$, closing with a dollar sign.",
        ],
        NothingTitle: "When nothing happens on purpose",
        NothingIntro: "Automatic conversion happens only when the text is clearly math, so ordinary writing is never changed. These stay text:",
        LeftAlone: ["hello", "sum", "integral", "1/2", "7x", "5!", "x=5", "x_1", "sin30", "ab"],
        NothingRules:
        [
            "An ordinary word, or a math word on its own, without what it applies to.",
            "Forms that ordinary text also uses (a fraction with a slash, 7x, 5!) and multiplication without a sign (np, ab). Inside an integral they are read.",
            "An expression typed with spaces: conversion looks only at the word before the space.",
            "Typed superscripts (x²): write x^2.",
        ],
        AliasesTitle: "Your own names",
        Aliases: "You can add your own names for math words in math-aliases.json, in %LocalAppData%\\FloatingTools "
            + "(instructions at the top of the file). For example \"binomial\": [\"בחר\"] turns 4בחר2 into 4 choose 2.",
        AiTitle: "When to use AI → Formula",
        Ai: "For free wording, an expression with spaces, or anything the converter does not understand: select the text, "
            + "click AI in the formatting toolbar, then Formula. For example: \"the expectation of x squared minus the square "
            + "of the expectation\". This needs an OpenAI key and a network connection; automatic conversion always works, offline too.",
        SwitchHebrew: "עברית",
        SwitchEnglish: "English",
        SwitchLabel: "Guide language");

    public static IReadOnlyList<FormulaGuideContent> All { get; } = [Hebrew, English];

    public static FormulaGuideContent For(ApplicationDisplayLanguage language) =>
        language == ApplicationDisplayLanguage.Hebrew ? Hebrew : English;
}
