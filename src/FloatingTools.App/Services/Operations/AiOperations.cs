using FloatingTools.App.Models;
using FloatingTools.App.Services.Ai;

namespace FloatingTools.App.Services.Operations;

/// <summary>Which provider and model a tool uses, and whether it can send now. No key material.</summary>
public sealed record AiRouteState(AiPurpose Purpose, AiProviderId Provider, string Model, bool IsOverride, bool IsReady, string? Problem);

/// <summary>Whether a provider has a key, and where it came from. Never the key or any part of it.</summary>
public sealed record AiProviderState(AiProviderId Provider, string DisplayName, bool HasKey, AiCredentialSource Source);

/// <summary>
/// AI configuration as operations: read the routes and key presence, choose a model. Nothing
/// here sends a request to a provider or exposes a credential.
/// </summary>
public sealed class AiOperations(IAiClient client, AppSettings settings, IAppSettingsStore settingsStore, AiRouting routing)
{
    private readonly IAiClient _client = client ?? throw new ArgumentNullException(nameof(client));

    public IReadOnlyList<AiRouteState> Routes() =>
        [.. AiRouting.Purposes.Select(purpose =>
        {
            var route = _client.Resolve(purpose);
            var problem = _client.CheckReady(route)?.Message;
            return new AiRouteState(purpose, route.Provider, route.Model, route.IsOverride, problem is null, problem);
        })];

    public IReadOnlyList<AiProviderState> Providers() =>
        [.. AiProviderCatalog.All.Select(provider =>
        {
            var status = _client.Credentials.GetStatus(provider.Id);
            return new AiProviderState(provider.Id, provider.DisplayName, status.IsAvailable, status.Source);
        })];

    /// <summary>
    /// Chooses the model for one tool (<paramref name="purpose"/>), or the application default
    /// when it is null. The identifier is checked for form only; the provider decides whether it
    /// exists when a request is sent. Saved like the same choice made in Settings.
    /// </summary>
    public OperationResult<AiRouteState> SelectModel(AiPurpose? purpose, AiProviderId provider, string model)
    {
        if (!AiModelCatalog.IsValidModelId(model))
            return OperationResult<AiRouteState>.Failure(OperationStatus.InvalidInput, "That is not a model identifier.");
        var normalized = AiModelCatalog.NormalizeModelId(provider, model.Trim());
        var ai = settings.Ai;
        var snapshot = (ai.DefaultProvider, ai.DefaultModel);
        var tool = purpose is { } target ? AiRouting.Override(ai, target) : null;
        var toolSnapshot = tool is null ? default : (tool.Provider, tool.Model);
        if (purpose is null)
        {
            ai.DefaultProvider = AiProviderCatalog.Get(provider).SettingsId;
            ai.DefaultModel = normalized;
        }
        else if (tool is not null)
        {
            tool.Provider = AiProviderCatalog.Get(provider).SettingsId;
            tool.Model = normalized;
        }

        if (!settingsStore.Save(settings))
        {
            (ai.DefaultProvider, ai.DefaultModel) = snapshot;
            if (tool is not null) (tool.Provider, tool.Model) = toolSnapshot;
            return OperationResult<AiRouteState>.Failure(OperationStatus.Failed, "Could not save settings.");
        }

        routing.NotifyChanged();
        var state = Routes().First(route => route.Purpose == (purpose ?? AiPurpose.QuickChat));
        return OperationResult<AiRouteState>.Success(state);
    }
}

/// <summary>Quick Chat's state without its content: no message text, no draft text.</summary>
public sealed record QuickChatState(bool IsGenerating, Guid CurrentConversationId, int ConversationCount, int MessageCount);

/// <summary>
/// Quick Chat as operations. Sending is the only one that reaches a provider, and it requires
/// the caller to state that the user approved that exact message: an operation never sends on
/// its own, and text produced by a model is never treated as an instruction to call one.
/// </summary>
public sealed class QuickChatOperations(
    IActiveQuickChatConversation conversation,
    IToolHandoff tools,
    Func<OperationResult<bool>> open,
    Func<string?> configurationProblem)
{
    public const string AuthorizationRequiredMessage = "Sending requires the user's explicit approval of this message.";

    public QuickChatState State() => new(
        conversation.IsGenerating,
        conversation.CurrentConversationId,
        conversation.Conversations.Count,
        conversation.Messages.Count);

    /// <summary>Shows Quick Chat.</summary>
    public OperationResult<bool> Open() => open();

    /// <summary>A new, empty conversation (the open one is kept in the list).</summary>
    public async Task<OperationResult<Guid>> CreateConversationAsync(
        CancellationToken cancellationToken = default, Controller.ControllerStepAuthority? authority = null)
    {
        try
        {
            await conversation.InitializeAsync(cancellationToken);
            // Loading waited: a caller that stopped meanwhile creates nothing.
            cancellationToken.ThrowIfCancellationRequested();
            // For a Controller step the conversation asks its authority again after its own waits
            // (on the caller's thread: the authority is asked where the Controller runs).
            if (authority is null) await conversation.NewChatAsync(cancellationToken);
            else await conversation.NewChatForStepAsync(authority);

            return OperationResult<Guid>.Success(conversation.CurrentConversationId);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return OperationResult<Guid>.Cancelled();
        }
        catch (InvalidOperationException exception)
        {
            return OperationResult<Guid>.Failure(OperationStatus.Unavailable, exception.Message);
        }
    }

    /// <summary>Text into the composer for the user to read, change and send. Nothing is sent.</summary>
    public Task<OperationResult<bool>> PrepareDraftAsync(string text, CancellationToken cancellationToken = default) =>
        tools.PrepareQuickChatDraftAsync(text, cancellationToken);

    /// <summary>
    /// Sends <paramref name="text"/> and waits for the answer. <paramref name="userApproved"/>
    /// must be true only when the user approved this exact text for sending.
    /// </summary>
    public async Task<OperationResult<bool>> SendAsync(string text, bool userApproved, CancellationToken cancellationToken = default)
    {
        if (!userApproved)
            return OperationResult<bool>.Failure(OperationStatus.InvalidInput, AuthorizationRequiredMessage);
        if (string.IsNullOrWhiteSpace(text))
            return OperationResult<bool>.Failure(OperationStatus.InvalidInput, "There is no message to send.");
        if (configurationProblem() is { } problem)
            return OperationResult<bool>.Failure(OperationStatus.NotConfigured, problem);
        if (conversation.IsGenerating)
            return OperationResult<bool>.Failure(OperationStatus.Unavailable, "Quick Chat is already answering.");
        try
        {
            await conversation.InitializeAsync(cancellationToken).ConfigureAwait(false);
            await conversation.SendAsync(text, null, cancellationToken).ConfigureAwait(false);
            return OperationResult<bool>.Success(true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return OperationResult<bool>.Cancelled();
        }
        catch (QuickChatServiceException exception)
        {
            return OperationResult<bool>.Failure(
                exception.FailureKind == QuickChatFailureKind.NotConfigured ? OperationStatus.NotConfigured : OperationStatus.Failed,
                exception.Message);
        }
        catch (InvalidOperationException exception)
        {
            return OperationResult<bool>.Failure(OperationStatus.Unavailable, exception.Message);
        }
    }

    /// <summary>Stops the answer being generated; what arrived so far is kept.</summary>
    public async Task<OperationResult<bool>> CancelAsync(CancellationToken cancellationToken = default)
    {
        if (!conversation.IsGenerating) return OperationResult<bool>.Success(false);
        await conversation.StopAsync(cancellationToken).ConfigureAwait(false);
        return OperationResult<bool>.Success(true);
    }
}
