using System.Windows;

namespace FloatingTools.App.Views;

/// <summary>
/// A narrow panel (the standard side dock) cannot hold every entry action with its label: the
/// Copy and Save labels give way to their icons (each keeps its tooltip and accessible name),
/// so More actions and Delete stay on the row.
/// </summary>
public partial class TranslationToolView
{
    /// <summary>Below this view width the entry actions show icons for Copy and Save.</summary>
    internal const double CompactEntryActionsWidth = 400;

    public static readonly DependencyProperty UsesCompactEntryActionsProperty =
        DependencyProperty.Register(
            nameof(UsesCompactEntryActions),
            typeof(bool),
            typeof(TranslationToolView),
            new PropertyMetadata(false));

    public bool UsesCompactEntryActions
    {
        get => (bool)GetValue(UsesCompactEntryActionsProperty);
        private set => SetValue(UsesCompactEntryActionsProperty, value);
    }

    private void InitializeCompactEntryActions() =>
        SizeChanged += (_, e) =>
        {
            if (e.WidthChanged) UsesCompactEntryActions = e.NewSize.Width < CompactEntryActionsWidth;
        };
}
