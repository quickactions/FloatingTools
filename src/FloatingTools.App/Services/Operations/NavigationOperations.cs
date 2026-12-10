using FloatingTools.App.Models;
using FloatingTools.App.Services.History;
using FloatingTools.App.Services.Navigation;
using FloatingTools.App.ViewModels;

namespace FloatingTools.App.Services.Operations;

/// <summary>What navigation looks like now. Holds no content of any tool.</summary>
public sealed record NavigationState(
    ToolId ActiveTool,
    PanelState Panel,
    ToolId? PreviouslyActiveTool,
    IReadOnlyList<ToolId> Order,
    bool IsDefaultOrder);

/// <summary>
/// Moving between tools and changing their order, as operations with validated input and
/// structured results: the same paths the header arrows, the shortcuts and Settings use.
/// With <see cref="Window"/> (the app's composition), moving to a tool refuses up front when the
/// windows cannot show it (hidden, capturing, being dragged) and succeeds only once the tool's
/// panel is really shown; nothing is reported for a command that was merely issued.
/// </summary>
public sealed class NavigationOperations
{
    private readonly FloatingToolbarViewModel _toolbar;
    private readonly ToolOrderService _order;

    public NavigationOperations(FloatingToolbarViewModel toolbar, ToolOrderService order)
    {
        _toolbar = toolbar ?? throw new ArgumentNullException(nameof(toolbar));
        _order = order ?? throw new ArgumentNullException(nameof(order));
    }

    /// <summary>The windows (null in tests without windows: then only the state is checked).</summary>
    public WindowOperations? Window { get; init; }

    public NavigationState ReadState() => new(
        _toolbar.ActiveTool,
        _toolbar.PanelState,
        _toolbar.PreviouslyActiveTool,
        _toolbar.OrderedTools,
        ToolOrder.IsDefault(_toolbar.OrderedTools));

    /// <summary>Opens a tool's panel.</summary>
    public Task<OperationResult<ToolId>> ActivateAsync(ToolId tool) =>
        ToolOrder.All.Contains(tool)
            ? OpenAsync(tool, () => _toolbar.SelectToolCommand.Execute(tool))
            : Task.FromResult(OperationResult<ToolId>.Failure(OperationStatus.InvalidInput, "There is no such tool."));

    /// <summary>Opens the tool after the current one in the order (wrapping around).</summary>
    public Task<OperationResult<ToolId>> NextAsync() =>
        OpenAsync(ToolOrder.Step(_toolbar.OrderedTools, _toolbar.ActiveTool, 1), () => _toolbar.NextToolCommand.Execute(null));

    /// <summary>Opens the tool before the current one in the order (wrapping around).</summary>
    public Task<OperationResult<ToolId>> PreviousAsync() =>
        OpenAsync(ToolOrder.Step(_toolbar.OrderedTools, _toolbar.ActiveTool, -1), () => _toolbar.PreviousToolCommand.Execute(null));

    /// <summary>Returns to the tool used before the current one (opens the current tool when there was none).</summary>
    public Task<OperationResult<ToolId>> ReturnToPreviousAsync()
    {
        var target = _toolbar.PanelState == PanelState.ActiveTool && _toolbar.PreviouslyActiveTool is { } previous
            ? previous
            : _toolbar.ActiveTool;
        return OpenAsync(target, () => _toolbar.ReturnToPreviousToolCommand.Execute(null));
    }

    private async Task<OperationResult<ToolId>> OpenAsync(ToolId target, Action open)
    {
        if (Window?.Blocker() is { } code)
            return OperationResult<ToolId>.Failure(OperationStatus.Unavailable, WindowOperations.BlockerMessage(code), code);
        open();
        bool Shown() => _toolbar.ActiveTool == target && _toolbar.PanelState == PanelState.ActiveTool
            && (Window is null || Window.IsPanelShown);
        if (Window is not null ? !await Window.WaitUntilAsync(Shown) : !Shown())
            return OperationResult<ToolId>.Failure(OperationStatus.Failed,
                "FloatingTools did not show the tool in time.", WindowBlockers.NotShown);
        return OperationResult<ToolId>.Success(_toolbar.ActiveTool);
    }

    public IReadOnlyList<ToolId> GetOrder() => _toolbar.OrderedTools;

