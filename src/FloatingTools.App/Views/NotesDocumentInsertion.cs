using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace FloatingTools.App.Views;

/// <summary>
/// N9: whether documents may be inserted (false while the notes are read-only). The Notes view
/// sets <see cref="IsAllowedProperty"/> from <c>CanEdit</c> and it is inherited down the view.
/// A menu with <see cref="FollowsPlacementTargetProperty"/> takes it from its placement target
/// (menus are not in the view's tree), its items inherit it, and an item with
/// <see cref="EnablesItemProperty"/> is enabled only while it is true. The view model still
/// refuses while read-only.
/// </summary>
public static class NotesDocumentInsertion
{
    public static readonly DependencyProperty IsAllowedProperty =
        DependencyProperty.RegisterAttached("IsAllowed", typeof(bool), typeof(NotesDocumentInsertion),
            new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.Inherits));

    public static bool GetIsAllowed(DependencyObject element) => (bool)element.GetValue(IsAllowedProperty);

    public static void SetIsAllowed(DependencyObject element, bool value) => element.SetValue(IsAllowedProperty, value);

    public static readonly DependencyProperty FollowsPlacementTargetProperty =
        DependencyProperty.RegisterAttached("FollowsPlacementTarget", typeof(bool), typeof(NotesDocumentInsertion),
            new PropertyMetadata(false, OnFollowsPlacementTargetChanged));

    public static bool GetFollowsPlacementTarget(DependencyObject element) => (bool)element.GetValue(FollowsPlacementTargetProperty);

    public static void SetFollowsPlacementTarget(DependencyObject element, bool value) => element.SetValue(FollowsPlacementTargetProperty, value);

    public static readonly DependencyProperty EnablesItemProperty =
        DependencyProperty.RegisterAttached("EnablesItem", typeof(bool), typeof(NotesDocumentInsertion),
            new PropertyMetadata(false, OnEnablesItemChanged));

    public static bool GetEnablesItem(DependencyObject element) => (bool)element.GetValue(EnablesItemProperty);

    public static void SetEnablesItem(DependencyObject element, bool value) => element.SetValue(EnablesItemProperty, value);

    private static void OnFollowsPlacementTargetChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is not ContextMenu menu) return;
        if (e.NewValue is true)
        {
            // Until it has been placed (opened), a menu allows nothing.
            BindingOperations.SetBinding(menu, IsAllowedProperty, new Binding
            {
                Source = menu,
                Path = new PropertyPath("PlacementTarget.(0)", IsAllowedProperty),
                FallbackValue = false
            });
        }
        else
        {
            BindingOperations.ClearBinding(menu, IsAllowedProperty);
        }
    }

    private static void OnEnablesItemChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is not UIElement item) return;
        if (e.NewValue is true)
            BindingOperations.SetBinding(item, UIElement.IsEnabledProperty, new Binding
            {
                Source = item,
                Path = new PropertyPath(IsAllowedProperty)
            });
        else
            BindingOperations.ClearBinding(item, UIElement.IsEnabledProperty);
    }
}
