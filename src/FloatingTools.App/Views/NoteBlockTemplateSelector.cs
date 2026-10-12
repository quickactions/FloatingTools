using System.Windows;
using System.Windows.Controls;
using FloatingTools.App.Models;
using FloatingTools.App.Notes;

namespace FloatingTools.App.Views;

/// <summary>
/// Picks the rich text block template when NoteEditorFeatures.UseRichTextEditor is on
/// for this view; every other block (and text blocks otherwise) uses its implicit DataTemplate.
/// </summary>
public sealed class NoteBlockTemplateSelector : DataTemplateSelector
{
    public DataTemplate? RichTextTemplate { get; set; }

    public override DataTemplate? SelectTemplate(object item, DependencyObject container) =>
        item is TextNoteBlock && NoteEditorFeatures.GetUseRichTextEditor(container) ? RichTextTemplate : null;
}
