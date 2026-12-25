using System.ComponentModel;
using FloatingTools.App.Services;

namespace FloatingTools.App.Notes;

/// <summary>
/// The words of the Notes interface around the document (header, overview, menus, find bar,
/// settings page, PDF reader, formatting toolbar) in English and Hebrew. A note's own content,
/// including generated titles such as "Untitled note", is not translated. One instance per
/// language; Notes views read the current one through <see cref="NotesTextSource"/>.
/// Technical names and keys stay as they are in both languages: FloatingTools, PDF, Markdown,
/// Word, Ctrl+B, file extensions.
/// </summary>
public sealed class NotesStrings
{
    private readonly bool _hebrew;

    private NotesStrings(bool hebrew) => _hebrew = hebrew;

    public static NotesStrings English { get; } = new(false);

    public static NotesStrings Hebrew { get; } = new(true);

    public static NotesStrings For(ApplicationDisplayLanguage language) =>
        language == ApplicationDisplayLanguage.Hebrew ? Hebrew : English;

    public bool IsHebrew => _hebrew;

    private string T(string english, string hebrew) => _hebrew ? hebrew : english;

    public string AddTextBlock => T("Add text block", "הוספת בלוק טקסט");

    public string AddLinkBlock => T("Add link block", "הוספת בלוק קישורים");

    public string InsertFormula => T("Insert formula", "הוספת נוסחה");

    public string InsertTable => T("Insert table", "הוספת טבלה");

    public string CaptureImage => T("Capture image", "צילום תמונה");

    public string AddPdf => T("Add PDF…", "הוספת PDF…");

    public string CopyBlock => T("Copy block", "העתקת הבלוק");

    public string CutBlock => T("Cut block", "גזירת הבלוק");

    public string DeleteBlock => T("Delete block", "מחיקת הבלוק");

    public string NewerContent => T("This content was created by a newer version of FloatingTools.", "התוכן הזה נוצר בגרסה חדשה יותר של FloatingTools.");

    public string NewerContentKept => T("This content was created by a newer version of FloatingTools. It is kept unchanged.", "התוכן הזה נוצר בגרסה חדשה יותר של FloatingTools. הוא נשמר ללא שינוי.");

    public string EditFormula => T("Edit formula", "עריכת הנוסחה");

    public string Copy => T("Copy", "העתקה");

    public string Cut => T("Cut", "גזירה");

    public string Delete => T("Delete", "מחיקה");

    public string FormulaSourceLatex => T("Formula source (LaTeX)", "מקור הנוסחה (LaTeX)");

    public string Read => T("Read", "קריאה");

    public string OpenExternally => T("Open externally", "פתיחה בחוץ");

    public string Remove => T("Remove", "הסרה");

    public string ReadHere => T("Read it here (Enter)", "קריאה כאן (Enter)");

    public string OpenInPdfApp => T("Open in your default PDF app", "פתיחה באפליקציית ה-PDF שלך");

    public string Rename => T("Rename", "שינוי שם");

    public string CaptureImageBelow => T("Capture image below", "צילום תמונה מתחת");

    public string ImageUnavailable => T("Image unavailable", "התמונה אינה זמינה");

    public string OpenNotes => T("Open notes", "פתיחת הפתקים");

    public string PreviousNote => T("Previous note", "הפתק הקודם");

    public string NextNote => T("Next note", "הפתק הבא");

    public string FindInNote => T("Find in this note", "חיפוש בפתק הזה");

    public string PreviousMatchKey => T("Previous match (Shift+Enter)", "התוצאה הקודמת (Shift+Enter)");

    public string PreviousMatch => T("Previous match", "התוצאה הקודמת");

    public string NextMatchKey => T("Next match (Enter)", "התוצאה הבאה (Enter)");

    public string NextMatch => T("Next match", "התוצאה הבאה");

    public string SearchAllNotesForThis => T("Search all notes for this", "חיפוש בכל הפתקים");

    public string SearchAllNotes => T("Search all notes", "חיפוש בכל הפתקים");

    public string AllNotes => T("All notes", "כל הפתקים");

    public string CloseEsc => T("Close (Esc)", "סגירה (Esc)");

    public string CloseFind => T("Close find", "סגירת החיפוש");

