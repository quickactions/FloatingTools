namespace FloatingTools.App.Notes.MathInput;

/// <summary>One group of the formula shortcuts guide: a title and what to type.</summary>
public sealed record FormulaGuideSection(string Title, IReadOnlyList<string> Examples);

/// <summary>
/// The formula shortcuts guide (Hebrew first): what the automatic converter turns into a
/// formula when a word is followed by a space. Every example here is typed text only: the
/// formula shown next to it is produced by the converter itself, so the guide cannot promise
/// something the converter does not do (tests hold every example to that).
/// </summary>
public static class FormulaGuide
{
    public const string Title = "קיצורי נוסחאות";

    public const string Intro =
        "כותבים את הנוסחה כמילה אחת, בלי רווחים, ולוחצים רווח: היא הופכת לנוסחה. "
        + "אפשר לערבב עברית, אנגלית, מספרים וסימנים (= + - ( ) ^).";

    public static IReadOnlyList<FormulaGuideSection> Sections { get; } =
    [
        new("שברים, חזקות ושורשים", ["1חלקי2", "איקסבריבוע", "xבחזקת3", "שורש9", "(a+b)בריבוע", "1חלקיאןבריבוע"]),
        new("עצרת ובחירה", ["אןעצרת", "אןבוחרקיי", "4בחירה2"]),
        new("סכומים, מכפלות וגבולות",
        [
            "סכוםk=1עדאןשלאחדחלקיקיי", "מכפלהאי=1עדאןשלאיקסאי", "גבולאיקסשואףל0שלסינוס(איקס)חלקיאיקס",
        ]),
        new("אינטגרלים", ["אינטגרלמ0עד1שלאיקסבריבועדאיקס", "אינטגרלמאפסעדאינסוףשלאיבחזקתמינוסאיקסדאיקס"]),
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
        new("באנגלית", ["xsquared", "1over2", "nchoosek", "sqrt(x+1)", "sumfromk=1tonofk"]),
    ];

    /// <summary>Short rules that go with the examples.</summary>
    public static IReadOnlyList<string> Rules { get; } =
    [
        "המילים \"של\", \"ל\" ו-\"ה\" הן רשות: הסתברותאיקסשווהקיי והסתברותשלאיקסשווהלקיי נותנות אותה נוסחה. \"של\" מתחיל את מה שבתוך סכום, גבול או אינטגרל.",
        "שמות אותיות: איקס, וואי, זד, אן, קיי, אי, טי. אותיות יווניות: אלפא, בטא, גמא, דלתא, למדא, מיו, סיגמא, פאי. מספרים במילים: מאפס עד עשר.",
        "\"בריבוע\" חל על האיבר האחרון בלבד; לביטוי שלם משתמשים בסוגריים. \"כולו\" סוגר תוחלת או שונות לפני החזקה.",
        "\"פי\" עם משהו אחריו הוא P(…); לבדו הוא p.",
        "שגיאת כתיב אחת במילה ארוכה נסלחת (תוכלת ← תוחלת), ואין הבדל בין אות סופית לרגילה.",
    ];

    public const string UndoTitle = "ביטול ועריכה";

    public static IReadOnlyList<string> Undo { get; } =
    [
        "Backspace מיד אחרי ההמרה, או Ctrl+Z, מחזירים את הטקסט שהוקלד. אותה מילה לא תומר שוב באותו מקום.",
        "לחיצה כפולה על נוסחה פותחת אותה לעריכה. \"Convert to text\" בתפריט הלחיצה הימנית מחזיר אותה לטקסט.",
        "LaTeX עובד תמיד: כותבים $x^2$ וסוגרים בדולר.",
    ];

    public const string NothingTitle = "מתי בכוונה לא קורה כלום";

    public const string NothingIntro =
        "ההמרה האוטומטית פועלת רק כשברור שמדובר במתמטיקה, כדי לא לקלקל טקסט רגיל. אלה נשארים טקסט:";

    /// <summary>Typed words the converter leaves alone on purpose (tests hold these to that too).</summary>
    public static IReadOnlyList<string> LeftAlone { get; } =
        ["שלום", "סכום", "תוחלת", "1/2", "7x", "5!", "x=5", "x_1", "sin30", "np"];

    public static IReadOnlyList<string> NothingRules { get; } =
    [
        "מילה רגילה, או מילה מתמטית לבדה בלי מה שהיא פועלת עליו.",
        "כתיב שגם טקסט רגיל משתמש בו (שבר עם קו נטוי, 7x, 5!) וכפל בלי סימן (np, ab).",
        "ביטוי שכתוב עם רווחים: ההמרה בודקת רק את המילה שלפני הרווח.",
    ];

    public const string AliasesTitle = "שמות משלך";

    public const string Aliases =
        "אפשר להוסיף שמות למילים המתמטיות בקובץ math-aliases.json שבתיקייה %LocalAppData%\\FloatingTools "
        + "(ההוראות בראש הקובץ). למשל \"binomial\": [\"בחר\"] הופך את 4בחר2 ל-4 מעל 2.";

    public const string AiTitle = "מתי להשתמש ב-AI ← נוסחה";

    public const string Ai =
        "כשכותבים בניסוח חופשי, עם רווחים, או כשההמרה האוטומטית לא מבינה: מסמנים את הטקסט, לוחצים AI בסרגל העיצוב "
        + "ואז \"נוסחה\". למשל: \"תוחלת איקס בריבוע פחות תוחלת איקס כולה בריבוע\". זה דורש מפתח OpenAI וחיבור לרשת; "
        + "ההמרה האוטומטית עובדת תמיד, גם בלי רשת.";
}
