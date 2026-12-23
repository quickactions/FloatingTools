using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace FloatingTools.App.Services.Controller;

/// <summary>
/// The FloatingTools Controller protocol, version 4: a closed table of operations that a local
/// controller (Adaptive AI Menu) can ask FloatingTools to perform. The written specification is
/// docs/controller-protocol.md; the golden fixtures in tests/…/Controller/Fixtures are shared
/// byte-for-byte with Adaptive AI Menu's mirrored contract.
/// </summary>
public static class ControllerProtocol
{
    public const string Name = "floatingtools.controller";
    public const int Version = 4;
    public static IReadOnlyList<int> SupportedVersions { get; } = [Version];

    /// <summary>A request is a few hundred bytes; anything larger is refused unread.</summary>
    public const int MaximumRequestBytes = 16 * 1024;

    public const int MaximumResponseBytes = 64 * 1024;

    public const int MaximumRequestIdLength = 64;

    /// <summary>A connected client must send its whole request within this time.</summary>
    public static readonly TimeSpan RequestReadTimeout = TimeSpan.FromSeconds(2);

    /// <summary>How long a request waits for the one before it to finish (requests run one at a time).</summary>
    public static readonly TimeSpan QueueTimeout = TimeSpan.FromSeconds(4);

    /// <summary>Most concurrent connections (requests still run one at a time).</summary>
    public const int MaximumConnections = 4;

    /// <summary>
    /// How long an answer may take to be written and read by the client. A client that connects
    /// and then stops reading loses its answer after this, and its connection is closed, so it can
    /// hold one of the <see cref="MaximumConnections"/> instances only this long.
    /// </summary>
    public static readonly TimeSpan ResponseWriteTimeout = TimeSpan.FromSeconds(5);

    /// <summary>The most steps one batch.run may hold.</summary>
    public const int MaximumBatchSteps = 3;

    public static string PipeName(string instanceHash) => "FloatingTools.Controller-" + instanceHash;

    public static JsonSerializerOptions Json { get; } = CreateJson();

    private static JsonSerializerOptions CreateJson()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
            MaxDepth = 8,
        };
        options.Converters.Add(new ExactEnumConverterFactory());
        options.MakeReadOnly();
        return options;
    }

    /// <summary>
    /// Enums are written and read only as their exact snake_case name: never a number, never in
    /// another case (System.Text.Json's own enum converter reads names case-insensitively).
    /// </summary>
    internal sealed class ExactEnumConverterFactory : JsonConverterFactory
    {
        public override bool CanConvert(Type typeToConvert) => typeToConvert.IsEnum;

        public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
            (JsonConverter)Activator.CreateInstance(typeof(ExactEnumConverter<>).MakeGenericType(typeToConvert))!;
    }

    private sealed class ExactEnumConverter<T> : JsonConverter<T> where T : struct, Enum
    {
        private static readonly Dictionary<string, T> ByName = Enum.GetValues<T>()
            .ToDictionary(value => JsonNamingPolicy.SnakeCaseLower.ConvertName(value.ToString()), StringComparer.Ordinal);

        private static readonly Dictionary<T, string> ByValue = ByName.ToDictionary(pair => pair.Value, pair => pair.Key);

        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.String && reader.GetString() is { } name && ByName.TryGetValue(name, out var value)
                ? value
                : throw new JsonException($"Not a {typeof(T).Name} name.");

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
            writer.WriteStringValue(ByValue.TryGetValue(value, out var name) ? name : throw new JsonException($"Not a {typeof(T).Name}."));
    }
}

/// <summary>The closed operation table. Nothing outside it can be asked for.</summary>
public static class ControllerOperations
{
    public const string Hello = "hello";
    public const string StateRead = "state.read";
    public const string Activate = "navigation.activate";
    public const string Next = "navigation.next";
    public const string Previous = "navigation.previous";
    public const string ReturnToPrevious = "navigation.return_to_previous";
    public const string PanelOpen = "panel.open";
    public const string PanelClose = "panel.close";
    public const string AppShow = "app.show";
    public const string AppHide = "app.hide";
    public const string Dock = "window.dock";
    public const string AppearanceSet = "appearance.set";
    public const string PanelSetSize = "panel.set_size";
    public const string PanelZoom = "panel.zoom";
    public const string OrderMove = "order.move";
    public const string OrderReset = "order.reset";
    public const string HistoryUndo = "history.undo";
    public const string HistoryRedo = "history.redo";

