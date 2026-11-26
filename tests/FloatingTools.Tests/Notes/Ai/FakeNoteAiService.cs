using FloatingTools.App.Notes.Ai;

namespace FloatingTools.Tests.Notes.Ai;

/// <summary>A scripted AI provider: no network, no credits. Every request it was given is recorded.</summary>
internal sealed class FakeNoteAiService : INoteAiService
{
    public bool IsConfigured { get; set; } = true;

    public List<NoteAiRequest> Requests { get; } = [];

    public List<CancellationToken> Tokens { get; } = [];

    /// <summary>What the provider does with a request (default: an empty replacement).</summary>
    public Func<NoteAiRequest, CancellationToken, Task<NoteAiResponse>> Handler { get; set; } =
        (_, _) => Task.FromResult(new NoteAiResponse(NoteAiResponseKind.Replacement, string.Empty, []));

    public Task<NoteAiResponse> RunAsync(NoteAiRequest request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        Tokens.Add(cancellationToken);
        return Handler(request, cancellationToken);
    }

    public FakeNoteAiService Replies(NoteAiResponseKind kind, string text = "", params string[] formulas)
    {
        Handler = (_, _) => Task.FromResult(new NoteAiResponse(kind, text, formulas));
        return this;
    }

    public FakeNoteAiService Replies(NoteAiResponse response)
    {
        Handler = (_, _) => Task.FromResult(response);
        return this;
    }

    public FakeNoteAiService Fails(NoteAiFailureKind kind)
    {
        Handler = (_, _) => Task.FromException<NoteAiResponse>(new NoteAiException(kind, kind.ToString()));
        return this;
    }

    /// <summary>The next requests stay in flight until the returned source completes them (or they are cancelled).</summary>
    public TaskCompletionSource<NoteAiResponse> Holds()
    {
        var pending = new TaskCompletionSource<NoteAiResponse>();
        Handler = (_, token) =>
        {
            token.Register(() => pending.TrySetCanceled(token));
            return pending.Task;
        };
        return pending;
    }
}
