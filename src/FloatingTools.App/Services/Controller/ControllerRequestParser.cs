using System.Text.Json;
using System.Text.RegularExpressions;
using FloatingTools.App.Services.Navigation;

namespace FloatingTools.App.Services.Controller;

/// <summary>
/// Reads a request strictly: bounded size and depth, no duplicated or unknown properties, the
/// exact protocol and version, a known operation, and arguments of exactly that operation's type
/// with values in range. Anything else is answered with an error and never reaches an operation.
/// Request text is never logged.
/// </summary>
public static partial class ControllerRequestParser
{
    private static readonly string[] EnvelopeProperties = ["protocol", "version", "request_id", "operation", "arguments"];

    /// <summary>Null when the request is valid (then <paramref name="request"/> is set); otherwise the error to answer with.</summary>
    public static ControllerResponse? TryParse(ReadOnlySpan<byte> utf8, out ParsedControllerRequest? request)
    {
        request = null;
        if (utf8.Length == 0 || utf8.Length > ControllerProtocol.MaximumRequestBytes)
        {
            return Error(null, ControllerStatus.InvalidInput, "request_size", "The request is empty or too large.");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(utf8.ToArray(), new JsonDocumentOptions { MaxDepth = 8 });
        }
        catch (JsonException)
        {
            return Error(null, ControllerStatus.InvalidInput, "malformed_json", "The request is not valid JSON.");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || HasDuplicateProperties(root)
                || !root.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal)
                    .SequenceEqual(EnvelopeProperties.Order(StringComparer.Ordinal)))
            {
                return Error(RequestIdOf(root), ControllerStatus.InvalidInput, "invalid_envelope",
                    "A request has exactly protocol, version, request_id, operation and arguments.");
            }

            ControllerRequestEnvelope envelope;
            try
            {
                envelope = root.Deserialize<ControllerRequestEnvelope>(ControllerProtocol.Json)
                    ?? throw new JsonException();
            }
            catch (JsonException)
            {
                return Error(RequestIdOf(root), ControllerStatus.InvalidInput, "invalid_envelope", "The request envelope has the wrong types.");
            }

            if (envelope.Protocol != ControllerProtocol.Name)
            {
                return Error(null, ControllerStatus.InvalidInput, "wrong_protocol", "This endpoint speaks floatingtools.controller.");
            }

            if (!RequestIdPattern().IsMatch(envelope.RequestId))
            {
                return Error(null, ControllerStatus.InvalidInput, "invalid_request_id",
                    "request_id is 1–64 letters, digits, '-' or '_'.");
            }

            if (!ControllerProtocol.SupportedVersions.Contains(envelope.Version))
            {
                // Answered in the version the request named, so an older client can read why it was
                // refused (it reports a version mismatch instead of an unknown outcome).
                return Error(envelope.RequestId, ControllerStatus.UnsupportedVersion, "unsupported_version",
                    $"Supported protocol versions: {string.Join(", ", ControllerProtocol.SupportedVersions)}.") with { Version = envelope.Version };
            }

            if (!ControllerOperations.Arguments.TryGetValue(envelope.Operation, out var argumentType))
            {
                return Error(envelope.RequestId, ControllerStatus.UnsupportedOperation, "unsupported_operation",
                    "FloatingTools does not offer that operation.");
            }

            object? arguments;
            try
            {
                arguments = envelope.Arguments.ValueKind == JsonValueKind.Object
                    ? envelope.Arguments.Deserialize(argumentType, ControllerProtocol.Json)
                    : null;
            }
            catch (JsonException)
            {
                arguments = null;
            }

            var problem = arguments is null ? "The arguments do not match the operation." : Validate(arguments);
            if (problem is not null)
            {
                return Error(envelope.RequestId, ControllerStatus.InvalidInput, "invalid_arguments", problem);
            }

            if (arguments is BatchArguments batch)
            {
                var steps = new List<ParsedControllerRequest>(batch.Steps.Count);
                foreach (var step in batch.Steps)
                {
                    var stepProblem = ParseStep(envelope.RequestId, step, out var parsedStep);
                    if (stepProblem is not null)
                        return Error(envelope.RequestId, ControllerStatus.InvalidInput, "invalid_arguments", stepProblem);
                    steps.Add(parsedStep!);
                }

                if (BatchProblem(steps) is { } batchProblem)
                    return Error(envelope.RequestId, ControllerStatus.InvalidInput, "invalid_arguments", batchProblem);
                arguments = new ParsedBatch(steps, batch.Expected);
            }
            else if (arguments is NoteAppendArguments { TextFromStep: not null })
            {
                return Error(envelope.RequestId, ControllerStatus.InvalidInput, "invalid_arguments", "text_from_step is used only inside a batch.");
            }