    public string NewNoteKey => T("New note (Ctrl+N)", "פתק חדש (Ctrl+N)");

    public string TemporaryNote => T("Temporary note", "פתק זמני");

    public string NotesCouldNotOpen => T("Notes couldn't be opened. Changes won't be saved.", "לא ניתן היה לפתוח את הפתקים. שינויים לא יישמרו.");

    public string NotesCouldNotOpenDetail => T("Notes couldn't be opened. Your notes file was left unchanged and changes won't be saved.", "לא ניתן היה לפתוח את הפתקים. קובץ הפתקים שלך לא שונה ושינויים לא יישמרו.");

    public string ReadOnlyNewer => T("Read-only: created by a newer version of FloatingTools.", "לקריאה בלבד: נוצר בגרסה חדשה יותר של FloatingTools.");

    public string ReadOnlyNewerTip => T("These notes were created by a newer version of FloatingTools. Nothing can be changed or saved here, and your notes file is left unchanged.", "הפתקים האלה נוצרו בגרסה חדשה יותר של FloatingTools. אי אפשר לשנות או לשמור כאן דבר, וקובץ הפתקים שלך נשאר ללא שינוי.");

    public string ReadOnlyNewerName => T("Read-only. These notes were created by a newer version of FloatingTools. Nothing can be changed or saved, and your notes file is left unchanged.", "לקריאה בלבד. הפתקים האלה נוצרו בגרסה חדשה יותר של FloatingTools. אי אפשר לשנות או לשמור דבר, וקובץ הפתקים שלך נשאר ללא שינוי.");

    public string Keep => T("Keep", "שמירה");

    public string NewTemporaryNote => T("New temporary note", "פתק זמני חדש");

    public string Settings => T("Settings", "הגדרות");

    public string BackToNote => T("Back to the note", "חזרה לפתק");

    public string NotesSettings => T("Notes settings", "הגדרות הפתקים");

    public string NotesText => T("Notes text", "טקסט הפתקים");

    public string DefaultFont => T("Default font", "גופן ברירת מחדל");

    public string DefaultNotesFont => T("Default Notes font", "גופן ברירת המחדל של הפתקים");

    public string DefaultFontTip => T("The font of Notes text without its own font. Type a font's first letters to jump to it.", "הגופן של טקסט בפתקים שאין לו גופן משלו. הקלידו את האותיות הראשונות של גופן כדי לקפוץ אליו.");

    public string DefaultSize => T("Default size", "גודל ברירת מחדל");

    public string DefaultNotesFontSize => T("Default Notes font size", "גודל הגופן ברירת המחדל של הפתקים");

    public string DefaultSizeTip => T("The size of Notes text without its own size", "הגודל של טקסט בפתקים שאין לו גודל משלו");

    public string DefaultAlignment => T("Default alignment", "יישור ברירת מחדל");

    public string DefaultNotesAlignment => T("Default Notes paragraph alignment", "יישור הפסקאות ברירת המחדל של הפתקים");

    public string DefaultAlignmentTip => T("The alignment of paragraphs without their own alignment", "היישור של פסקאות שאין להן יישור משלהן");

    public string ResetNotesDefaults => T("Reset Notes defaults", "איפוס ברירות המחדל של הפתקים");

    public string ResetNotesDefaultsTip => T("Segoe UI, 11.25 pt, Auto alignment", "Segoe UI, 11.25pt, יישור אוטומטי");

    public string Formulas => T("Formulas", "נוסחאות");

    public string FormulaShortcutsGuide => T("Formula shortcuts guide", "מדריך קיצורי נוסחאות");

    public string FormulaShortcutsGuideTip => T("What to type for fractions, sums, probability and more (Hebrew)", "מה להקליד עבור שברים, סכומים, הסתברות ועוד (בעברית)");

    public string SearchNotes => T("Search notes", "חיפוש בפתקים");

    public string SearchNotesTip => T("Search notes: titles, text, formulas and image titles", "חיפוש בפתקים: כותרות, טקסט, נוסחאות וכותרות תמונות");

    public string Select => T("Select", "בחירה");

    public string NoteActions => T("Note actions", "פעולות על הפתק");

    public string Export => T("Export", "ייצוא");

