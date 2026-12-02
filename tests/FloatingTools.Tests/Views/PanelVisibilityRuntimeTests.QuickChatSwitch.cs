using System.Windows.Controls;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.ViewModels;

namespace FloatingTools.Tests.Views;

public sealed partial class PanelVisibilityRuntimeTests
{
    /// <summary>
    /// A Quick Chat reply keeps streaming while the person works in another tool: switching by
    /// the menu, the arrows, Ctrl+1…4 positions and the last-tool command never stops it, and
    /// returning shows the same conversation, still generating.
    /// </summary>
    [Fact]
    public void SwitchingTools_NeverStopsAQuickChatReply()
        => WpfTestApplication.Run(() =>
        {
            var session = new GeneratingQuickChatSession();
            using var harness = ShortcutHarness.Create(ToolId.QuickChat, null, quickChatSession: session);
            DrainDispatcher();
            var host = (ContentControl)harness.Panel.FindName("QuickChatTool");
            var view = Assert.IsAssignableFrom<Control>(host.Content);
            var quickChat = Assert.IsType<QuickChatViewModel>(view.DataContext);
            Assert.True(quickChat.IsGenerating);

            harness.ViewModel.SelectToolCommand.Execute(ToolId.Notes);
            DrainDispatcher();
            harness.ViewModel.NextToolCommand.Execute(null);
            DrainDispatcher();
            harness.ViewModel.PreviousToolCommand.Execute(null);
            DrainDispatcher();
            harness.ViewModel.SelectToolAtCommand.Execute(4);
            DrainDispatcher();
            harness.ViewModel.ReturnToPreviousToolCommand.Execute(null);
            DrainDispatcher();
            harness.ViewModel.SelectToolCommand.Execute(ToolId.QuickChat);
            DrainDispatcher();

            Assert.Equal(0, session.StopCalls);
            Assert.Equal(0, session.ExitCalls);
            Assert.True(quickChat.IsGenerating);
            Assert.Same(view, host.Content); // the same view: scroll position and draft are kept
        }, TimeSpan.FromMinutes(1));

    private sealed class GeneratingQuickChatSession : IActiveQuickChatConversation
    {
        public int StopCalls { get; private set; }
        public int ExitCalls { get; private set; }

        public event EventHandler<QuickChatConversationChangedEventArgs>? Changed;

        public QuickChatConversationState CurrentState { get; } = new();
        public IReadOnlyList<QuickChatMessage> Messages => CurrentState.Messages;
        public string? AdditionalInstructions => null;
        public bool IsGenerating => StopCalls == 0 && ExitCalls == 0;
        public bool IsInitialized => true;

        public Task InitializeAsync(CancellationToken cancellationToken = default)
        {
            Changed?.Invoke(this, new QuickChatConversationChangedEventArgs(QuickChatConversationChangeKind.Reset));
            return Task.CompletedTask;
        }

        public Task SendAsync(string? text, IReadOnlyList<QuickChatAttachment>? attachments = null,
            CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task RetryAsync(Guid assistantMessageId, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken = default)
        {
            StopCalls++;
            return Task.CompletedTask;
        }

        public Task NewChatAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task SetAdditionalInstructionsAsync(string? instructions,
            CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task DeleteUnsentAttachmentAsync(string assetFileName,
            CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task PrepareForExitAsync(CancellationToken cancellationToken = default)
        {
            ExitCalls++;
            return Task.CompletedTask;
        }
    }
}
