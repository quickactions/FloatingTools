namespace FloatingTools.App.Models;

public sealed class QuickChatMessage
{
    private List<QuickChatAttachment> _attachments = [];

    public Guid Id { get; set; }

    public QuickChatMessageRole Role { get; set; }

    public string? Text { get; set; }

    public List<QuickChatAttachment> Attachments
    {
        get => _attachments;
        set => _attachments = value ?? [];
    }

    public DateTimeOffset CreatedAt { get; set; }

    public QuickChatMessageStatus? Status { get; set; }

    public string? ErrorMessage { get; set; }

    /// <summary>The provider that wrote this reply (assistant messages; settings id such as "OpenAI").</summary>
    public string? Provider { get; set; }

    /// <summary>The model that wrote this reply.</summary>
    public string? Model { get; set; }

    /// <summary>Earlier messages not resent with the request for this reply (context budget).</summary>
    public int? OmittedMessages { get; set; }
}

public enum QuickChatMessageRole
{
    User,
    Assistant
}

public enum QuickChatMessageStatus
{
    InProgress,
    Completed,
    Interrupted,
    Error
}