    /// <summary>Moves one tool to a 1-based position. Undoable (Settings, Ctrl+Z) like a change made there.</summary>
    public OperationResult<IReadOnlyList<ToolId>> Move(ToolId tool, int position) =>
        position < 1 || position > ToolOrder.All.Count
            ? OperationResult<IReadOnlyList<ToolId>>.Failure(OperationStatus.InvalidInput,
                $"Choose a position from 1 to {ToolOrder.All.Count}.")
            : _order.Move(tool, position - 1);
    /// <summary>Sets the order (every tool exactly once). Undoable from Settings (Ctrl+Z) like a change made there.</summary>
    public OperationResult<IReadOnlyList<ToolId>> SetOrder(IReadOnlyList<ToolId> order) => _order.SetOrder(order);

    public OperationResult<IReadOnlyList<ToolId>> ResetOrder() => _order.ResetToDefault();
}

/// <summary>Kinds of items an operation can delete.</summary>
public enum ItemKind { Note, Chat, Translation, CalendarEvent }

/// <summary>A deletion as asked: which kind, which items (by identity).</summary>
public sealed record ItemDeletionRequest(ItemKind Kind, IReadOnlyList<Guid> Ids);

/// <summary>What a deletion would remove, for the person to approve: titles shown to them only.</summary>
public sealed record ItemDeletionPreview(ItemKind Kind, IReadOnlyList<Guid> Ids, IReadOnlyList<string> Titles);

/// <summary>
/// Asks the person to approve a deletion before it runs (a dialog, a confirmation in a future
/// controller's interface). Returning true is the person's decision; a model's output never is.
/// </summary>
public interface IItemDeletionApprover
{
    Task<bool> ApproveAsync(ItemDeletionPreview preview, CancellationToken cancellationToken = default);
}

/// <summary>The item history in numbers: no titles or content.</summary>
public sealed record ItemHistoryState(HistoryContext Context, int UndoCount, int RedoCount, string? NextUndo);

/// <summary>
/// Deleting identified items and undoing item actions, as operations. A deletion runs only
/// after an <see cref="IItemDeletionApprover"/> (the person) approves its preview: without an
/// approver it is refused, so nothing generated by a model can delete on its own. Deletions go
/// through the same reversible paths as the GUI (one action, undoable).
/// </summary>
public sealed class ItemOperations
{
    private readonly ApplicationHistory _history;
    private readonly NotesToolViewModel? _notes;
    private readonly QuickChatViewModel? _quickChat;
    private readonly TranslationToolViewModel? _translation;
    private readonly CalendarToolViewModel? _calendar;

    public ItemOperations(
        ApplicationHistory history,
        NotesToolViewModel? notes,
        QuickChatViewModel? quickChat,
        TranslationToolViewModel? translation,
        CalendarToolViewModel? calendar)
    {
        _history = history ?? throw new ArgumentNullException(nameof(history));
        _notes = notes;
        _quickChat = quickChat;
        _translation = translation;
        _calendar = calendar;
    }

    /// <summary>The approval step; null (as today: there is no controller) refuses every deletion.</summary>
    public IItemDeletionApprover? Approver { get; init; }

    public const int MaximumItemsPerRequest = 200;

    public OperationResult<ItemDeletionPreview> Preview(ItemDeletionRequest request)
    {
        if (request is null || request.Ids is null || request.Ids.Count == 0)
            return OperationResult<ItemDeletionPreview>.Failure(OperationStatus.InvalidInput, "Name at least one item.");
        if (request.Ids.Count > MaximumItemsPerRequest)
            return OperationResult<ItemDeletionPreview>.Failure(OperationStatus.InvalidInput,
                $"At most {MaximumItemsPerRequest} items can be deleted at once.");
        var ids = request.Ids.Distinct().ToList();
        var found = Find(request.Kind);
        if (found is null)
            return OperationResult<ItemDeletionPreview>.Failure(OperationStatus.Unavailable, "That tool is not available.");
        var missing = ids.Where(id => !found.ContainsKey(id)).ToList();
        if (missing.Count > 0)
            return OperationResult<ItemDeletionPreview>.Failure(OperationStatus.NothingFound,
                $"{missing.Count} of the items do not exist.");
        return OperationResult<ItemDeletionPreview>.Success(
            new ItemDeletionPreview(request.Kind, ids, ids.Select(id => found[id]).ToList()));
    }

