using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FloatingTools.App.Models;
using FloatingTools.App.Notes;
using FloatingTools.App.Services;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;
using FloatingTools.Tests.Controls.NoteRichText;
using FloatingTools.Tests.Services;
using FloatingTools.Tests.ViewModels;
using Xunit.Abstractions;

namespace FloatingTools.Tests.Views;

/// <summary>
/// N9 with real OS input (SendInput) in the Notes view: a normal left click on a document
/// card's Open externally launches the Notes copy once per click, without selecting the card
/// first; a click on the card itself selects it and opens nothing; right-click → Open
/// externally still opens. The launcher is a test double (no real PDF app is started).
/// Opt-in like the other real-input harnesses: FLOATINGTOOLS_REAL_INPUT=1; input is only
/// sent while the test window is in the foreground.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NotesDocumentRealInputTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"notes-n9-real-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void RealClicks_OpenExternallyLaunchesOncePerClick_TheCardSelects()
    {
        if (Environment.GetEnvironmentVariable("FLOATINGTOOLS_REAL_INPUT") != "1")
        {
            output.WriteLine("Skipped: set FLOATINGTOOLS_REAL_INPUT=1 to drive real OS input.");
            return;
        }

        WpfTestApplication.Run(() =>
        {
            var assets = Path.Combine(_root, "notes-assets");
            var sources = Path.Combine(_root, "downloads");
            Directory.CreateDirectory(assets);
            Directory.CreateDirectory(sources);
            var source = Path.Combine(sources, "Lecture.pdf");
            File.WriteAllBytes(source, NotesAssetStoreTests.PdfBytes(100));

            var store = new NotesAssetStore(assets);
            var documents = new NotesDocumentTests.FakeDocuments();
            var vm = new NotesToolViewModel(new JsonNotesStore(Path.Combine(_root, "notes.json")), TimeSpan.FromHours(1),
                imageStore: new LocalNotesImageStore(store), documentStore: new LocalNotesDocumentStore(store), documentService: documents);
            var view = new NotesToolView { DataContext = vm };
            var window = new Window { Content = view, Width = 460, Height = 380, Left = 120, Top = 120,
                WindowStyle = WindowStyle.None, ShowInTaskbar = false, Topmost = true };
            var run = new NoteRichTextRealInputTests.Run(window, output);
            void Await(Task task)
            {
                for (var waited = 0; !task.IsCompleted && waited < 10_000; waited += 20) run.Pump(20);
                task.GetAwaiter().GetResult();
            }

            try
            {
                Await(vm.InitializeAsync());
                window.Show();
                run.Pump(400);
                documents.Picks.Enqueue(source);
                var addition = view.AddPdfDocumentAsync(new NotesImageInsertionTarget.Boundary(null));
                Await(addition);
                var document = addition.Result!;
                vm.SelectDocument(null);
                view.Focus();
                run.Pump(200);
                var copy = Path.Combine(assets, document.AssetFileName);
                var card = view.FindDocumentCard(document)!;
                var button = Descendants(card).OfType<Button>().Single(element => element.Name == "DocumentOpenButton");
                var name = Descendants(card).OfType<TextBlock>().Single(element => element.Name == "DocumentName");
                Assert.True(run.EnsureForeground(), "the test window could not take the foreground");

                run.ClickElement(button);
                run.Pump(300);
                run.Check("one normal click on Open externally launches once", documents.Opened.Count == 1, documents.Opened.Count);
                run.Check("it launches the Notes copy, not the original", documents.Opened.All(path => path == copy && path != source), string.Join(", ", documents.Opened));

                run.ClickElement(name);
                run.Pump(300);
                run.Check("a click on the card selects it", ReferenceEquals(vm.SelectedDocumentBlock, document) && card.IsKeyboardFocused, Keyboard.FocusedElement);
                run.Check("and opens nothing", documents.Opened.Count == 1, documents.Opened.Count);

                for (var click = 2; click <= 3; click++)
                {
                    run.Pump(600); // separate clicks, not a double-click
                    run.ClickElement(button);
                    run.Pump(300);
                    run.Check($"click {click} launches once more", documents.Opened.Count == click, documents.Opened.Count);
                }

                run.ClickElement(card, right: true);
                run.Pump(300);
                var menu = card.ContextMenu!;
                run.Check("right-click opens the card menu", menu.IsOpen, menu.IsOpen);
                var open = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Open externally"));
                run.ClickElement(open);
                run.Pump(300);
                run.Check("right-click → Open externally launches once", documents.Opened.Count == 4, documents.Opened.Count);
                run.Check("every launch was the Notes copy", documents.Opened.All(path => path == copy), string.Join(", ", documents.Opened));
                run.Check("no problem was reported", documents.Problems.Count == 0, string.Join("; ", documents.Problems));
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
