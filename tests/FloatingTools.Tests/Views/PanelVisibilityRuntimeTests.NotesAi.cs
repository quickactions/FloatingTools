using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Ai;
using FloatingTools.App.Services;
using FloatingTools.App.Views;
using FloatingTools.Tests.Notes.Ai;
using Mode = FloatingTools.App.Controls.NoteRichText.NoteFormattingToolbar.ToolbarMode;

namespace FloatingTools.Tests.Views;

public sealed partial class PanelVisibilityRuntimeTests
{
    /// <summary>
    /// Notes AI in the real panel — docked at the side or the top, Standard or Large, Hebrew or
    /// English: the AI modes keep the formatting toolbar's exact place and size inside the
    /// Notes page, a press on an AI control is not taken for a click outside the text (the
    /// panel's own focus rule), and the result surface stays inside the page.
    /// </summary>
    [Theory]
    [InlineData(DockSide.Right, PanelSizePreset.Standard, ApplicationDisplayLanguage.Hebrew)]
    [InlineData(DockSide.Right, PanelSizePreset.Large, ApplicationDisplayLanguage.English)]
    [InlineData(DockSide.Top, PanelSizePreset.Standard, ApplicationDisplayLanguage.English)]
    [InlineData(DockSide.Top, PanelSizePreset.Large, ApplicationDisplayLanguage.Hebrew)]
    public void NotesAi_InTheRealPanel_KeepsOneStableToolbarInEveryDockAndSize(DockSide side, PanelSizePreset size, ApplicationDisplayLanguage language)
        => WpfTestApplication.Run(() =>
        {
            var service = new FakeNoteAiService().Replies(NoteAiResponseKind.Replacement, "משפט מתוקן");
            var assistant = new NoteAiAssistant(service, language: language);
            var note = new NoteDocument
            {
                Title = "AI",
                Blocks = new System.Collections.ObjectModel.ObservableCollection<NoteBlock>(
                    [new TextNoteBlock { Text = "זהו משפט עם טעויות כתיב שצריך לתקן\nAnd a second line in English" }])
            };
            PanelFixture.NotesOverride = () => new FloatingTools.App.ViewModels.NotesToolViewModel(
                new FloatingTools.Tests.Views.PdfReader.MemoryNotesStore(new NotesStorageState { Notes = [note], LastOpenedNoteId = note.Id }),
                TimeSpan.Zero, ai: assistant);
            try
            {
                var harness = CreateDockHarness(side, ToolId.Translation);
                using var _ = harness;
                harness.Panel.Reveal.AnimationsEnabled = () => false;
                harness.ViewModel.SelectToolCommand.Execute(ToolId.Notes);
                DrainDispatcher();
                if (harness.Settings.ActiveToolPanelSize != size)
                    ((Button)harness.Panel.FindName("PanelSizeButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Settle(harness);
                Assert.Equal(size, harness.Settings.ActiveToolPanelSize);

                var view = RichDescendants(harness.Panel).OfType<NotesToolView>().Single();
                Assert.Same(assistant, NoteFormattingToolbar.GetAssistant(view)); // wired from the view model
                var editor = RichDescendants(view).OfType<NoteRichTextEditor>().First();
                harness.Panel.Activate();
                editor.Focus();
                DrainDispatcher();
                Assert.True(editor.IsKeyboardFocusWithin, $"{side}/{size}: the text takes the keyboard");
                editor.Select(4, 7);
                Settle(harness);

                var toolbar = editor.FormattingToolbar;
                var scroll = (ScrollViewer)view.FindName("NotePageScrollViewer");
                Assert.True(toolbar.IsShown, $"{side}/{size}");
                var formatting = toolbar.StripBounds;

                void Press(ButtonBase button)
                {
                    // As the mouse does it: the press tunnels through the panel window first.
                    var press = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseDownEvent };
                    button.RaiseEvent(press);
                    Assert.False(press.Handled, $"{side}/{size}: {button.Name} press consumed above the toolbar");
                    Assert.True(editor.IsKeyboardFocusWithin, $"{side}/{size}: the panel took the keyboard from the text on {button.Name}");
                    button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Settle(harness);
                }

                void InsidePage(string state)
                {
                    Assert.True(toolbar.IsShown, $"{side}/{size}: {state}");
                    Assert.Equal(formatting, toolbar.StripBounds);
                    Assert.True(formatting.Left >= 0 && formatting.Right <= scroll.ViewportWidth + 0.5
                        && formatting.Top >= 0 && formatting.Bottom <= scroll.ViewportHeight + 0.5, $"{side}/{size}: {state} {formatting}");
                }

                Press(toolbar.AiButton);
                Assert.Equal(Mode.AiActions, toolbar.Mode);
                InsidePage("AI actions");
                Assert.Equal((4, 7), (editor.SelectionStart, editor.SelectionLength));
                Assert.Equal(language == ApplicationDisplayLanguage.Hebrew ? "תקן" : "Correct", toolbar.AiCorrectButton.Content);
                // Every shown action is whole inside the strip.
                foreach (var button in new[] { toolbar.AiBackButton, toolbar.AiRewriteButton, toolbar.AiCorrectButton, toolbar.AiMoreButton }.Where(button => button.IsVisible))
                {
                    var box = button.TransformToVisual(toolbar.Strip).TransformBounds(new Rect(button.RenderSize));
                    Assert.True(box.Left >= -0.5 && box.Right <= toolbar.Strip.ActualWidth + 0.5, $"{side}/{size}: {button.Name} {box}");
                }

                Press(toolbar.AiCorrectButton);
                var deadline = DateTime.UtcNow.AddSeconds(5);
                while (!toolbar.AiRequestTask.IsCompleted && DateTime.UtcNow < deadline) DrainDispatcher();
                Settle(harness);
                Assert.IsType<NoteAiOutcome.Edit>(toolbar.AiOutcome);
                InsidePage("a result");
                var flyout = toolbar.FlyoutBounds;
                Assert.True(flyout.Left >= 0 && flyout.Right <= scroll.ViewportWidth + 0.5 && flyout.Top >= 0 && flyout.Bottom <= scroll.ViewportHeight + 0.5,
                    $"{side}/{size}: result {flyout} in {scroll.ViewportWidth}×{scroll.ViewportHeight}");
                Assert.Equal("משפט עם", Assert.Single(service.Requests).SelectedText);

                Press(toolbar.AiReplaceButton);
                Assert.StartsWith("זהו משפט מתוקן טעויות", note.Blocks.OfType<TextNoteBlock>().First().Text);
                Assert.True(editor.IsKeyboardFocusWithin, $"{side}/{size}: back in the text after Replace");
            }
            finally
            {
                PanelFixture.NotesOverride = null;
            }
        });
}
