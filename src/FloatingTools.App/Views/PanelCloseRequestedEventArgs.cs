namespace FloatingTools.App.Views;

/// <summary>Why the panel asks to be closed.</summary>
public sealed class PanelCloseRequestedEventArgs(bool FromEscape) : EventArgs
{
    public bool FromEscape { get; } = FromEscape;
}
