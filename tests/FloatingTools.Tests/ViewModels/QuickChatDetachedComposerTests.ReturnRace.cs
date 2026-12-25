using FloatingTools.App.Services;
using FloatingTools.App.ViewModels;

namespace FloatingTools.Tests.ViewModels;

/// <summary>
/// Return from the panel while an image of a floating draft is being removed: the file is going away, so
/// the panel must not take the images until the removal is over.
/// </summary>
public sealed partial class QuickChatDetachedComposerTests
{
    [Theory]
    [InlineData("the X, one image")]
    [InlineData("remove all")]
    [InlineData("the panel's preview")]
    public async Task PanelReturn_WhileAnImageIsBeingRemoved_TakesNothing_AndWorksOnceItIsGone(string how)
    {
        await _viewModel.InitializeAsync();
        var composer = await DetachAsync("first");
        Assert.True(await PasteAsync(composer));
        var other = composer.ActiveDraft!.Attachments[0];
        Add(composer, "second");
        Assert.True(await PasteAsync(composer));
        Assert.True(await PasteAsync(composer));
        var (one, two) = (composer.ActiveDraft!.Attachments[0], composer.ActiveDraft.Attachments[1]);
        var availability = 0;
        _viewModel.ReturnComposerCommand.CanExecuteChanged += (_, _) => availability++;
        var refocus = 0;                        // the floating window takes the keyboard back on this
        composer.OwnImageRemovalFinished += (_, _) => refocus++;
        Assert.True(_viewModel.ReturnComposerCommand.CanExecute(null));

        // "Remove all" waits on its second image: one is already gone, the rest is still to go.
        _deletes.Hold(skip: how == "remove all" ? 1 : 0);
        var removal = how switch
        {
            "the X, one image" => composer.RemoveImageCommand.ExecuteAsync(one),
            "remove all" => composer.RemoveAllImagesCommand.ExecuteAsync(null),
            _ => _viewModel.RemovePendingAttachmentCommand.ExecuteAsync(one)
        };
        await _deletes.Waiting.Task;
        var held = composer.ActiveDraft.Attachments.ToList();

        Assert.False(composer.CanReturn);
        Assert.False(_viewModel.ReturnComposerCommand.CanExecute(null));
        Assert.True(availability > 0, "the panel's button was not told");
        await _viewModel.ReturnComposerCommand.ExecuteAsync(null);      // and the command itself refuses

        Assert.Same(composer, _viewModel.DetachedComposer);
        Assert.Empty(_viewModel.PendingAttachments);
        Assert.Equal(string.Empty, _viewModel.DraftText);
        Assert.Equal("second", composer.ActiveDraft.Text);
        Assert.Equal(held, composer.ActiveDraft.Attachments);
        Assert.Equal([other], composer.Drafts[0].Attachments);

        var told = availability;
        _deletes.Release();
        await removal;

        Assert.Equal(how == "the panel's preview" ? 0 : 1, refocus);
        Assert.True(availability > told);
        Assert.True(_viewModel.ReturnComposerCommand.CanExecute(null));
        await _viewModel.ReturnComposerCommand.ExecuteAsync(null);

        Assert.Null(_viewModel.DetachedComposer);
        Assert.Equal(how == "remove all" ? [other] : [other, two], _viewModel.PendingAttachments);
        Assert.All(_viewModel.PendingAttachments, item => Assert.True(File.Exists(item.RuntimePath), item.RuntimePath));
        Assert.Contains("second", _viewModel.DraftText);
    }

    [Fact]
    public async Task PanelReturn_ARemovalThatBeginsWhileItOpensTheChat_IsSeenBeforeAnythingMoves()
    {
        await StartBothAsync();
        var (alpha, beta) = await TwoChatsAsync();
        await SwitchPanelToAsync(alpha);
        var composer = await DetachAsync("for alpha");
        Assert.True(await PasteAsync(composer));
        var picture = composer.ActiveDraft!.Attachments[0];
        await SwitchPanelToAsync(beta);

        // Raised when the panel has opened the drafts' chat again: after the waits, before the transfer.
        Task? removal = null;
        void StartRemoving(object? sender, EventArgs e)
        {
            _viewModel.ComposerHistoryResetRequested -= StartRemoving;
            _deletes.Hold();
            removal = composer.RemoveAllImagesCommand.ExecuteAsync(null);
        }

        _viewModel.ComposerHistoryResetRequested += StartRemoving;
        await _viewModel.ReturnComposerCommand.ExecuteAsync(null);

        Assert.NotNull(removal);
        Assert.False(removal!.IsCompleted);
        Assert.Same(composer, _viewModel.DetachedComposer);
        Assert.Empty(_viewModel.PendingAttachments);
        Assert.Equal("for alpha", composer.ActiveDraft.Text);
        Assert.Equal([picture], composer.ActiveDraft.Attachments);

        _deletes.Release();
        await removal;
        await _viewModel.ReturnComposerCommand.ExecuteAsync(null);

        Assert.Null(_viewModel.DetachedComposer);
        Assert.Empty(_viewModel.PendingAttachments);
        Assert.Equal("for alpha", _viewModel.DraftText);
    }

