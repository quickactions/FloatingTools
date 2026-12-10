using System.Buffers.Binary;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace FloatingTools.App.Services.Controller;

/// <summary>
/// The AI Menu assistant protocol, version 1, as FloatingTools' Controller tool speaks it: AI Menu
/// hosts the endpoint, FloatingTools is the client. The written specification is
/// docs/controller-assistant.md (mirrored in AI Menu's docs/assistant-protocol.md); both test
/// suites check the same golden fixture, copied byte for byte.
///
/// The request carries no origin and no target: AI Menu treats everything that arrives here as a
/// Controller turn, scoped to FloatingTools, because of where it arrived.
/// </summary>
public static class AssistantProtocol
{
    public const string Name = "aimenu.assistant";
    public const int Version = 1;

    public const int MaximumRequestBytes = 16 * 1024;
    public const int MaximumResponseBytes = 64 * 1024;
    public const int MaximumTextLength = 2000;
    public const int MaximumAnswerLength = 4000;

    /// <summary>How long to wait for AI Menu's endpoint to accept a connection.</summary>
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromMilliseconds(600);

    /// <summary>An instruction: AI Menu answers within 140 s (its turn limit plus FloatingTools' answers).</summary>
    public static readonly TimeSpan SubmitTimeout = TimeSpan.FromSeconds(150);

    /// <summary>Everything else answers at once.</summary>
    public static readonly TimeSpan ShortTimeout = TimeSpan.FromSeconds(10);

    /// <summary>AI Menu's endpoint for this user (and isolation scope): the same 16-character instance hash as the Controller endpoint.</summary>
    public static string PipeName(string instanceHash) => "AiMenu.Assistant-" + instanceHash;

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
        options.Converters.Add(new ControllerProtocol.ExactEnumConverterFactory());
        options.MakeReadOnly();
        return options;
    }
}

public static class AssistantOperations
{
    public const string Hello = "hello";
    public const string Submit = "submit";
    public const string Cancel = "cancel";
    public const string Undo = "undo";
    public const string Reset = "conversation.reset";

    public static IReadOnlyDictionary<string, Type> Arguments { get; } = new Dictionary<string, Type>(StringComparer.Ordinal)
    {
        [Hello] = typeof(AssistantEmptyArguments),
        [Submit] = typeof(AssistantSubmitArguments),
        [Cancel] = typeof(AssistantCancelArguments),
        [Undo] = typeof(AssistantUndoArguments),
        [Reset] = typeof(AssistantEmptyArguments),
    };

    public static IReadOnlyList<string> All { get; } = Arguments.Keys.ToArray();
}

public enum AssistantStatus { Completed, Clarification, Refused, Failed, Busy, Unavailable, Cancelled, InvalidInput, UnsupportedOperation, UnsupportedVersion }

/// <summary>
/// AI Menu's answers given before anything runs there (its access gate). Codes under existing
/// statuses, so protocol version 1 is unchanged. Mirrors AiMenu.Core.Assistant.AssistantAccessCodes.
/// </summary>
public static class AssistantAccessCodes
{
    /// <summary>Unavailable: FloatingTools access is off in AI Menu's Settings.</summary>
    public const string IntegrationOff = "integration_off";

    /// <summary>Refused: AI Menu could not identify the connecting program as FloatingTools.</summary>
    public const string UnknownClient = "unknown_client";

    /// <summary>Refused: this FloatingTools is not the one allowed in AI Menu's Settings.</summary>
    public const string ClientNotAllowed = "client_not_allowed";

    /// <summary>Busy: too many instructions in the last minute or hour.</summary>
    public const string RateLimited = "rate_limited";

    /// <summary>Invalid input: a request id already used.</summary>
    public const string DuplicateRequest = "duplicate_request";
}

public enum AssistantLanguage { En, He }

/// <summary>What a receipt says happened in FloatingTools (AI Menu's reading of FloatingTools' own answers).</summary>
public enum AssistantOutcome { Applied, Partial, NotApplied, Unknown, Undone, PartiallyUndone }

public sealed record AssistantRequest(string Protocol, int Version, string RequestId, string Operation, JsonElement Arguments);
public sealed record AssistantEmptyArguments;
public sealed record AssistantSubmitArguments(string Text, AssistantLanguage UiLanguage);
public sealed record AssistantCancelArguments(string TargetRequestId);
public sealed record AssistantUndoArguments(string UndoId, AssistantLanguage UiLanguage);

