using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Navigation;

namespace FloatingTools.App.ViewModels;

public partial class FloatingToolbarViewModel : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActivePanelTitle))]
    private PanelState _panelState = PanelState.Closed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveTool))]
    [NotifyPropertyChangedFor(nameof(LastUsedToolName))]
    [NotifyPropertyChangedFor(nameof(ActiveToolName))]
    [NotifyPropertyChangedFor(nameof(ActivePanelTitle))]
    [NotifyPropertyChangedFor(nameof(NextToolName))]
    [NotifyPropertyChangedFor(nameof(PreviousToolName))]
    [NotifyPropertyChangedFor(nameof(NextToolToolTip))]
    [NotifyPropertyChangedFor(nameof(PreviousToolToolTip))]
    [NotifyPropertyChangedFor(nameof(LeftToolToolTip))]
    [NotifyPropertyChangedFor(nameof(RightToolToolTip))]
    private ToolId _lastUsedTool;

    private PanelSizePreset _activeToolPanelSize;
    private double _standardPanelZoomPercentage;
    private double _largePanelZoomPercentage;
    private double _effectivePanelZoomPercentage;
    private Func<double, bool>? _canApplyZoomPercentage;
    private IReadOnlyList<ToolId> _orderedTools = ToolOrder.Default;
    private ToolId? _previouslyActiveTool;
    private string _nextToolGesture = "Alt+PageDown"; // the registry default until App applies the current keys
    private string _previousToolGesture = "Alt+PageUp";

    public FloatingToolbarViewModel(
        ToolId lastUsedTool = ToolId.Translation,
        PanelSizePreset activeToolPanelSize = PanelSizePreset.Standard,
        double panelZoomPercentage = PanelZoomCalculator.DefaultPercentage,
        double largePanelZoomPercentage = PanelZoomCalculator.DefaultPercentage,
        IEnumerable<ToolId>? toolOrder = null)
    {
        _orderedTools = ToolOrder.Normalize(toolOrder);
        _lastUsedTool = NormalizeTool(lastUsedTool);
        _activeToolPanelSize = PanelSizeCalculator.NormalizePreset(activeToolPanelSize);
        _standardPanelZoomPercentage = PanelZoomCalculator.NormalizePercentage(
            PanelSizePreset.Standard,
            panelZoomPercentage);
        _largePanelZoomPercentage = PanelZoomCalculator.NormalizePercentage(
            PanelSizePreset.Large,
            largePanelZoomPercentage);
        _effectivePanelZoomPercentage = PanelZoomPercentage;
    }

    public PanelSizePreset ActiveToolPanelSize
    {
        get => _activeToolPanelSize;
        private set
        {
            var normalized = PanelSizeCalculator.NormalizePreset(value);
            if (SetProperty(ref _activeToolPanelSize, normalized))
            {
                OnPropertyChanged(nameof(PanelZoomPercentage));
            }
        }
    }

    public double PanelZoomPercentage =>
        ActiveToolPanelSize == PanelSizePreset.Large
            ? _largePanelZoomPercentage
            : _standardPanelZoomPercentage;

    public double StandardPanelZoomPercentage => _standardPanelZoomPercentage;

    public double LargePanelZoomPercentage => _largePanelZoomPercentage;

    public ToolId ActiveTool => LastUsedTool;

    public string LastUsedToolName => GetToolName(LastUsedTool);

    public string ActiveToolName => GetToolName(ActiveTool);

    public string ActivePanelTitle => PanelState == PanelState.ApplicationSettings
        ? SettingsPanelTitle
        : ActiveToolName;

    private string _settingsPanelTitle = "FloatingTools Settings";

    /// <summary>The panel's title while Settings shows, in the app's language (the app keeps it current).</summary>
    public string SettingsPanelTitle
    {
        get => _settingsPanelTitle;
        set
        {
            if (SetProperty(ref _settingsPanelTitle, value ?? "FloatingTools Settings"))
                OnPropertyChanged(nameof(ActivePanelTitle));
        }
    }

    public void UpdateZoomContext(
        double effectivePercentage,
        Func<double, bool> canApplyZoomPercentage)
    {
        ArgumentNullException.ThrowIfNull(canApplyZoomPercentage);
        _effectivePanelZoomPercentage = double.IsFinite(effectivePercentage)
            ? effectivePercentage
            : PanelZoomPercentage;
        _canApplyZoomPercentage = canApplyZoomPercentage;
    }

    [RelayCommand]
    private void ToggleActiveToolPanel()
    {
        PanelState = PanelState == PanelState.ActiveTool
            ? PanelState.Closed
            : PanelState.ActiveTool;
    }

    [RelayCommand]
    private void ToggleToolMenu()
    {
        PanelState = PanelState == PanelState.ToolMenu
            ? PanelState.Closed
            : PanelState.ToolMenu;
    }

    [RelayCommand]
    private void ClosePanel() => PanelState = PanelState.Closed;

    partial void OnPanelStateChanged(PanelState value) => _automaticVisit?.OwnerChangedPanel();

    [RelayCommand]
    private void OpenApplicationSettings() =>
        PanelState = PanelState.ApplicationSettings;

    [RelayCommand]
    private void SelectTool(ToolId tool)
    {
        _automaticVisit?.OwnerSelected(tool);
        LastUsedTool = NormalizeTool(tool);
        PanelState = PanelState.ActiveTool;
    }

    // ------------------------------------------------------------------ tool order and navigation

    /// <summary>
    /// The tools in the user's order: the toolbar strip, the header's Previous/Next buttons,
    /// Alt+PageUp/PageDown and Ctrl+1…9 all follow it.
    /// </summary>
    public IReadOnlyList<ToolId> OrderedTools => _orderedTools;

    /// <summary>The tool that was active before the current one (Alt+Q returns to it), or null.</summary>
    public ToolId? PreviouslyActiveTool => _previouslyActiveTool;

    public string NextToolName => GetToolName(ToolOrder.Step(OrderedTools, ActiveTool, 1));

    public string PreviousToolName => GetToolName(ToolOrder.Step(OrderedTools, ActiveTool, -1));

    /// <summary>
    /// The strip lists the tools from right to left (top dock opening leftward). The header's
    /// left and right arrows then step forward and backward the other way round, so each arrow
    /// goes to the neighbour on its own side (Alt+PageUp/PageDown are not directional and stay).
    /// </summary>
    public bool IsToolStripRightToLeft
    {
        get => _isToolStripRightToLeft;
        set
        {
            if (!SetProperty(ref _isToolStripRightToLeft, value)) return;
            OnPropertyChanged(nameof(LeftToolCommand));
            OnPropertyChanged(nameof(RightToolCommand));
            OnPropertyChanged(nameof(LeftToolToolTip));
            OnPropertyChanged(nameof(RightToolToolTip));
        }
    }

    private bool _isToolStripRightToLeft;

    public IRelayCommand LeftToolCommand => _isToolStripRightToLeft ? NextToolCommand : PreviousToolCommand;

    public IRelayCommand RightToolCommand => _isToolStripRightToLeft ? PreviousToolCommand : NextToolCommand;

    public string LeftToolToolTip => _isToolStripRightToLeft ? NextToolToolTip : PreviousToolToolTip;

    public string RightToolToolTip => _isToolStripRightToLeft ? PreviousToolToolTip : NextToolToolTip;

    public string NextToolToolTip => WithGesture($"Next tool: {NextToolName}", NextToolGesture);

    public string PreviousToolToolTip => WithGesture($"Previous tool: {PreviousToolName}", PreviousToolGesture);

    /// <summary>The current gesture of the Next tool shortcut, shown in the button's tooltip ("" when none).</summary>
    public string NextToolGesture
    {
        get => _nextToolGesture;
        set
        {
            if (SetProperty(ref _nextToolGesture, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(NextToolToolTip));
                OnPropertyChanged(nameof(LeftToolToolTip));
                OnPropertyChanged(nameof(RightToolToolTip));
            }
        }
    }

    public string PreviousToolGesture
    {
        get => _previousToolGesture;
        set
        {
            if (SetProperty(ref _previousToolGesture, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(PreviousToolToolTip));
                OnPropertyChanged(nameof(LeftToolToolTip));
                OnPropertyChanged(nameof(RightToolToolTip));
            }
        }
    }

    /// <summary>
    /// Replaces the tool order (normalized: every tool once). Changes no tool's state and
    /// activates nothing. Returns false when the order is unchanged.
    /// </summary>
    public bool SetToolOrder(IEnumerable<ToolId> order)
    {
        var normalized = ToolOrder.Normalize(order);
        if (normalized.SequenceEqual(_orderedTools)) return false;
        _orderedTools = normalized;
        OnPropertyChanged(nameof(OrderedTools));
        OnPropertyChanged(nameof(NextToolName));
        OnPropertyChanged(nameof(PreviousToolName));
        OnPropertyChanged(nameof(NextToolToolTip));
        OnPropertyChanged(nameof(PreviousToolToolTip));
        OnPropertyChanged(nameof(LeftToolToolTip));
        OnPropertyChanged(nameof(RightToolToolTip));
        return true;
    }

    /// <summary>Opens the tool after the current one in the order, wrapping around.</summary>
    [RelayCommand]
    private void NextTool() => SelectTool(ToolOrder.Step(OrderedTools, ActiveTool, 1));

    /// <summary>Opens the tool before the current one in the order, wrapping around.</summary>
    [RelayCommand]
    private void PreviousTool() => SelectTool(ToolOrder.Step(OrderedTools, ActiveTool, -1));

    /// <summary>
    /// Returns to the tool used before the current one. From Settings, returns to the current
    /// tool. With no earlier tool this session, opens the current tool.
    /// </summary>
    [RelayCommand]
    private void ReturnToPreviousTool()
    {
        if (PanelState != PanelState.ActiveTool || _previouslyActiveTool is not { } previous || previous == ActiveTool)
        {
            SelectTool(ActiveTool);
            return;
        }

        SelectTool(previous);
    }

    /// <summary>Opens the tool at a 1-based position in the order (Ctrl+1…9); a position past the end does nothing.</summary>
    [RelayCommand]
    private void SelectToolAt(object? position)
    {
        var value = position switch
        {
            int number => number,
            string text when int.TryParse(text, out var parsed) => parsed,
            _ => 0
        };
        if (value < 1 || value > OrderedTools.Count) return;
        SelectTool(OrderedTools[value - 1]);
    }

    // ------------------------------------------------------------------ automatic visits

    private AutomaticToolVisit? _automaticVisit;

    /// <summary>
    /// Remembers the tool and its history before the app (not the user) shows another tool for
    /// a moment, as a Controller approval does. Call <see cref="AutomaticToolVisit.Arrived"/>
    /// once it shows, and dispose the visit when it is over.
    /// </summary>
    internal AutomaticToolVisit BeginAutomaticVisit(ToolId shown) =>
        _automaticVisit = new AutomaticToolVisit(this, shown, LastUsedTool, _previouslyActiveTool);

    /// <summary>One tool shown by the app itself, and what the user did meanwhile.</summary>
    internal sealed class AutomaticToolVisit(
        FloatingToolbarViewModel owner, ToolId shown, ToolId before, ToolId? previousBefore) : IDisposable
    {
        private bool _arrived;

        public ToolId Before { get; } = before;

        /// <summary>The user opened or left a tool themselves.</summary>
        public bool OwnerChoseTool { get; private set; }

        /// <summary>The user did something to the panel: the view is theirs now.</summary>
        public bool OwnerMoved { get; private set; }

        public void Arrived() => _arrived = true;

        /// <summary>Puts the tool history back as it was before the visit.</summary>
        public void RestoreHistory()
        {
            Dispose();
            owner.LastUsedTool = Before;
            owner._previouslyActiveTool = previousBefore;
            owner.OnPropertyChanged(nameof(PreviouslyActiveTool));
        }

        internal void OwnerSelected(ToolId tool)
        {
            if (!_arrived) return;
            OwnerMoved = true;
            // Choosing the shown tool makes it a tool the user really visited.
            if (tool == shown) OwnerChoseTool = true;
        }

        internal void OwnerChangedPanel()
        {
            if (_arrived) OwnerMoved = true;
        }

        /// <summary>The tool "return" leads to after a move from <paramref name="left"/> to <paramref name="next"/>.</summary>
        internal ToolId? PreviousAfter(ToolId left, ToolId next)
        {
            if (!_arrived) return left;
            var leavingUnchosenVisit = !OwnerChoseTool && left == shown;
            OwnerMoved = OwnerChoseTool = true;
            // Leaving a tool they never chose: "return" still means the one they had chosen.
            return !leavingUnchosenVisit ? left : next == Before ? previousBefore : Before;
        }

        public void Dispose()
        {
            if (ReferenceEquals(owner._automaticVisit, this)) owner._automaticVisit = null;
        }
    }

    partial void OnLastUsedToolChanged(ToolId oldValue, ToolId newValue)
    {
        if (oldValue == newValue) return;
        _previouslyActiveTool = _automaticVisit is { } visit ? visit.PreviousAfter(oldValue, newValue) : oldValue;
        OnPropertyChanged(nameof(PreviouslyActiveTool));
    }

    private static string WithGesture(string text, string gesture) =>
        string.IsNullOrEmpty(gesture) ? text : $"{text} ({gesture})";

    [RelayCommand]
    private void SelectPanelSize(PanelSizePreset preset) =>
        ActiveToolPanelSize = PanelSizeCalculator.NormalizePreset(preset);

    [RelayCommand]
    private void ZoomIn()
    {
        if (PanelZoomPercentage > _effectivePanelZoomPercentage + PanelZoomCalculator.PercentageStepTolerance)
        {
            return;
        }

        SetPanelZoomPercentage(
            PanelZoomCalculator.Increase(
                ActiveToolPanelSize,
                PanelZoomPercentage));
    }

    [RelayCommand]
    private void ZoomOut() =>
        SetPanelZoomPercentage(
            PanelZoomCalculator.DecreaseFromEffective(
                ActiveToolPanelSize,
                _effectivePanelZoomPercentage));

    [RelayCommand]
    private void ResetZoom() =>
        SetPanelZoomPercentage(PanelZoomCalculator.DefaultPercentage);

    /// <summary>Sets one zoom step directly (an Undo puts a zoom back); refused like the zoom buttons when it does not fit.</summary>
    public void TrySetPanelZoomPercentage(double percentage) => SetPanelZoomPercentage(percentage);

    private void SetPanelZoomPercentage(double percentage)
    {
        var normalized = PanelZoomCalculator.NormalizePercentage(
            ActiveToolPanelSize,
            percentage);
        if (normalized == PanelZoomPercentage
            || (_canApplyZoomPercentage is not null
                && !_canApplyZoomPercentage(normalized)))
        {
            return;
        }

        if (ActiveToolPanelSize == PanelSizePreset.Large)
        {
            SetProperty(
                ref _largePanelZoomPercentage,
                normalized,
                nameof(LargePanelZoomPercentage));
        }
        else
        {
            SetProperty(
                ref _standardPanelZoomPercentage,
                normalized,
                nameof(StandardPanelZoomPercentage));
        }

        _effectivePanelZoomPercentage = normalized;
        OnPropertyChanged(nameof(PanelZoomPercentage));
    }

    private static ToolId NormalizeTool(ToolId tool) =>
        Enum.IsDefined(tool) ? tool : ToolId.Translation;

    private static string GetToolName(ToolId tool) => ToolOrder.DisplayName(NormalizeTool(tool));
}
