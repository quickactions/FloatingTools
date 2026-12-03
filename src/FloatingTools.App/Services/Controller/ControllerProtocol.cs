using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace FloatingTools.App.Services.Controller;

/// <summary>
/// The FloatingTools Controller protocol, version 1: a closed table of operations that a local
/// controller (Adaptive AI Menu) can ask FloatingTools to perform. The written specification is
/// docs/controller-protocol.md; the golden fixtures in tests/…/Controller/Fixtures are shared
/// byte-for-byte with Adaptive AI Menu's mirrored contract.
/// </summary>
public static class ControllerProtocol
{
    public const string Name = "floatingtools.controller";
    public const int Version = 1;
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
    private sealed class ExactEnumConverterFactory : JsonConverterFactory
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
    };

    public static IReadOnlyList<string> All { get; } = Arguments.Keys.ToArray();

    /// <summary>Operations that only read.</summary>
    public static bool IsRead(string operation) => operation is Hello or StateRead;
}

public enum ControllerStatus
{
    Succeeded, InvalidInput, UnsupportedOperation, UnsupportedVersion, Denied,
    Unavailable, Busy, Conflict, NothingToDo, Failed
}

public enum ControllerPersistence { Saved, NotSaved, NotApplicable }

public enum ControllerTool { Translation, Notes, QuickChat, Calendar }

public enum ControllerPanel { Closed, ToolMenu, ActiveTool, ApplicationSettings }

public enum ControllerDockSide { Left, Right, Top }

public enum ControllerAppearance { System, Dark, Light }

public enum ControllerTheme { Dark, Light }

public enum ControllerPanelSize { Standard, Large }

public enum ControllerZoomChange { In, Out, Reset }

public enum ControllerHistoryContext { Notes, QuickChat, Translation, Calendar, ToolOrder }

public enum ControllerLanguage { System, English, Hebrew }

/// <summary>Why FloatingTools cannot act right now (null: it can).</summary>
public enum ControllerBusy { Stopping, CaptureActive, DragActive, NotReady }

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

public sealed record PanelSizeArguments(ControllerPanelSize Size, ControllerPanelSize? ExpectedSize = null);

/// <summary>Exactly one of <see cref="Change"/> (a step) or <see cref="Percent"/> (a value, as an Undo uses).</summary>
public sealed record ZoomArguments(ControllerZoomChange? Change = null, int? Percent = null, int? ExpectedPercent = null);

/// <summary>Moves a tool to a 1-based position.</summary>
public sealed record MoveToolArguments(ControllerTool Tool, int Position, IReadOnlyList<ControllerTool>? ExpectedOrder = null);

public sealed record OrderArguments(IReadOnlyList<ControllerTool>? ExpectedOrder = null);

/// <summary>
/// Undo or redo in one context's own history. For the tool order, an Undo of a controller
/// change names the order it expects and how many steps the history should hold, so a manual
/// change made since is never undone in its place.
/// </summary>
public sealed record HistoryArguments(
    ControllerHistoryContext Context,
    IReadOnlyList<ControllerTool>? ExpectedOrder = null,
    int? ExpectedUndoCount = null);

/// <summary>A request after strict parsing: a known operation and its typed arguments.</summary>
public sealed record ParsedControllerRequest(string RequestId, string Operation, object Arguments);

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
    ControllerHello? Hello);

public sealed record ControllerInverse(string Operation, JsonElement Arguments);

public sealed record ControllerHello(
    string App,
    string AppVersion,
    IReadOnlyList<int> ProtocolVersions,
    IReadOnlyList<string> Operations);

/// <summary>What FloatingTools looks like now: navigation, windows, appearance, history counts. No tool content.</summary>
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
    ControllerTheme? AppliedTheme,
    ControllerPanelSize PanelSize,
    int ZoomPercent,
    int ZoomMinimum,
    int ZoomMaximum,
    ControllerLanguage ApplicationLanguage,
    IReadOnlyList<ControllerHistoryCount> History);

public sealed record ControllerHistoryCount(ControllerHistoryContext Context, int Undo, int Redo);