    public string ExportWord => T("Word (.docx)", "Word‏ (.docx)");

    public string ExportMarkdown => T("Markdown for AI (.md / .zip)", "Markdown ל-AI‏ (.md / .zip)");

    public string DeleteNoteTip => T("Delete this note (Ctrl+Z restores it)", "מחיקת הפתק (Ctrl+Z משחזר אותו)");

    public string ImportName => T("Import Markdown or HTML", "ייבוא Markdown או HTML");

    public string ImportTip => T("Import a Markdown (.md) or HTML (.html) file as a new note", "ייבוא קובץ Markdown ‏(.md) או HTML ‏(.html) כפתק חדש");

    public string ImportMenu => T("Import Markdown or HTML…", "ייבוא Markdown או HTML…");

    public string SelectNotes => T("Select notes", "בחירת פתקים");

    public string SelectNotesTip => T("Select notes to delete several at once (or Ctrl+Click, Shift+Click a note)", "בחרו פתקים כדי למחוק כמה בבת אחת (או Ctrl+לחיצה, Shift+לחיצה על פתק)");

    public string NotesSettingsTip => T("Notes settings: default font, size and alignment", "הגדרות הפתקים: גופן, גודל ויישור ברירת מחדל");

    public string Open => T("Open", "פתיחה");

    public string Edit => T("Edit", "עריכה");

    public string Name => T("Name", "שם");

    public string InvalidUrl => T("Enter a valid HTTP/HTTPS URL.", "הזינו כתובת HTTP/HTTPS תקינה.");

    public string AddLink => T("Add link", "הוספת קישור");

    public string OnlyHttp => T("Only HTTP/HTTPS links are supported.", "נתמכים רק קישורי HTTP/HTTPS.");

    public string PdfReader => T("PDF reader", "קורא PDF");

    public string ZoomOutKey => T("Zoom out (Ctrl+Minus)", "הקטנה (Ctrl+Minus)");

    public string ZoomOut => T("Zoom out", "הקטנה");

    public string ZoomTip => T("Zoom: fit width, or a size (Ctrl+wheel or pinch to zoom; Ctrl+0 fits the width)", "זום: התאמה לרוחב, או גודל (Ctrl+גלגלת או צביטה לזום; Ctrl+0 מתאים לרוחב)");

    public string FitWidth => T("Fit width", "התאמה לרוחב");

    public string ZoomInKey => T("Zoom in (Ctrl+Plus)", "הגדלה (Ctrl+Plus)");

    public string ZoomIn => T("Zoom in", "הגדלה");

    public string SearchPdfKey => T("Search in this PDF (Ctrl+F)", "חיפוש ב-PDF הזה (Ctrl+F)");

    public string SearchPdf => T("Search in this PDF", "חיפוש ב-PDF הזה");

    public string OpenExternallyTip => T("Open externally, in your default PDF app", "פתיחה בחוץ, באפליקציית ה-PDF שלך");

    public string PreviousResultKey => T("Previous result (Shift+Enter)", "התוצאה הקודמת (Shift+Enter)");

    public string PreviousResult => T("Previous result", "התוצאה הקודמת");

    public string NextResultKey => T("Next result (Enter)", "התוצאה הבאה (Enter)");

    public string NextResult => T("Next result", "התוצאה הבאה");

    public string CloseSearchKey => T("Close search (Esc)", "סגירת החיפוש (Esc)");

    public string CloseSearch => T("Close search", "סגירת החיפוש");

    public string Pages => T("Pages", "עמודים");

    public string SearchPdfMenu => T("Search in this PDF…", "חיפוש ב-PDF הזה…");

    public string Opening => T("Opening…", "פותח…");

    public string TextFormatting => T("Text formatting", "עיצוב טקסט");

    public string BoldKey => T("Bold (Ctrl+B)", "מודגש (Ctrl+B)");

    public string Bold => T("Bold", "מודגש");

    public string ItalicKey => T("Italic (Ctrl+I)", "נטוי (Ctrl+I)");

    public string Italic => T("Italic", "נטוי");

    public string LinkKey => T("Link (Ctrl+K)", "קישור (Ctrl+K)");

    public string Link => T("Link", "קישור");

    public string FontSize => T("Font size", "גודל גופן");

