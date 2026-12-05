using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Controller;

namespace FloatingTools.Tests.Services.Controller;

/// <summary>
/// The Controller protocol v3 contract against the golden fixtures that Adaptive AI Menu shares
/// byte for byte: endpoint names, which requests are accepted or refused (and how), and the
/// canonical response shape.
/// </summary>
public sealed class ControllerProtocolTests
{
    private static readonly JsonObject Fixtures = LoadFixtures();

    public static TheoryData<string> RequestNames()
    {
        var data = new TheoryData<string>();
        foreach (var request in Fixtures["requests"]!.AsArray()) data.Add((string)request!["name"]!);
        return data;
    }

    public static TheoryData<string> ResponseNames()
    {
        var data = new TheoryData<string>();
        foreach (var response in Fixtures["responses"]!.AsArray()) data.Add((string)response!["name"]!);
        return data;
    }

    [Fact]
    public void Fixtures_NameThisProtocolAndVersion()
    {
        Assert.Equal(ControllerProtocol.Name, (string)Fixtures["protocol"]!);
        Assert.Equal(ControllerProtocol.Version, (int)Fixtures["version"]!);
    }

    /// <summary>
    /// Adaptive AI Menu keeps a copy of this fixture (tests/AiMenu.Tests/Core/Fixtures/
    /// floatingtools-controller-protocol-v3.json) and pins the same hash, so a change on either side
    /// shows up as a failing test in both until the copies agree again.
    /// </summary>
    [Fact]
    public void Fixtures_AreTheCopySharedWithAdaptiveAiMenu()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Services", "Controller", "Fixtures", "controller-protocol-v3.json");
        var text = File.ReadAllText(path).ReplaceLineEndings("\n");
        Assert.Equal("2233C20C989373058D981598D7F03AD61E67531A9D3136795AF37B5893DFA335",
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text))));
    }

    [Fact]
    public void PipeNames_MatchTheFixtures()
    {
        foreach (var entry in Fixtures["pipe_names"]!.AsArray())
        {
            var sid = (string)entry!["user_sid"]!;
            var scope = (string?)entry["scope"];
            Assert.Equal((string)entry["name"]!, ControllerProtocol.PipeName(AppDataLocation.InstanceHash(sid, scope)));
        }
    }

    [Fact]
    public void PipeNames_DifferByUserAndByIsolatedDataRoot()
    {
        var plain = AppDataLocation.InstanceHash("S-1-5-21-1-2-3-1001", null);
        Assert.NotEqual(plain, AppDataLocation.InstanceHash("S-1-5-21-1-2-3-1002", null));
        Assert.NotEqual(plain, AppDataLocation.InstanceHash("S-1-5-21-1-2-3-1001", AppDataLocation.NormalizeScope(@"C:\temp\a")));
        Assert.Equal(16, plain.Length);
        Assert.Equal(AppDataLocation.NormalizeScope(@"C:\Temp\A\"), AppDataLocation.NormalizeScope(@"c:\temp\a"));
    }

    [Theory]
    [MemberData(nameof(RequestNames))]
    public void Requests_AreAcceptedOrRefusedAsTheFixtureSays(string name)
    {
        var fixture = Fixtures["requests"]!.AsArray().Single(request => (string)request!["name"]! == name)!;
        var bytes = fixture["raw"] is { } raw
            ? Encoding.UTF8.GetBytes((string)raw!)
            : Encoding.UTF8.GetBytes(fixture["wire"]!.ToJsonString());
        var expect = (string)fixture["expect"]!;

        var error = ControllerRequestParser.TryParse(bytes, out var parsed);

        if (expect == "valid")
        {
            Assert.Null(error);
            Assert.NotNull(parsed);
            Assert.Equal((string)fixture["wire"]!["operation"]!, parsed!.Operation);
            // A batch is parsed into its steps (each a complete request of its own).
            Assert.IsType(parsed.Operation == ControllerOperations.BatchRun ? typeof(ParsedBatch) : ControllerOperations.Arguments[parsed.Operation], parsed.Arguments);
            return;
        }

        Assert.NotNull(error);
        Assert.Null(parsed);
        Assert.Equal(expect, Wire(error!.Status));
        Assert.False(error.Changed);
        Assert.Null(error.State);
        Assert.Null(error.Inverse);
    }

    [Theory]
    [MemberData(nameof(ResponseNames))]
    public void Responses_RoundTripToTheCanonicalWire(string name)
    {
        var fixture = Fixtures["responses"]!.AsArray().Single(response => (string)response!["name"]! == name)!;
        var wire = fixture["wire"]!.ToJsonString();

        var response = JsonSerializer.Deserialize<ControllerResponse>(wire, ControllerProtocol.Json)!;
        var again = JsonSerializer.Serialize(response, ControllerProtocol.Json);

        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(wire), JsonNode.Parse(again)), again);
    }

    [Fact]
    public void Hello_ListsExactlyTheOperationTable()
    {
        var hello = Fixtures["responses"]!.AsArray().Single(response => (string)response!["name"]! == "hello")!;
        var listed = hello["wire"]!["hello"]!["operations"]!.AsArray().Select(node => (string)node!).ToArray();
        Assert.Equal(ControllerOperations.All, listed);
    }

    [Fact]
    public void Parser_RefusesOversizedAndDeepRequests()
    {
        var oversized = Encoding.UTF8.GetBytes(Envelope("state.read", "{}", "big").Replace("\"big\"", "\"" + new string('a', 20_000) + "\""));
        Assert.Equal("request_size", ControllerRequestParser.TryParse(oversized, out _)!.Code);

        var deep = Envelope("state.read", "{\"a\":{\"b\":{\"c\":{\"d\":{\"e\":{\"f\":{\"g\":{\"h\":{}}}}}}}}}");
        var error = ControllerRequestParser.TryParse(Encoding.UTF8.GetBytes(deep), out _);
        Assert.NotNull(error);
        Assert.Equal(ControllerStatus.InvalidInput, error!.Status);
    }

    [Theory]
    [InlineData("")]
    [InlineData("has space")]
    [InlineData("ünicode")]
    [InlineData("x/../y")]
    public void Parser_RefusesUnsafeRequestIds(string id)
    {
        var error = ControllerRequestParser.TryParse(Encoding.UTF8.GetBytes(Envelope("state.read", "{}", id)), out _);
        Assert.Equal("invalid_request_id", error!.Code);
        Assert.Null(error.RequestId); // an unsafe id is never echoed
    }

    [Theory]
    [InlineData("panel.zoom", "{\"change\":null,\"percent\":85,\"expected_percent\":null}")]   // not a step
    [InlineData("panel.zoom", "{\"change\":null,\"percent\":150,\"expected_percent\":null}")]  // above the range
    [InlineData("panel.zoom", "{\"change\":null,\"percent\":null,\"expected_percent\":null}")] // neither
    [InlineData("order.move", "{\"tool\":\"notes\",\"position\":0,\"expected_order\":null}")]
    [InlineData("order.reset", "{\"expected_order\":[\"notes\",\"notes\",\"quick_chat\",\"calendar\"]}")]
    [InlineData("order.reset", "{\"expected_order\":[\"notes\",\"translation\"]}")]
    [InlineData("history.undo", "{\"context\":\"notes\",\"expected_order\":[\"translation\",\"notes\",\"quick_chat\",\"calendar\"],\"expected_undo_count\":null}")]
    [InlineData("history.undo", "{\"context\":\"tool_order\",\"expected_order\":null,\"expected_undo_count\":-1}")]
    [InlineData("navigation.activate", "{\"tool\":\"Notes\",\"expected_tool\":null}")]      // enums are lower snake case only
    [InlineData("navigation.activate", "{\"tool\":\"quickChat\",\"expected_tool\":null}")]
    [InlineData("navigation.activate", "{\"expected_tool\":null}")]                         // required argument missing
    [InlineData("window.dock", "{\"side\":\"right\",\"expected_side\":\"Right\"}")]
    [InlineData("window.dock", "{\"side\":\"right\",\"expected_side\":\"\"}")]
    public void Parser_RefusesInvalidArguments(string operation, string arguments)
    {
        var error = ControllerRequestParser.TryParse(Encoding.UTF8.GetBytes(Envelope(operation, arguments)), out _);
        Assert.NotNull(error);
        Assert.Equal(ControllerStatus.InvalidInput, error!.Status);
        Assert.Equal("req-1", error.RequestId);
    }

    [Fact]
    public void Parser_RefusesAJsonArrayOrNonObjectArguments()
    {
        Assert.Equal("invalid_envelope", ControllerRequestParser.TryParse("[]"u8, out _)!.Code);
        Assert.NotNull(ControllerRequestParser.TryParse(Encoding.UTF8.GetBytes(Envelope("state.read", "[]")), out _));
        Assert.NotNull(ControllerRequestParser.TryParse(Encoding.UTF8.GetBytes(Envelope("state.read", "null")), out _));
    }

    [Fact]
    public void Parser_OmittedOptionalExpectationsMeanNoExpectation()
    {
        var error = ControllerRequestParser.TryParse(Encoding.UTF8.GetBytes(Envelope("window.dock", "{\"side\":\"top\"}")), out var parsed);
        Assert.Null(error);
        Assert.Equal(new DockArguments(ControllerDockSide.Top, null), parsed!.Arguments);
    }

    [Fact]
    public void Parser_NeverThrowsOnRandomBytes()
    {
        var random = new Random(7);
        for (var index = 0; index < 500; index++)
        {
            var bytes = new byte[random.Next(0, 300)];
            random.NextBytes(bytes);
            var error = ControllerRequestParser.TryParse(bytes, out var parsed);
            Assert.True(error is not null || parsed is not null);
        }
    }

    private static string Envelope(string operation, string arguments, string id = "req-1") =>
        $"{{\"protocol\":\"floatingtools.controller\",\"version\":3,\"request_id\":\"{id}\",\"operation\":\"{operation}\",\"arguments\":{arguments}}}";

    private static string Wire(ControllerStatus status) => JsonSerializer.Serialize(status, ControllerProtocol.Json).Trim('"');

    private static JsonObject LoadFixtures()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Services", "Controller", "Fixtures", "controller-protocol-v3.json");
        return JsonNode.Parse(File.ReadAllText(path))!.AsObject();
    }
}