    /// <summary>Version 2: up to <see cref="ControllerProtocol.MaximumBatchSteps"/> changes, run in order, stopping at the first that does not succeed.</summary>
    public const string BatchRun = "batch.run";

    // Version 3: what FloatingTools offers and how each is permitted, its settings, its pages and
    // its tools' own operations. Reads answer with `data`; changes may run in a batch.
    public const string CapabilitiesRead = "capabilities.read";
    public const string SettingsRead = "settings.read";
    public const string PageOpen = "page.open";
    public const string ShortcutSet = "shortcut.set";
    public const string NotesOpen = "notes.open";
    public const string NotesCreate = "notes.create";
    public const string NotesAppend = "notes.append";
    public const string NotesRead = "notes.read";
    public const string CalendarShowDate = "calendar.show_date";
    public const string CalendarAddEvent = "calendar.add_event";
    public const string CalendarRead = "calendar.read";
    public const string QuickChatNew = "quick_chat.new_conversation";
    public const string QuickChatDraft = "quick_chat.draft";
    public const string TranslationPrepare = "translation.prepare";
    public const string TranslationTranslate = "translation.translate";
    public const string TextCaptureStart = "text_capture.start";

    // The Controller tool's own conversation, exactly as FloatingTools shows it (never written by the model).
    public const string ConversationCopy = "conversation.copy";
    public const string ConversationToNote = "conversation.to_note";

    // Version 4: the colour style (its own setting, apart from Light and Dark), and Quick Chat's composer in its floating window.
    public const string AppearanceSetStyle = "appearance.set_style";
    public const string QuickChatFloatComposer = "quick_chat.float_composer";

    /// <summary>Each operation and the exact type of its arguments.</summary>
    public static IReadOnlyDictionary<string, Type> Arguments { get; } = new Dictionary<string, Type>(StringComparer.Ordinal)
    {
        [Hello] = typeof(EmptyArguments),
        [StateRead] = typeof(EmptyArguments),
        [Activate] = typeof(ActivateArguments),
        [Next] = typeof(ExpectedToolArguments),
        [Previous] = typeof(ExpectedToolArguments),
        [ReturnToPrevious] = typeof(ExpectedToolArguments),
        [PanelOpen] = typeof(ExpectedToolArguments),
        [PanelClose] = typeof(ExpectedToolArguments),
        [AppShow] = typeof(EmptyArguments),
        [AppHide] = typeof(EmptyArguments),
        [Dock] = typeof(DockArguments),
        [AppearanceSet] = typeof(AppearanceArguments),
        [PanelSetSize] = typeof(PanelSizeArguments),
        [PanelZoom] = typeof(ZoomArguments),
        [OrderMove] = typeof(MoveToolArguments),
        [OrderReset] = typeof(OrderArguments),
        [HistoryUndo] = typeof(HistoryArguments),
        [HistoryRedo] = typeof(HistoryArguments),
        [BatchRun] = typeof(BatchArguments),
        [CapabilitiesRead] = typeof(EmptyArguments),
        [SettingsRead] = typeof(SettingsReadArguments),
        [PageOpen] = typeof(PageArguments),
        [ShortcutSet] = typeof(ShortcutArguments),
        [NotesOpen] = typeof(NoteTargetArguments),
        [NotesCreate] = typeof(NoteCreateArguments),
        [NotesAppend] = typeof(NoteAppendArguments),
        [NotesRead] = typeof(NoteTargetArguments),
        [CalendarShowDate] = typeof(DateArguments),
        [CalendarAddEvent] = typeof(CalendarEventArguments),
        [CalendarRead] = typeof(CalendarRangeArguments),
        [QuickChatNew] = typeof(EmptyArguments),
        [QuickChatDraft] = typeof(TextArguments),
        [TranslationPrepare] = typeof(TextArguments),
        [TranslationTranslate] = typeof(TranslateArguments),
        [TextCaptureStart] = typeof(EmptyArguments),
        [ConversationCopy] = typeof(ConversationArguments),
        [ConversationToNote] = typeof(ConversationNoteArguments),
        [AppearanceSetStyle] = typeof(AppearanceStyleArguments),
        [QuickChatFloatComposer] = typeof(EmptyArguments),
    };

