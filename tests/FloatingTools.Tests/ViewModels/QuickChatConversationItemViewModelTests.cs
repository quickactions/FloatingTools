using System.Windows;
using FloatingTools.App.Services;
using FloatingTools.App.ViewModels;

namespace FloatingTools.Tests.ViewModels;

public sealed class QuickChatConversationItemViewModelTests
{
    [Theory]
    [InlineData("What is DPAPI?", FlowDirection.LeftToRight)]
    [InlineData("מה זה DPAPI?", FlowDirection.RightToLeft)]
    [InlineData("Windows מאפשר צילום מסך מהיר", FlowDirection.RightToLeft)]
    public void Titles_ReadInTheirOwnDirection(string title, FlowDirection expected)
    {
        var item = new QuickChatConversationItemViewModel(new QuickChatConversationSummary { Id = Guid.NewGuid(), Title = title }, isCurrent: false);

        Assert.Equal(expected, item.TitleFlowDirection);
    }

    [Fact]
    public void Subtitle_CountsMessages_AndMarksADraft_AndTheOpenOneIsAnnounced()
    {
        var item = new QuickChatConversationItemViewModel(
            new QuickChatConversationSummary { Id = Guid.NewGuid(), Title = "", MessageCount = 1, Draft = "unsent", UpdatedAt = DateTimeOffset.Now },
            isCurrent: true);

        Assert.Equal("New chat", item.Title);
        Assert.StartsWith("1 message · ", item.Subtitle);
        Assert.EndsWith(" · draft", item.Subtitle);
        Assert.Equal("New chat (open)", item.AutomationName);
    }
}
