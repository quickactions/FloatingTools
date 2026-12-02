using CommunityToolkit.Mvvm.ComponentModel;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.SharedUi.Direction;
using System.Text;
using System.Windows;

namespace FloatingTools.App.ViewModels;

public sealed record QuickChatAttachmentPresentation(
    Guid Id,
    QuickChatAttachmentType Type,
    string AssetFileName,
    string MediaType,
    double Width,
    double Height,
    string RuntimePath);

public sealed record QuickChatParagraphPresentation(
    string Text,
    FlowDirection FlowDirection,
    TextAlignment TextAlignment);

public sealed class QuickChatPendingAttachmentViewModel(
    QuickChatAttachment attachment,
    string runtimePath = "")
{
    public QuickChatAttachment Attachment { get; } = attachment
        ?? throw new ArgumentNullException(nameof(attachment));

    public Guid Id => Attachment.Id;

    public string AssetFileName => Attachment.AssetFileName;

    public string MediaType => Attachment.MediaType;

    public double Width => Attachment.Width;

    public double Height => Attachment.Height;

    public string RuntimePath { get; } = runtimePath;
}

public sealed class QuickChatMessageViewModel : ObservableObject
{
    private sealed record LogicalParagraphRun(
        string Text,
        TextDirectionResolution Direction);

    private readonly Func<string, string> _resolveRuntimePath;
    private string? _text;
    private QuickChatMessageStatus? _status;
    private string? _errorMessage;
    private IReadOnlyList<QuickChatAttachmentPresentation> _attachments = [];
    private IReadOnlyList<QuickChatParagraphPresentation> _paragraphs = [];
    private bool _isLatest;
    private string? _modelText;
    private int _omittedMessages;

    public QuickChatMessageViewModel(
        QuickChatMessage message,
        Func<string, string>? resolveRuntimePath = null)
    {
        ArgumentNullException.ThrowIfNull(message);
        Id = message.Id;
        Role = message.Role;
        _resolveRuntimePath = resolveRuntimePath ?? (assetFileName => assetFileName);
        UpdateFrom(message);
    }

    public Guid Id { get; }

    public QuickChatMessageRole Role { get; }

    public bool IsUser => Role == QuickChatMessageRole.User;

    public bool IsAssistant => Role == QuickChatMessageRole.Assistant;

    public string? Text
    {
        get => _text;
        private set
        {
            if (SetProperty(ref _text, value))
            {
                OnPropertyChanged(nameof(HasText));
                OnPropertyChanged(nameof(CanCopy));
            }
        }
    }

    public bool HasText => !string.IsNullOrWhiteSpace(Text);

    public bool CanCopy => IsAssistant && HasText;

    public IReadOnlyList<QuickChatParagraphPresentation> Paragraphs
    {
        get => _paragraphs;
        private set => SetProperty(ref _paragraphs, value);
    }

    public QuickChatMessageStatus? Status
    {
        get => _status;
        private set
        {
            if (SetProperty(ref _status, value))
            {
                OnPropertyChanged(nameof(CanRetry));
                OnPropertyChanged(nameof(IsCompleted));
                OnPropertyChanged(nameof(IsInProgress));
                OnPropertyChanged(nameof(IsInterrupted));
                OnPropertyChanged(nameof(IsError));
            }
        }
    }

    public string? ErrorMessage
    {
        get => _errorMessage;
        private set => SetProperty(ref _errorMessage, value);
    }

    public IReadOnlyList<QuickChatAttachmentPresentation> Attachments
    {
        get => _attachments;
        private set
        {
            if (SetProperty(ref _attachments, value))
            {
                OnPropertyChanged(nameof(HasAttachments));
            }
        }
    }

    public bool HasAttachments => Attachments.Count > 0;

    public bool IsCompleted => Status == QuickChatMessageStatus.Completed;

    public bool IsInProgress => Status == QuickChatMessageStatus.InProgress;

    public bool IsInterrupted => Status == QuickChatMessageStatus.Interrupted;

    public bool IsError => Status == QuickChatMessageStatus.Error;

    public bool CanRetry => IsAssistant && IsError;

    /// <summary>True for the last message of the conversation (only that answer can be regenerated).</summary>
    public bool IsLatest
    {
        get => _isLatest;
        set => SetProperty(ref _isLatest, value);
    }

    /// <summary>The provider and model that wrote this answer ("Anthropic · claude-opus-5-5"); null for questions.</summary>
    public string? ModelText
    {
        get => _modelText;
        private set
        {
            if (SetProperty(ref _modelText, value))
            {
                OnPropertyChanged(nameof(HasModelText));
            }
        }
    }

    public bool HasModelText => !string.IsNullOrEmpty(ModelText);

    /// <summary>How many earlier messages did not fit the context budget and were not sent with this request.</summary>
    public int OmittedMessages
    {
        get => _omittedMessages;
        private set
        {
            if (SetProperty(ref _omittedMessages, value))
            {
                OnPropertyChanged(nameof(HasOmittedMessages));
                OnPropertyChanged(nameof(OmittedMessagesText));
            }
        }
    }

    public bool HasOmittedMessages => OmittedMessages > 0;

    public string OmittedMessagesText => OmittedMessages == 1
        ? "1 earlier message was not sent (context limit)."
        : $"{OmittedMessages} earlier messages were not sent (context limit).";

