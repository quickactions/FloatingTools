using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Ai;
using FloatingTools.App.Services;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;
using FloatingTools.Tests.Notes.Ai;
using Xunit.Abstractions;
using Key = FloatingTools.Tests.Controls.NoteRichText.NoteRichTextRealInputTests.Key;

namespace FloatingTools.Tests.Controls.NoteRichText;

/// <summary>
/// Notes AI with real OS input (SendInput) in the product Notes view, with a scripted provider
/// (no network): a mouse drag selects, a real click on AI and on an action keeps the text's
/// keyboard and selection, typing goes into the instruction (not the note), Enter sends,
/// Replace applies, Ctrl+Z undoes it, Esc steps out. Opt-in: FLOATINGTOOLS_REAL_INPUT=1; input
/// is only sent while the test window is in the foreground.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NoteAiToolbarRealInputTests(ITestOutputHelper output)
{
    [Fact]
    public void RealMouseAndKeyboard_OpenAiCorrectReplaceUndoAndAsk()
    {
        if (Environment.GetEnvironmentVariable("FLOATINGTOOLS_REAL_INPUT") != "1")
        {
            output.WriteLine("Skipped: set FLOATINGTOOLS_REAL_INPUT=1 to drive real OS input.");
            return;
        }

        WpfTestApplication.Run(() =>
        {
            const string text = "This sentense has a speling mistake\nA second line of words";
            var block = new TextNoteBlock { Text = text };
            var note = new NoteDocument { Title = "Real AI", Blocks = new ObservableCollection<NoteBlock>([block]) };
            var service = new FakeNoteAiService();
            var assistant = new NoteAiAssistant(service, language: ApplicationDisplayLanguage.English);
            var vm = new NotesToolViewModel(new FloatingTools.Tests.Views.PdfReader.MemoryNotesStore(
                new NotesStorageState { Notes = [note], LastOpenedNoteId = note.Id }), TimeSpan.FromHours(1), ai: assistant);
            vm.InitializeAsync().GetAwaiter().GetResult();
            var view = new NotesToolView { DataContext = vm };
            var window = new Window { Content = view, Width = 460, Height = 380, Left = 120, Top = 120,
                WindowStyle = WindowStyle.None, ShowInTaskbar = false, Topmost = true };
            var run = new NoteRichTextRealInputTests.Run(window, output);
            try
            {
                window.Show();
                run.Pump(500);
                var editor = Descendants(view).OfType<NoteRichTextEditor>().Single();
                Assert.True(run.EnsureForeground(), "the test window could not take the foreground");
                var toolbar = editor.FormattingToolbar;
                var start = text.IndexOf("sentense", StringComparison.Ordinal);
                TextPointer At(int offset)
                {
                    editor.CaretIndex = offset;
                    return editor.CaretPosition.GetPositionAtOffset(0, LogicalDirection.Forward)!;
                }

                void Settle()
                {
                    var deadline = DateTime.UtcNow.AddSeconds(5);
                    while (!toolbar.AiRequestTask.IsCompleted && DateTime.UtcNow < deadline) run.Pump(50);
                    run.Pump(250);
                }

                // A real drag selects the misspelled phrase; the toolbar appears on release.
                editor.CaretIndex = 0;
                var end = text.IndexOf(" mistake", StringComparison.Ordinal);
                run.Drag(editor, At(start), At(end));
                // Word selection (as WPF drags do) may take the space after the last word too.
                var selected = (editor.SelectionStart, editor.SelectionLength);
                var selectedText = text.Substring(selected.SelectionStart, selected.SelectionLength);
                run.Check("a mouse drag selects the phrase", selected.SelectionStart == start && selectedText.TrimEnd() == "sentense has a speling", $"{selected} \"{selectedText}\"");
                run.Check("the toolbar appears", toolbar.IsShown, toolbar.StripBounds);
                var formatting = toolbar.StripBounds;

                // A real click on AI: same toolbar, same place, same size; the text keeps the keyboard.
                var hit = VisualTreeHelper.HitTest(window, toolbar.AiButton.TranslatePoint(new Point(toolbar.AiButton.ActualWidth / 2, toolbar.AiButton.ActualHeight / 2), window));
                run.Check("the AI button is what is under its centre", hit?.VisualHit is DependencyObject target && (toolbar.AiButton.IsAncestorOf(target) || ReferenceEquals(target, toolbar.AiButton)), hit?.VisualHit);
                run.ClickElement(toolbar.AiButton);
                run.Check("a real click on AI shows the AI actions", toolbar.Mode == NoteFormattingToolbar.ToolbarMode.AiActions, toolbar.Mode);
                run.Check("the toolbar keeps its place and size", toolbar.StripBounds == formatting, $"{formatting} -> {toolbar.StripBounds}");
                run.Check("the text keeps the keyboard and the selection", editor.IsKeyboardFocusWithin
                    && (editor.SelectionStart, editor.SelectionLength) == selected, Keyboard.FocusedElement);

                // Correct, then a real click on Replace; Ctrl+Z gives the original back.
                service.Replies(NoteAiResponseKind.Replacement, "sentence has a spelling");
                run.ClickElement(toolbar.AiCorrectButton);
                Settle();
                run.Check("the correction is previewed, the note unchanged", toolbar.AiOutcome is NoteAiOutcome.Edit && editor.Text == text, toolbar.AiOutcome);
                run.Check("only the selection was sent", service.Requests.Count == 1 && service.Requests[0].SelectedText == selectedText, service.Requests.LastOrDefault()?.SelectedText);
                run.ClickElement(toolbar.AiReplaceButton);
                run.Pump(200);
                var corrected = text.Replace("sentense has a speling", "sentence has a spelling", StringComparison.Ordinal);
                run.Check("a real click on Replace applies it", editor.Text == corrected, editor.Text);
                run.Check("the keyboard is back in the text", editor.IsKeyboardFocusWithin, Keyboard.FocusedElement);
                run.Chord(Key.Control, Key.Z);
                run.Pump(200);
                run.Check("Ctrl+Z gives the original text back in one step", editor.Text == text, editor.Text);

                // Other: real typing goes into the instruction, Enter sends, the answer changes nothing.
                editor.Select(selected.SelectionStart, selected.SelectionLength);
                run.Pump(300);
                run.ClickElement(toolbar.AiButton);
                run.ClickElement(toolbar.AiOtherButton.IsVisible ? toolbar.AiOtherButton : toolbar.AiMoreButton);
                if (toolbar.OpenFlyout == NoteFormattingToolbar.ToolbarFlyout.AiMore) toolbar.RunAiAction(NoteAiAction.Custom);
                run.Pump(300);
                run.Check("Other puts the keyboard in the instruction", toolbar.AiInstruction.IsKeyboardFocused, Keyboard.FocusedElement);
                service.Replies(NoteAiResponseKind.Answer, "Two words are misspelled.");
                run.Type("how many mistakes");
                run.Check("typing goes into the instruction, not the note", toolbar.AiInstruction.Text == "how many mistakes" && editor.Text == text, toolbar.AiInstruction.Text);
                run.Chord(Key.Enter);
                Settle();
                run.Check("Enter sends; the answer is shown", toolbar.AiOutcome is NoteAiOutcome.Answer && service.Requests[^1].Instruction == "how many mistakes", toolbar.AiOutcome);
                run.Check("an answer changes nothing", editor.Text == text, editor.Text);

                // Esc steps out: the result, the instruction, AI.
                run.Chord(Key.Escape);
                run.Chord(Key.Escape);
                run.Chord(Key.Escape);
                run.Pump(200);
                run.Check("Esc steps back to the formatting toolbar", toolbar.Mode == NoteFormattingToolbar.ToolbarMode.Formatting && toolbar.OpenFlyout == NoteFormattingToolbar.ToolbarFlyout.None, toolbar.Mode);
                run.Check("the note is as it was", editor.Text == text && block.Text == text, block.Text);
            }
            finally
            {
                window.Close();
            }

            output.WriteLine(string.Join(Environment.NewLine, run.Results));
            Assert.False(run.Aborted, "real input stopped: " + string.Join("; ", run.Results.Where(line => line.StartsWith("ABORTED", StringComparison.Ordinal))));
            Assert.DoesNotContain(run.Results, line => line.StartsWith("FAIL", StringComparison.Ordinal));
        }, TimeSpan.FromSeconds(90));
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
}