    public static IReadOnlyList<string> All { get; } = Arguments.Keys.ToArray();

    /// <summary>Operations that only read (never a batch step).</summary>
    public static bool IsRead(string operation) => operation is Hello or StateRead or CapabilitiesRead or SettingsRead or NotesRead or CalendarRead;

    /// <summary>
    /// The permission category of each operation (docs/controller-permissions.md). The owner's
    /// policy for the category decides whether it runs, is asked for, or is refused. hello,
    /// state.read and capabilities.read carry no content and are always answered.
    /// </summary>
    /// <summary>
    /// The category of one request: an Undo in a content history (with its receipt) takes back a
    /// change the Controller made to content, so it is authorized like adding content, never as
    /// App Control. Everything else by its operation.
    /// </summary>
    public static ControllerPermissionCategory? Category(string operation, object? arguments) =>
        operation is HistoryUndo or HistoryRedo && arguments is HistoryArguments { Context: not ControllerHistoryContext.ToolOrder }
            ? ControllerPermissionCategory.ItemCreate
            : Category(operation);

    public static ControllerPermissionCategory? Category(string operation) => operation switch

    {
        Hello or StateRead or CapabilitiesRead or BatchRun => null,
        SettingsRead => ControllerPermissionCategory.SettingsRead,
        Dock or AppearanceSet or AppearanceSetStyle or PanelSetSize or PanelZoom or OrderMove or OrderReset or ShortcutSet => ControllerPermissionCategory.SettingsChange,
        // Local content that never leaves FloatingTools: opening a note, copying the Controller conversation.
        NotesOpen or ConversationCopy => ControllerPermissionCategory.LocalContent,
        NotesCreate or NotesAppend or ConversationToNote or CalendarAddEvent or QuickChatNew or QuickChatDraft or TranslationPrepare => ControllerPermissionCategory.ItemCreate,
        TranslationTranslate => ControllerPermissionCategory.ExternalSend,
        NotesRead or CalendarRead => ControllerPermissionCategory.ContentDisclosure,
        // Navigation, the panel and windows (Quick Chat's floating composer too: its text stays where it
        // is), pages, the calendar's date, starting a capture the owner draws, and Undo/Redo in a history (item redo stays refused below).
        _ => ControllerPermissionCategory.AppControl,
    };

    /// <summary>Operations that produce text a later step of the same batch can use (text_from_step).</summary>
    public static bool ProducesText(string operation) => operation == TranslationTranslate;

    /// <summary>Operations a batch step may name: every change, never a read and never another batch.</summary>
    public static bool IsBatchStep(string operation) => Arguments.ContainsKey(operation) && !IsRead(operation) && operation != BatchRun;
}

public enum ControllerStatus
{
    Succeeded, InvalidInput, UnsupportedOperation, UnsupportedVersion, Denied,
    Unavailable, Busy, Conflict, NothingToDo, Failed
}

public enum ControllerPersistence { Saved, NotSaved, NotApplicable }

/// <summary>The five tools. Wire names only (the declaration order has no meaning on the wire).</summary>
public enum ControllerTool { Translation, Notes, QuickChat, Calendar, Controller }

public enum ControllerPanel { Closed, ToolMenu, ActiveTool, ApplicationSettings }

public enum ControllerDockSide { Left, Right, Top }

public enum ControllerAppearance { System, Dark, Light }

public enum ControllerTheme { Dark, Light }

/// <summary>The colour styles, chosen apart from <see cref="ControllerAppearance"/>. capabilities.read lists them.</summary>
public enum ControllerAppearanceStyle { Slate, Paper, Ink, Mono, GraphiteTint }

public enum ControllerPanelSize { Standard, Large }

public enum ControllerZoomChange { In, Out, Reset }

public enum ControllerHistoryContext { Notes, QuickChat, Translation, Calendar, ToolOrder }

