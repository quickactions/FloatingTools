using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FloatingTools.App.Notes;
using FloatingTools.App.Services;

namespace FloatingTools.App.ViewModels;

/// <summary>One unsent draft in the floating Quick Chat composer: its text and its own images.</summary>
public sealed partial class QuickChatDraftViewModel : ObservableObject
{
    public QuickChatDraftViewModel(string text)
    {
        _text = text;
        Attachments.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasAttachments));
            OnPropertyChanged(nameof(AttachmentCount));
            OnPropertyChanged(nameof(HasContent));
            OnPropertyChanged(nameof(CanAttach));
            OnPropertyChanged(nameof(AutomationName));
        };
    }

    public Guid Id { get; } = Guid.NewGuid();

    /// <summary>The images attached to this draft; they are sent with it and with nothing else.</summary>
    public ObservableCollection<QuickChatPendingAttachmentViewModel> Attachments { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasText))]
    [NotifyPropertyChangedFor(nameof(HasContent))]
    [NotifyPropertyChangedFor(nameof(AutomationName))]
    private string _text;

    [ObservableProperty]
    private bool _isActive;

    /// <summary>The 1-based position shown on the draft's tab; sections of a combined message use it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Label))]
    [NotifyPropertyChangedFor(nameof(AutomationName))]
    private int _number;

    public bool HasText => !string.IsNullOrWhiteSpace(Text);

    public bool HasAttachments => Attachments.Count > 0;

    public int AttachmentCount => Attachments.Count;

    /// <summary>Anything to send: text, or an image on its own.</summary>
    public bool HasContent => HasText || HasAttachments;

    public bool CanAttach => Attachments.Count < QuickChatViewModel.MaximumPendingAttachmentCount;

    public string Label => Number.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public string AutomationName => HasContent
        ? string.Format(NotesTextSource.Instance.Text.FloatingDraftNumber, Number)
        : string.Format(NotesTextSource.Instance.Text.FloatingDraftEmpty, Number);

    internal void RefreshLanguage() => OnPropertyChanged(nameof(AutomationName));
}

/// <summary>The outcome of handing one message from the floating composer to its conversation.</summary>
/// <param name="Accepted">
/// The conversation took the message (it is saved there, whatever the reply does). False means
/// nothing was added to any conversation and the drafts must stay as they are.
/// </param>
public sealed record DetachedSendResult(bool Accepted, string? Error)
{
    public static DetachedSendResult Success { get; } = new(true, null);

    public static DetachedSendResult Rejected(string error) => new(false, error);
}

/// <summary>
/// A composer taken out of the panel (Quick Chat's, or the Controller's): up to five unsent drafts in a
/// small floating window. Send and Send all go where the composer was detached from (for Quick Chat,
/// that conversation, whatever the panel shows now); "Send to…" takes one draft elsewhere after the
/// destination is shown and confirmed. A draft counts as having content when it has text or an image.
/// </summary>
public sealed partial class QuickChatDetachedComposerViewModel : ObservableObject, IDisposable
{
    public const int MaximumDraftCount = 5;

    private readonly IFloatingComposerHost _owner;
    private QuickChatDraftViewModel? _destinationDraft;
    private readonly string _anchorTitle;
    private bool _closed;

    internal QuickChatDetachedComposerViewModel(
        IFloatingComposerHost owner,
        Guid anchorConversationId,
        bool anchorIsBlankChat,
        string anchorTitle,
        string firstDraftText)
    {
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        AnchorConversationId = anchorConversationId;
        AnchorIsBlankChat = anchorIsBlankChat;
        _anchorTitle = anchorTitle ?? string.Empty;
        Drafts.CollectionChanged += (_, _) => RefreshState();
        AddDraftCore(firstDraftText ?? string.Empty);
        _owner.PropertyChanged += OnOwnerPropertyChanged;
        NotesTextSource.Instance.PropertyChanged += OnLanguageChanged;
    }

    private static NotesStrings S => NotesTextSource.Instance.Text;

    /// <summary>The conversation every draft here is sent to.</summary>
    public Guid AnchorConversationId { get; }

