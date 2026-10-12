using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Models;
using FloatingTools.App.ViewModels;

namespace FloatingTools.Tests.Views;

/// <summary>
/// F2-B blocker: in the real PanelWindow, a click in rich text reports a Run, Paragraph or
/// FlowDocument (content elements, not visuals) as its source. The panel's outside-click
/// focus release must judge such a click by the editor that hosts it, not crash.
/// </summary>
public sealed partial class PanelVisibilityRuntimeTests
{
    public enum RichTextTarget { Run, Paragraph, Document }

    [Theory]
    [InlineData(RichTextTarget.Run)]
    [InlineData(RichTextTarget.Paragraph)]
    [InlineData(RichTextTarget.Document)]
    public void RichNotes_ClickInTheFocusedEditorsText_KeepsFocusInsteadOfCrashing(RichTextTarget target)
        => WpfTestApplication.Run(() =>
        {
            using var panel = RichNotesPanel();
            var editor = RichEditors(panel).First();
            panel.Window.Activate();
            editor.Focus();
            DrainDispatcher();
            Assert.True(editor.IsKeyboardFocusWithin);

            PressLeft(Target(editor, target));
            DrainDispatcher();

            Assert.True(editor.IsKeyboardFocusWithin);
        });

    [Fact]
    public void RichNotes_ClickInAnotherBlocksText_ReleasesTheFocusedEditorLikeAnyOutsideClick()
        => WpfTestApplication.Run(() =>
        {
            using var panel = RichNotesPanel();
            var (first, second) = (RichEditors(panel)[0], RichEditors(panel)[1]);
            panel.Window.Activate();
            first.Focus();
            DrainDispatcher();

            PressLeft(Target(second, RichTextTarget.Paragraph));
            DrainDispatcher();

            Assert.False(first.IsKeyboardFocusWithin);
        });

    private static PanelFixture RichNotesPanel()
    {
        var toolbar = new FloatingToolbarViewModel(ToolId.Notes);
        toolbar.SelectToolCommand.Execute(ToolId.Notes);
        var panel = PanelFixture.Create(toolbar, richNotesEditor: true);
        var blocks = panel.Notes.ActiveNote!.Blocks;
        blocks.Clear();
        blocks.Add(new TextNoteBlock { Text = @"נחשב $\binom{4}{2}$ ואז $x^{2}$ ונמשיך" });
        blocks.Add(new ImageNoteBlock { AssetFileName = "missing-image.png" });
        blocks.Add(new TextNoteBlock { Text = "second block $y$ text" });
        DrainDispatcher();
        panel.Window.UpdateLayout();
        Assert.Equal(2, RichEditors(panel).Count);
        return panel;
    }

    private static List<NoteRichTextEditor> RichEditors(PanelFixture panel) =>
        RichDescendants(panel.Window).OfType<NoteRichTextEditor>().ToList();

    private static ContentElement Target(NoteRichTextEditor editor, RichTextTarget target)
    {
        var paragraph = (Paragraph)editor.Document.Blocks.FirstBlock;
        return target switch
        {
            RichTextTarget.Run => paragraph.Inlines.OfType<Run>().First(),
            RichTextTarget.Paragraph => paragraph,
            _ => editor.Document,
        };
    }

    // What the input manager does for a real press on rich text: PreviewMouseDown from the
    // content element, re-raised by WPF as PreviewMouseLeftButtonDown through the window.
    private static void PressLeft(ContentElement target) =>
        target.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            { RoutedEvent = UIElement.PreviewMouseDownEvent });

    private static IEnumerable<DependencyObject> RichDescendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in RichDescendants(child)) yield return descendant;
        }
    }
}
