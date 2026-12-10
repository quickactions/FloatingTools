using CommunityToolkit.Mvvm.ComponentModel;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Controller;

namespace FloatingTools.App.ViewModels;

public sealed record ControllerAccessChoice(bool Value, string DisplayName);

/// <summary>
/// Settings → AI Menu control: whether Adaptive AI Menu may control FloatingTools, the state of
/// the connection and the last request (its kind and result only, never its content).
/// </summary>
public sealed partial class ControllerSettingsViewModel : ObservableObject
{
    private readonly AppSettings _settings;
    private readonly IAppSettingsStore _store;
    private readonly ControllerHost _host;
    private ControllerActivity? _lastActivity;
    private ControllerPermissions? _permissions;

    [ObservableProperty]
    private string? _errorMessage;

    public ControllerSettingsViewModel(AppSettings settings, IAppSettingsStore store, ControllerHost host)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _host.StateChanged += (_, _) => OnPropertyChanged(nameof(StatusText));
    }

    /// <summary>The owner's permission per kind of operation (docs/controller-permissions.md).</summary>
    public ControllerPermissions? Permissions
    {
        get => _permissions;
        init
        {
            _permissions = value;
            if (value is null) return;
            PermissionRows = ControllerPermissions.Categories.Select(category => new ControllerPermissionRowViewModel(value, category)).ToArray();
            value.Changed += (_, _) =>
            {
                foreach (var row in PermissionRows) row.Refresh();
                OnPropertyChanged(nameof(BoundClientText));
            };
        }
    }

    public IReadOnlyList<ControllerPermissionRowViewModel> PermissionRows { get; private set; } = [];

    /// <summary>Which AI Menu program "Always allow" belongs to.</summary>
    public string BoundClientText => _permissions?.BoundClientPath is { } path
        ? "Always allow applies to AI Menu at " + path + ". Another program is asked again."
        : "Always allow applies to the first AI Menu that uses it; another program is then asked again.";

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void ResetPermissions() => _permissions?.ResetAll();

    private PairedAiMenuServer? _pairing;

    private readonly SynchronizationContext? _ui = SynchronizationContext.Current;

    /// <summary>
    /// The one AI Menu program FloatingTools exchanges Controller messages with, in both directions.
    /// Nothing pairs by itself: only the owner's Pair here, for the path shown.
    /// </summary>
    public PairedAiMenuServer? Pairing
    {
        get => _pairing;
        init
        {
            _pairing = value;
            if (value is not null) value.Changed += (_, _) => OnUi(RefreshPairing);
        }
    }

    public string PairedAiMenuText => _pairing?.PairedPath is { } path
        ? "FloatingTools exchanges Controller messages only with AI Menu at " + path + ". Another program gets nothing and is refused."
        : "No AI Menu is paired. Until you pair one here, FloatingTools sends nothing to AI Menu and serves nothing to it.";

    /// <summary>The program that answered or connected while nothing was paired, waiting for the owner's Pair or Ignore.</summary>
    public string? PendingAiMenuPath => _pairing is { PairedPath: null, PendingPath: { } path } ? path : null;

    public bool HasPendingAiMenu => PendingAiMenuPath is not null;

    public string PendingAiMenuText => PendingAiMenuPath is { } path
        ? "A program at " + path + " asked to work with FloatingTools as AI Menu. Pair it only if this is where you installed Adaptive AI Menu."
        : "";

    public bool CanForgetAiMenu => _pairing?.PairedPath is not null;

    /// <summary>
    /// Called when the owner turns control off or changes the pairing here: the Controller request
    /// running now stops (its current step is cancelled, no further step runs).
    /// </summary>
    public Action? AuthorizationChanged { get; init; }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void PairAiMenu()
    {
        if (_pairing is null || PendingAiMenuPath is not { } shown) return;
        ErrorMessage = _pairing.Pair(shown) ? null : "Not paired: the program changed or settings could not be saved. Retry from AI Menu.";
        AuthorizationChanged?.Invoke();
        RefreshPairing();
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void IgnoreAiMenu()
    {
        _pairing?.Ignore();
        RefreshPairing();
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void ForgetAiMenu()
    {
        if (_pairing is null) return;
        ErrorMessage = _pairing.Forget() ? null : "Could not save settings.";
        AuthorizationChanged?.Invoke();
        RefreshPairing();
    }

    private void RefreshPairing()
    {
        OnPropertyChanged(nameof(PairedAiMenuText));
        OnPropertyChanged(nameof(PendingAiMenuPath));
        OnPropertyChanged(nameof(HasPendingAiMenu));
        OnPropertyChanged(nameof(PendingAiMenuText));
        OnPropertyChanged(nameof(CanForgetAiMenu));
    }

    private void OnUi(Action action)
    {
        if (_ui is null || SynchronizationContext.Current == _ui) action();
        else _ui.Post(_ => action(), null);
    }

    public IReadOnlyList<ControllerAccessChoice> AccessChoices { get; } =
    [
        new(false, "Off"),
        new(true, "On")
    ];

    /// <summary>On: AI Menu may control FloatingTools. Saved first; the endpoint follows.</summary>
    public bool IsEnabled
    {
        get => _settings.Controller.Enabled;
        set
        {
            if (value == _settings.Controller.Enabled) return;
            _settings.Controller.Enabled = value;
            if (!_store.Save(_settings))
            {
                _settings.Controller.Enabled = !value;
                ErrorMessage = "Could not save settings.";
                OnPropertyChanged();
                return;
            }

            ErrorMessage = null;
            if (!value)
            {
                _lastActivity = null;
                AuthorizationChanged?.Invoke();
            }

            OnPropertyChanged();
            OnPropertyChanged(nameof(StatusText));
            _ = _host.ApplyAsync(value);
        }
    }

    public string StatusText => _host.State switch
    {
        ControllerEndpointState.Listening when _lastActivity is { } activity =>
            $"Connected. Last request: {Describe(activity.Operation)} at {activity.At:HH:mm} ({DescribeStatus(activity)}).",
        ControllerEndpointState.Listening => "On. Waiting for AI Menu.",
        ControllerEndpointState.NameTaken => "Another program already answers AI Menu, so this FloatingTools does not.",
        ControllerEndpointState.Failed => "The connection for AI Menu could not start.",
        _ when _settings.Controller.Enabled => "Starting…",
        _ => "Off. AI Menu cannot see or change FloatingTools."
    };

    /// <summary>Called (on the UI thread) after each request that reached an operation.</summary>
    public void Record(ControllerActivity activity)
    {
        _lastActivity = activity;
        OnPropertyChanged(nameof(StatusText));
    }

    private static string DescribeStatus(ControllerActivity activity) =>
        activity.Status == ControllerStatus.Succeeded ? activity.Changed ? "done" : "nothing to change"
        : activity.Code is { } code ? Plain(activity.Status) + ": " + code.Replace('_', ' ')
        : Plain(activity.Status);

    // The code is FloatingTools' own (never request text), so the line helps find a recurring failure.
    private static string Plain(ControllerStatus status) => status switch
    {
        ControllerStatus.Succeeded => "done",
        ControllerStatus.Busy => "busy",
        ControllerStatus.Conflict => "changed since, not undone",
        ControllerStatus.Denied => "refused",
        ControllerStatus.Unavailable => "unavailable",
        ControllerStatus.NothingToDo => "nothing to do",
        _ => "failed"
    };

    private static string Describe(string operation) => operation switch
    {
        ControllerOperations.Hello => "connect",
        ControllerOperations.StateRead => "read the state",
        ControllerOperations.Activate => "open a tool",
        ControllerOperations.Next => "next tool",
        ControllerOperations.Previous => "previous tool",
        ControllerOperations.ReturnToPrevious => "return to the previous tool",
        ControllerOperations.PanelOpen => "open the panel",
        ControllerOperations.PanelClose => "close the panel",
        ControllerOperations.AppShow => "show FloatingTools",
        ControllerOperations.AppHide => "hide FloatingTools",
        ControllerOperations.Dock => "dock",
        ControllerOperations.AppearanceSet => "appearance",
        ControllerOperations.PanelSetSize => "panel size",
        ControllerOperations.PanelZoom => "zoom",
        ControllerOperations.OrderMove => "move a tool",
        ControllerOperations.OrderReset => "reset the tool order",
        ControllerOperations.HistoryUndo => "undo",
        ControllerOperations.HistoryRedo => "redo",
        ControllerOperations.BatchRun => "several steps",
        ControllerOperations.CapabilitiesRead => "read capabilities",
        ControllerOperations.SettingsRead => "read settings",
        ControllerOperations.PageOpen => "open a page",
        ControllerOperations.ShortcutSet => "shortcut",
        ControllerOperations.NotesOpen => "open a note",
        ControllerOperations.NotesCreate => "create a note",
        ControllerOperations.NotesAppend => "add to a note",
        ControllerOperations.NotesRead => "read a note",
        ControllerOperations.CalendarShowDate => "show a date",
        ControllerOperations.CalendarAddEvent => "add an event",
        ControllerOperations.CalendarRead => "read events",
        ControllerOperations.QuickChatNew => "new Quick Chat conversation",
        ControllerOperations.QuickChatDraft => "Quick Chat draft",
        ControllerOperations.TranslationPrepare => "put text in Translation",
        ControllerOperations.TranslationTranslate => "translate",
        ControllerOperations.TextCaptureStart => "start a capture",
        ControllerOperations.ConversationCopy => "copy the conversation",
        ControllerOperations.ConversationToNote => "conversation to a note",
        _ => "request"
    };
}