    public string Font => T("Font", "גופן");

    public string ParagraphAlignment => T("Paragraph alignment", "יישור פסקה");

    public string LinkAddress => T("Link address", "כתובת הקישור");

    public string EnterWebAddress => T("Enter a web address (http:// or https://).", "הזינו כתובת אינטרנט (http:// או https://).");

    public string RemoveLink => T("Remove link", "הסרת הקישור");

    public string Apply => T("Apply", "החלה");

    public string ApplyLink => T("Apply link", "החלת הקישור");

    public string SearchFonts => T("Search fonts", "חיפוש גופנים");

    public string Fonts => T("Fonts", "גופנים");

    public string AiResult => T("AI result", "תוצאת AI");

    public string FormulaSource => T("Formula source", "מקור הנוסחה");

    public string FormulaSourceTip => T("Enter applies, Esc cancels", "Enter מחיל, Esc מבטל");

    public string ConvertToText => T("Convert to text", "המרה לטקסט");

    public string ConvertToTextHelp => T("Turns the formula into ordinary text: the source shown above", "הופך את הנוסחה לטקסט רגיל: המקור המוצג למעלה");

    public string HideFormulaShortcuts => T("Hide formula shortcuts", "הסתרת קיצורי הנוסחאות");

    public string NoMatches => T("No matches", "אין תוצאות");

    public string FindCount => T("{0} of {1}", "{0} מתוך {1}");

    // ---- The floating Quick Chat composer (drafts). The words live here because this is the one
    //      place the app's language is already carried to the views (see NotesTextSource).

    public string FloatingDraftsFor => T("Drafts for “{0}”", "טיוטות עבור “{0}”");

    public string FloatingNewChat => T("New chat", "שיחה חדשה");

    public string FloatingOneDraft => T("1 draft", "טיוטה אחת");

    public string FloatingDraftCount => T("{0} drafts", "{0} טיוטות");

    public string FloatingCollapse => T("Collapse to a slim bar", "כיווץ לסרגל צר");

    public string FloatingExpand => T("Expand the composer", "הרחבת תיבת הכתיבה");

    public string FloatingReturnTip => T("Return to Quick Chat: the drafts become one editable text, nothing is sent", "חזרה ל-Quick Chat: הטיוטות הופכות לטקסט אחד לעריכה, דבר אינו נשלח");

    public string FloatingReturnName => T("Return to Quick Chat", "חזרה ל-Quick Chat");

    public string FloatingReturnNothingToSend => T("Return to Quick Chat (nothing to send)", "חזרה ל-Quick Chat (אין מה לשלוח)");

    public string FloatingReturn => T("Return", "חזרה");

    public string FloatingAddDraftTip => T("Add another draft (up to five)", "הוספת טיוטה נוספת (עד חמש)");

    public string FloatingAddDraft => T("Add draft", "הוספת טיוטה");

    public string FloatingDraftNumber => T("Draft {0}", "טיוטה {0}");

    public string FloatingDraftEmpty => T("Draft {0} (empty)", "טיוטה {0} (ריקה)");

    public string FloatingDraftText => T("Draft text", "טקסט הטיוטה");

    public string FloatingSendDraftTip => T("Send draft {0} to “{1}”", "שליחת טיוטה {0} אל “{1}”");

    public string FloatingSendDraftName => T("Send this draft", "שליחת הטיוטה הזו");

    public string FloatingSendAll => T("Send all drafts ({0})", "שליחת כל הטיוטות ({0})");

    public string FloatingSendAllTip => T("Send every draft with content as one message to “{0}” (Ctrl+Enter)", "שליחת כל הטיוטות שיש בהן תוכן כהודעה אחת אל “{0}” (Ctrl+Enter)");

    public string FloatingWaitingForReply => T("A reply is still being written. Drafts can be sent when it has finished.", "תשובה עדיין נכתבת. אפשר לשלוח את הטיוטות כשהיא תסתיים.");

    public string FloatingOneImage => T("1 image attached", "תמונה אחת מצורפת");

    public string FloatingImageCount => T("{0} images attached", "{0} תמונות מצורפות");

    public string FloatingShowAttachments => T("{0}. Click to see them in Quick Chat.", "{0}. לחיצה תציג אותן ב-Quick Chat.");

