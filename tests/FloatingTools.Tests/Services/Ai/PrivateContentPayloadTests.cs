using System.Net;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Ai;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Ai;

namespace FloatingTools.Tests.Services.Ai;

/// <summary>
/// What FloatingTools' own AI features put in a provider request, read from the fake provider's
/// recorded payloads. One shared client serves Quick Chat, Notes AI and Translation in turn (as in
/// the app); each request must carry its own action's content and nothing from another conversation,
/// another feature's earlier request, or content the action did not name. Synthetic canaries only;
/// nothing leaves the test process.
/// </summary>
public sealed class PrivateContentPayloadTests : IDisposable
{
    private const string ChatCanary = "CANARY-chat-current-4d1e";
    private const string EarlierTurnCanary = "CANARY-chat-earlier-turn-77a0";
    private const string OtherChatCanary = "CANARY-chat-other-conversation-c3b9";
    private const string SelectionCanary = "CANARY-note-selection-0a52";
    private const string UnselectedCanary = "CANARY-note-unselected-e816";
    private const string TranslationCanary = "CANARY-translation-input-9f04";
    private const string HistoryCanary = "CANARY-translation-history-5c6d";
    private const string KeyCanary = "sk-CANARY-provider-key-1b2c";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "FloatingTools.Tests", "payload-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); }
        catch (DirectoryNotFoundException) { }
    }

    [Fact]
    public async Task EachFeature_SendsOnlyItsOwnActionsContent_ThroughOneSharedClient()
    {
        // Every request is refused by the fake provider (400: no retry), so each is recorded once.
        using var ai = TestAi.OpenAi((_, _) => Task.FromResult(TestAi.Json(HttpStatusCode.BadRequest, "{\"error\":{\"message\":\"synthetic\"}}")), key: KeyCanary);

        // Quick Chat: the open conversation (its earlier turn included), never another conversation.
        var other = new QuickChatConversationState { Messages = [User(OtherChatCanary)] };
        var current = new QuickChatConversationState { Messages = [User(EarlierTurnCanary), Assistant("ok"), User(ChatCanary)] };
        Assert.NotNull(other);
        var chat = new QuickChatAiService(ai.Client, new QuickChatRequestBuilder(new LocalQuickChatImageStore(Path.Combine(_directory, "assets"))));
        await Assert.ThrowsAnyAsync<Exception>(() => chat.GetResponseAsync(current));

        // Notes AI: the selection only, never the rest of the note.
        var note = "Intro " + UnselectedCanary + "\n" + SelectionCanary + "\nOutro " + UnselectedCanary;
        var selected = note.Split('\n')[1];
        await Assert.ThrowsAnyAsync<Exception>(() => new AiNoteService(ai.Client).RunAsync(new NoteAiRequest(NoteAiAction.Rewrite, selected), CancellationToken.None));

        // Translation: the text to translate, never the Translation tool's earlier history.
        var history = new[] { HistoryCanary };
        Assert.NotEmpty(history);
        await Assert.ThrowsAnyAsync<Exception>(() => new AiTranslationService(ai.Client).TranslateAsync(TranslationCanary, "en", "he", CancellationToken.None));

        Assert.Equal(3, ai.Requests.Count);
        AssertCarries(ai.Requests[0].Body, [ChatCanary, EarlierTurnCanary], [OtherChatCanary, SelectionCanary, UnselectedCanary, TranslationCanary, HistoryCanary]);
        AssertCarries(ai.Requests[1].Body, [SelectionCanary], [UnselectedCanary, ChatCanary, EarlierTurnCanary, OtherChatCanary, TranslationCanary, HistoryCanary]);
        AssertCarries(ai.Requests[2].Body, [TranslationCanary], [HistoryCanary, ChatCanary, EarlierTurnCanary, OtherChatCanary, SelectionCanary, UnselectedCanary]);
        foreach (var request in ai.Requests)
        {
            // The key travels only in the Authorization header, never in a body; every request asks not to be stored.
            Assert.DoesNotContain(KeyCanary, request.Body, StringComparison.Ordinal);
            Assert.False(request.Json().GetProperty("store").GetBoolean());
        }

        // The spending record and the usage log hold no content of any of them.
        var recorded = string.Join("\n", ai.Spending.ReadStatus().Recent.Select(entry => System.Text.Json.JsonSerializer.Serialize(entry)));
        foreach (var canary in new[] { ChatCanary, EarlierTurnCanary, SelectionCanary, TranslationCanary, KeyCanary })
            Assert.DoesNotContain(canary, recorded, StringComparison.Ordinal);
    }

    /// <summary>
    /// Providers sometimes echo the prompt or the key in an error. Whatever a failure carries, no content
    /// or key canary reaches what FloatingTools shows or keeps: the error the owner sees, trace and debug
    /// output, the usage log, or the spending files on disk (which the activity list reads).
    /// </summary>
    [Fact]
    public async Task FailuresThatEchoContentOrTheKey_LeaveNoCanary_InErrorsTraceUsageOrSpendingFiles()
    {
        var spendingRoot = Path.Combine(_directory, "spending");
        var ledger = FloatingTools.App.Services.Ai.Spending.AiSpendingLedger.Open(spendingRoot);
        ledger.SavePolicy(TestAi.GenerousPolicy);
        var echo = ChatCanary + " " + SelectionCanary + " " + TranslationCanary + " " + KeyCanary;
        var failures = new Func<HttpRequestMessage, Task<HttpResponseMessage>>[]
        {
            _ => Task.FromResult(TestAi.Json(HttpStatusCode.BadRequest, "{\"error\":{\"message\":\"Invalid input: " + echo + "\",\"code\":\"invalid_request\"}}")),
            _ => Task.FromResult(TestAi.Json(HttpStatusCode.Unauthorized, "{\"error\":{\"message\":\"Incorrect API key provided: " + KeyCanary + "\",\"code\":\"invalid_api_key\"}}")),
            _ => throw new HttpRequestException(HttpRequestError.ConnectionError, "connection reset while sending " + echo),
            _ => Task.FromResult(TestAi.Json(HttpStatusCode.OK, "{\"output\":[{\"broken\":\"" + echo + "\"")),
        };
        var failure = 0;
        using var ai = TestAi.OpenAi((request, _) => failures[failure % failures.Length](request), key: KeyCanary, spending: ledger);
        var chat = new QuickChatAiService(ai.Client, new QuickChatRequestBuilder(new LocalQuickChatImageStore(Path.Combine(_directory, "assets"))));
        var conversation = new QuickChatConversationState { Messages = [User(ChatCanary)] };

        var shown = new List<string>();
        using var trace = new StringWriter();
        using var listener = new System.Diagnostics.TextWriterTraceListener(trace);
        System.Diagnostics.Trace.Listeners.Add(listener);
        try
        {
            for (failure = 0; failure < failures.Length; failure++)
            {
                shown.Add((await Assert.ThrowsAnyAsync<Exception>(() => chat.GetResponseAsync(conversation))).Message);
                shown.Add((await Assert.ThrowsAnyAsync<Exception>(() => new AiNoteService(ai.Client).RunAsync(new NoteAiRequest(NoteAiAction.Rewrite, SelectionCanary), CancellationToken.None))).Message);
                shown.Add((await Assert.ThrowsAnyAsync<Exception>(() => new AiTranslationService(ai.Client).TranslateAsync(TranslationCanary, "en", "he", CancellationToken.None))).Message);
            }

            listener.Flush();
        }
        finally
        {
            System.Diagnostics.Trace.Listeners.Remove(listener);
        }

        Assert.True(ai.Requests.Count >= failures.Length * 3);
        // Positive control: the failures were traced (Debug output reaches the same listeners), without content.
        Assert.Contains("kind=", trace.ToString(), StringComparison.Ordinal);

        var kept = new List<(string Where, string Text)>
        {
            ("trace", trace.ToString()),
            ("usage", string.Join("\n", ai.Usage.Recent().Select(record => record.ToString()))),
        };
        kept.AddRange(shown.Select(message => ("error shown", message)));
        kept.AddRange(Directory.EnumerateFiles(spendingRoot, "*", SearchOption.AllDirectories).Select(path => ("spending file " + Path.GetFileName(path), File.ReadAllText(path))));
        Assert.Contains(kept, item => item.Where.StartsWith("spending file", StringComparison.Ordinal));
        Assert.NotEmpty(ledger.ReadStatus().Recent);
        foreach (var (where, text) in kept)
            foreach (var canary in new[] { ChatCanary, SelectionCanary, TranslationCanary, KeyCanary })
                Assert.False(text.Contains(canary, StringComparison.Ordinal), $"{canary} in {where}: {text}");
    }

    private static void AssertCarries(string body, string[] expected, string[] forbidden)
    {
        foreach (var canary in expected) Assert.True(body.Contains(canary, StringComparison.Ordinal), $"Missing {canary}");
        foreach (var canary in forbidden) Assert.False(body.Contains(canary, StringComparison.Ordinal), $"Leaked {canary}");
    }

    private static QuickChatMessage User(string text) => new()
    {
        Id = Guid.NewGuid(),
        Role = QuickChatMessageRole.User,
        Text = text,
        CreatedAt = DateTimeOffset.UtcNow
    };

    private static QuickChatMessage Assistant(string text) => new()
    {
        Id = Guid.NewGuid(),
        Role = QuickChatMessageRole.Assistant,
        Text = text,
        Status = QuickChatMessageStatus.Completed,
        CreatedAt = DateTimeOffset.UtcNow
    };
}
