using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Documents;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Formatting;
using FloatingTools.App.Services;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;
using FloatingTools.Tests.Notes.Formatting;
using Xunit.Abstractions;
using Key = FloatingTools.Tests.Controls.NoteRichText.NoteRichTextRealInputTests.Key;

namespace FloatingTools.Tests.Controls.NoteRichText;

/// <summary>
/// N7 with real OS input: typed text follows the Notes defaults as they change; text made
/// explicit with the real Ctrl+B and the toolbar keeps its own size when the default changes
/// again. Opt-in: FLOATINGTOOLS_REAL_INPUT=1 (input only while the test window is in front).
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NotesDefaultFormattingRealInputTests(ITestOutputHelper output)
{
    [Fact]
    public void RealTyping_FollowsTheDefaults_ExplicitTextKeepsItsOwn()
    {
        if (Environment.GetEnvironmentVariable("FLOATINGTOOLS_REAL_INPUT") != "1")
        {
            output.WriteLine("Skipped: set FLOATINGTOOLS_REAL_INPUT=1 to drive real OS input.");
            return;
        }

        WpfTestApplication.Run(() =>
        {
            using var scope = new NotesDefaultsScope("Segoe UI", 11.25);
            var block = new TextNoteBlock { Text = "Start" };
            var note = new NoteDocument { Title = "Real defaults", Blocks = new ObservableCollection<NoteBlock>([block]) };
            var vm = new NotesToolViewModel(new Store(new NotesStorageState { Notes = [note], LastOpenedNoteId = note.Id }), TimeSpan.FromHours(1));
            vm.InitializeAsync().GetAwaiter().GetResult();
            var view = new NotesToolView { DataContext = vm };
            var window = new Window { Content = view, Width = 460, Height = 320, Left = 120, Top = 120,
                WindowStyle = WindowStyle.None, ShowInTaskbar = false, Topmost = true };
            var run = new NoteRichTextRealInputTests.Run(window, output);
            const double Dips = 96d / 72d;
            IEnumerable<Run> Runs(NoteRichTextEditor editor) =>
                editor.Document.Blocks.OfType<Paragraph>().SelectMany(paragraph => paragraph.Inlines.OfType<Run>());
            try
            {
                window.Show();
                run.Pump(500);
                var editor = Descendants(view).OfType<NoteRichTextEditor>().Single();
                Assert.True(run.EnsureForeground(), "the test window could not take the foreground");

                run.ClickAt(editor, editor.Document.ContentEnd);
                run.Type(" plain");
                run.Check("real typing is unformatted text", block.Text == "Start plain" && block.Formatting is null, block.Text);

                scope.Set("Georgia", 14);
                run.Pump(300);
                run.Check("a new default restyles it at once", Runs(editor).All(item => item.FontFamily.Source == "Georgia, Segoe UI"
                    && Math.Abs(item.FontSize - 14 * Dips) < 0.01), Runs(editor).First().FontFamily.Source);

                run.Type(" more");
                run.Check("text typed now uses the new default, still unformatted", block.Text == "Start plain more" && block.Formatting is null
                    && Runs(editor).All(item => Math.Abs(item.FontSize - 14 * Dips) < 0.01), block.Text);

                // "Start" made explicitly bold 20 pt: the real Ctrl+B, the toolbar's size list.
                editor.Select(0, 5);
                run.Pump(200);
                run.Chord(Key.Control, Key.B);
                editor.FormattingToolbar.Open(NoteFormattingToolbar.ToolbarFlyout.Size);
                editor.FormattingToolbar.ApplyFontSize(20);
                run.Pump(200);
                var marks = TextFormattingModelTestsBridge.Describe(editor.Formatting);
                run.Check("Ctrl+B and the toolbar make it explicit", marks == "bold[0,5) fontSize[0,5)20", marks);

                scope.Set("Arial", 10, NoteParagraphAlignment.Center);
                run.Pump(300);
                var start = Runs(editor).First(item => item.Text.Contains("Start", StringComparison.Ordinal));
                var plain = Runs(editor).Last();
                run.Check("the explicit text keeps its size, the rest follows", Math.Abs(start.FontSize - 20 * Dips) < 0.01
                    && Math.Abs(plain.FontSize - 10 * Dips) < 0.01 && plain.FontFamily.Source == "Arial, Segoe UI", $"{start.FontSize} / {plain.FontSize}");
                run.Check("the default alignment applies", editor.Document.Blocks.OfType<Paragraph>().Single().TextAlignment == TextAlignment.Center, "");
                run.Check("the note holds only the explicit marks", TextFormattingModelTestsBridge.Describe(TextBlockFormatting.Resolve(block)) == "bold[0,5) fontSize[0,5)20", block.Formatting?.TextHash);
            }
            finally
            {
                window.Close();
            }

            output.WriteLine(string.Join(Environment.NewLine, run.Results));
            Assert.False(run.Aborted, "real input stopped: " + string.Join("; ", run.Results.Where(line => line.StartsWith("ABORTED", StringComparison.Ordinal))));
            Assert.DoesNotContain(run.Results, line => line.StartsWith("FAIL", StringComparison.Ordinal));
        }, TimeSpan.FromSeconds(60));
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