    public string QuickChatDraftsTitle => T("Quick Chat drafts", "טיוטות Quick Chat");

    public string ControllerDraftsTitle => T("Controller drafts", "טיוטות Controller");

    public string ControllerFloatingNotice => T("Composer is floating · drafts go to Controller", "תיבת הכתיבה צפה · הטיוטות נשלחות ל-Controller");

    public string ControllerReturnTip => T("Return to Controller: the drafts become one editable text, nothing is sent", "חזרה ל-Controller: הטיוטות הופכות לטקסט אחד לעריכה, דבר לא נשלח");

    public string ControllerReturnName => T("Return to Controller", "חזרה ל-Controller");

    public string ControllerReturnNothingToSend => T("Return to Controller (nothing to send)", "חזרה ל-Controller (אין מה לשלוח)");

    public string ControllerFloatingWaiting => T("AI Menu is still working. Drafts can be sent when it has finished.", "AI Menu עדיין עובד. אפשר לשלוח את הטיוטות כשיסיים.");

    public string ControllerStillWorking => T("AI Menu is still working on an instruction. Your drafts are kept.", "AI Menu עדיין עובד על הוראה. הטיוטות נשמרו.");

    public string ControllerDraftKept => T("Nothing was done, so your draft is kept. Controller shows why.", "דבר לא בוצע, ולכן הטיוטה נשמרה. ההסבר מופיע ב-Controller.");

    public string ControllerNotAvailable => T("Controller is not available.", "Controller אינו זמין.");

    public string ControllerDraftTooLong => T("Controller takes up to {0} characters. Shorten the draft.", "Controller מקבל עד {0} תווים. קצרו את הטיוטה.");

    public string ControllerNoImages => T("Controller takes text only. Remove the images or choose a chat.", "Controller מקבל טקסט בלבד. הסירו את התמונות או בחרו שיחה.");

    public string ControllerNoImagesPaste => T("Controller takes text only; the image was not added.", "Controller מקבל טקסט בלבד; התמונה לא נוספה.");

    public string FloatingSendTo => T("Send to…", "שליחה אל…");

    public string FloatingSendToQuestion => T("Send draft {0} to {1}?", "לשלוח את טיוטה {0} אל {1}?");

    public string FloatingChatDestination => T("Quick Chat “{0}”", "Quick Chat „{0}”");

    public string FloatingSendToConfirm => T("Send", "שליחה");

    public string FloatingSendToCancel => T("Cancel", "ביטול");

    public string FloatingNoOtherChats => T("No saved chats", "אין שיחות שמורות");

    public string FloatingDestinationEditing => T("A question is being edited in Quick Chat. Finish it first.", "שאלה נמצאת בעריכה ב-Quick Chat. סיימו אותה קודם.");

    public string FloatingRemoveImage => T("Remove image", "הסרת התמונה");

    public string FloatingRemoveImagesMenu => T("Remove images…", "הסרת תמונות…");

    public string FloatingRemoveImageNumber => T("Remove image {0}", "הסרת תמונה {0}");

    public string FloatingRemoveAllImages => T("Remove all images", "הסרת כל התמונות");

    public string FloatingRemoveImages => T("Remove images", "הסרת התמונות");

    public string FloatingImageNotRemoved => T("The image couldn't be removed. Try again.", "לא ניתן היה להסיר את התמונה. נסו שוב.");

    public string FloatingNewChatHasText => T("Quick Chat's new chat has unsent text. Send or clear it first.", "בשיחה החדשה ב-Quick Chat יש טקסט שלא נשלח. שלחו או מחקו אותו קודם.");

    public string FloatingTooManyImages => T("A chat message takes up to {0} images.", "הודעה בשיחה מקבלת עד {0} תמונות.");

    public string FloatingModelNoImages => T("Quick Chat's model doesn't accept images. Change the model or remove them.", "המודל של Quick Chat לא מקבל תמונות. החליפו מודל או הסירו אותן.");

    public string FloatingNotAvailable => T("Quick Chat is not available.", "Quick Chat אינו זמין.");

    public string FloatingNothingToSend => T("There is nothing to send.", "אין מה לשלוח.");