    /// <summary>Deletes after approval, as one undoable action. Returns how many items were deleted.</summary>
    public async Task<OperationResult<int>> DeleteAsync(ItemDeletionRequest request, CancellationToken cancellationToken = default)
    {
        var preview = Preview(request);
        if (!preview.Succeeded) return OperationResult<int>.Failure(preview.Status, preview.Message!);
        if (Approver is null)
            return OperationResult<int>.Failure(OperationStatus.Unavailable,
                "Deleting needs the person's approval, and nothing can ask for it here.", "approval-unavailable");
        if (!await Approver.ApproveAsync(preview.Value!, cancellationToken)) return OperationResult<int>.Cancelled();
        var ids = preview.Value!.Ids;
        var deleted = request.Kind switch
        {
            ItemKind.Note => await _notes!.DeleteNotesAsync(_notes.Notes.Where(note => ids.Contains(note.Id)).ToList()),
            ItemKind.Chat => await _quickChat!.DeleteConversationsAsync(ids.ToHashSet()),
            ItemKind.Translation => _translation!.DeleteEntries(_translation.Items.Where(item => ids.Contains(item.Entry.Id)).ToList()),
            ItemKind.CalendarEvent => await DeleteEventsAsync(ids, cancellationToken),
            _ => 0
        };
        return deleted > 0
            ? OperationResult<int>.Success(deleted)
            : OperationResult<int>.Failure(OperationStatus.Failed, "Nothing was deleted: the items could not be saved.");
    }

    public IReadOnlyList<ItemHistoryState> ReadHistory() =>
        Enum.GetValues<HistoryContext>()
            .Select(context => new ItemHistoryState(context, _history.UndoCount(context), _history.RedoCount(context), _history.UndoDescription(context)))
            .ToList();

    public async Task<OperationResult<string>> UndoAsync(HistoryContext context) => ToResult(await _history.UndoAsync(context));

    public async Task<OperationResult<string>> RedoAsync(HistoryContext context) => ToResult(await _history.RedoAsync(context));

    /// <summary>The action the next Undo in a context would take back (null: none).</summary>
    public IReversibleAction? LatestUndo(HistoryContext context) => _history.LatestUndo(context);

    /// <summary>Undoes exactly this action, only while it is still the latest in its history (a Controller receipt's Undo).</summary>
    public async Task<OperationResult<string>> UndoExactAsync(HistoryContext context, IReversibleAction action,
        Controller.ControllerStepAuthority? authority = null) =>
        ToResult(await _history.UndoExactAsync(context, action, authority));

    private static OperationResult<string> ToResult(HistoryResult result) => result.Outcome switch
    {
        HistoryOutcome.Succeeded => OperationResult<string>.Success(result.Message),
        HistoryOutcome.NothingToDo => OperationResult<string>.Failure(OperationStatus.NothingFound, result.Message.Length > 0 ? result.Message : "Nothing to do."),
        HistoryOutcome.Conflict => OperationResult<string>.Failure(OperationStatus.Unavailable, result.Message, "conflict"),
        _ => OperationResult<string>.Failure(OperationStatus.Failed, result.Message)
    };

    private async Task<int> DeleteEventsAsync(IReadOnlyList<Guid> ids, CancellationToken cancellationToken)
    {
        var count = 0;
        foreach (var id in ids)
        {
            if (await _calendar!.DeleteEventByIdAsync(id, cancellationToken)) count++;
        }

        return count;
    }

    private Dictionary<Guid, string>? Find(ItemKind kind) => kind switch
    {
        ItemKind.Note when _notes is not null => _notes.Notes.Where(note => !note.IsTemporary)
            .GroupBy(note => note.Id).ToDictionary(group => group.Key, group => group.First().Title),
        ItemKind.Chat when _quickChat is not null => _quickChat.Conversations
            .GroupBy(chat => chat.Id).ToDictionary(group => group.Key, group => group.First().Title),
        ItemKind.Translation when _translation is not null => _translation.Items
            .GroupBy(item => item.Entry.Id).ToDictionary(group => group.Key, group => group.First().Entry.SourceText),
        ItemKind.CalendarEvent when _calendar is not null => _calendar.EventEntries
            .GroupBy(entry => entry.Id).ToDictionary(group => group.Key, group => group.First().Text),
        _ => null
    };
}
