using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FloatingTools.App.Models;

namespace FloatingTools.App.Services;

/// <summary>One saved conversation as listed: never its messages.</summary>
public sealed record QuickChatConversationSummary
{
    public Guid Id { get; init; }

    public string Title { get; init; } = string.Empty;

    public DateTimeOffset UpdatedAt { get; init; }

    public int MessageCount { get; init; }

    /// <summary>The composer text left unsent in this conversation.</summary>
    public string? Draft { get; init; }

    /// <summary>Managed image files the conversation references (to clean up when it is deleted).</summary>
    public IReadOnlyList<string> Assets { get; init; } = [];
}

/// <summary>The conversation list, which one is open, and the instructions every conversation shares.</summary>
public sealed class QuickChatLibraryState
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public Guid? ActiveConversationId { get; set; }

    public string? AdditionalInstructions { get; set; }

    public List<QuickChatConversationSummary> Conversations { get; set; } = [];
}

/// <summary>Where saved conversations live: an index and one file per conversation.</summary>
public interface IQuickChatLibrary
{
    Task<QuickChatLibraryState> LoadAsync(CancellationToken cancellationToken = default);

    Task SaveAsync(QuickChatLibraryState state, CancellationToken cancellationToken = default);

    /// <summary>The store of one conversation's messages.</summary>
    IQuickChatStore StoreFor(Guid conversationId);

    /// <summary>Removes a conversation's file (its images are the caller's to delete).</summary>
    Task DeleteConversationAsync(Guid conversationId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sets a deleted conversation's file aside while its deletion can be undone: it is no
    /// longer a conversation file (an index rebuilt from the files never lists it).
    /// </summary>
    Task RetainConversationAsync(Guid conversationId, CancellationToken cancellationToken = default) => Task.CompletedTask;

    /// <summary>Puts a set-aside file back. Throws <see cref="IOException"/> rather than overwrite a conversation file that exists.</summary>
    Task RestoreRetainedConversationAsync(Guid conversationId, CancellationToken cancellationToken = default) => Task.CompletedTask;

    /// <summary>Deletes a set-aside file for good.</summary>
    Task DeleteRetainedConversationAsync(Guid conversationId, CancellationToken cancellationToken = default) =>
        DeleteConversationAsync(conversationId, cancellationToken);

    /// <summary>Deletes set-aside files left by a session that ended without finishing them (start-up).</summary>
    Task DeleteAllRetainedConversationsAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
}

/// <summary>
/// Quick Chat conversations on disk, under %LocalAppData%\FloatingTools\quickchat: index.json
/// and {id}.json per conversation (the same format the single quickchat.json always had).
/// The first start after the upgrade moves the single conversation into the library; the old
/// quickchat.json is left untouched (an older build still reads it).
/// </summary>
public sealed class JsonQuickChatLibrary : IQuickChatLibrary
{
    public const string DirectoryName = "quickchat";
    public const string IndexFileName = "index.json";

    /// <summary>The list keeps at most this many conversations; the oldest beyond it are not listed.</summary>
    public const int MaximumConversations = 500;

    private static readonly JsonSerializerOptions SerializerOptions = CreateOptions();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly string _legacyPath;
    private volatile bool _indexIsNewer;

    public JsonQuickChatLibrary()
        : this(JsonQuickChatStore.GetDefaultStoragePath())
    {
    }