    [Fact]
    public async Task PanelReturn_TakesTheDraftsAsTheyAreAfterTheWait_NotAsTheyWereWhenPressed()
    {
        await StartBothAsync();
        var (alpha, beta) = await TwoChatsAsync();
        await SwitchPanelToAsync(alpha);
        var composer = await DetachAsync("for alpha");
        Assert.True(await PasteAsync(composer));
        Assert.True(await PasteAsync(composer));
        var (gone, kept) = (composer.ActiveDraft!.Attachments[0], composer.ActiveDraft.Attachments[1]);
        await SwitchPanelToAsync(beta);
        _viewModel.DraftText = "typed in beta";                 // saved on the way out: the wait

        _library.HoldNextWrite();
        var returning = _viewModel.ReturnComposerCommand.ExecuteAsync(null);
        await _library.Waiting.Task;
        var removal = composer.RemoveImageCommand.ExecuteAsync(gone);    // starts and ends inside the wait
        composer.ActiveDraft.Text = "for alpha, and more";
        _library.Release();
        await removal;
        await returning;

        Assert.Null(_viewModel.DetachedComposer);
        Assert.Equal([kept], _viewModel.PendingAttachments);
        Assert.True(File.Exists(kept.RuntimePath));
        Assert.False(File.Exists(gone.RuntimePath));
        Assert.Equal("for alpha, and more", _viewModel.DraftText);
    }

    [Fact]
    public async Task ARemovalThatFails_MakesReturnAvailableAgain()
    {
        await _viewModel.InitializeAsync();
        var composer = await DetachAsync("still here");
        Assert.True(await PasteAsync(composer));
        var picture = composer.ActiveDraft!.Attachments[0];
        _deletes.Fail = true;

        await composer.RemoveAllImagesCommand.ExecuteAsync(null);

        Assert.Equal([picture], composer.ActiveDraft.Attachments);
        Assert.True(_viewModel.ReturnComposerCommand.CanExecute(null));
        await _viewModel.ReturnComposerCommand.ExecuteAsync(null);
        Assert.Equal([picture], _viewModel.PendingAttachments);
        Assert.True(File.Exists(picture.RuntimePath));
    }

    [Fact]
    public async Task TheControllersPanelReturn_FollowsTheSameRule()
    {
        await StartBothAsync();
        var composer = DetachController("open the notes");
        var availability = 0;
        _controller.ReturnComposerCommand.CanExecuteChanged += (_, _) => availability++;

        composer.IsRemovingImages = true;
        Assert.False(_controller.ReturnComposerCommand.CanExecute(null));
        await _controller.ReturnComposerCommand.ExecuteAsync(null);
        Assert.Same(composer, _controller.DetachedComposer);
        Assert.Equal(string.Empty, _controller.DraftText);

        composer.IsRemovingImages = false;
        Assert.True(availability >= 2);
        Assert.True(_controller.ReturnComposerCommand.CanExecute(null));
        await _controller.ReturnComposerCommand.ExecuteAsync(null);
        Assert.Equal("open the notes", _controller.DraftText);
    }

    /// <summary>The image store, whose clean-up a test can keep waiting or make fail.</summary>
    private sealed class HeldDeletes(IQuickChatImageStore inner) : IQuickChatImageStore
    {
        private TaskCompletionSource? _gate;
        private int _skip;

        public bool Fail { get; set; }

        /// <summary>Completes when a delete has started to wait.</summary>
        public TaskCompletionSource Waiting { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Hold(int skip = 0)
        {
            _skip = skip;
            Waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public void Release() => _gate?.TrySetResult();

        public async Task DeleteAsync(string assetFileName, CancellationToken cancellationToken = default)
        {
            if (_gate is { Task.IsCompleted: false } gate && _skip-- <= 0)
            {
                Waiting.TrySetResult();
                await gate.Task;
            }

            if (Fail) throw new IOException("Synthetic storage failure.");
            await inner.DeleteAsync(assetFileName, cancellationToken);
        }

        public Task<ManagedQuickChatImage> ImportFileAsync(string sourcePath, CancellationToken cancellationToken = default) =>
            inner.ImportFileAsync(sourcePath, cancellationToken);

        public Task<ManagedQuickChatImage> ImportBytesAsync(ReadOnlyMemory<byte> imageBytes, CancellationToken cancellationToken = default) =>
            inner.ImportBytesAsync(imageBytes, cancellationToken);

        public string GetAbsolutePath(string assetFileName) => inner.GetAbsolutePath(assetFileName);

        public IReadOnlyList<string> GetManagedAssetFileNames() => inner.GetManagedAssetFileNames();
    }
}
