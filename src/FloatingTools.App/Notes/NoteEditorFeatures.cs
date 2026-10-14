using System.Windows;

namespace FloatingTools.App.Notes;

public enum NoteTextEditorKind
{
    /// <summary>NoteRichTextEditor: the Notes text editor (inline formulas, Formula Inspector).</summary>
    Rich,

    /// <summary>The F1 TextBox editor (NoteDirectionalTextBox), kept only as an emergency fallback.</summary>
    Legacy
}

/// <summary>
/// Chooses the Notes text block editor. Since N4 the rich text editor is the product editor:
/// with FLOATINGTOOLS_NOTES_EDITOR unset, "rich", or any unrecognised value, Notes uses it.
/// The legacy TextBox editor survives for one release cycle ONLY as a hidden emergency/debug
/// fallback, opted into explicitly with FLOATINGTOOLS_NOTES_EDITOR=legacy before starting
/// FloatingTools. It is not a Notes setting, is not shown anywhere in the UI, and does not get
/// new features; remove it (this switch, the TextNoteBlock DataTemplate in NotesToolView.xaml and
/// NoteBlockTemplateSelector) once the rich editor has shipped a release without needing it.
/// The value is an inherited attached property so one Notes view (a test) can choose its editor
/// without affecting any other.
/// </summary>
public static class NoteEditorFeatures
{
    public const string EnvironmentVariable = "FLOATINGTOOLS_NOTES_EDITOR";
    public const string LegacyValue = "legacy";

    /// <summary>Only an explicit, case-insensitive "legacy" selects the fallback; everything else is rich.</summary>
    public static NoteTextEditorKind ResolveEditor(string? value) =>
        string.Equals(value?.Trim(), LegacyValue, StringComparison.OrdinalIgnoreCase)
            ? NoteTextEditorKind.Legacy
            : NoteTextEditorKind.Rich;

    public static NoteTextEditorKind ReadEnvironment() =>
        ResolveEditor(Environment.GetEnvironmentVariable(EnvironmentVariable));

    /// <summary>The process-wide editor, read once at startup.</summary>
    public static NoteTextEditorKind DefaultEditor { get; } = ReadEnvironment();

    public static bool DefaultUsesRichTextEditor => DefaultEditor == NoteTextEditorKind.Rich;

    public static readonly DependencyProperty UseRichTextEditorProperty =
        DependencyProperty.RegisterAttached("UseRichTextEditor", typeof(bool), typeof(NoteEditorFeatures),
            new FrameworkPropertyMetadata(DefaultUsesRichTextEditor, FrameworkPropertyMetadataOptions.Inherits));

    public static bool GetUseRichTextEditor(DependencyObject element) => (bool)element.GetValue(UseRichTextEditorProperty);

    public static void SetUseRichTextEditor(DependencyObject element, bool value) => element.SetValue(UseRichTextEditorProperty, value);
}