public enum ControllerLanguage { System, English, Hebrew }

/// <summary>Why FloatingTools cannot act right now (null: it can).</summary>
public enum ControllerBusy { Stopping, CaptureActive, DragActive, NotReady }

/// <summary>Pages and help surfaces page.open can show (each is the same place the owner reaches by hand).</summary>
public enum ControllerPage
{
    Settings, SettingsGeneral, SettingsAi, SettingsToolOrder, SettingsShortcuts, SettingsController, ShortcutGuide,
    Notes, NotesSettings, FormulaGuide,
    TranslationFeed, TranslationSavedWords, TranslationFrequentWords, TranslationSettings,
    QuickChat, QuickChatSettings,
    Calendar, CalendarEvents, CalendarSettings,
}

/// <summary>Which note: the one "Add to Notes" offers (opened last), or one found by its title in FloatingTools.</summary>
public enum ControllerNoteTarget { LastOpened, Title }

public enum ControllerSettingsTopic { Languages, Shortcuts, AiModels }

/// <summary>Which messages of the Controller conversation: all of them, the last answer, or the ones the owner selected.</summary>
public enum ControllerConversationScope { All, LastAnswer, Selected }

/// <summary>What the owner allows for a kind of operation (docs/controller-permissions.md).</summary>
public enum ControllerPermissionCategory
{
    AppControl, SettingsRead, SettingsChange, LocalContent, ItemCreate, ExternalSend, ContentDisclosure, Destructive
}

public enum ControllerPermissionPolicy { Allow, Ask, Deny, Unavailable }

// ---------------------------------------------------------------------- request

/// <summary>The envelope every request has. <c>arguments</c> is read by the operation's own type.</summary>
public sealed record ControllerRequestEnvelope(
    string Protocol,
    int Version,
    string RequestId,
    string Operation,
    JsonElement Arguments);

public sealed record EmptyArguments;

/// <summary>Optional precondition: the tool that must be active (an Undo's guard against a later manual change).</summary>
public sealed record ExpectedToolArguments(ControllerTool? ExpectedTool = null);

public sealed record ActivateArguments(ControllerTool Tool, ControllerTool? ExpectedTool = null);

public sealed record DockArguments(ControllerDockSide Side, ControllerDockSide? ExpectedSide = null);

public sealed record AppearanceArguments(ControllerAppearance Mode, ControllerAppearance? ExpectedMode = null);

/// <summary>The colour style only: System, Dark or Light stays as it is.</summary>
public sealed record AppearanceStyleArguments(ControllerAppearanceStyle Style, ControllerAppearanceStyle? ExpectedStyle = null);

public sealed record PanelSizeArguments(ControllerPanelSize Size, ControllerPanelSize? ExpectedSize = null);

/// <summary>Exactly one of <see cref="Change"/> (a step) or <see cref="Percent"/> (a value, as an Undo uses).</summary>
public sealed record ZoomArguments(ControllerZoomChange? Change = null, int? Percent = null, int? ExpectedPercent = null);

/// <summary>Moves a tool to a 1-based position.</summary>
public sealed record MoveToolArguments(ControllerTool Tool, int Position, IReadOnlyList<ControllerTool>? ExpectedOrder = null);

public sealed record OrderArguments(IReadOnlyList<ControllerTool>? ExpectedOrder = null);

/// <summary>
/// Undo or redo in one context's own history. For the tool order, an Undo of a controller
/// change names the order it expects and how many steps the history should hold, so a manual
/// change made since is never undone in its place. In any other context (Notes, Quick Chat,
/// Translation, Calendar) only an Undo with a <see cref="Receipt"/> runs: the receipt FloatingTools
/// returned (in the inverse) for one change the Controller made there, and only while that change
/// is still the latest in its history. The owner's own changes are never undone from here.
/// </summary>
public sealed record HistoryArguments(
    ControllerHistoryContext Context,
    IReadOnlyList<ControllerTool>? ExpectedOrder = null,
    int? ExpectedUndoCount = null,
    string? Receipt = null);

