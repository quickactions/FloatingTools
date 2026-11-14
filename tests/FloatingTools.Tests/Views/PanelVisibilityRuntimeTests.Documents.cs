using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using FloatingTools.App.Models;
using FloatingTools.App.Views;

namespace FloatingTools.Tests.Views;

public sealed partial class PanelVisibilityRuntimeTests
{
    /// <summary>
    /// N9, in the real panel — docked at the side or the top, Standard or Large: a document
    /// card stays compact (it never stretches across a wide Large panel), inside the Notes
    /// area, with its name trimmed and Open externally visible. (No file here: the card shows
    /// its unavailable state, which has the same layout.)
    /// </summary>
    [Theory]
    [InlineData(DockSide.Right, PanelSizePreset.Standard)]
    [InlineData(DockSide.Right, PanelSizePreset.Large)]
    [InlineData(DockSide.Top, PanelSizePreset.Standard)]
    [InlineData(DockSide.Top, PanelSizePreset.Large)]
    public void ADocumentCard_InTheRealPanel_FitsEveryDockAndSize(DockSide side, PanelSizePreset size)
        => WpfTestApplication.Run(() =>
        {
            var harness = CreateDockHarness(side, ToolId.Translation);
            using var _ = harness;
            harness.Panel.Reveal.AnimationsEnabled = () => false;
            harness.ViewModel.SelectToolCommand.Execute(ToolId.Notes);
            DrainDispatcher();
            if (harness.Settings.ActiveToolPanelSize != size)
                ((Button)harness.Panel.FindName("PanelSizeButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            var notes = harness.Fixture.Notes;
            var document = new DocumentNoteBlock
            {
                AssetFileName = $"{Guid.NewGuid():N}.pdf",
                FileName = "A long lecture title that keeps going and going — Discrete Probability, part 3.pdf",
                Size = 2_400_000
            };
            notes.ActiveNote!.Blocks.Insert(0, document);
            Settle(harness);
            Assert.Equal(size, harness.Settings.ActiveToolPanelSize);

            var view = RichDescendants(harness.Panel).OfType<NotesToolView>().Single();
            var card = RichDescendants(view).OfType<Border>().Single(border => border.Name == "DocumentCard");
            var name = RichDescendants(card).OfType<TextBlock>().Single(text => text.Name == "DocumentName");
            var open = RichDescendants(card).OfType<Button>().Single(button => button.Name == "DocumentOpenButton");
            var bounds = card.TransformToAncestor(view).TransformBounds(new Rect(card.RenderSize));

            Assert.True(card.ActualWidth <= 460.5, $"{side}/{size}: {card.ActualWidth}");
            Assert.True(bounds.Left >= -0.5 && bounds.Right <= view.ActualWidth + 0.5, $"{side}/{size}: {bounds} in {view.ActualWidth}");
            Assert.True(name.ActualWidth > 40 && name.ActualWidth < card.ActualWidth, $"{side}/{size}: name {name.ActualWidth}");
            Assert.True(open.ActualWidth > 40 && open.IsVisible, $"{side}/{size}: Open externally");
        });
}

public sealed partial class PanelVisibilityRuntimeTests
{
    /// <summary>
    /// N11, in the real panel — docked at the side or the top, Standard or Large: Read opens the
    /// reader in the Notes area with its header inside the panel, the first page drawn at fit
    /// width (no sideways scrolling), and Back returns to the note.
    /// </summary>
    [Theory]
    [InlineData(DockSide.Right, PanelSizePreset.Standard)]
    [InlineData(DockSide.Right, PanelSizePreset.Large)]
    [InlineData(DockSide.Top, PanelSizePreset.Standard)]
    [InlineData(DockSide.Top, PanelSizePreset.Large)]
    public void ThePdfReader_InTheRealPanel_FitsEveryDockAndSize(DockSide side, PanelSizePreset size)
        => WpfTestApplication.Run(() =>
        {
            var root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"ft-reader-panel-{Guid.NewGuid():N}");
            var assets = System.IO.Path.Combine(root, "notes-assets");
            System.IO.Directory.CreateDirectory(assets);
            var asset = $"{Guid.NewGuid():N}.pdf";
            System.IO.File.WriteAllBytes(System.IO.Path.Combine(assets, asset), FloatingTools.Tests.Services.Pdf.Reader.PdfFixtures.NumberedPages(6));
            var document = new DocumentNoteBlock { AssetFileName = asset, FileName = "Lecture notes, week 3.pdf", Size = 4000 };
            var note = new NoteDocument { Title = "Lectures", Blocks = new System.Collections.ObjectModel.ObservableCollection<NoteBlock>([new TextNoteBlock { Text = "Reading" }, document]) };
            using var engine = new FloatingTools.App.Services.Pdf.Pdfium.PdfiumEngine();
            var store = new FloatingTools.App.Services.NotesAssetStore(assets);
            PanelFixture.NotesOverride = () => new FloatingTools.App.ViewModels.NotesToolViewModel(
                new FloatingTools.Tests.Views.PdfReader.MemoryNotesStore(new NotesStorageState { Notes = [note], LastOpenedNoteId = note.Id }),
                TimeSpan.Zero, documentStore: new FloatingTools.App.Services.LocalNotesDocumentStore(store), pdfEngine: engine);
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
                var notes = harness.Fixture.Notes;
                var view = RichDescendants(harness.Panel).OfType<NotesToolView>().Single();
                var reader = FloatingTools.Tests.Views.PdfReader.PdfReaderHarness.Wait(view.ReadDocumentAsync(document));
                Assert.NotNull(reader);
                var pages = view.NotesPdfReader.Pages;
                var watch = System.Diagnostics.Stopwatch.StartNew();
                while (pages.Cache?.Get(0)?.Base is null && watch.Elapsed < TimeSpan.FromSeconds(15)) FloatingTools.Tests.Views.PdfReader.PdfReaderHarness.Pump(20);
                Settle(harness);

                Assert.True(notes.IsReaderPage, $"{side}/{size}");
                Assert.NotNull(pages.Cache!.Get(0)!.Base);
                var readerView = view.NotesPdfReader;
                foreach (var button in new[] { readerView.ReaderBackButton, readerView.ReaderZoomInButton, readerView.ReaderSearchButton, readerView.ReaderOpenExternallyButton })
                {
                    var bounds = button.TransformToAncestor(view).TransformBounds(new Rect(button.RenderSize));
                    Assert.True(button.IsVisible && bounds.Left >= -0.5 && bounds.Right <= view.ActualWidth + 0.5 && bounds.Bottom <= view.ActualHeight + 0.5,
                        $"{side}/{size}: {button.Name} at {bounds} in {view.ActualWidth}×{view.ActualHeight}");
                }

                Assert.True(reader!.IsFitWidth);
                Assert.Equal(0, readerView.Scroller.ScrollableWidth, 0);
                Assert.True(pages.Layout!.PageRect(0).Width <= readerView.Scroller.ViewportWidth, $"{side}/{size}");

                FloatingTools.Tests.Views.PdfReader.PdfReaderHarness.Wait(notes.CloseReaderAsync());
                Settle(harness);
                Assert.False(notes.IsReaderPage);
                Assert.Equal(0, engine.OpenSessionCount);
            }
            finally
            {
                PanelFixture.NotesOverride = null;
                try { System.IO.Directory.Delete(root, recursive: true); } catch (System.IO.IOException) { }
            }
        });
}