public sealed record AssistantResponse(
    string Protocol,
    int Version,
    string? RequestId,
    AssistantStatus Status,
    string? Code,
    string? Answer,
    AssistantClarification? Clarification,
    AssistantReceipt? Receipt,
    AssistantHello? Hello);

public sealed record AssistantClarification(string Question, IReadOnlyList<string> Options);
public sealed record AssistantReceipt(string Text, AssistantOutcome Outcome, string? UndoId, IReadOnlyList<AssistantReceiptStep> Steps);
public sealed record AssistantReceiptStep(string Action, string Outcome);
public sealed record AssistantHello(string App, string AppVersion, IReadOnlyList<int> ProtocolVersions, IReadOnlyList<string> Operations, bool Ready);

/// <summary>How a call to AI Menu ended, as far as FloatingTools can know.</summary>
public enum AssistantCallKind
{
    /// <summary>AI Menu answered; the response says what happened.</summary>
    Answered,

    /// <summary>Nothing reached AI Menu (not running, or the name belongs to another user). Nothing happened.</summary>
    Unavailable,

    /// <summary>The request may have reached AI Menu but no valid answer came back. Never resent.</summary>
    UnknownOutcome,
}

public sealed record AssistantCallResult(AssistantCallKind Kind, AssistantResponse? Response, string Code);

/// <summary>Sends one request to AI Menu's assistant endpoint and reads its one answer.</summary>
public interface IAiMenuAssistant
{
    /// <summary>Sends <paramref name="operation"/> as request <paramref name="requestId"/> (a new id per request: an instruction is cancelled by its id).</summary>
    Task<AssistantCallResult> SendAsync(string requestId, string operation, object arguments, CancellationToken cancellationToken);

    static string NewRequestId() => "ft-" + Guid.NewGuid().ToString("N")[..24];
}

/// <summary>An assistant that is never there (a panel built without the app's Controller client).</summary>
public sealed class DisconnectedAiMenuAssistant : IAiMenuAssistant
{
    public static DisconnectedAiMenuAssistant Instance { get; } = new();

    private DisconnectedAiMenuAssistant() { }

    public Task<AssistantCallResult> SendAsync(string requestId, string operation, object arguments, CancellationToken cancellationToken) =>
        Task.FromResult(new AssistantCallResult(AssistantCallKind.Unavailable, null, "not_running"));
}

/// <summary>
/// The current-user named-pipe client of AI Menu's assistant endpoint. It connects only to an
/// endpoint owned by the current Windows user (PipeOptions.CurrentUserOnly), sends one framed
/// request (4-byte little-endian length, UTF-8 JSON) and reads one framed answer, strictly. All
/// I/O is asynchronous, so the UI thread stays free while AI Menu calls back into FloatingTools'
/// Controller endpoint (which runs on the UI thread). A request is never sent twice.
/// </summary>
public sealed class AiMenuAssistantPipeClient : IAiMenuAssistant
{
    private readonly string _pipeName;

    public AiMenuAssistantPipeClient(string pipeName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        _pipeName = pipeName;
    }

    public static AiMenuAssistantPipeClient ForCurrentUser(ControllerInstructionScope? instruction = null, IAiMenuServerTrust? serverTrust = null) =>
        new(AssistantProtocol.PipeName(AppDataLocation.InstanceHash(AppDataLocation.IsolationScope))) { Instruction = instruction, ServerTrust = serverTrust };

    /// <summary>Checked after connecting and before anything is written (production: the paired AI Menu).</summary>
    public IAiMenuServerTrust? ServerTrust { get; init; }

    public string PipeName => _pipeName;

    public TimeSpan ConnectTimeout { get; init; } = AssistantProtocol.ConnectTimeout;

    /// <summary>
    /// The owner's running instruction: when an instruction is submitted, the AI Menu process that
    /// answers it (as Windows reports the pipe server) is the one allowed to carry it out.
    /// </summary>
    public ControllerInstructionScope? Instruction { get; init; }