/// <summary>
/// batch.run: one to three changes, run in order under one queue slot, stopping at the first step
/// that does not succeed. Each step is an operation of this table with its own typed arguments.
/// <see cref="Expected"/> is checked against the state before step 1; any mismatch runs nothing.
/// </summary>
public sealed record BatchArguments(IReadOnlyList<BatchStep> Steps, BatchExpectation? Expected = null);

public sealed record BatchStep(string Operation, JsonElement Arguments);

/// <summary>The state the caller planned against (from its last state.read). Null members are not checked.</summary>
public sealed record BatchExpectation(
    ControllerTool? ActiveTool = null,
    IReadOnlyList<ControllerTool>? ToolOrder = null,
    ControllerDockSide? DockSide = null,
    ControllerAppearance? Appearance = null,
    ControllerPanelSize? PanelSize = null,
    int? ZoomPercent = null);

// Version 3 arguments. Text is the owner's instruction as AI Menu planned it; FloatingTools shows
// it to the owner before anything that needs approval, and never reads it as an instruction.

public sealed record SettingsReadArguments(ControllerSettingsTopic Topic);

public sealed record PageArguments(ControllerPage Page);

/// <summary>A shortcut's keys ("Ctrl+Shift+T"); null keys restore its default keys.</summary>
public sealed record ShortcutArguments(string Id, string? Keys, string? ExpectedKeys = null);

public sealed record NoteTargetArguments(ControllerNoteTarget Note, string? Title = null);

public sealed record NoteCreateArguments(string? Text = null);

/// <summary>Adds to the end of a note: either <see cref="Text"/>, or the text an earlier step of the same batch produced.</summary>
public sealed record NoteAppendArguments(ControllerNoteTarget Note, string? Title = null, string? Text = null, int? TextFromStep = null);

/// <summary>A day as yyyy-MM-dd (the owner's local calendar).</summary>
public sealed record DateArguments(string Date);

public sealed record CalendarEventArguments(string Date, string Text);

public sealed record CalendarRangeArguments(string From, string To);

public sealed record TextArguments(string Text);

/// <summary>translation.translate: the text, and the language to translate it into (a code such as he or en; null: the Translation tool's own route).</summary>
public sealed record TranslateArguments(string Text, string? Language = null);

/// <summary>conversation.copy: which messages of the Controller conversation go to the clipboard, as FloatingTools shows them.</summary>
public sealed record ConversationArguments(ControllerConversationScope Scope);

/// <summary>conversation.to_note: the messages, into a new note (<see cref="Note"/> null) or at the end of the note named.</summary>
public sealed record ConversationNoteArguments(ControllerConversationScope Scope, ControllerNoteTarget? Note = null, string? Title = null);

/// <summary>A request after strict parsing: a known operation and its typed arguments.</summary>
public sealed record ParsedControllerRequest(string RequestId, string Operation, object Arguments);

/// <summary>A batch after strict parsing: each step parsed exactly as a request of its own would be.</summary>
public sealed record ParsedBatch(IReadOnlyList<ParsedControllerRequest> Steps, BatchExpectation? Expected);

// ---------------------------------------------------------------------- response

/// <summary>
/// The answer to every request. <see cref="Changed"/> says whether the application state really
/// changed (checked against the state read after acting); <see cref="Persistence"/> whether the
/// change is saved; <see cref="Inverse"/> is the request that would put it back, guarded by the
/// state this request left.
/// </summary>
public sealed record ControllerResponse(
    string Protocol,
    int Version,
    string? RequestId,
    ControllerStatus Status,
    string? Code,
    string? Message,
    bool Changed,
    ControllerPersistence Persistence,
    ControllerState? Before,
    ControllerState? State,
    ControllerInverse? Inverse,
    ControllerHello? Hello,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ControllerStepResult>? Steps = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonElement? Data = null);

/// <summary>
/// One step of a batch.run that ran. Steps after the first one that did not succeed are not run
/// and not listed, so the list says exactly how far the batch got.
/// </summary>
public sealed record ControllerStepResult(
    string Operation,
    ControllerStatus Status,
    string? Code,
    bool Changed,
    ControllerPersistence Persistence,
    ControllerInverse? Inverse);

public sealed record ControllerInverse(string Operation, JsonElement Arguments);

