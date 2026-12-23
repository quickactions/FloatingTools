using FloatingTools.App.Models;
using FloatingTools.App.Services;

namespace FloatingTools.Tests.ViewModels;

/// <summary>
/// A real conversation library whose writes can be made to fail or to wait: a synthetic storage failure, and
/// a moment inside a save that a test can act in. Nothing else about the library is faked.
/// </summary>
internal sealed class ScriptedQuickChatLibrary(IQuickChatLibrary inner) : IQuickChatLibrary
{
    private TaskCompletionSource? _gate;

    /// <summary>Saving a conversation's messages fails, as on a full or read-only disk.</summary>
    public bool FailMessages { get; set; }

    /// <summary>Saving the conversation list (titles and unsent drafts) fails.</summary>
    public bool FailIndex { get; set; }

    /// <summary>Completes when a write has started to wait at the gate.</summary>
    public TaskCompletionSource Waiting { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The next write of either kind waits until <see cref="Release"/>.</summary>
    public void HoldNextWrite()
    {
        Waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _held = _gate;
    }

    private TaskCompletionSource? _held;

    public void Release() => _held?.TrySetResult();

    private async Task BeforeWriteAsync(bool fail)
    {
        if (Interlocked.Exchange(ref _gate, null) is { } gate)
        {
            Waiting.TrySetResult();
            await gate.Task;
        }

        if (fail) throw new IOException("Synthetic storage failure.");
    }

    public Task<QuickChatLibraryState> LoadAsync(CancellationToken cancellationToken = default) => inner.LoadAsync(cancellationToken);

    public async Task SaveAsync(QuickChatLibraryState state, CancellationToken cancellationToken = default)
    {
        await BeforeWriteAsync(FailIndex);
        await inner.SaveAsync(state, cancellationToken);
    }

    public IQuickChatStore StoreFor(Guid conversationId) => new Store(this, inner.StoreFor(conversationId));

    public Task DeleteConversationAsync(Guid conversationId, CancellationToken cancellationToken = default) =>
        inner.DeleteConversationAsync(conversationId, cancellationToken);

    public Task RetainConversationAsync(Guid conversationId, CancellationToken cancellationToken = default) =>
        inner.RetainConversationAsync(conversationId, cancellationToken);

    public Task RestoreRetainedConversationAsync(Guid conversationId, CancellationToken cancellationToken = default) =>
        inner.RestoreRetainedConversationAsync(conversationId, cancellationToken);

    public Task DeleteRetainedConversationAsync(Guid conversationId, CancellationToken cancellationToken = default) =>
        inner.DeleteRetainedConversationAsync(conversationId, cancellationToken);

    public Task DeleteAllRetainedConversationsAsync(CancellationToken cancellationToken = default) =>
        inner.DeleteAllRetainedConversationsAsync(cancellationToken);

    private sealed class Store(ScriptedQuickChatLibrary owner, IQuickChatStore inner) : IQuickChatStore
    {
        public Task<QuickChatConversationState> LoadAsync(CancellationToken cancellationToken = default) => inner.LoadAsync(cancellationToken);

        public async Task SaveAsync(QuickChatConversationState state, CancellationToken cancellationToken = default)
        {
            await owner.BeforeWriteAsync(owner.FailMessages);
            await inner.SaveAsync(state, cancellationToken);
        }
    }
}
