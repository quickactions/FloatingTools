using System.Windows;
using System.Windows.Controls;
using FloatingTools.App.Models;
using FloatingTools.App.Notes;

namespace FloatingTools.App.Views;

/// <summary>
/// Picks the rich text block template (the Notes text editor) while NoteEditorFeatures.UseRichTextEditor
/// is on, which it is unless the legacy fallback was selected; every other block (and text blocks
/// under the fallback) uses its implicit DataTemplate.
/// </summary>
public sealed class NoteBlockTemplateSelector : DataTemplateSelector
{
    public DataTemplate? RichTextTemplate { get; set; }

    public override DataTemplate? SelectTemplate(object item, DependencyObject container) =>
        item is TextNoteBlock && NoteEditorFeatures.GetUseRichTextEditor(container) ? RichTextTemplate : null;
}