            request = new ParsedControllerRequest(envelope.RequestId, envelope.Operation, arguments!);
            return null;
        }
    }

    /// <summary>
    /// One batch step, parsed exactly as a request of its own: a change of the table (never a read
    /// or another batch) with arguments of exactly its type and in range.
    /// </summary>
    private static string? ParseStep(string requestId, BatchStep step, out ParsedControllerRequest? parsed)
    {
        parsed = null;
        if (!ControllerOperations.IsBatchStep(step.Operation)) return "A batch step is one change of the operation table.";
        object? arguments;
        try
        {
            arguments = step.Arguments.ValueKind == JsonValueKind.Object
                ? step.Arguments.Deserialize(ControllerOperations.Arguments[step.Operation], ControllerProtocol.Json)
                : null;
        }
        catch (JsonException)
        {
            arguments = null;
        }

        if (arguments is null) return "A batch step's arguments do not match its operation.";
        if (Validate(arguments) is { } problem) return problem;
        parsed = new ParsedControllerRequest(requestId, step.Operation, arguments);
        return null;
    }

    /// <summary>Range and consistency rules the types cannot express. Null when the arguments are valid.</summary>
    public static string? Validate(object arguments) => arguments switch
    {
        ZoomArguments zoom when (zoom.Change is null) == (zoom.Percent is null) =>
            "Give either a zoom change or a zoom percentage.",
        ZoomArguments { Percent: { } percent } when percent is < 80 or > 140 || percent % 10 != 0 =>
            "A zoom percentage is 80 to 140 in steps of 10.",
        ZoomArguments { ExpectedPercent: { } expected } when expected is < 80 or > 140 =>
            "The expected zoom is out of range.",
        MoveToolArguments move when move.Position < 1 || move.Position > ToolOrder.All.Count =>
            $"A position is 1 to {ToolOrder.All.Count}.",
        MoveToolArguments { ExpectedOrder: { } order } when !IsCompleteOrder(order) => "The expected order must list each tool once.",
        OrderArguments { ExpectedOrder: { } order } when !IsCompleteOrder(order) => "The expected order must list each tool once.",
        HistoryArguments { ExpectedOrder: { } order } when !IsCompleteOrder(order) => "The expected order must list each tool once.",
        HistoryArguments history when (history.ExpectedOrder is not null || history.ExpectedUndoCount is not null)
                                      && history.Context != ControllerHistoryContext.ToolOrder =>
            "Expected values apply only to the tool order history.",
        HistoryArguments { ExpectedUndoCount: < 0 } => "The expected history count cannot be negative.",
        HistoryArguments { Receipt: { } receipt } history when history.Context == ControllerHistoryContext.ToolOrder || !ReceiptPattern().IsMatch(receipt) =>
            "A receipt is the one FloatingTools returned for a change the Controller made in that tool.",

        BatchArguments batch when batch.Steps.Count is < 1 or > ControllerProtocol.MaximumBatchSteps =>
            $"A batch has 1 to {ControllerProtocol.MaximumBatchSteps} steps.",
        BatchArguments { Expected.ToolOrder: { } order } when !IsCompleteOrder(order) => "The expected order must list each tool once.",
        BatchArguments { Expected.ZoomPercent: { } percent } when percent is < 80 or > 140 => "The expected zoom is out of range.",
        ShortcutArguments shortcut when !ShortcutIdPattern().IsMatch(shortcut.Id) => "That is not a shortcut id.",
        ShortcutArguments { Keys.Length: > 64 } or ShortcutArguments { ExpectedKeys.Length: > 128 } => "The keys are too long.",
        NoteTargetArguments target => TitleProblem(target.Note, target.Title),
        NoteCreateArguments { Text: { } text } => TextProblem(text),
        NoteAppendArguments append when TitleProblem(append.Note, append.Title) is { } problem => problem,
        NoteAppendArguments append when (append.Text is null) == (append.TextFromStep is null) => "Give either text or the step whose text to add.",
        NoteAppendArguments { Text: { } text } => TextProblem(text),
        NoteAppendArguments { TextFromStep: < 1 or > ControllerProtocol.MaximumBatchSteps } => "text_from_step names a step of the same batch.",
        DateArguments date when ParseDate(date.Date) is null => "A date is yyyy-MM-dd.",
        CalendarEventArguments e when ParseDate(e.Date) is null => "A date is yyyy-MM-dd.",
        CalendarEventArguments e when TextProblem(e.Text) is { } problem => problem,
        CalendarEventArguments { Text.Length: > 500 } => "An event's text is at most 500 characters.",
        CalendarRangeArguments range when ParseDate(range.From) is null || ParseDate(range.To) is null => "A date is yyyy-MM-dd.",
        CalendarRangeArguments range when ParseDate(range.To)!.Value.DayNumber - ParseDate(range.From)!.Value.DayNumber is < 0 or >= ControllerDispatcher.MaximumCalendarDays =>
            $"A range is 1 to {ControllerDispatcher.MaximumCalendarDays} days, from before to.",
        TranslateArguments translate when TextProblem(translate.Text) is { } problem => problem,
        TranslateArguments { Language: { } language } when !LanguagePattern().IsMatch(language) => "A language is a code such as en or he.",
        ConversationNoteArguments { Note: null, Title: not null } => "A new note takes no title.",
        ConversationNoteArguments { Note: { } target } conversation => TitleProblem(target, conversation.Title),
        TextArguments text => TextProblem(text.Text),
        _ => null
    };

    /// <summary>
    /// Rules between a batch's steps: text_from_step names an earlier step that produces text,
    /// and starting a capture (which the owner then draws) comes last.
    /// </summary>
    private static string? BatchProblem(IReadOnlyList<ParsedControllerRequest> steps)
    {
        for (var index = 0; index < steps.Count; index++)
        {
            if (steps[index].Arguments is NoteAppendArguments { TextFromStep: { } from }
                && (from > index || !ControllerOperations.ProducesText(steps[from - 1].Operation)))
                return "text_from_step names an earlier step that produces text.";
            if (steps[index].Operation == ControllerOperations.TextCaptureStart && index != steps.Count - 1)
                return "Starting a capture is the last step.";
        }

        return null;
    }

    private static string? TitleProblem(ControllerNoteTarget target, string? title) => target switch
    {
        ControllerNoteTarget.LastOpened when title is not null => "The last opened note takes no title.",
        ControllerNoteTarget.Title when string.IsNullOrWhiteSpace(title) => "Give the note's title.",
        ControllerNoteTarget.Title when title!.Length > ControllerDispatcher.MaximumTitleLength => "The title is too long.",
        _ => null
    };

    private static string? TextProblem(string text) =>
        string.IsNullOrWhiteSpace(text) ? "There is no text."
        : text.Length > ControllerDispatcher.MaximumTextLength ? $"Text is at most {ControllerDispatcher.MaximumTextLength} characters."
        : text.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')) ? "The text has control characters."
        : null;

    private static DateOnly? ParseDate(string text) =>
        DateOnly.TryParseExact(text, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var date)
            ? date : null;

    [GeneratedRegex("^[a-z0-9][a-z0-9.-]{0,63}$")]
    private static partial Regex ShortcutIdPattern();

    [GeneratedRegex("^[a-z]{2,3}$")]
    private static partial Regex LanguagePattern();

    [GeneratedRegex("^[0-9a-f]{32}$")]
    private static partial Regex ReceiptPattern();

    private static bool IsCompleteOrder(IReadOnlyList<ControllerTool> order) =>
        order.Count == Enum.GetValues<ControllerTool>().Length && order.Distinct().Count() == order.Count
        && order.All(Enum.IsDefined);

    public static ControllerResponse Error(string? requestId, ControllerStatus status, string code, string message) =>
        new(ControllerProtocol.Name, ControllerProtocol.Version, requestId, status, code, message,
            Changed: false, ControllerPersistence.NotApplicable, Before: null, State: null, Inverse: null, Hello: null);

    private static string? RequestIdOf(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object
        && root.TryGetProperty("request_id", out var id)
        && id.ValueKind == JsonValueKind.String
        && id.GetString() is { } text
        && RequestIdPattern().IsMatch(text)
            ? text
            : null;

    private static bool HasDuplicateProperties(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (var property in element.EnumerateObject())
                {
                    if (!names.Add(property.Name) || HasDuplicateProperties(property.Value)) return true;
                }

                return false;
            case JsonValueKind.Array:
                return element.EnumerateArray().Any(HasDuplicateProperties);
            default:
                return false;
        }
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")]
    private static partial Regex RequestIdPattern();
}
