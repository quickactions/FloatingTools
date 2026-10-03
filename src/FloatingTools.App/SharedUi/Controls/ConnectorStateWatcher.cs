using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Data;

namespace FloatingTools.App.SharedUi.Controls;

/// <summary>
/// Reports changes of the read-only interaction properties (hover, pressed) and the
/// selected state of a button synchronously, through one-way bindings.
/// </summary>
internal sealed class ConnectorStateWatcher : DependencyObject
{
    private static readonly DependencyProperty HoverProperty = Register("Hover");
    private static readonly DependencyProperty PressedProperty = Register("Pressed");
    private static readonly DependencyProperty SelectedProperty = Register("Selected");

    private readonly Action _changed;

    internal ConnectorStateWatcher(ButtonBase button, Action changed)
    {
        ArgumentNullException.ThrowIfNull(button);
        _changed = changed ?? throw new ArgumentNullException(nameof(changed));
        Bind(HoverProperty, button, new PropertyPath(UIElement.IsMouseOverProperty));
        Bind(PressedProperty, button, new PropertyPath(ButtonBase.IsPressedProperty));
        Bind(SelectedProperty, button, new PropertyPath(InteractionState.IsSelectedProperty));
    }

    private void Bind(DependencyProperty property, object source, PropertyPath path) =>
        BindingOperations.SetBinding(this, property,
            new Binding { Source = source, Path = path, Mode = BindingMode.OneWay });

    private static DependencyProperty Register(string name) =>
        DependencyProperty.Register(name, typeof(bool), typeof(ConnectorStateWatcher),
            new PropertyMetadata(false, (d, _) => ((ConnectorStateWatcher)d)._changed()));
}