public sealed record ControllerHello(
    string App,
    string AppVersion,
    IReadOnlyList<int> ProtocolVersions,
    IReadOnlyList<string> Operations);

/// <summary>
/// What FloatingTools looks like now: navigation, windows, appearance, history counts. No tool content:
/// <see cref="ComposerFloating"/> says only that Quick Chat's floating composer is open, never what is in it.
/// </summary>
public sealed record ControllerState(
    ControllerTool ActiveTool,
    ControllerTool? PreviousTool,
    ControllerPanel Panel,
    bool PanelVisible,
    bool AppVisible,
    ControllerBusy? Busy,
    IReadOnlyList<ControllerTool> ToolOrder,
    bool DefaultToolOrder,
    ControllerDockSide? DockSide,
    ControllerAppearance Appearance,
    ControllerAppearanceStyle AppearanceStyle,
    ControllerTheme? AppliedTheme,
    ControllerPanelSize PanelSize,
    int ZoomPercent,
    int ZoomMinimum,
    int ZoomMaximum,
    ControllerLanguage ApplicationLanguage,
    IReadOnlyList<ControllerHistoryCount> History,
    ControllerPage? Page = null,
    bool ComposerFloating = false);

public sealed record ControllerHistoryCount(ControllerHistoryContext Context, int Undo, int Redo);

// ---------------------------------------------------------------------- version 3 data

/// <summary>capabilities.read: every operation with its category and the owner's current policy for it, and the colour styles there are.</summary>
public sealed record ControllerCapabilitiesData(
    IReadOnlyList<ControllerCategoryState> Categories,
    IReadOnlyList<ControllerCapability> Operations,
    IReadOnlyList<ControllerAppearanceStyle> AppearanceStyles);

/// <summary>
/// A permission category as the owner set it. <see cref="NeedsInstruction"/>: such operations run
/// only while the owner's own instruction from FloatingTools' Controller tool is being carried out.
/// </summary>
public sealed record ControllerCategoryState(ControllerPermissionCategory Category, ControllerPermissionPolicy Policy, bool NeedsInstruction);

public sealed record ControllerCapability(string Operation, ControllerPermissionCategory? Category, ControllerPermissionPolicy Policy);

/// <summary>settings.read languages: the configured languages, never anything typed or translated.</summary>
public sealed record ControllerLanguagesData(
    ControllerLanguage ApplicationLanguage,
    string MyLanguage,
    string SecondLanguage,
    string? TranslationTarget,
    bool TranslateCapturedText,
    bool TranslateWordsOnHover);

/// <summary>settings.read shortcuts: each shortcut with the keys it has now (customized or default).</summary>
public sealed record ControllerShortcutData(
    string Id,
    string Group,
    string Scope,
    string Name,
    string Keys,
    bool Customized,
    bool Disabled,
    bool Customizable);

/// <summary>settings.read ai_models: provider and model names per purpose, and whether a key is configured. Never a key.</summary>
public sealed record ControllerAiData(IReadOnlyList<ControllerAiRouteData> Routes, IReadOnlyList<ControllerAiProviderData> Providers);

public sealed record ControllerAiRouteData(string Purpose, string Provider, string Model, bool Ready);

/// <summary>The provider and model an approval named (wire names): what the approved request may use.</summary>
public sealed record ControllerRouteBinding(string Provider, string Model)
{
    public override string ToString() => $"{Provider} · {Model}";
}

public sealed record ControllerAiProviderData(string Provider, string Name, bool HasKey);

/// <summary>notes.read (content disclosure): the note's plain text, bounded.</summary>
public sealed record ControllerNoteData(string Title, string Text, bool Truncated);

/// <summary>calendar.read (content disclosure): the events in a range, bounded.</summary>
public sealed record ControllerCalendarData(IReadOnlyList<ControllerEventData> Events, bool Truncated);

public sealed record ControllerEventData(string Date, string Text);

/// <summary>
/// Messages of the Controller conversation, taken from the conversation FloatingTools shows (never
/// from the model): plain text for the clipboard and Markdown for Notes, oldest first, each with
/// its speaker. Built once, before an approval, so what is approved is what is used.
/// </summary>
public sealed record ControllerTranscript(int Messages, string PlainText, string Markdown);
