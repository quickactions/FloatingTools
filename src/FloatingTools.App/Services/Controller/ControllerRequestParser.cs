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
                return Error(envelope.RequestId, ControllerStatus.UnsupportedVersion, "unsupported_version",
                    $"Supported protocol versions: {string.Join(", ", ControllerProtocol.SupportedVersions)}.");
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

            request = new ParsedControllerRequest(envelope.RequestId, envelope.Operation, arguments!);
            return null;
        }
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
        _ => null
    };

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
