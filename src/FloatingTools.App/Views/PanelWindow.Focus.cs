using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FloatingTools.App.Models;
using FloatingTools.App.ViewModels;

namespace FloatingTools.App.Views;

/// <summary>
/// Where the keyboard goes when the panel is opened to type into it. An input of the shown
/// tool that already has the keyboard keeps it (a rename or an event being written is not
/// left); otherwise the page's main input gets it; a page without one keeps its place and
/// the panel itself takes the keyboard, so Escape and the shortcuts work. Nothing is opened,
/// expanded or switched to find an input.
/// </summary>
public partial class PanelWindow
{
    /// <summary>Runs once the page shown now is built and laid out.</summary>
    internal void FocusPrimaryInput() => Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
    {
        if (IsVisible && !IsShortcutGuideOpen) FocusPrimaryInputNow();
    });

    private void FocusPrimaryInputNow()
    {
        if (DataContext is FloatingToolbarViewModel { PanelState: PanelState.ActiveTool } toolbar
            && ActiveToolView(toolbar.ActiveTool) is { } view)
        {
            if ((Keyboard.FocusedElement ?? FocusManager.GetFocusedElement(this)) is TextBoxBase current
                && IsUsableInput(current) && view.IsAncestorOf(current) && !IsCovered(current, view))
            {
                current.Focus();
                return;
            }

            var focused = view switch
            {
                NotesToolView notes => notes.FocusPrimaryInput(),
                ControllerToolView controller => TryFocus(controller.Composer),
                TranslationToolView => TranslationInput() is { } name && TryFocus(FindInput(view, name)),
                QuickChatToolView => !IsQuickChatComposerCovered && TryFocus(FindInput(view, "ComposerTextBox")),
                CalendarToolView => TryFocus(FindInput(view, "EventEditorTextBox") ?? FindInput(view, "FullEventsSearchTextBox")),
                _ => false
            };
            if (focused) return;
        }

        FocusPanelSurface();
    }

    // Some pages and dialogs are laid over another page, whose inputs still count as visible:
    // the tool's state, not the visual tree, says which of them can really be typed in.
    private string? TranslationInput() => _translationToolViewModel.CurrentPage switch
    {
        TranslationAssistantPage.Feed => "ComposerTextBox",
        TranslationAssistantPage.SavedWords => "SavedWordsSearchTextBox",
        _ => null
    };

    private bool IsQuickChatComposerCovered => _quickChatViewModel.IsConversationListOpen
        || _quickChatViewModel.IsDeleteConversationConfirmationOpen
        || _quickChatViewModel.IsNewChatConfirmationOpen;

    private bool IsCovered(TextBoxBase input, FrameworkElement view) => view switch
    {
        TranslationToolView => input.Name is "ComposerTextBox" or "SavedWordsSearchTextBox"
            && input.Name != TranslationInput(),
        QuickChatToolView => input.Name == "ComposerTextBox" && IsQuickChatComposerCovered,
        NotesToolView notes => notes.IsCovered(input),
        _ => false
    };

    private FrameworkElement? ActiveToolView(ToolId tool) => tool switch
    {
        ToolId.Controller => ExistingControllerView,
        ToolId.Translation => ExistingTranslationView,
        ToolId.Notes => ExistingNotesView,
        ToolId.QuickChat => ExistingQuickChatView,
        ToolId.Calendar => ExistingCalendarView,
        _ => null
    };

    internal static bool IsUsableInput(TextBoxBase input) =>
        input is { IsVisible: true, IsEnabled: true, Focusable: true, IsReadOnly: false };

    private static bool TryFocus(TextBoxBase? input) => input is not null && IsUsableInput(input) && input.Focus();

    /// <summary>The first usable input with this name under <paramref name="root"/>, or null.</summary>
    internal static TextBoxBase? FindInput(DependencyObject root, string name)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is TextBoxBase input && input.Name == name && IsUsableInput(input)) return input;
            if (FindInput(child, name) is { } found) return found;
        }

        return null;
    }

    private void FocusPanelSurface()
    {
        VisiblePanelHost.Focusable = true;
        VisiblePanelHost.FocusVisualStyle = null;
        KeyboardNavigation.SetIsTabStop(VisiblePanelHost, false);
        Keyboard.Focus(VisiblePanelHost);
    }
}
