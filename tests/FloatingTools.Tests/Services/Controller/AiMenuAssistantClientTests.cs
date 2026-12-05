using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Controller;

namespace FloatingTools.Tests.Services.Controller;

/// <summary>
/// FloatingTools' side of AI Menu's assistant protocol ("aimenu.assistant" v1): the shared golden
/// fixture, the exact request shapes FloatingTools sends, strict reading of AI Menu's answers, and the
/// client's behaviour over a real current-user pipe (synthetic server; no AI Menu, no model).
/// </summary>
public sealed class AiMenuAssistantClientTests
{
    private static readonly JsonObject Fixtures = JsonNode.Parse(File.ReadAllText(FixturePath))!.AsObject();

    private static string FixturePath =>
        Path.Combine(AppContext.BaseDirectory, "Services", "Controller", "Fixtures", "aimenu-assistant-protocol-v1.json");

    public static TheoryData<string> ValidRequestNames()
    {
        var data = new TheoryData<string>();
        foreach (var request in Fixtures["requests"]!.AsArray())
            if ((string)request!["expect"]! == "valid") data.Add((string)request["name"]!);
        return data;
    }

    public static TheoryData<string> ResponseNames()
    {
        var data = new TheoryData<string>();
        foreach (var response in Fixtures["responses"]!.AsArray()) data.Add((string)response!["name"]!);
        return data;
    }

