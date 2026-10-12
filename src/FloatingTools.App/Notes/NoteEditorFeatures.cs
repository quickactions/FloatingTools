using System.Windows;

namespace FloatingTools.App.Notes;

/// <summary>
/// F2-B rollout switch for the Notes text block editor. The TextBox editor stays the
/// default until the rich text editor passes manual acceptance: set the environment
/// variable FLOATINGTOOLS_NOTES_EDITOR=rich before starting FloatingTools to use it.
/// The value is an inherited attached property so one Notes view (a test) can choose
/// its editor without affecting any other.
/// </summary>
public static class NoteEditorFeatures
{
    public const string EnvironmentVariable = "FLOATINGTOOLS_NOTES_EDITOR";

    public static bool DefaultUsesRichTextEditor { get; } =
        string.Equals(Environment.GetEnvironmentVariable(EnvironmentVariable), "rich", StringComparison.OrdinalIgnoreCase);

    public static readonly DependencyProperty UseRichTextEditorProperty =
        DependencyProperty.RegisterAttached("UseRichTextEditor", typeof(bool), typeof(NoteEditorFeatures),
            new FrameworkPropertyMetadata(DefaultUsesRichTextEditor, FrameworkPropertyMetadataOptions.Inherits));

    public static bool GetUseRichTextEditor(DependencyObject element) => (bool)element.GetValue(UseRichTextEditorProperty);

    public static void SetUseRichTextEditor(DependencyObject element, bool value) => element.SetValue(UseRichTextEditorProperty, value);
}
