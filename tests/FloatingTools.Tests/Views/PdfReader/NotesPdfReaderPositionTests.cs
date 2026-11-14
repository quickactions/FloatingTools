using System.IO;
using System.Text.Json;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Pdf.Pdfium;
using FloatingTools.App.ViewModels;
using FloatingTools.Tests.Services.Pdf.Reader;
using static FloatingTools.Tests.Views.PdfReader.PdfReaderHarness;

namespace FloatingTools.Tests.Views.PdfReader;

/// <summary>N13: the reader remembers where it was in each document (and a chosen zoom), across Back and restarts.</summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NotesPdfReaderPositionTests
{
    static NotesPdfReaderPositionTests() => NotePdfReaderViewModel.PositionSaveDelay = TimeSpan.FromMilliseconds(50);

    [Fact]
    public void BackAndReadAgain_ReturnsToTheSamePlace() => WpfTestApplication.Run(() =>
    {
        using var h = new PdfReaderHarness(PdfFixtures.NumberedPages(20));
        h.Open();
        h.ScrollToPage(7, 0.4);
        Wait(h.Vm.CloseReaderAsync());

        var reader = h.Open();
        Assert.Equal(7, reader.InitialPosition.PageIndex);
        Assert.Equal(0.4, reader.InitialPosition.PageOffset, 2);
        var rect = h.Pages.Layout!.PageRect(7);
        Assert.Equal(rect.Y + 0.4 * rect.Height, h.Scroller.VerticalOffset, 0);
        Assert.Equal("8 / 20", reader.PageIndicator);
    });

    [Fact]
    public void AfterARestart_TheReaderReturnsThere_AndToAChosenZoom() => WpfTestApplication.Run(() =>
    {
        var root = Path.Combine(Path.GetTempPath(), $"ft-reader-restart-{Guid.NewGuid():N}");
        var id = Guid.NewGuid();
        var asset = $"{Guid.NewGuid():N}.pdf";
        var pdf = PdfFixtures.NumberedPages(15);
        try
        {
            using (var engine = new PdfiumEngine())
            using (var first = new PdfReaderHarness(pdf, root: root, engine: engine, documentId: id, assetFileName: asset))
            {
                var reader = first.Open();
                reader.SetZoom(1.5);
                first.Drain();
                first.ScrollToPage(9, 0.25);
                Wait(first.Vm.PrepareForExitAsync()); // the app exits
            }

            Assert.True(File.Exists(Path.Combine(root, "notes-reader-state.json")));
            using var engine2 = new PdfiumEngine();
            using var second = new PdfReaderHarness(pdf, root: root, engine: engine2, documentId: id, assetFileName: asset);
            var again = second.Open();
            Assert.False(again.IsFitWidth);
            Assert.Equal(1.5, again.Zoom, 3);
            Assert.Equal(9, again.InitialPosition.PageIndex);
            var rect = second.Pages.Layout!.PageRect(9);
            Assert.InRange(second.Scroller.VerticalOffset, rect.Y + 0.2 * rect.Height, rect.Y + 0.3 * rect.Height);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    });

    [Fact]
    public void FitWidth_IsRememberedAsFitWidth_NotAsAFixedPercentage() => WpfTestApplication.Run(() =>
    {
        using var h = new PdfReaderHarness(PdfFixtures.NumberedPages(5));
        h.Open();
        h.ScrollToPage(2);
        Wait(h.Vm.CloseReaderAsync());
        var saved = Wait(h.State.GetAsync(h.Document.Id, h.Document.AssetFileName));
        Assert.NotNull(saved);
        Assert.Null(saved!.Zoom);
        Assert.Equal(2, saved.PageIndex);
    });

    [Fact]
    public void TheStateFile_HoldsOnlyAPosition_NotTextOrPaths() => WpfTestApplication.Run(() =>
    {
        using var h = new PdfReaderHarness(PdfFixtures.NumberedPages(5, "secret-word", 3));
        h.Open();
        h.ScrollToPage(3, 0.5);
        Wait(h.Vm.CloseReaderAsync());
        var json = File.ReadAllText(h.StatePath);
        using var document = JsonDocument.Parse(json);
        var entry = document.RootElement.GetProperty("documents").GetProperty(h.Document.Id.ToString("N"));
        Assert.Equal(h.Document.AssetFileName, entry.GetProperty("asset").GetString());
        Assert.Equal(3, entry.GetProperty("page").GetInt32());
        Assert.DoesNotContain("secret-word", json);
        Assert.DoesNotContain(h.Root.Replace("\\", "\\\\"), json);
        Assert.DoesNotContain("Lecture", json);
    });

    [Fact]
    public void ReadingNeverMarksTheNoteAsEdited() => WpfTestApplication.Run(() =>
    {
        using var h = new PdfReaderHarness(PdfFixtures.NumberedPages(10));
        var modified = h.Note.UpdatedAt;
        h.Open();
        h.ScrollToPage(5);
        h.Vm.ActiveReader!.ZoomIn();
        h.Drain();
        Wait(h.Vm.CloseReaderAsync());
        Assert.Equal(modified, h.Note.UpdatedAt);
        Assert.False(h.Vm.CanUndoDocumentOperation);
    });

    [Fact]
    public void DeletingTheDocumentsNote_ForgetsItsPosition() => WpfTestApplication.Run(() =>
    {
        using var h = new PdfReaderHarness(PdfFixtures.NumberedPages(6));
        h.Open();
        h.ScrollToPage(4);
        Wait(h.Vm.CloseReaderAsync());
        Assert.NotNull(Wait(h.State.GetAsync(h.Document.Id, h.Document.AssetFileName)));

        Wait(h.Vm.DeleteDocumentAsync(h.Document)); // removed: still undoable, the copy (and position) stay
        Assert.NotNull(Wait(h.State.GetAsync(h.Document.Id, h.Document.AssetFileName)));
        Wait(h.Vm.PrepareForExitAsync()); // undo history ends: the copy is deleted, and so is its position
        h.WaitUntil(() => !File.Exists(h.AssetPath));
        Assert.Null(Wait(h.State.GetAsync(h.Document.Id, h.Document.AssetFileName)));
    });

    [Fact]
    public void ADamagedStateFile_StartsOver_AndIsReplaced() => WpfTestApplication.Run(() =>
    {
        using var h = new PdfReaderHarness(PdfFixtures.NumberedPages(4));
        File.WriteAllText(h.StatePath, "{ not json");
        var reader = h.Open();
        Assert.Equal(0, reader.InitialPosition.PageIndex);
        h.ScrollToPage(2);
        Wait(h.Vm.CloseReaderAsync());
        using var document = JsonDocument.Parse(File.ReadAllText(h.StatePath));
        Assert.Equal(2, document.RootElement.GetProperty("documents").GetProperty(h.Document.Id.ToString("N")).GetProperty("page").GetInt32());
    });

    [Fact]
    public void UnknownPropertiesInTheStateFile_AreKept() => WpfTestApplication.Run(() =>
    {
        using var h = new PdfReaderHarness(PdfFixtures.NumberedPages(4));
        File.WriteAllText(h.StatePath, $$"""
            { "formatVersion": "1.3", "future": { "x": 1 },
              "documents": { "{{h.Document.Id:N}}": { "asset": "{{h.Document.AssetFileName}}", "page": 1, "offset": 0.5, "layout": "two-up" } } }
            """);
        var reader = h.Open();
        Assert.Equal(1, reader.InitialPosition.PageIndex);
        h.ScrollToPage(3);
        Wait(h.Vm.CloseReaderAsync());
        var json = File.ReadAllText(h.StatePath);
        Assert.Contains("\"future\"", json);
        Assert.Contains("two-up", json);
        Assert.Contains("1.3", json);
    });

    [Fact]
    public void APositionForAnotherCopy_IsIgnored() => WpfTestApplication.Run(() =>
    {
        using var h = new PdfReaderHarness(PdfFixtures.NumberedPages(8));
        Wait(h.State.SetAsync(h.Document.Id, "someone-elses.pdf", new PdfReadingPosition(6, 0.5, 2)));
        var reader = h.Open();
        Assert.Equal(0, reader.InitialPosition.PageIndex);
        Assert.True(reader.IsFitWidth);
    });

    [Fact]
    public void APositionPastTheEnd_OpensAtTheLastPage() => WpfTestApplication.Run(() =>
    {
        using var h = new PdfReaderHarness(PdfFixtures.NumberedPages(3));
        Wait(h.State.SetAsync(h.Document.Id, h.Document.AssetFileName, new PdfReadingPosition(50, 0.2, null)));
        var reader = h.Open();
        Assert.Equal(2, reader.InitialPosition.PageIndex);
    });
}
