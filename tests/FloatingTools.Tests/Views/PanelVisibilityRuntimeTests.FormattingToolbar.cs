using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Models;
using FloatingTools.App.Views;

namespace FloatingTools.Tests.Views;

/// <summary>
/// N6 in the real PanelWindow: a press on the formatting toolbar keeps the text's keyboard
/// and selection (the panel releases a focused input on any other press), and the toolbar
/// follows its selection through panel resizing, Side ↔ Top docking and Standard ↔ Large.
/// </summary>
public sealed partial class PanelVisibilityRuntimeTests
{
    private static void PressToolbarButton(ButtonBase button)
    {
        // The press goes through the window first (the panel's outside-click focus release).
        button.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            { RoutedEvent = UIElement.PreviewMouseDownEvent });
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        DrainDispatcher();
    }

    /// <summary>Next to its selection (above or below it, never over it) and wholly inside the visible page.</summary>
    private static void AssertToolbarAnchored(NoteFormattingToolbar toolbar, NoteRichTextEditor editor)
    {
        Assert.True(toolbar.IsShown, "the toolbar is shown");
        var host = (ScrollViewer)toolbar.Host;
        var line = editor.TransformToAncestor(host).TransformBounds(editor.Selection.Start.GetCharacterRect(LogicalDirection.Forward));
        var strip = toolbar.StripBounds;
        Assert.True(strip.Bottom <= line.Top + 0.5 || strip.Top >= line.Bottom - 0.5, $"next to the selection: {strip} / {line}");
        Assert.True(Math.Abs(strip.Bottom - line.Top) <= 12 || Math.Abs(strip.Top - line.Bottom) <= 12, $"close to it: {strip} / {line}");
        Assert.InRange(strip.Left, 0, host.ViewportWidth - strip.Width);
        Assert.InRange(strip.Top, 0, host.ViewportHeight - strip.Height);
    }

    [Fact]
    public void RichNotes_APressOnTheFormattingToolbar_KeepsTheTextsKeyboardAndSelection()
        => WpfTestApplication.Run(() =>
        {
            using var panel = RichNotesPanel();
            var editor = RichEditors(panel)[1];
            panel.Window.Activate();
            editor.Focus();
            DrainDispatcher();
            editor.Select(0, 6); // "second"
            DrainDispatcher();
            var toolbar = editor.FormattingToolbar;
            Assert.True(toolbar.IsShown);

            PressToolbarButton(toolbar.BoldButton);
            PressToolbarButton(toolbar.ItalicButton);

            Assert.True(editor.IsKeyboardFocusWithin, "the panel did not take the keyboard away for a toolbar press");
            Assert.Equal((0, 6), (editor.SelectionStart, editor.SelectionLength));
            var block = (TextNoteBlock)editor.DataContext;
            Assert.Equal("bold[0,6) italic[0,6)", FloatingTools.Tests.Controls.NoteRichText.TextFormattingModelTestsBridge.Describe(editor.Formatting));
            Assert.NotNull(block.Formatting);
            AssertToolbarAnchored(toolbar, editor);

            // A press on anything else in the panel still releases the text, as before N6.
            PressLeft(((Paragraph)RichEditors(panel)[0].Document.Blocks.FirstBlock));
            DrainDispatcher();
            Assert.False(editor.IsKeyboardFocusWithin);
            Assert.False(toolbar.IsShown);
        });

    [Fact]
    public void RichNotes_TheFormattingToolbarFollowsItsSelection_ThroughResizeDockAndSizeChanges()
        => WpfTestApplication.Run(() =>
        {
            using var harness = CreateDockHarness(DockSide.Right, ToolId.Translation);
            harness.Panel.Reveal.AnimationsEnabled = () => false;
            FloatingTools.App.Notes.NoteEditorFeatures.SetUseRichTextEditor(harness.Panel, true);
            harness.ViewModel.SelectToolCommand.Execute(ToolId.Notes);
            DrainDispatcher();
            var blocks = harness.Fixture.Notes.ActiveNote!.Blocks;
            blocks.Clear();
            blocks.Add(new TextNoteBlock { Text = "First line of the note\nשלום עולם and the selected words here\nlast line" });
            DrainDispatcher();
            harness.Panel.UpdateLayout();
            var editor = RichDescendants(harness.Panel).OfType<NoteRichTextEditor>().Single();
            harness.Panel.Activate();
            editor.Focus();
            DrainDispatcher();
            var start = editor.Text.IndexOf("selected", StringComparison.Ordinal);
            editor.Select(start, 8);
            DrainDispatcher();
            var toolbar = editor.FormattingToolbar;
            AssertToolbarAnchored(toolbar, editor);

            void Settle()
            {
                DrainDispatcher();
                harness.Panel.UpdateLayout();
                DrainDispatcher();
                // A move may take the keyboard with the hidden panel; the user's click on the text brings it back.
                if (!editor.IsKeyboardFocusWithin)
                {
                    harness.Panel.Activate();
                    editor.Focus();
                    DrainDispatcher();
                }

                Assert.Equal((start, 8), (editor.SelectionStart, editor.SelectionLength));
                AssertToolbarAnchored(toolbar, editor);
            }

            harness.Panel.Width += 140;
            Settle();
            harness.Panel.Width -= 200;
            Settle();

            PrepareDrop(harness, DockSide.Top);
            harness.Toolbar.CompletePendingDrag();
            Settle();
            Assert.Equal(DockSide.Top, harness.Settings.WindowPlacement!.DockSide);

            foreach (var expected in new[] { PanelSizePreset.Large, PanelSizePreset.Standard })
            {
                ((Button)harness.Panel.FindName("PanelSizeButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Settle();
                Assert.Equal(expected, harness.Settings.ActiveToolPanelSize);
            }

            PrepareDrop(harness, DockSide.Right);
            harness.Toolbar.CompletePendingDrag();
            Settle();
            Assert.Equal(DockSide.Right, harness.Settings.WindowPlacement!.DockSide);
        });
}
