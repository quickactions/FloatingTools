using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.SharedUi.Text;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;
using FloatingTools.Tests.Diagnostics;
using FloatingTools.Tests.Views.PdfReader;

namespace FloatingTools.Tests.Views;

/// <summary>
/// A note's page is released when another note is shown. The regression this guards: grouped
/// text history subscribed to every enabled TextBox through a static table, so each image
/// block's title box and each formula block's source box kept its whole template (and the
/// note's data) alive forever — the managed heap grew by megabytes on every note switch.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NotesMemoryRegressionTests
{
    [Fact]
    public void SwitchingNotes_ReleasesThePagesOfImageAndFormulaBlocks() => WpfTestApplication.Run(() =>
    {
        var assets = Path.Combine(Path.GetTempPath(), $"notes-release-{Guid.NewGuid():N}");
        Directory.CreateDirectory(assets);
        try
        {
            NoteDocument Note(int index)
            {
                var name = $"{Guid.NewGuid():N}.png";
                File.WriteAllBytes(Path.Combine(assets, name), NotesMemoryProbeTests.Png(640, 360, index));
                return new NoteDocument
                {
                    Id = Guid.NewGuid(), Title = $"Note {index}",
                    Blocks = new ObservableCollection<NoteBlock>([
                        new TextNoteBlock { Text = $"Text of note {index} with $x^{index}$" },
                        new ImageNoteBlock { AssetFileName = name, NaturalWidth = 640, NaturalHeight = 360, DisplayWidth = 300 },
                        new FormulaNoteBlock { Source = @"\int_0^1 x\,dx" },
                    ]),
                };
            }

            var notes = Enumerable.Range(0, 4).Select(Note).ToList();
            var vm = new NotesToolViewModel(new MemoryNotesStore(new NotesStorageState { Notes = notes, LastOpenedNoteId = notes[0].Id }),
                TimeSpan.FromHours(1), imageStore: new LocalNotesImageStore(assets));
            vm.InitializeAsync().GetAwaiter().GetResult();
            var view = new NotesToolView { DataContext = vm };
            var window = new Window { Content = view, Width = 420, Height = 600, Left = -10000, Top = -10000,
                WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false };
            window.Show();
            var seen = new List<WeakReference>();
            try
            {
                for (var cycle = 1; cycle <= 12; cycle++)
                {
                    var select = vm.SelectNoteCommand.ExecuteAsync(notes[cycle % notes.Count]);
                    while (!select.IsCompleted) PdfReaderHarness.Pump(5);
                    window.Dispatcher.Invoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () => { });
                    foreach (var element in Descendants(view).Where(element =>
                                 element is Image || element is TextBox box && GroupedTextHistory.GetIsEnabled(box) && box.DataContext is ImageNoteBlock or FormulaNoteBlock))
                        seen.Add(new WeakReference(element));
                }

                for (var pass = 0; pass < 3; pass++)
                {
                    GC.Collect(2, GCCollectionMode.Forced, true, true);
                    GC.WaitForPendingFinalizers();
                }

                var shown = Descendants(view).Where(element => element is Image or TextBox).ToHashSet();
                var alive = seen.Select(reference => reference.Target).OfType<DependencyObject>().Where(element => !shown.Contains(element)).ToList();
                Assert.True(seen.Count >= 24, $"{seen.Count} elements observed");
                Assert.True(alive.Count <= 2, $"{alive.Count} of {seen.Count} elements of notes no longer shown are still alive: {string.Join(", ", alive.Select(element => element.GetType().Name))}");
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            try { Directory.Delete(assets, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    });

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
