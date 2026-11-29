using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;

namespace FloatingTools.App.SharedUi.Text;

public enum GroupedTextEnterMode
{
    Auto,
    Newline,
    Submit
}

/// <summary>Opt-in grouped Undo/Redo for app-authored editable TextBoxes.</summary>
public static class GroupedTextHistory
{
    public static readonly DependencyProperty IsEnabledProperty =
        DependencyProperty.RegisterAttached("IsEnabled", typeof(bool), typeof(GroupedTextHistory),
            new PropertyMetadata(false, OnIsEnabledChanged));

    public static readonly DependencyProperty EnterModeProperty =
        DependencyProperty.RegisterAttached("EnterMode", typeof(GroupedTextEnterMode),
            typeof(GroupedTextHistory), new PropertyMetadata(GroupedTextEnterMode.Auto));

    private static readonly DependencyProperty ControllerProperty =
        DependencyProperty.RegisterAttached("Controller", typeof(GroupedTextUndoController),
            typeof(GroupedTextHistory));

    // The editor's IsReadOnly, mirrored by a binding the editor itself holds. (A
    // DependencyPropertyDescriptor.AddValueChanged subscription is held by a static table until it
    // is removed, so every TextBox of a discarded template stayed alive with its whole visual tree
    // and data: an image block's title box or a formula block's source box on every note switch.)
    private static readonly DependencyProperty ObservedReadOnlyProperty =
        DependencyProperty.RegisterAttached("ObservedReadOnly", typeof(bool), typeof(GroupedTextHistory),
            new PropertyMetadata(false, (target, _) => { if (target is TextBox editor) Reconcile(editor); }));

    public static bool GetIsEnabled(DependencyObject target) =>
        (bool)target.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(DependencyObject target, bool value) =>
        target.SetValue(IsEnabledProperty, value);

    public static GroupedTextEnterMode GetEnterMode(DependencyObject target) =>
        (GroupedTextEnterMode)target.GetValue(EnterModeProperty);

    public static void SetEnterMode(DependencyObject target, GroupedTextEnterMode value) =>
        target.SetValue(EnterModeProperty, value);

    public static void CloseGroup(TextBox editor) => GetController(editor)?.CloseGroup();

    public static void Reset(TextBox editor) => GetController(editor)?.Reset();

    /// <summary>
    /// Marks the next binding-driven Text change as an intentional external edit.
    /// By default it resets history; recordAsGroup makes that single change undoable.
    /// Call immediately before changing the bound source property.
    /// </summary>
    public static void ExternalChange(TextBox editor, bool recordAsGroup = false) =>
        GetController(editor)?.PrepareExternalChange(recordAsGroup);

    internal static GroupedTextUndoController? GetController(TextBox editor) =>
        editor.GetValue(ControllerProperty) as GroupedTextUndoController;

    internal static GroupedTextEnterMode ResolveEnterMode(TextBoxBase editor) =>
        GetEnterMode(editor) is { } mode && mode != GroupedTextEnterMode.Auto
            ? mode
            : editor.AcceptsReturn ? GroupedTextEnterMode.Newline : GroupedTextEnterMode.Submit;

    private static void OnIsEnabledChanged(DependencyObject target,
        DependencyPropertyChangedEventArgs change)
    {
        if (target is not TextBox editor)
            throw new InvalidOperationException("Grouped text history requires a TextBox.");

        if ((bool)change.NewValue)
            BindingOperations.SetBinding(editor, ObservedReadOnlyProperty,
                new Binding { Path = new PropertyPath(TextBoxBase.IsReadOnlyProperty), Source = editor, Mode = BindingMode.OneWay });
        else
            BindingOperations.ClearBinding(editor, ObservedReadOnlyProperty);

        Reconcile(editor);
    }

    private static void Reconcile(TextBox editor)
    {
        var controller = GetController(editor);
        if (GetIsEnabled(editor) && !editor.IsReadOnly)
        {
            if (controller is null)
                editor.SetValue(ControllerProperty, new GroupedTextUndoController(editor));
        }
        else if (controller is not null)
        {
            controller.Dispose();
            editor.ClearValue(ControllerProperty);
        }
    }
}