    /// <summary>AI Menu keeps the original (tests/AiMenu.Tests/Core/Fixtures) and pins the same hash.</summary>
    [Fact]
    public void Fixture_IsTheCopySharedWithAiMenu()
    {
        var text = File.ReadAllText(FixturePath).ReplaceLineEndings("\n");
        Assert.Equal("5D303CD916F684F94AE2A526EEBEAEB50D8C3178747F9ACD5FC38E2CF0A303E3",
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text))));
        Assert.Equal(AssistantProtocol.Name, (string)Fixtures["protocol"]!);
        Assert.Equal(AssistantProtocol.Version, (int)Fixtures["version"]!);
    }

    [Fact]
    public void PipeNames_MatchTheFixture_AndShareFloatingToolsInstanceHash()
    {
        foreach (var entry in Fixtures["pipe_names"]!.AsArray())
        {
            var hash = AppDataLocation.InstanceHash((string)entry!["user_sid"]!, (string?)entry["scope"]);
            Assert.Equal((string)entry["name"]!, AssistantProtocol.PipeName(hash));
            // The same instance answers AI Menu's control requests under the same hash.
            Assert.EndsWith(hash, ControllerProtocol.PipeName(hash), StringComparison.Ordinal);
        }
    }

    /// <summary>Every valid request in the fixture is exactly what FloatingTools' types serialize.</summary>
    [Theory]
    [MemberData(nameof(ValidRequestNames))]
    public void ValidRequests_AreWhatFloatingToolsSends(string name)
    {
        var wire = Fixtures["requests"]!.AsArray().Single(request => (string)request!["name"]! == name)!["wire"]!;
        var operation = (string)wire["operation"]!;
        var arguments = JsonSerializer.Deserialize(wire["arguments"]!.ToJsonString(), AssistantOperations.Arguments[operation], AssistantProtocol.Json)!;

        var request = new AssistantRequest(AssistantProtocol.Name, AssistantProtocol.Version, (string)wire["request_id"]!, operation,
            JsonSerializer.SerializeToElement(arguments, AssistantOperations.Arguments[operation], AssistantProtocol.Json));
        var sent = JsonSerializer.Serialize(request, AssistantProtocol.Json);

        Assert.True(JsonNode.DeepEquals(wire, JsonNode.Parse(sent)), sent);
    }

    /// <summary>The origin is the endpoint, never a claim: FloatingTools cannot even express one.</summary>
    [Fact]
    public void Requests_CarryNoOriginTargetOrApproval()
    {
        var names = new[] { typeof(AssistantRequest), typeof(AssistantSubmitArguments), typeof(AssistantUndoArguments), typeof(AssistantCancelArguments) }
            .SelectMany(type => type.GetProperties()).Select(property => property.Name.ToLowerInvariant()).ToArray();
        Assert.DoesNotContain(names, name => name.Contains("origin") || name.Contains("target_app") || name.Contains("approv") || name == "target");
    }

    [Theory]
    [MemberData(nameof(ResponseNames))]
    public void Responses_AreReadStrictly(string name)
    {
        var wire = Fixtures["responses"]!.AsArray().Single(response => (string)response!["name"]! == name)!["wire"]!;
        var requestId = (string?)wire["request_id"];
        var frame = Encoding.UTF8.GetBytes(wire.ToJsonString());

        var parsed = AiMenuAssistantPipeClient.Parse(frame, requestId ?? "ft-sent-1");

        if (requestId is null)
        {
            // An answer that cannot name FloatingTools' request is not an answer to it.
            Assert.Null(parsed);
            return;
        }

        Assert.NotNull(parsed);
        Assert.Equal(requestId, parsed!.RequestId);
        // Read back exactly: nothing dropped, nothing added.
        Assert.True(JsonNode.DeepEquals(wire, JsonNode.Parse(JsonSerializer.Serialize(parsed, AssistantProtocol.Json))));
    }

    [Theory]
    [InlineData("{\"protocol\":\"aimenu.assistant\",\"version\":1,\"request_id\":\"other\",\"status\":\"completed\",\"code\":null,\"answer\":\"x\",\"clarification\":null,\"receipt\":null,\"hello\":null}")]
    [InlineData("{\"protocol\":\"floatingtools.controller\",\"version\":1,\"request_id\":\"ft-1\",\"status\":\"completed\",\"code\":null,\"answer\":\"x\",\"clarification\":null,\"receipt\":null,\"hello\":null}")]
    [InlineData("{\"protocol\":\"aimenu.assistant\",\"version\":2,\"request_id\":\"ft-1\",\"status\":\"completed\",\"code\":null,\"answer\":\"x\",\"clarification\":null,\"receipt\":null,\"hello\":null}")]
    [InlineData("{\"protocol\":\"aimenu.assistant\",\"version\":1,\"request_id\":\"ft-1\",\"status\":\"Completed\",\"code\":null,\"answer\":\"x\",\"clarification\":null,\"receipt\":null,\"hello\":null}")]
    [InlineData("{\"protocol\":\"aimenu.assistant\",\"version\":1,\"request_id\":\"ft-1\",\"status\":\"completed\",\"code\":null,\"answer\":\"x\",\"clarification\":null,\"receipt\":null,\"hello\":null,\"approved\":true}")]
    [InlineData("{\"protocol\":\"aimenu.assistant\",\"version\":1,\"request_id\":\"ft-1\",\"status\":\"completed\",\"code\":null,\"answer\":null,\"clarification\":null,\"receipt\":{\"text\":\"t\",\"outcome\":\"applied\",\"undo_id\":\"not-a-handle\",\"steps\":[]},\"hello\":null}")]
    [InlineData("not json")]
    public void Answers_ThatAreNotExactlyTheProtocol_AreRefused(string json)
    {
        Assert.Null(AiMenuAssistantPipeClient.Parse(Encoding.UTF8.GetBytes(json), "ft-1"));
    }

    [Fact]
    public void AnOverlongAnswer_IsRefused()
    {
        var json = $"{{\"protocol\":\"aimenu.assistant\",\"version\":1,\"request_id\":\"ft-1\",\"status\":\"completed\",\"code\":null,\"answer\":\"{new string('a', AssistantProtocol.MaximumAnswerLength + 1)}\",\"clarification\":null,\"receipt\":null,\"hello\":null}}";
        Assert.Null(AiMenuAssistantPipeClient.Parse(Encoding.UTF8.GetBytes(json), "ft-1"));
    }

    // ------------------------------------------------------------------ over a real pipe

    private static string UniqueName() => "AiMenu.Assistant.FtTest-" + Guid.NewGuid().ToString("N")[..12];

    private static string Answer(string requestId, string status = "completed", string? answer = "Done.") =>
        $"{{\"protocol\":\"aimenu.assistant\",\"version\":1,\"request_id\":\"{requestId}\",\"status\":\"{status}\",\"code\":null,\"answer\":{(answer is null ? "null" : "\"" + answer + "\"")},\"clarification\":null,\"receipt\":null,\"hello\":null}}";

    /// <summary>A one-connection synthetic AI Menu: reads one frame, then does what <paramref name="respond"/> says.</summary>
    private static async Task<JsonNode?> ServeOnceAsync(string name, Func<JsonNode, NamedPipeServerStream, CancellationToken, Task> respond, CancellationToken token)
    {
        await using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await server.WaitForConnectionAsync(token);
        var header = new byte[4];
        await server.ReadExactlyAsync(header, token);
        var body = new byte[BinaryPrimitives.ReadInt32LittleEndian(header)];
        await server.ReadExactlyAsync(body, token);
        var request = JsonNode.Parse(body)!;
        await respond(request, server, token);
        return request;
    }

    private static async Task WriteFrameAsync(Stream stream, string json, CancellationToken token)
    {
        var body = Encoding.UTF8.GetBytes(json);
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, body.Length);
        await stream.WriteAsync(header, token);
        await stream.WriteAsync(body, token);
        await stream.FlushAsync(token);
    }

    [Fact]
    public async Task Submit_IsOneFramedRequest_AndItsAnswerIsRead()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = limit.Token;
        var name = UniqueName();
        var server = ServeOnceAsync(name, (request, pipe, t) => WriteFrameAsync(pipe, Answer((string)request["request_id"]!), t), token);
        var client = new AiMenuAssistantPipeClient(name);

        var result = await client.SendAsync("ft-abc", AssistantOperations.Submit,
            new AssistantSubmitArguments("עגון שמאלה", AssistantLanguage.He), token);

        Assert.Equal(AssistantCallKind.Answered, result.Kind);
        Assert.Equal("Done.", result.Response!.Answer);
        var sent = (await server)!;
        Assert.Equal("submit", (string)sent["operation"]!);
        Assert.Equal("עגון שמאלה", (string)sent["arguments"]!["text"]!);
        Assert.Equal("he", (string)sent["arguments"]!["ui_language"]!);
        Assert.Equal(["protocol", "version", "request_id", "operation", "arguments"], sent.AsObject().Select(pair => pair.Key));
    }

    [Fact]
    public async Task NoAiMenu_IsUnavailable_AndNothingWasSent()
    {
        var client = new AiMenuAssistantPipeClient(UniqueName()) { ConnectTimeout = TimeSpan.FromMilliseconds(100) };

        var result = await client.SendAsync("ft-1", AssistantOperations.Hello, new AssistantEmptyArguments(), CancellationToken.None);

        Assert.Equal(AssistantCallKind.Unavailable, result.Kind);
        Assert.Equal("not_running", result.Code);
    }

    [Fact]
    public async Task AConnectionLostAfterSending_IsAnUnknownOutcome()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = limit.Token;
        var name = UniqueName();
        var server = ServeOnceAsync(name, (_, pipe, _) => { pipe.Disconnect(); return Task.CompletedTask; }, token);

        var result = await new AiMenuAssistantPipeClient(name).SendAsync("ft-1", AssistantOperations.Submit,
            new AssistantSubmitArguments("dock left", AssistantLanguage.En), token);
        await server;

        Assert.Equal(AssistantCallKind.UnknownOutcome, result.Kind);
        Assert.Equal("connection_lost", result.Code);
    }

    [Fact]
    public async Task AnAnswerToAnotherRequest_IsAnUnknownOutcome()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = limit.Token;
        var name = UniqueName();
        var server = ServeOnceAsync(name, (_, pipe, t) => WriteFrameAsync(pipe, Answer("ft-someone-else"), t), token);

        var result = await new AiMenuAssistantPipeClient(name).SendAsync("ft-1", AssistantOperations.Submit,
            new AssistantSubmitArguments("dock left", AssistantLanguage.En), token);
        await server;

        Assert.Equal(AssistantCallKind.UnknownOutcome, result.Kind);
        Assert.Equal("invalid_response", result.Code);
    }

    [Fact]
    public async Task CancellingWhileAiMenuWorks_IsAnUnknownOutcome_NeverAResend()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = limit.Token;
        var name = UniqueName();
        var connections = 0;
        var server = ServeOnceAsync(name, async (_, _, t) =>
        {
            Interlocked.Increment(ref connections);
            try { await Task.Delay(Timeout.Infinite, t); } catch (OperationCanceledException) { }
        }, token);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        stop.CancelAfter(300);

        var result = await new AiMenuAssistantPipeClient(name).SendAsync("ft-1", AssistantOperations.Submit,
            new AssistantSubmitArguments("dock left", AssistantLanguage.En), stop.Token);

        Assert.Equal(AssistantCallKind.UnknownOutcome, result.Kind);
        Assert.Equal("cancelled", result.Code);
        Assert.Equal(1, connections);
        limit.Cancel(); // release the synthetic server
        await server;
    }

    [Fact]
    public async Task AVersionRefusal_InAnyVersion_IsAnAnswer()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = limit.Token;
        var name = UniqueName();
        var server = ServeOnceAsync(name, (request, pipe, t) => WriteFrameAsync(pipe,
            $"{{\"protocol\":\"aimenu.assistant\",\"version\":2,\"request_id\":\"{(string)request["request_id"]!}\",\"status\":\"unsupported_version\",\"code\":\"unsupported_version\",\"answer\":null,\"clarification\":null,\"receipt\":null,\"hello\":null}}", t), token);

        var result = await new AiMenuAssistantPipeClient(name).SendAsync("ft-1", AssistantOperations.Hello, new AssistantEmptyArguments(), token);
        await server;

        Assert.Equal(AssistantCallKind.Answered, result.Kind);
        Assert.Equal(AssistantStatus.UnsupportedVersion, result.Response!.Status);
    }

    [Fact]
    public async Task WrongArgumentsForAnOperation_AreAProgrammingError_NotARequest()
    {
        var client = new AiMenuAssistantPipeClient(UniqueName());
        await Assert.ThrowsAsync<ArgumentException>(() => client.SendAsync("ft-1", AssistantOperations.Submit, new AssistantEmptyArguments(), CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => client.SendAsync("ft-1", "read_notes", new AssistantEmptyArguments(), CancellationToken.None));
    }
}