    /// <summary>
    /// The conversation had nothing sent yet when it was detached, so it is not in the saved list;
    /// a send opens it again as a blank chat. A saved conversation that was deleted is never replaced.
    /// </summary>
    public bool AnchorIsBlankChat { get; }

    public string AnchorTitle => string.IsNullOrWhiteSpace(_anchorTitle) ? S.FloatingNewChat : _anchorTitle;

    /// <summary>The window mirrors for Hebrew, like the rest of the app's interface.</summary>
    public FlowDirection UiFlowDirection =>
        NotesTextSource.Instance.Language == ApplicationDisplayLanguage.Hebrew
            ? FlowDirection.RightToLeft
            : FlowDirection.LeftToRight;

    public ObservableCollection<QuickChatDraftViewModel> Drafts { get; } = [];

    [ObservableProperty]
    private QuickChatDraftViewModel? _activeDraft;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsExpanded))]
    private bool _isCollapsed;

    [ObservableProperty]
    private bool _isSending;

    [ObservableProperty]
    private bool _isRemovingImages;

    /// <summary>Close was asked for while a draft has text or an image: waiting for "Discard drafts" or "Keep editing".</summary>
    [ObservableProperty]
    private bool _isConfirmingDiscard;

    [ObservableProperty]
    private string? _errorMessage;

    /// <summary>Chosen in "Send to…" and not yet confirmed: the question on screen names it.</summary>
    [ObservableProperty]
    private ComposerDestination? _pendingDestination;

    public bool IsConfirmingDestination => PendingDestination is not null;

    public string DestinationQuestion => PendingDestination is { } destination
        ? string.Format(S.FloatingSendToQuestion, _destinationDraft?.Number ?? 1,
            destination.IsController ? destination.Title : string.Format(S.FloatingChatDestination, destination.Title))
        : string.Empty;

    public string? DestinationProblem =>
        PendingDestination is { } destination && _destinationDraft is { } draft
            ? draft.HasContent
                ? _owner.Destinations?.Problem(destination, draft.Text, draft.AttachmentCount)
                : S.FloatingNothingToSend
            : null;

    /// <summary>The destination refuses the draft because of its images: the question offers to remove them.</summary>
    public bool OffersRemovingImages =>
        PendingDestination is { } destination && _destinationDraft is { HasAttachments: true } draft
        && _owner.Destinations is { } destinations
        && destinations.Problem(destination, draft.Text, draft.AttachmentCount) is { } problem
        && problem != destinations.Problem(destination, draft.Text, 0);

    public bool CanConfirmDestination =>
        !IsSending && !IsRemovingImages && IsConfirmingDestination && DestinationProblem is null;

    public bool CanRemoveImages => !IsSending && !IsRemovingImages && ActiveDraft is { HasAttachments: true };

    public string RemoveImagesLabel =>
        ActiveDraft is { AttachmentCount: > 1 } ? S.FloatingRemoveImagesMenu : S.FloatingRemoveImage;

    /// <summary>Removes one image of the draft on screen. Nothing is sent.</summary>
    [RelayCommand(CanExecute = nameof(CanRemoveImages))]
    private Task RemoveImageAsync(QuickChatPendingAttachmentViewModel? attachment) =>
        attachment is not null && ActiveDraft?.Attachments.Contains(attachment) == true
            ? RemoveImagesAsync([attachment])
            : Task.CompletedTask;

    /// <summary>
    /// Removes every image of the draft on screen; its text, a destination being asked about and the other
    /// drafts stay. Nothing is sent: that still takes its own press on Send.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRemoveImages))]
    private Task RemoveAllImagesAsync() =>
        ActiveDraft is { } draft ? RemoveImagesAsync(draft.Attachments.ToList()) : Task.CompletedTask;

    private async Task RemoveImagesAsync(IReadOnlyList<QuickChatPendingAttachmentViewModel> attachments)
    {
        if (!CanRemoveImages) return;
        using (BeginImageRemoval())
        {
            ErrorMessage = null;
            try
            {
                foreach (var attachment in attachments) await _owner.RemoveDraftImageAsync(attachment);
            }
            catch (Exception exception) when (exception is System.IO.IOException or UnauthorizedAccessException)
            {
                ErrorMessage = S.FloatingImageNotRemoved;
            }
        }

        OwnImageRemovalFinished?.Invoke(this, EventArgs.Empty);
    }

    private int _imageRemovals;

    /// <summary>
    /// Holds <see cref="IsRemovingImages"/> until disposed: while an image's file is going away nothing is
    /// sent or returned. Also for a removal that starts outside this composer (the panel's preview).
    /// </summary>
    internal IDisposable BeginImageRemoval()
    {
        _imageRemovals++;
        IsRemovingImages = true;
        return new ImageRemoval(this);
    }

    private sealed class ImageRemoval(QuickChatDetachedComposerViewModel composer) : IDisposable
    {
        private bool _ended;

        public void Dispose()
        {
            if (_ended) return;
            _ended = true;
            if (--composer._imageRemovals == 0) composer.IsRemovingImages = false;
        }
    }

    /// <summary>A removal asked for in the floating composer is over: the keyboard can go back to the text.</summary>
    internal event EventHandler? OwnImageRemovalFinished;

    public bool OffersSendTo => _owner.Destinations is not null;

    public bool CanSendTo => !IsSending && !IsRemovingImages && OffersSendTo && ActiveDraft is { HasContent: true };

    public bool TakesImages => _owner.TakesImages;

    public int MaximumDraftLength => _owner.MaximumDraftLength;

    public string WindowTitle => _owner.Words.WindowTitle;

    public string ReturnToolTip => _owner.Words.ReturnTip;

    public string ReturnName => _owner.Words.ReturnName;

    public string WaitingNotice => _owner.Words.Waiting;

    internal Task<IReadOnlyList<ComposerDestination>> LoadDestinationsAsync() => _owner.LoadDestinationsAsync(this);

    [RelayCommand]
    private void ChooseDestination(ComposerDestination? destination)
    {
        if (destination is null || !CanSendTo) return;
        ErrorMessage = null;
        IsCollapsed = false;
        IsConfirmingDiscard = false;
        _destinationDraft = ActiveDraft;
        PendingDestination = destination;
        ConfirmDestinationCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void CancelDestination()
    {
        if (PendingDestination is null) return;
        PendingDestination = null;
        RequestFocus();
    }

    [RelayCommand(CanExecute = nameof(CanConfirmDestination))]
    private async Task ConfirmDestinationAsync()
    {
        if (!CanConfirmDestination || PendingDestination is not { } destination
            || _destinationDraft is not { } draft || _owner.Destinations is not { } destinations) return;
        PendingDestination = null;
        IsSending = true;
        ErrorMessage = null;
        try
        {
            // This draft only; the others stay, and so does whatever the destination had not sent.
            var result = await destinations.SendAsync(destination, draft.Text, draft.Attachments.ToList());
            if (!result.Accepted)
            {
                ErrorMessage = result.Error;
                return;
            }

            RemoveSent(draft);
        }
        finally
        {
            IsSending = false;
        }
    }

    partial void OnPendingDestinationChanged(ComposerDestination? value)
    {
        if (value is null) _destinationDraft = null;
        RefreshState();
    }

    partial void OnIsConfirmingDiscardChanged(bool value)
    {
        if (value) PendingDestination = null;
    }

    public bool IsExpanded => !IsCollapsed;

    public bool CanAddDraft => !IsSending && Drafts.Count < MaximumDraftCount;

    /// <summary>The panel is writing a reply: nothing more can be sent until it finishes.</summary>
    public bool IsWaitingForReply => _owner.IsBusy;

    /// <summary>How many drafts have something to send: text, or an image on its own.</summary>
    public int ContentDraftCount => Drafts.Count(draft => draft.HasContent);

    /// <summary>"Send all" only means something with two or more drafts that have content.</summary>
    public bool ShowSendAll => ContentDraftCount >= 2;

    public string SendAllLabel => string.Format(S.FloatingSendAll, ContentDraftCount);

    /// <summary>
    /// Send for the draft on screen. A lone empty draft has nothing to send: the same action then
    /// just returns the composer to Quick Chat.
    /// </summary>
    public bool CanSendActive =>
        !IsSending && !IsRemovingImages && !IsConfirmingDestination && ActiveDraft is { } draft
        && (draft.HasContent ? !IsWaitingForReply : Drafts.Count == 1);

    /// <summary>The same eligibility for the button and for Ctrl+Enter.</summary>
    public bool CanSendAll => !IsSending && !IsRemovingImages && !IsConfirmingDestination && ShowSendAll && !IsWaitingForReply;

    public bool CanReturn => !IsSending && !IsRemovingImages;

    public bool HasActiveAttachments => ActiveDraft?.HasAttachments == true;

    public string ActiveAttachmentText => ActiveDraft is { AttachmentCount: > 0 } draft
        ? draft.AttachmentCount == 1
            ? S.FloatingOneImage
            : string.Format(S.FloatingImageCount, draft.AttachmentCount)
        : string.Empty;

    public string ActiveAttachmentToolTip => string.Format(S.FloatingShowAttachments, ActiveAttachmentText);

    public string SummaryText => Drafts.Count == 1 ? S.FloatingOneDraft : string.Format(S.FloatingDraftCount, Drafts.Count);

    /// <summary>The title bar: where the drafts go, or (slim bar) how many there are and where they go.</summary>
    public string HeaderText => IsCollapsed
        ? $"{SummaryText} · {AnchorTitle}"
        : string.Format(S.FloatingDraftsFor, AnchorTitle);

    public string CollapseToolTip => IsCollapsed ? S.FloatingExpand : S.FloatingCollapse;

    public string SendActiveToolTip => ActiveDraft?.HasContent == true || Drafts.Count > 1
        ? string.Format(S.FloatingSendDraftTip, ActiveDraft?.Number ?? 1, AnchorTitle)
        : _owner.Words.NothingToSend;

    public string SendAllToolTip => string.Format(S.FloatingSendAllTip, AnchorTitle);

    /// <summary>Raised when the text box should take the keyboard (a new draft, a changed tab, expanding).</summary>
    public event EventHandler? FocusRequested;

    /// <summary>Raised when the images of the active draft, or which draft is active, changed.</summary>
    public event EventHandler? AttachmentsChanged;

    internal void RequestFocus() => FocusRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand(CanExecute = nameof(CanAddDraft))]
    private void AddDraft()
    {
        if (!CanAddDraft) return;
        IsCollapsed = false;
        Select(AddDraftCore(string.Empty));
    }

    [RelayCommand]
    private void SelectDraft(QuickChatDraftViewModel? draft)
    {
        if (draft is null || !Drafts.Contains(draft)) return;
        Select(draft);
    }

    /// <summary>Some draft has text or a supported image, so closing needs a decision.</summary>
    public bool HasAnyContent => Drafts.Any(draft => draft.HasContent);

    /// <summary>
    /// The X: closes at once when every draft is empty, otherwise asks. The drafts are never lost by
    /// accident; Return is the way back to the panel with them.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanClose))]
    private async Task CloseAsync()
    {
        if (!CanClose) return;
        if (HasAnyContent)
        {
            IsCollapsed = false;
            IsConfirmingDiscard = true;
            return;
        }

        await _owner.DiscardDetachedComposerAsync(this);
    }

    private bool CanClose => !IsSending;

    [RelayCommand]
    private async Task ConfirmDiscardAsync()
    {
        if (!IsConfirmingDiscard || IsSending) return;
        IsConfirmingDiscard = false;
        await _owner.DiscardDetachedComposerAsync(this);
    }

    [RelayCommand]
    private void KeepEditing()
    {
        if (!IsConfirmingDiscard) return;
        IsConfirmingDiscard = false;
        RequestFocus();
    }

    [RelayCommand]
    private void ToggleCollapsed()
    {
        IsCollapsed = !IsCollapsed;
        if (!IsCollapsed) RequestFocus();
    }

    /// <summary>Pastes the clipboard's image into the draft on screen (the panel's own image handling).</summary>
    [RelayCommand]
    private async Task AttachClipboardImageAsync()
    {
        if (IsSending || ActiveDraft is not { } draft) return;
        if (!_owner.TakesImages)
        {
            ErrorMessage = S.ControllerNoImagesPaste;
            return;
        }

        await _owner.AttachClipboardImageToDraftAsync(this, draft);
    }

    /// <summary>Shows the originating conversation in the panel, where the draft's images are previewed.</summary>
    [RelayCommand]
    private async Task ShowAttachmentsAsync()
    {
        if (IsSending) return;
        ErrorMessage = null;
        var problem = await _owner.ShowDetachedConversationAsync(this);
        if (problem is not null) ErrorMessage = problem;
    }

    [RelayCommand(CanExecute = nameof(CanSendActive))]
    private async Task SendActiveAsync()
    {
        if (!CanSendActive || ActiveDraft is not { } draft) return;
        if (!draft.HasContent)
        {
            // The lone empty draft: nothing is sent; the composer simply goes back to the panel.
            await ReturnAsync();
            return;
        }

        IsSending = true;
        ErrorMessage = null;
        try
        {
            var result = await _owner.SendFromDetachedAsync(this, draft.Text, draft.Attachments.ToList());
            if (!result.Accepted)
            {
                ErrorMessage = result.Error;
                return;
            }

            RemoveSent(draft);
        }
        finally
        {
            IsSending = false;
        }
    }

    /// <summary>The message and its images belong to where it went now.</summary>
    private void RemoveSent(QuickChatDraftViewModel draft)
    {
        var index = Drafts.IndexOf(draft);
        draft.Attachments.Clear();
        Drafts.Remove(draft);
        Renumber();
        if (Drafts.Count == 0)
        {
            // The only draft was sent: the composer goes back to its tool.
            _owner.CloseDetachedComposer(this);
            return;
        }

        // Any other draft keeps the composer open, even an empty one.
        Select(Drafts[Math.Min(index, Drafts.Count - 1)]);
    }

    [RelayCommand(CanExecute = nameof(CanSendAll))]
    private async Task SendAllAsync()
    {
        if (!CanSendAll) return;
        IsSending = true;
        ErrorMessage = null;
        try
        {
            var result = await _owner.SendFromDetachedAsync(this, CombinedText(), CombinedAttachments());
            if (!result.Accepted)
            {
                ErrorMessage = result.Error;
                return;
            }

            foreach (var draft in Drafts) draft.Attachments.Clear();
            _owner.CloseDetachedComposer(this);
        }
        finally
        {
            IsSending = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanReturn))]
    private Task ReturnAsync() => CanReturn
        ? _owner.ReturnDetachedComposerAsync(this)
        : Task.CompletedTask;

    /// <summary>
    /// The text of the drafts that have text, in tab order, as one editable text. One such draft
    /// stays as written; several get a heading each ("Draft 2:") numbered as on the tabs. Drafts
    /// with only an image add nothing here: their images travel in <see cref="CombinedAttachments"/>.
    /// </summary>
    public string CombinedText()
    {
        var withText = Drafts.Where(draft => draft.HasText).ToList();
        if (withText.Count == 0) return string.Empty;
        if (withText.Count == 1) return withText[0].Text;
        return string.Join(
            "\n\n",
            withText.Select(draft => $"Draft {draft.Number}:\n{draft.Text.Trim()}"));
    }

    /// <summary>Every image of the drafts that are combined, in tab order.</summary>
    public IReadOnlyList<QuickChatPendingAttachmentViewModel> CombinedAttachments() =>
        Drafts.SelectMany(draft => draft.Attachments).ToList();

    private QuickChatDraftViewModel AddDraftCore(string text)
    {
        var draft = new QuickChatDraftViewModel(text);
        draft.PropertyChanged += OnDraftPropertyChanged;
        draft.Attachments.CollectionChanged += OnDraftAttachmentsChanged;
        Drafts.Add(draft);
        Renumber();
        if (ActiveDraft is null) Select(draft, focus: false);
        return draft;
    }

    private void Select(QuickChatDraftViewModel draft, bool focus = true)
    {
        // A question about another draft must not outlive the switch.
        if (!ReferenceEquals(draft, ActiveDraft)) PendingDestination = null;
        foreach (var other in Drafts) other.IsActive = ReferenceEquals(other, draft);
        ActiveDraft = draft;
        if (focus) RequestFocus();
    }

    private void Renumber()
    {
        for (var index = 0; index < Drafts.Count; index++) Drafts[index].Number = index + 1;
    }

    private void OnDraftPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(QuickChatDraftViewModel.Text) or nameof(QuickChatDraftViewModel.HasText)
            or nameof(QuickChatDraftViewModel.HasContent) or nameof(QuickChatDraftViewModel.Number))
            RefreshState();
    }

    private void OnDraftAttachmentsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        RefreshState();
        AttachmentsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnOwnerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(QuickChatViewModel.IsGenerating) or nameof(ControllerToolViewModel.IsWorking)) RefreshState();
    }

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_closed || e.PropertyName != nameof(NotesTextSource.Text)) return;
        foreach (var draft in Drafts) draft.RefreshLanguage();
        // Every word and the direction of the window follow the language: refresh all bindings.
        OnPropertyChanged(string.Empty);
    }

    partial void OnActiveDraftChanged(QuickChatDraftViewModel? value)
    {
        RefreshState();
        AttachmentsChanged?.Invoke(this, EventArgs.Empty);
    }

    partial void OnIsSendingChanged(bool value) => RefreshState();

    partial void OnIsRemovingImagesChanged(bool value) => RefreshState();

    partial void OnIsCollapsedChanged(bool value)
    {
        if (value) PendingDestination = null;
        OnPropertyChanged(nameof(HeaderText));
        OnPropertyChanged(nameof(CollapseToolTip));
    }

    private void RefreshState()
    {
        if (_closed) return;
        OnPropertyChanged(nameof(CanAddDraft));
        OnPropertyChanged(nameof(ShowSendAll));
        OnPropertyChanged(nameof(SendAllLabel));
        OnPropertyChanged(nameof(IsWaitingForReply));
        OnPropertyChanged(nameof(ContentDraftCount));
        OnPropertyChanged(nameof(CanSendActive));
        OnPropertyChanged(nameof(CanSendAll));
        OnPropertyChanged(nameof(CanReturn));
        OnPropertyChanged(nameof(HasActiveAttachments));
        OnPropertyChanged(nameof(ActiveAttachmentText));
        OnPropertyChanged(nameof(ActiveAttachmentToolTip));
        OnPropertyChanged(nameof(SummaryText));
        OnPropertyChanged(nameof(HeaderText));
        OnPropertyChanged(nameof(SendActiveToolTip));
        OnPropertyChanged(nameof(IsConfirmingDestination));
        OnPropertyChanged(nameof(DestinationQuestion));
        OnPropertyChanged(nameof(DestinationProblem));
        OnPropertyChanged(nameof(CanConfirmDestination));
        OnPropertyChanged(nameof(CanSendTo));
        OnPropertyChanged(nameof(OffersRemovingImages));
        OnPropertyChanged(nameof(CanRemoveImages));
        OnPropertyChanged(nameof(RemoveImagesLabel));
        RemoveImageCommand.NotifyCanExecuteChanged();
        RemoveAllImagesCommand.NotifyCanExecuteChanged();
        ConfirmDestinationCommand.NotifyCanExecuteChanged();
        AddDraftCommand.NotifyCanExecuteChanged();
        SendActiveCommand.NotifyCanExecuteChanged();
        SendAllCommand.NotifyCanExecuteChanged();
        ReturnCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Called by the owner when the composer is closed; later changes are ignored.</summary>
    public void Dispose()
    {
        if (_closed) return;
        _owner.PropertyChanged -= OnOwnerPropertyChanged;
        NotesTextSource.Instance.PropertyChanged -= OnLanguageChanged;
        foreach (var draft in Drafts)
        {
            draft.PropertyChanged -= OnDraftPropertyChanged;
            draft.Attachments.CollectionChanged -= OnDraftAttachmentsChanged;
        }

        _closed = true;
    }
}