    public bool CanEdit => IsUser && HasText;

    public void UpdateFrom(QuickChatMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (message.Id != Id || message.Role != Role)
        {
            throw new ArgumentException(
                "A presentation message can only update from the same domain message.",
                nameof(message));
        }

        Text = message.Text;
        var paragraphs = CreateLogicalParagraphs(message.Text);
        if (!Paragraphs.SequenceEqual(paragraphs))
        {
            Paragraphs = paragraphs;
        }

        Status = message.Status;
        ErrorMessage = message.ErrorMessage;
        ModelText = IsAssistant ? FormatModel(message.Provider, message.Model) : null;
        OmittedMessages = IsAssistant ? Math.Max(0, message.OmittedMessages ?? 0) : 0;
        var attachments = message.Attachments
            .Select(attachment => new QuickChatAttachmentPresentation(
                attachment.Id,
                attachment.Type,
                attachment.AssetFileName,
                attachment.MediaType,
                attachment.Width,
                attachment.Height,
                _resolveRuntimePath(attachment.AssetFileName)))
            .ToArray();
        if (!Attachments.SequenceEqual(attachments))
        {
            Attachments = attachments;
        }
    }

    private static string? FormatModel(string? provider, string? model)
    {
        if (string.IsNullOrWhiteSpace(model)) return null;
        var providerName = FloatingTools.App.Services.Ai.AiProviderCatalog.TryParse(provider, out var id)
            ? FloatingTools.App.Services.Ai.AiProviderCatalog.Get(id).DisplayName
            : provider;
        return string.IsNullOrWhiteSpace(providerName) ? model : $"{providerName} · {model}";
    }

    private static IReadOnlyList<QuickChatParagraphPresentation> CreateLogicalParagraphs(
        string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        // Empty source lines delimit paragraphs and remain explicit spacing units.
        // Within each group, adjacent lines stay together until their first-strong
        // directions differ; neutral lines remain part of the surrounding run.
        var normalized = text
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');
        return SplitLogicalParagraphs(normalized)
            .Select(run => new QuickChatParagraphPresentation(
                NormalizePresentationMarkdown(run.Text),
                run.Direction.ToFlowDirection(),
                run.Direction.ToPhysicalTextAlignment()))
            .ToArray();
    }

    private static IReadOnlyList<LogicalParagraphRun> SplitLogicalParagraphs(string text)
    {
        var paragraphs = new List<LogicalParagraphRun>();
        var current = new StringBuilder();
        var currentDirection = TextDirectionResolver.Resolve(null);
        foreach (var line in text.Split('\n'))
        {
            if (line.Length == 0)
            {
                FlushCurrentParagraph();
                paragraphs.Add(new LogicalParagraphRun(
                    string.Empty,
                    TextDirectionResolver.Resolve(string.Empty)));
                continue;
            }

            var lineDirection = QuickChatLineDirectionResolver.Resolve(line);
            if (current.Length > 0
                && currentDirection.Direction != TextDirection.Neutral
                && lineDirection.Direction != TextDirection.Neutral
                && lineDirection.Direction != currentDirection.Direction)
            {
                FlushCurrentParagraph();
            }

            if (current.Length > 0)
            {
                current.Append('\n');
            }

            current.Append(line);
            if (currentDirection.Direction == TextDirection.Neutral
                && lineDirection.Direction != TextDirection.Neutral)
            {
                currentDirection = lineDirection;
            }
        }

        FlushCurrentParagraph();
        return paragraphs;

        void FlushCurrentParagraph()
        {
            if (current.Length == 0)
            {
                return;
            }

            paragraphs.Add(new LogicalParagraphRun(
                current.ToString(),
                currentDirection));
            current.Clear();
            currentDirection = TextDirectionResolver.Resolve(null);
        }
    }

    private static string NormalizePresentationMarkdown(string paragraph)
    {
        if (paragraph.Length == 0)
        {
            return paragraph;
        }

        var lines = paragraph.Split('\n');
        for (var index = 0; index < lines.Length; index++)
        {
            var line = NormalizeSimpleBullet(lines[index]);
            line = RemovePairedDelimiter(line, "**");
            line = RemovePairedDelimiter(line, "`");
            lines[index] = RemovePairedDelimiter(line, "*");
        }

        return string.Join('\n', lines);
    }

    private static string NormalizeSimpleBullet(string line)
    {
        var contentIndex = 0;
        while (contentIndex < line.Length && char.IsWhiteSpace(line[contentIndex]))
        {
            contentIndex++;
        }

        return contentIndex + 1 < line.Length
            && line[contentIndex] is '-' or '*'
            && line[contentIndex + 1] == ' '
                ? string.Concat(line.AsSpan(0, contentIndex), "• ", line.AsSpan(contentIndex + 2))
                : line;
    }

    private static string RemovePairedDelimiter(string text, string delimiter)
    {
        var searchFrom = 0;
        while (true)
        {
            var opening = text.IndexOf(delimiter, searchFrom, StringComparison.Ordinal);
            if (opening < 0)
            {
                return text;
            }

            var closing = text.IndexOf(
                delimiter,
                opening + delimiter.Length,
                StringComparison.Ordinal);
            if (closing < 0)
            {
                return text;
            }

            text = text.Remove(closing, delimiter.Length)
                .Remove(opening, delimiter.Length);
            searchFrom = opening;
        }
    }
}
