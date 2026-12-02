using System.Globalization;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Selection;
using FloatingTools.App.SharedUi.Direction;

namespace FloatingTools.App.ViewModels;

/// <summary>One saved conversation in Quick Chat's list (its title only; messages load when opened).</summary>
public sealed class QuickChatConversationItemViewModel(QuickChatConversationSummary summary, bool isCurrent)
    : ObservableObject, ISelectableItem
{
    private bool _isSelected;

    /// <summary>Selected in the chats list (kept by id when the list is rebuilt).</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    public Guid Id { get; } = summary?.Id ?? throw new ArgumentNullException(nameof(summary));

    public string Title { get; } = string.IsNullOrWhiteSpace(summary.Title) ? "New chat" : summary.Title;

    /// <summary>A Hebrew title reads right to left (also one that opens with an English word).</summary>
    public FlowDirection TitleFlowDirection => MixedTextDirectionResolver.ResolveLine(Title).ToFlowDirection();

    public TextAlignment TitleTextAlignment => MixedTextDirectionResolver.ResolveLine(Title).ToPhysicalTextAlignment();

    public DateTimeOffset UpdatedAt { get; } = summary.UpdatedAt;

    public int MessageCount { get; } = summary.MessageCount;

    public bool IsCurrent { get; } = isCurrent;

    public bool HasDraft { get; } = !string.IsNullOrWhiteSpace(summary.Draft);

    /// <summary>"12 messages · 3 Nov 14:05" in local time.</summary>
    public string Subtitle
    {
        get
        {
            var local = UpdatedAt.ToLocalTime();
            var when = local.Date == DateTime.Today
                ? local.ToString("t", CultureInfo.CurrentCulture)
                : local.ToString("d MMM", CultureInfo.CurrentCulture);
            var count = MessageCount == 1 ? "1 message" : $"{MessageCount} messages";
            return HasDraft ? $"{count} · {when} · draft" : $"{count} · {when}";
        }
    }

    public string AutomationName => IsCurrent ? $"{Title} (open)" : Title;
}
