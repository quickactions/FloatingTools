using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FloatingTools.App.Services.Shortcuts;
using FloatingTools.App.ViewModels;

namespace FloatingTools.App.Views.Settings;

/// <summary>Settings → Keyboard shortcuts: the recorder of each changeable shortcut.</summary>
public partial class ShortcutsSettingsPage : UserControl
{
    public ShortcutsSettingsPage()
    {
        InitializeComponent();
        // Leaving the page while a recorder listens stops it (the panel's keys work again).
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is false && Shortcuts is { } shortcuts && shortcuts.Items.Any(item => item.IsRecording)) shortcuts.CancelRecording();
        };
    }

    private ShortcutSettingsViewModel? Shortcuts => ShortcutsSection.DataContext as ShortcutSettingsViewModel;

    // ------------------------------------------------------------------ shortcut recorder

    private void ShortcutRecorderButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (Shortcuts is not { } shortcuts || sender is not FrameworkElement { DataContext: ShortcutSettingItem item }) return;
        if (item.IsRecording) shortcuts.CancelRecording();
        else shortcuts.BeginRecording(item);
    }

    private void ShortcutRecorderButton_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Shortcuts is not { } shortcuts || sender is not FrameworkElement { DataContext: ShortcutSettingItem { IsRecording: true } item }) return;
        // Every key goes to the recorder while it listens (Alt+F4, Tab and the like included).
        e.Handled = true;
        var gesture = ShortcutGesture.FromKeyEvent(e, Keyboard.Modifiers);
        if (gesture.IsModifierKeyOnly) return;
        if (gesture.Modifiers == ModifierKeys.None && gesture.Key == Key.Escape)
        {
            shortcuts.CancelRecording();
            return;
        }

        if (gesture.Modifiers == ModifierKeys.None && gesture.Key == Key.Back)
        {
            shortcuts.Assign(item, null);
            return;
        }

        shortcuts.Assign(item, gesture);
    }

    private void ShortcutRecorderButton_OnLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ShortcutSettingItem { IsRecording: true } }) Shortcuts?.CancelRecording();
    }
}
