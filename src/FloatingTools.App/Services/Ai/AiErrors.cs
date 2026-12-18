using System.Net;

namespace FloatingTools.App.Services.Ai;

/// <summary>Why a request gave no usable reply, the same set for every provider.</summary>
public enum AiErrorKind
{
    /// <summary>No credential for the provider the request is routed to.</summary>
    NotConfigured,
    InvalidCredentials,
    PermissionDenied,
    RateLimited,
    /// <summary>The account's quota, credit or billing does not allow the request.</summary>
    QuotaExceeded,
    Timeout,
    Network,
    ProviderUnavailable,
    /// <summary>The configured model does not exist or the key cannot use it.</summary>
    ModelUnavailable,
    InvalidRequest,
    /// <summary>The request is larger than the model's context window.</summary>
    ContextTooLong,
    /// <summary>The reply stopped at its output limit.</summary>
    OutputLimit,
    /// <summary>The provider declined or filtered the request or reply.</summary>
    Refused,
    EmptyResponse,
    InvalidResponse,
    /// <summary>A streamed reply ended before the provider said it was complete.</summary>
    StreamInterrupted,
    /// <summary>The provider ended the reply early for another reason.</summary>
    Incomplete,
    /// <summary>The request needs something the model is not known to support (images).</summary>
    UnsupportedInput,
    /// <summary>The shared AI spending rules refused the request before anything was sent.</summary>
    SpendingLimit,
    /// <summary>External AI is turned off (the emergency stop): nothing is sent, running requests are stopped.</summary>
    AiDisabled,
    /// <summary>The provider is not used until the owner confirms its privacy terms (Settings → Privacy &amp; security).</summary>
    PrivacyBlocked
}

/// <summary>
/// A provider failure in the shared vocabulary. Its message is safe to show: it never carries
/// the request, the reply, the credential or the provider's raw error text.
/// </summary>
public sealed class AiProviderException(
    AiErrorKind kind,
    AiProviderId? provider,
    string message,
    Exception? innerException = null,
    HttpStatusCode? statusCode = null) : Exception(message, innerException)
{
    public AiErrorKind Kind { get; } = kind;

    public AiProviderId? Provider { get; } = provider;

    public HttpStatusCode? StatusCode { get; } = statusCode;

    /// <summary>A server-suggested wait before trying again (Retry-After), when one was given.</summary>
    public TimeSpan? RetryAfter { get; init; }

    /// <summary>For <see cref="AiErrorKind.SpendingLimit"/> and <see cref="AiErrorKind.AiDisabled"/> refusals: the spending rule's code (Spending.AiSpendingCodes), so a message can link to the setting that fixes it.</summary>
    public string? SpendingCode { get; init; }

    /// <summary>Nothing was produced or billed by the provider for this failure (safe to retry automatically).</summary>
    public bool IsRejectedBeforeProcessing { get; init; }
}

/// <summary>User-facing wording, one place for every tool.</summary>
public static class AiErrorMessages
{
    public static string For(AiErrorKind kind, AiProviderId? provider)
    {
        var name = provider is { } id ? AiProviderCatalog.Get(id).DisplayName : "AI provider";
        return kind switch
        {
            AiErrorKind.NotConfigured => MissingKey(provider),
            AiErrorKind.InvalidCredentials => $"The {name} API key is invalid or is not authorized.",
            AiErrorKind.PermissionDenied => $"The {name} API key is not allowed to make this request.",
            AiErrorKind.RateLimited => $"The {name} rate limit was reached. Please try again later.",
            AiErrorKind.QuotaExceeded => $"The {name} quota or billing limit was reached.",
            AiErrorKind.Timeout => "The AI request timed out.",
            AiErrorKind.Network => "The AI service could not be reached. Check your connection.",
            AiErrorKind.ProviderUnavailable => $"{name} is temporarily unavailable. Please try again later.",
            AiErrorKind.ModelUnavailable => $"The selected model is not available for this {name} key. Choose another model in Settings.",
            AiErrorKind.InvalidRequest => $"{name} could not accept this request.",
            AiErrorKind.ContextTooLong => "The request is longer than the model can accept.",
            AiErrorKind.OutputLimit => "The response was cut short at its output limit.",
            AiErrorKind.Refused => $"{name} declined to answer this request.",
            AiErrorKind.EmptyResponse => "The AI provider returned an empty response.",
            AiErrorKind.InvalidResponse => "The AI provider returned an unusable response.",
            AiErrorKind.StreamInterrupted => "The response ended before it was complete.",
            AiErrorKind.Incomplete => "The AI provider returned an incomplete response.",
            AiErrorKind.UnsupportedInput => "The selected model is not known to accept images. Choose an image-capable model or remove the image.",
            AiErrorKind.SpendingLimit => "The AI spending limit was reached. Nothing was sent. Change the limits in Settings → AI spending.",
            AiErrorKind.AiDisabled => "External AI is turned off. Turn it back on in Settings → AI spending.",
            AiErrorKind.PrivacyBlocked => $"{name} is not used until you confirm its privacy terms in Settings → Privacy & security.",
            _ => "The AI request could not be completed."
        };
    }

    /// <summary>The OpenAI wording is the one Translation and Quick Chat have always shown.</summary>
    public static string MissingKey(AiProviderId? provider) => provider switch
    {
        null => "No AI provider is configured. Add an API key in Settings.",
        { } id => $"{AiProviderCatalog.Get(id).DisplayName} API key is missing. Add it in Settings."
    };
}
