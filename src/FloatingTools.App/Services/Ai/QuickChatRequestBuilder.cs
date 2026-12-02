using System.IO;
using FloatingTools.App.Diagnostics;
using FloatingTools.App.Models;

namespace FloatingTools.App.Services.Ai;

/// <summary>A Quick Chat request and what was left out of it.</summary>
public sealed record QuickChatPreparedRequest(AiRequest Request, int OmittedMessages);

/// <summary>
/// Builds a Quick Chat request from the conversation, provider-neutrally.
/// <para>How a request is built (also in docs/ai-platform.md):</para>
/// <list type="number">
/// <item>The product instruction, plus the user's additional instructions, as system instructions.</item>
/// <item>Messages from the newest backwards: user turns, and assistant turns that have text and did
/// not fail. Generation stops at <see cref="MaximumHistoryMessages"/> messages or the character
/// budget; the newest user turn is always included. Nothing is summarized or deleted: older
/// messages stay visible in the conversation and are only not resent.</item>
/// <item>Images are resent from the most recent <see cref="MaximumImageTurns"/> user turns with
/// images, and only to a model known to accept images; older images become a short text note.</item>
/// <item>Only what is in the conversation is sent: never Notes, the clipboard, screenshots or other tools.</item>
/// </list>
/// </summary>
public sealed class QuickChatRequestBuilder(
    IQuickChatImageStore imageStore,
    QuickChatAttachmentContentCache? attachmentContentCache = null)
{
    public const string ProductInstruction =
        "You are the assistant in FloatingTools Quick Chat. "
        + "Help with quick questions and short conversations. "
        + "Answer directly and clearly. "
        + "Follow the user's language unless they request another language.";

    public const int MaximumHistoryMessages = 60;

    /// <summary>About 50,000 tokens of history at most, whatever the model's context window.</summary>
    public const int DefaultHistoryCharacterBudget = 200_000;

    public const int MaximumImageTurns = 3;

    /// <summary>What one resent image counts for against the character budget.</summary>
    public const int ImageBudgetCharacters = 4_000;

    public const string OmittedImageNote = "[An image was attached here earlier; it is not resent.]";

    public async Task<QuickChatPreparedRequest> BuildAsync(
        QuickChatConversationState conversation,
        AiModelCapabilities capabilities,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(conversation);
        ArgumentNullException.ThrowIfNull(capabilities);
        using var timing = DebugAiRequestTiming.Start("quick_chat", "payload");
        timing.SetHasImages(conversation.Messages.Any(message => message.Attachments.Count > 0));
        var budget = capabilities.ContextTokens is { } context
            ? (int)Math.Min(DefaultHistoryCharacterBudget, context * 2)
            : DefaultHistoryCharacterBudget;

        var eligible = conversation.Messages.Where(IsEligible).ToList();
        var lastUserIndex = eligible.FindLastIndex(message => message.Role == QuickChatMessageRole.User);
        var selected = new List<QuickChatMessage>();
        var used = 0;
        var imageTurns = 0;
        var imageTurnIds = new HashSet<Guid>();
        for (var index = eligible.Count - 1; index >= 0; index--)
        {
            var message = eligible[index];
            var withImages = message.Role == QuickChatMessageRole.User && message.Attachments.Count > 0
                && (index == lastUserIndex || (capabilities.SupportsImages && imageTurns < MaximumImageTurns));
            var cost = (message.Text?.Length ?? 0) + (withImages ? message.Attachments.Count * ImageBudgetCharacters : 0);
            var required = index == lastUserIndex;
            if (!required && (selected.Count >= MaximumHistoryMessages || used + cost > budget)) break;
            used += cost;
            selected.Add(message);
            if (withImages)
            {
                imageTurns++;
                imageTurnIds.Add(message.Id);
            }
        }

        selected.Reverse();
        // A conversation sent to a provider starts with the user.
        while (selected.Count > 0 && selected[0].Role != QuickChatMessageRole.User) selected.RemoveAt(0);
        var omitted = eligible.Count - selected.Count;

        var messages = new List<AiMessage>(selected.Count);
        foreach (var message in selected)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (message.Role == QuickChatMessageRole.Assistant)
            {
                messages.Add(AiMessage.AssistantText(message.Text!));
                continue;
            }

            var parts = new List<AiContentPart>();
            if (!string.IsNullOrWhiteSpace(message.Text)) parts.Add(new AiTextPart(message.Text));
            if (imageTurnIds.Contains(message.Id))
            {
                foreach (var attachment in message.Attachments)
                {
                    parts.Add(await CreateImagePartAsync(attachment, timing, cancellationToken).ConfigureAwait(false));
                }
            }
            else if (message.Attachments.Count > 0)
            {
                parts.Add(new AiTextPart(OmittedImageNote));
            }

            if (parts.Count > 0) messages.Add(new AiMessage(AiRole.User, parts));
        }

        timing.Mark("history_built");
        timing.Complete("success");
        return new QuickChatPreparedRequest(
            new AiRequest
            {
                SystemInstructions = CreateInstructions(conversation.AdditionalInstructions),
                Messages = messages
            },
            omitted);
    }

    public static string CreateInstructions(string? additionalInstructions) =>
        string.IsNullOrWhiteSpace(additionalInstructions)
            ? ProductInstruction
            : ProductInstruction
                + "\n\nAdditional user instructions:\n"
                + additionalInstructions.Trim();

    private static bool IsEligible(QuickChatMessage message) => message.Role switch
    {
        QuickChatMessageRole.User => !string.IsNullOrWhiteSpace(message.Text) || message.Attachments.Count > 0,
        _ => message.Status is not (QuickChatMessageStatus.Error or QuickChatMessageStatus.InProgress)
            && !string.IsNullOrWhiteSpace(message.Text)
    };

    private async Task<AiImagePart> CreateImagePartAsync(
        QuickChatAttachment attachment,
        DebugAiRequestTiming timing,
        CancellationToken cancellationToken)
    {
        if (attachment.Type != QuickChatAttachmentType.Image) throw MissingImageException();
        var mediaType = Path.GetExtension(attachment.AssetFileName) switch
        {
            ".png" => "image/png",
            ".jpg" => "image/jpeg",
            _ => throw MissingImageException()
        };
        if (attachmentContentCache is not null
            && attachmentContentCache.TryGetBase64(attachment.AssetFileName, out var cached))
        {
            timing.Mark("image_cache_hit");
            return new AiImagePart(mediaType, cached);
        }

        string path;
        try
        {
            path = imageStore.GetAbsolutePath(attachment.AssetFileName);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
        {
            throw MissingImageException(exception);
        }

        byte[] bytes;
        try
        {
            if (!File.Exists(path)) throw MissingImageException();
            bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
            timing.Mark("image_read");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw MissingImageException(exception);
        }

        var base64 = Convert.ToBase64String(bytes);
        attachmentContentCache?.SetBase64(attachment.AssetFileName, base64);
        return new AiImagePart(mediaType, base64);
    }

    private static QuickChatServiceException MissingImageException(Exception? innerException = null) =>
        new(
            QuickChatFailureKind.MissingManagedImage,
            "A managed Quick Chat image is missing or unavailable.",
            innerException);
}