    public string FloatingWaitForReply => T("A reply is still being written. Send again when it has finished; your drafts are kept.", "תשובה עדיין נכתבת. שלחו שוב כשהיא תסתיים; הטיוטות נשמרות.");

    public string FloatingAnchorGone => T("The chat these drafts came from no longer exists. Return the drafts to keep their text.", "השיחה שממנה הגיעו הטיוטות כבר לא קיימת. החזירו את הטיוטות כדי לשמור את הטקסט.");

    public string FloatingAnchorNotOpened => T("Quick Chat could not open the chat these drafts came from.", "Quick Chat לא הצליח לפתוח את השיחה שממנה הגיעו הטיוטות.");

    public string FloatingNotSent => T("The draft could not be sent.", "לא ניתן היה לשלוח את הטיוטה.");

    public string MessageNotSaved => T("The message could not be saved, so it was not sent. Nothing was lost; send it again.", "לא ניתן היה לשמור את ההודעה, ולכן היא לא נשלחה. שום דבר לא אבד; שלחו אותה שוב.");

    public string FloatingNotDetached => T("The composer stays here because its draft could not be saved. Try again.", "תיבת הכתיבה נשארת כאן כי לא ניתן היה לשמור את הטיוטה. נסו שוב.");

    public string FloatingReplyNotSaved => T("Quick Chat could not finish saving the reply.", "Quick Chat לא הצליח לסיים לשמור את התשובה.");

    public string FloatingReturnedHere => T("Drafts returned here: “{0}” could not be opened right now.", "הטיוטות הוחזרו לכאן: לא ניתן לפתוח כרגע את “{0}”.");

    public string FloatingNotice => T("Composer is floating · drafts go to “{0}”", "תיבת הכתיבה צפה · הטיוטות נשלחות אל “{0}”");

    public string FloatingNoticeAttachments => T("Attached to the open draft in the floating composer", "מצורף לטיוטה הפתוחה בתיבת הכתיבה הצפה");

    public string FloatingFloatTip => T("Float this composer in its own window", "הצפת תיבת הכתיבה בחלון משלה");

    public string FloatingClose => T("Close", "סגירה");

    public string FloatingCloseTip => T("Close the composer. Drafts with text or images ask before they are discarded", "סגירת תיבת הכתיבה. טיוטות עם טקסט או תמונות יישאלו לפני שהן נמחקות");

    public string FloatingDiscardQuestion => T("Discard all drafts and their images?", "למחוק את כל הטיוטות והתמונות שלהן?");

    public string FloatingDiscardDrafts => T("Discard drafts", "מחיקת הטיוטות");

    public string FloatingKeepEditing => T("Keep editing", "המשך עריכה");

    public string FloatingMore => T("More options", "אפשרויות נוספות");

    public string FloatingResetSize => T("Reset size", "איפוס גודל");

    public string FloatingResetSizeTip => T("Restore the default size of the composer", "החזרת תיבת הכתיבה לגודל ברירת המחדל");

    public string FloatingResetTextSize => T("Reset text size", "איפוס גודל טקסט");

    public string FloatingResetTextSizeTip => T("Restore the default text size. Pinch on the touchpad to change it", "החזרת הטקסט לגודל ברירת המחדל. משנים אותו בצביטה על משטח המגע");

    public string FloatingResizeGrip => T("Resize the composer", "שינוי גודל תיבת הכתיבה");

    public string FloatingFloatName => T("Float composer", "הצפת תיבת הכתיבה");
}

/// <summary>
/// The language Notes shows its own words in: the app language, set where the app applies it.
/// Views bind to <see cref="Text"/> through <see cref="NotesTextExtension"/>, so a change of
/// language reaches every open view, menu and popup at once.
/// </summary>
public sealed class NotesTextSource : INotifyPropertyChanged
{
    public static NotesTextSource Instance { get; } = new();

    private ApplicationDisplayLanguage _language = ApplicationDisplayLanguage.English;

    public event PropertyChangedEventHandler? PropertyChanged;

    public ApplicationDisplayLanguage Language
    {
        get => _language;
        set
        {
            if (_language == value) return;
            _language = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Language)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Text)));
        }
    }

    public NotesStrings Text => NotesStrings.For(_language);
}
