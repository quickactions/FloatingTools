using System.Windows;
using System.Windows.Controls;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Models;

namespace FloatingTools.App.Views.Settings;

/// <summary>Settings → General: theme, the panel's size and zoom, and the languages.</summary>
public partial class GeneralSettingsPage : UserControl
{
    public GeneralSettingsPage()
    {
        InitializeComponent();
    }

    /// <summary>The panel's own state (absent outside the panel, as in tests that host Settings alone).</summary>
    internal FloatingToolbarViewModel? Panel
    {
        get => PanelGroup.DataContext as FloatingToolbarViewModel;
        set
        {
            PanelGroup.DataContext = value;
            PanelGroup.Visibility = value is null ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    private void GeneralSettingsPage_OnLoaded(object sender, RoutedEventArgs e)
    {
        if (Panel is null && Window.GetWindow(this)?.DataContext is FloatingToolbarViewModel toolbar) Panel = toolbar;
    }

    /// <summary>The owner's choice goes through the panel's own command (the same as its size menu).</summary>
    private void PanelSizeComboBox_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Panel is not { } panel || PanelSizeComboBox.SelectedValue is not PanelSizePreset preset) return;
        if (preset != panel.ActiveToolPanelSize && panel.SelectPanelSizeCommand.CanExecute(preset))
            panel.SelectPanelSizeCommand.Execute(preset);
    }
}
