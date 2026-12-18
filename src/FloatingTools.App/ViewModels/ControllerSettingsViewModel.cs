using CommunityToolkit.Mvvm.ComponentModel;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Controller;

namespace FloatingTools.App.ViewModels;


/// <summary>
/// Settings → AI Menu control: whether Adaptive AI Menu may control FloatingTools, the state of
/// the connection and the last request (its kind and result only, never its content).
/// </summary>
public sealed partial class ControllerSettingsViewModel : ObservableObject, ISettingsText
{
    private SettingsStrings _text = SettingsStrings.English;
    private Func<SettingsStrings, string>? _error;

    /// <summary>Shows this page in a language (choices keep their items, so nothing is chosen again).</summary>
    public void UseText(SettingsStrings text)
    {
        _text = text ?? SettingsStrings.English;
        foreach (var choice in AccessChoices) choice.DisplayName = choice.Value ? _text.On : _text.Off;
        foreach (var row in PermissionRows) row.UseText(_text);
        ErrorMessage = _error?.Invoke(_text);
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(BoundClientText));
        RefreshPairing();
    }

    private void SayError(Func<SettingsStrings, string>? error)
    {
        _error = error;
        ErrorMessage = error?.Invoke(_text);
    }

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
            PermissionRows = ControllerPermissions.Categories.Select(category => new ControllerPermissionRowViewModel(value, category, _text)).ToArray();
            value.Changed += (_, _) =>
            {
                foreach (var row in PermissionRows) row.Refresh();
                OnPropertyChanged(nameof(BoundClientText));
            };
        }
    }

    public IReadOnlyList<ControllerPermissionRowViewModel> PermissionRows { get; private set; } = [];

    /// <summary>Which AI Menu program "Always allow" belongs to.</summary>
    public string BoundClientText => _text.BoundClient(_permissions?.BoundClientPath);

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

    public string PairedAiMenuText => _text.PairedAiMenu(_pairing?.PairedPath);

    /// <summary>The program that answered or connected while nothing was paired, waiting for the owner's Pair or Ignore.</summary>
    public string? PendingAiMenuPath => _pairing is { PairedPath: null, PendingPath: { } path } ? path : null;

    public bool HasPendingAiMenu => PendingAiMenuPath is not null;

    public string PendingAiMenuText => PendingAiMenuPath is { } path ? _text.PendingAiMenu(path) : "";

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
        SayError(_pairing.Pair(shown) ? null : text => text.NotPaired);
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
        SayError(_pairing.Forget() ? null : text => text.CouldNotSave);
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
                SayError(text => text.CouldNotSave);
                OnPropertyChanged();
                return;
            }

            SayError(null);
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
            _text.ControllerConnected(_text.ControllerOperation(activity.Operation), activity.At.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture), DescribeStatus(activity)),
        ControllerEndpointState.Listening => _text.ControllerWaiting,
        ControllerEndpointState.NameTaken => _text.ControllerNameTaken,
        ControllerEndpointState.Failed => _text.ControllerFailed,
        _ when _settings.Controller.Enabled => _text.ControllerStarting,
        _ => _text.ControllerOff
    };

    /// <summary>Called (on the UI thread) after each request that reached an operation.</summary>
    public void Record(ControllerActivity activity)
    {
        _lastActivity = activity;
        OnPropertyChanged(nameof(StatusText));
    }

    private string DescribeStatus(ControllerActivity activity) =>
        activity.Status == ControllerStatus.Succeeded ? activity.Changed ? _text.ControllerStatusWord(ControllerStatus.Succeeded) : _text.NothingChanged
        : activity.Code is { } code ? _text.ControllerStatusWord(activity.Status) + ": " + code.Replace('_', ' ')
        : _text.ControllerStatusWord(activity.Status);
}
