using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Formatting;
using FloatingTools.App.Services;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;
using Xunit.Abstractions;
using Key = FloatingTools.Tests.Controls.NoteRichText.NoteRichTextRealInputTests.Key;

namespace FloatingTools.Tests.Controls.NoteRichText;

/// <summary>
/// N6 with real OS input (SendInput) in the default Notes view: a mouse drag selects and the
/// toolbar appears on release; a real click on Bold formats without taking the keyboard;
/// Ctrl+Z / Ctrl+Y; keyboard selection with Ctrl+I; Ctrl+K with a typed address; Alt+F10 and
/// Esc; a resize with the selection kept. Opt-in like the other real-input harnesses:
/// FLOATINGTOOLS_REAL_INPUT=1; input is only sent while the test window is in the foreground.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NoteFormattingToolbarRealInputTests(ITestOutputHelper output)
{
    [Fact]
    public void RealMouseAndKeyboard_FormatThroughTheToolbarAndTheShortcuts()
    {
        if (Environment.GetEnvironmentVariable("FLOATINGTOOLS_REAL_INPUT") != "1")
        {
            output.WriteLine("Skipped: set FLOATINGTOOLS_REAL_INPUT=1 to drive real OS input.");
            return;
        }

        WpfTestApplication.Run(() =>
        {
            var block = new TextNoteBlock { Text = "A first line of plain words here\nSecond line with words to format\nThird line שלום עולם end" };
            var note = new NoteDocument { Title = "Real toolbar", Blocks = new ObservableCollection<NoteBlock>([block]) };
            var vm = new NotesToolViewModel(new Store(new NotesStorageState { Notes = [note], LastOpenedNoteId = note.Id }), TimeSpan.FromHours(1));
            vm.InitializeAsync().GetAwaiter().GetResult();
            var view = new NotesToolView { DataContext = vm };
            var window = new Window { Content = view, Width = 460, Height = 380, Left = 120, Top = 120,
                WindowStyle = WindowStyle.None, ShowInTaskbar = false, Topmost = true };
            var run = new NoteRichTextRealInputTests.Run(window, output);
            string Marks(NoteRichTextEditor editor) => TextFormattingModelTestsBridge.Describe(editor.Formatting);
            try
            {
                window.Show();
                run.Pump(500);
                var editor = Descendants(view).OfType<NoteRichTextEditor>().Single();
                Assert.True(run.EnsureForeground(), "the test window could not take the foreground");
                var toolbar = editor.FormattingToolbar;
                var second = block.Text.IndexOf("words to", StringComparison.Ordinal);
                // A fixed position (the caret's own pointer would move with the caret).
                TextPointer At(int offset)
                {
                    editor.CaretIndex = offset;
                    return editor.CaretPosition.GetPositionAtOffset(0, LogicalDirection.Forward)!;
                }

                // A real drag selects "words"; the toolbar appears once the button is released.
                editor.CaretIndex = 0;
                run.Drag(editor, At(second), At(second + 5));
                run.Check("a mouse drag selects the word", (editor.SelectionStart, editor.SelectionLength) == (second, 5),
                    $"{editor.SelectionStart},{editor.SelectionLength}");
                run.Check("the toolbar appears after the release, next to the selection", toolbar.IsShown && toolbar.Editor == editor, toolbar.StripBounds);

                // A real click on Bold: the text keeps the keyboard and the selection.
                var bold = toolbar.BoldButton;
                var hit = System.Windows.Media.VisualTreeHelper.HitTest(window, bold.TranslatePoint(new Point(bold.ActualWidth / 2, bold.ActualHeight / 2), window));
                run.Check("the Bold button is what is under its centre", hit?.VisualHit is DependencyObject target && bold.IsAncestorOf(target) || ReferenceEquals(hit?.VisualHit, bold),
                    $"{hit?.VisualHit} at {toolbar.StripBounds}, opacity {toolbar.Opacity}");
                run.ClickElement(toolbar.BoldButton);
                run.Check("a real click on Bold formats the selection", Marks(editor) == $"bold[{second},{second + 5})", Marks(editor));
                run.Check("the text kept the keyboard and its selection", editor.IsKeyboardFocusWithin
                    && (editor.SelectionStart, editor.SelectionLength) == (second, 5), $"{editor.SelectionStart},{editor.SelectionLength}");
                run.Chord(Key.Control, Key.Z);
                run.Check("Ctrl+Z takes the bold back", Marks(editor) == string.Empty, Marks(editor));
                run.Chord(Key.Control, Key.Y);
                run.Check("Ctrl+Y brings it back", Marks(editor) == $"bold[{second},{second + 5})", Marks(editor));

                // Keyboard selection, then Ctrl+I with the real keys.
                editor.CaretIndex = 2;
                for (var step = 0; step < 5; step++) run.Chord(Key.Shift, Key.Right);
                run.Check("Shift+Right selects with the keyboard", (editor.SelectionStart, editor.SelectionLength) == (2, 5),
                    $"{editor.SelectionStart},{editor.SelectionLength}");
                run.Chord(Key.Control, Key.I);
                run.Check("Ctrl+I makes it italic", Marks(editor).Contains("italic[2,7)", StringComparison.Ordinal), Marks(editor));
                run.Chord(Key.Control, Key.B);
                run.Check("Ctrl+B makes it bold", Marks(editor).Contains("bold[2,7)", StringComparison.Ordinal), Marks(editor));

                // Ctrl+K: the link field takes the typed address; Enter links the selection.
                run.Chord(Key.Control, Key.K);
                run.Check("Ctrl+K opens the link field", toolbar.OpenFlyout == NoteFormattingToolbar.ToolbarFlyout.Link
                    && toolbar.LinkField.IsKeyboardFocused, toolbar.OpenFlyout);
                run.Type("example.com/real");
                run.Chord(Key.Enter);
                run.Check("Enter links the selection", Marks(editor).Contains("link[2,7)https://example.com/real", StringComparison.Ordinal), Marks(editor));
                run.Check("the keyboard is back in the text", editor.IsKeyboardFocusWithin, Keyboard.FocusedElement);

                // Alt+F10 goes to the toolbar; Esc comes back with the selection.
                run.Chord(Key.Alt, Key.F10);
                run.Check("Alt+F10 moves the keyboard to the toolbar", toolbar.BoldButton.IsKeyboardFocused, Keyboard.FocusedElement);
                run.Chord(Key.Escape);
                run.Check("Esc returns to the text with its selection", editor.IsKeyboardFocusWithin
                    && (editor.SelectionStart, editor.SelectionLength) == (2, 5), $"{editor.SelectionStart},{editor.SelectionLength}");

                // A resize keeps the toolbar by its selection, inside the page.
                window.Width = 360;
                run.Pump(300);
                var scroll = (System.Windows.Controls.ScrollViewer)view.FindName("NotePageScrollViewer");
                run.Check("after a resize the toolbar is inside the page", toolbar.IsShown && toolbar.StripBounds.Right <= scroll.ViewportWidth
                    && toolbar.StripBounds.Left >= 0, toolbar.StripBounds);
                run.Check("the stored formatting is the editor's", TextBlockFormatting.Resolve(block).Marks.SequenceEqual(editor.Formatting.Marks), block.Formatting?.TextHash);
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
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    private sealed class Store(NotesStorageState state) : INotesStore
    {
        public Task<NotesStorageState> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(state);
        public Task SaveAsync(NotesStorageState state, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
