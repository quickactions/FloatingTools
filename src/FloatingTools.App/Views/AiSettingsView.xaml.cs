using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FloatingTools.App.ViewModels;

namespace FloatingTools.App.Views;

/// <summary>
/// Settings → AI providers. A key is read from its PasswordBox only when Save is pressed, handed to the
/// vault and the box cleared: it is never bound, kept in a view model or shown again.
/// </summary>
public partial class AiSettingsView : UserControl
{
    public AiSettingsView()
    {
        InitializeComponent();
        // Built without AI (tests): nothing to show.
        DataContextChanged += (_, _) => AiPageShell.Visibility = DataContext is null ? Visibility.Collapsed : Visibility.Visible;
        AiPageShell.Visibility = DataContext is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private AiSettingsViewModel? ViewModel => DataContext as AiSettingsViewModel;

    private void SaveKey_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: PasswordBox box, DataContext: AiProviderCredentialViewModel provider })
        {
            SaveKey(box, provider);
        }
    }

    private void CancelKey_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: PasswordBox box, DataContext: AiProviderCredentialViewModel provider })
        {
            box.Clear();
            provider.CancelEditCommand.Execute(null);
        }
    }

    private void KeyBox_OnKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not PasswordBox { DataContext: AiProviderCredentialViewModel provider } box) return;
        if (e.Key == Key.Enter)
        {
            SaveKey(box, provider);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            box.Clear();
            provider.CancelEditCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void KeyBox_OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not PasswordBox box) return;
        if (e.NewValue is true)
        {
            // Opening the editor puts the caret in the box.
            box.Dispatcher.BeginInvoke(() => box.Focus(), System.Windows.Threading.DispatcherPriority.Input);
        }
        else
        {
            box.Clear();
        }
    }

    private void ModelIdBox_OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || sender is not TextBox box) return;
        box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        e.Handled = true;
    }

    private void AiSettingsView_OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is false)
        {
            ViewModel?.CancelEdits();
        }
    }

    private static void SaveKey(PasswordBox box, AiProviderCredentialViewModel provider)
    {
        var saved = provider.SaveKey(box.Password);
        if (saved)
        {
            box.Clear();
        }
    }
}
