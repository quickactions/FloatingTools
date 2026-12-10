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
            && attachmentContentCache.TryGetImage(attachment.AssetFileName, out var cached, out var cachedWidth, out var cachedHeight)
            && cachedWidth > 0 && cachedHeight > 0)
        {
            timing.Mark("image_cache_hit");
            return new AiImagePart(mediaType, cached, cachedWidth, cachedHeight);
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

        var (sent, width, height) = BoundedImage(bytes, mediaType);
        timing.Mark("image_bounded");
        var base64 = Convert.ToBase64String(sent);
        attachmentContentCache?.SetImage(attachment.AssetFileName, base64, width, height);
        return new AiImagePart(mediaType, base64, width, height);
    }

    /// <summary>
    /// The image as it is sent: unchanged when neither side is longer than
    /// <see cref="Spending.AiSpendingEstimate.MaxImageSide"/>, otherwise scaled down to fit (same
    /// format), so its cost can be reserved before sending. An image that cannot be decoded is
    /// treated as missing: its size, and so its cost, would not be known.
    /// </summary>
    internal static (byte[] Bytes, int PixelWidth, int PixelHeight) BoundedImage(byte[] bytes, string mediaType)
    {
        const int maxSide = Spending.AiSpendingEstimate.MaxImageSide;
        try
        {
            using var input = new MemoryStream(bytes, writable: false);
            var decoder = System.Windows.Media.Imaging.BitmapDecoder.Create(
                input,
                System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat,
                System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
            var frame = decoder.Frames[0];
            int width = frame.PixelWidth, height = frame.PixelHeight;
            if (width <= 0 || height <= 0) throw MissingImageException();
            if (width <= maxSide && height <= maxSide) return (bytes, width, height);

            // The longer side becomes exactly the limit; the shorter keeps the shape (integer arithmetic, rounded down).
            var longer = Math.Max(width, height);
            var target = (Width: Math.Max(1, (int)((long)width * maxSide / longer)), Height: Math.Max(1, (int)((long)height * maxSide / longer)));
            // Decoded straight at the target size (exact pixel dimensions, no rounding surprises).
            using var again = new MemoryStream(bytes, writable: false);
            var scaled = new System.Windows.Media.Imaging.BitmapImage();
            scaled.BeginInit();
            scaled.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            scaled.StreamSource = again;
            scaled.DecodePixelWidth = target.Width;
            scaled.DecodePixelHeight = target.Height;
            scaled.EndInit();
            scaled.Freeze();
            if (scaled.PixelWidth > maxSide || scaled.PixelHeight > maxSide) throw MissingImageException();

            System.Windows.Media.Imaging.BitmapEncoder encoder = mediaType == "image/jpeg"
                ? new System.Windows.Media.Imaging.JpegBitmapEncoder { QualityLevel = 90 }
                : new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(scaled));
            using var output = new MemoryStream();
            encoder.Save(output);
            return (output.ToArray(), scaled.PixelWidth, scaled.PixelHeight);
        }
        catch (Exception exception) when (exception is NotSupportedException or FileFormatException
            or ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException
            or OverflowException)
        {
            throw MissingImageException(exception);
        }
    }


    private static QuickChatServiceException MissingImageException(Exception? innerException = null) =>
        new(
            QuickChatFailureKind.MissingManagedImage,
            "A managed Quick Chat image is missing or unavailable.",
            innerException);
}