    /// <param name="legacyStoragePath">The single-conversation file of earlier versions; the library sits beside it.</param>
    public JsonQuickChatLibrary(string legacyStoragePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(legacyStoragePath);
        _legacyPath = legacyStoragePath;
        RootDirectory = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(legacyStoragePath))!, DirectoryName);
    }

    public string RootDirectory { get; }

    private string IndexPath => Path.Combine(RootDirectory, IndexFileName);

    public IQuickChatStore StoreFor(Guid conversationId) =>
        new JsonQuickChatStore(Path.Combine(RootDirectory, conversationId.ToString("N") + ".json"));

    public async Task<QuickChatLibraryState> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (File.Exists(IndexPath))
        {
            try
            {
                var json = await File.ReadAllTextAsync(IndexPath, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
                var state = JsonSerializer.Deserialize<QuickChatLibraryState>(json, SerializerOptions);
                if (state is not null && state.SchemaVersion is >= 0 and <= QuickChatLibraryState.CurrentSchemaVersion)
                {
                    return Normalize(state);
                }

                // A newer library: work from a fresh list for this session and never overwrite
                // the index a newer build wrote (conversation files are still saved one by one).
                _indexIsNewer = true;
                return Normalize(new QuickChatLibraryState());
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
            {
                return await RebuildFromFilesAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        return await MigrateLegacyAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task SaveAsync(QuickChatLibraryState state, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (_indexIsNewer) return;
        var json = JsonSerializer.Serialize(Normalize(state), SerializerOptions);
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        var temporary = IndexPath + ".tmp";
        try
        {
            Directory.CreateDirectory(RootDirectory);
            await File.WriteAllTextAsync(temporary, json, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
            File.Move(temporary, IndexPath, overwrite: true);
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public Task DeleteConversationAsync(Guid conversationId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        TryDelete(ConversationPath(conversationId));
        return Task.CompletedTask;
    }

    /// <summary>The extension of a deleted conversation's file kept for Undo ({id}.deleted).</summary>
    public const string RetainedExtension = ".deleted";

    public Task RetainConversationAsync(Guid conversationId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var path = ConversationPath(conversationId);
        if (File.Exists(path)) File.Move(path, RetainedPath(conversationId), overwrite: true);
        return Task.CompletedTask;
    }

    public Task RestoreRetainedConversationAsync(Guid conversationId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var retained = RetainedPath(conversationId);
        if (!File.Exists(retained)) return Task.CompletedTask;
        var path = ConversationPath(conversationId);
        if (File.Exists(path)) throw new IOException("A conversation file with the same identity exists.");
        File.Move(retained, path);
        return Task.CompletedTask;
    }

    public Task DeleteRetainedConversationAsync(Guid conversationId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        TryDelete(RetainedPath(conversationId));
        return Task.CompletedTask;
    }

    public Task DeleteAllRetainedConversationsAsync(CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(RootDirectory)) return Task.CompletedTask;
        foreach (var path in Directory.EnumerateFiles(RootDirectory, "*" + RetainedExtension))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out _)) TryDelete(path);
        }

        return Task.CompletedTask;
    }

    internal string ConversationPath(Guid conversationId) =>
        Path.Combine(RootDirectory, conversationId.ToString("N") + ".json");

    internal string RetainedPath(Guid conversationId) =>
        Path.Combine(RootDirectory, conversationId.ToString("N") + RetainedExtension);

    private async Task<QuickChatLibraryState> MigrateLegacyAsync(CancellationToken cancellationToken)
    {
        var state = new QuickChatLibraryState();
        if (!File.Exists(_legacyPath)) return state;
        var legacy = await new JsonQuickChatStore(_legacyPath).LoadAsync(cancellationToken).ConfigureAwait(false);
        state.AdditionalInstructions = legacy.AdditionalInstructions;
        if (legacy.Messages.Count > 0)
        {
            var id = Guid.NewGuid();
            await StoreFor(id).SaveAsync(legacy, cancellationToken).ConfigureAwait(false);
            state.Conversations.Add(Summarize(id, legacy, DateTimeOffset.UtcNow, draft: null));
            state.ActiveConversationId = id;
        }

        await SaveAsync(state, cancellationToken).ConfigureAwait(false);
        return state;
    }

    /// <summary>A damaged index: the conversation files are still there, so the list is rebuilt from them.</summary>
    private async Task<QuickChatLibraryState> RebuildFromFilesAsync(CancellationToken cancellationToken)
    {
        var state = new QuickChatLibraryState();
        if (!Directory.Exists(RootDirectory)) return state;
        foreach (var path in Directory.EnumerateFiles(RootDirectory, "*.json"))
        {
            if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out var id)) continue;
            var conversation = await new JsonQuickChatStore(path).LoadAsync(cancellationToken).ConfigureAwait(false);
            if (conversation.Messages.Count == 0) continue;
            state.Conversations.Add(Summarize(id, conversation, File.GetLastWriteTimeUtc(path), draft: null));
        }

        state.Conversations.Sort((left, right) => right.UpdatedAt.CompareTo(left.UpdatedAt));
        state.ActiveConversationId = state.Conversations.FirstOrDefault()?.Id;
        return state;
    }

    /// <summary>A conversation's list entry: its title is the start of its first question.</summary>
    public static QuickChatConversationSummary Summarize(
        Guid id,
        QuickChatConversationState conversation,
        DateTimeOffset updatedAt,
        string? draft) => new()
    {
        Id = id,
        Title = TitleOf(conversation),
        UpdatedAt = updatedAt,
        MessageCount = conversation.Messages.Count,
        Draft = string.IsNullOrEmpty(draft) ? null : draft,
        Assets = conversation.Messages
            .SelectMany(message => message.Attachments)
            .Select(attachment => attachment.AssetFileName)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList()
    };

    public static string TitleOf(QuickChatConversationState conversation)
    {
        var first = conversation.Messages.FirstOrDefault(message => message.Role == QuickChatMessageRole.User);
        if (first is null) return "New chat";
        var text = string.Join(' ', (first.Text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (text.Length == 0) return first.Attachments.Count > 0 ? "Image" : "New chat";
        return text.Length <= 60 ? text : text[..57].TrimEnd() + "…";
    }

    private static QuickChatLibraryState Normalize(QuickChatLibraryState state)
    {
        state.SchemaVersion = QuickChatLibraryState.CurrentSchemaVersion;
        state.Conversations = (state.Conversations ?? [])
            .Where(summary => summary is not null && summary.Id != Guid.Empty)
            .GroupBy(summary => summary.Id)
            .Select(group => group.First() with { Assets = group.First().Assets ?? [], Title = group.First().Title ?? "New chat" })
            .OrderByDescending(summary => summary.UpdatedAt)
            .Take(MaximumConversations)
            .ToList();
        if (state.ActiveConversationId is { } active && state.Conversations.All(summary => summary.Id != active))
        {
            state.ActiveConversationId = null;
        }

        return state;
    }

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
        return options;
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