    public async Task<AssistantCallResult> SendAsync(string requestId, string operation, object arguments, CancellationToken cancellationToken)
    {
        if (!AssistantOperations.Arguments.TryGetValue(operation, out var type) || arguments.GetType() != type)
            throw new ArgumentException("Not an operation of the assistant protocol, or the wrong arguments.", nameof(operation));
        var request = new AssistantRequest(AssistantProtocol.Name, AssistantProtocol.Version, requestId, operation,
            JsonSerializer.SerializeToElement(arguments, type, AssistantProtocol.Json));
        return await SendAsync(request, operation == AssistantOperations.Submit ? AssistantProtocol.SubmitTimeout : AssistantProtocol.ShortTimeout,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Sends a request whose id the caller chose (an instruction can then be cancelled by it).</summary>
    public async Task<AssistantCallResult> SendAsync(AssistantRequest request, TimeSpan responseTimeout, CancellationToken cancellationToken)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(request, AssistantProtocol.Json);
        if (body.Length > AssistantProtocol.MaximumRequestBytes)
            throw new ArgumentException("The request is larger than the protocol allows.", nameof(request));

        var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await using (pipe.ConfigureAwait(false))
        {
            try
            {
                await pipe.ConnectAsync((int)ConnectTimeout.TotalMilliseconds, cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException) { return new(AssistantCallKind.Unavailable, null, "not_running"); }
            catch (IOException) { return new(AssistantCallKind.Unavailable, null, "not_running"); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return new(AssistantCallKind.Unavailable, null, "cancelled"); }
            // CurrentUserOnly: the name exists but belongs to another user. Never talk to it.
            catch (UnauthorizedAccessException) { return new(AssistantCallKind.Unavailable, null, "not_accessible"); }

            // Who answers, as Windows reports the pipe's server: a program other than the paired AI
            // Menu gets nothing, not even a hello.
            var server = PipePeers.Server(pipe);
            if (ServerTrust?.Check(server) is { } refusal) return new(AssistantCallKind.Unavailable, null, refusal);

            if (request.Operation == AssistantOperations.Submit && Instruction is { } instruction)
            {
                instruction.IdentifyServer(server.ProcessId, server.ImagePath);
            }

            // From here the request may reach AI Menu: any failure is an unknown outcome.
            using var answer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            answer.CancelAfter(responseTimeout);
            byte[]? frame;
            try
            {
                var header = new byte[4];
                BinaryPrimitives.WriteInt32LittleEndian(header, body.Length);
                await pipe.WriteAsync(header, answer.Token).ConfigureAwait(false);
                await pipe.WriteAsync(body, answer.Token).ConfigureAwait(false);
                await pipe.FlushAsync(answer.Token).ConfigureAwait(false);
                frame = await ReadFrameAsync(pipe, answer.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return new(AssistantCallKind.UnknownOutcome, null, "cancelled");
            }
            catch (OperationCanceledException) { return new(AssistantCallKind.UnknownOutcome, null, "timeout"); }
            catch (IOException) { return new(AssistantCallKind.UnknownOutcome, null, "connection_lost"); }

            var response = Parse(frame, request.RequestId);
            return response is null
                ? new(AssistantCallKind.UnknownOutcome, null, "invalid_response")
                : new(AssistantCallKind.Answered, response, response.Code ?? "");
        }
    }

    /// <summary>
    /// Strictly reads AI Menu's answer to <paramref name="requestId"/>: the exact protocol, this
    /// version (or a version refusal in any version), the same request id, bounded plain text.
    /// Null for anything else.
    /// </summary>
    public static AssistantResponse? Parse(byte[]? frame, string requestId)
    {
        if (frame is null) return null;
        try
        {
            var response = JsonSerializer.Deserialize<AssistantResponse>(frame, AssistantProtocol.Json);
            if (response is null || response.Protocol != AssistantProtocol.Name || response.RequestId != requestId) return null;
            var versionOk = response.Version == AssistantProtocol.Version
                || response.Status == AssistantStatus.UnsupportedVersion && response.Receipt is null && response.Answer is null;
            if (!versionOk) return null;
            if (response.Answer is { Length: > AssistantProtocol.MaximumAnswerLength }
                || response.Receipt is { } receipt && (receipt.Text.Length > AssistantProtocol.MaximumAnswerLength || receipt.Steps.Count > 10
                    || receipt.UndoId is { } undo && !Guid.TryParseExact(undo, "N", out _))
                || response.Clarification is { } clarification && (clarification.Question.Length > AssistantProtocol.MaximumAnswerLength
                    || clarification.Options.Count > 6 || clarification.Options.Any(o => o.Length > 300)))
                return null;
            return response;
        }
        catch (JsonException) { return null; }
    }

    private static async Task<byte[]?> ReadFrameAsync(Stream stream, CancellationToken cancellationToken)
    {
        var header = new byte[4];
        await stream.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length <= 0 || length > AssistantProtocol.MaximumResponseBytes) return null;
        var body = new byte[length];
        await stream.ReadExactlyAsync(body, cancellationToken).ConfigureAwait(false);
        return body;
    }
}
