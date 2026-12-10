using CommunityToolkit.Mvvm.ComponentModel;

namespace FloatingTools.App.ViewModels;

public sealed partial class SettingsViewModel
{
    /// <summary>Settings → Tool order (absent in tests that build Settings alone).</summary>
    [ObservableProperty]
    private ToolOrderSettingsViewModel? _toolOrder;

    /// <summary>Settings → Keyboard shortcuts (absent in tests that build Settings alone).</summary>
    [ObservableProperty]
    private ShortcutSettingsViewModel? _shortcuts;

    /// <summary>Settings → AI spending &amp; privacy (absent in tests that build Settings alone).</summary>
    [ObservableProperty]
    private AiSpendingSettingsViewModel? _aiSpending;

    /// <summary>Settings → AI Menu control (absent in tests that build Settings alone).</summary>
    [ObservableProperty]
    private ControllerSettingsViewModel? _controller;
}
