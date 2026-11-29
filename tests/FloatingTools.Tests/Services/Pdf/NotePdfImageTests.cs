using System.IO;
using FloatingTools.App.Models;
using SkiaSharp;
using UglyToad.PdfPig.Content;
using static FloatingTools.Tests.Services.Pdf.PdfTestSupport;

namespace FloatingTools.Tests.Services.Pdf;

/// <summary>N8B: images are drawn from their source bytes, keep their aspect ratio, never grow, fit the content area and stay whole.</summary>
[Collection(PdfExportCollection.Name)]
public sealed class NotePdfImageTests : IDisposable
{
    private const double ContentWidth = A4Width - 2 * Margin;
    private const double ContentHeight = A4Height - 2 * Margin;
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"FloatingTools-pdf-images-{Guid.NewGuid():N}");

    public NotePdfImageTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private string Create(string name, int width, int height, SKEncodedImageFormat format = SKEncodedImageFormat.Png, bool transparent = false)
    {
        var path = Path.Combine(_directory, name);
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, transparent ? SKAlphaType.Premul : SKAlphaType.Opaque));
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(transparent ? SKColors.Transparent : new SKColor(0xB0, 0xC4, 0xDE));
            using var paint = new SKPaint { Color = new SKColor(0x8B, 0, 0), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = Math.Max(2, width / 50f) };
            canvas.DrawRect(width * 0.1f, height * 0.1f, width * 0.8f, height * 0.8f, paint);
            canvas.DrawLine(0, 0, width, height, paint);
        }

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(format, 90);
        File.WriteAllBytes(path, data.ToArray());
        return path;
    }

    private static ImageNoteBlock Block(string path, int width, int height, double displayWidth) => new()
    {
        AssetFileName = Path.GetFileName(path), AssetPath = path, NaturalWidth = width, NaturalHeight = height, DisplayWidth = displayWidth
    };

    private static IReadOnlyList<(Page Page, IPdfImage Image)> Images(UglyToad.PdfPig.PdfDocument document) =>
        Pages(document).SelectMany(page => page.GetImages().Select(image => (page, image))).ToList();

    // N15: a size the user chose is a share of the page, so the PDF does not depend on the panel
    // it was chosen in; an image saved without one is exported exactly as before.
    [Theory]
    [InlineData(150)] // chosen in a narrow panel
    [InlineData(420)] // the same share chosen in a wide one
    public void AChosenRelativeSize_IsThatShareOfThePdfPage_WhicheverPanelItWasChosenIn(double chosenWidth)
    {
        var path = Create("relative.png", 1600, 800);
        var block = Block(path, 1600, 800, chosenWidth);
        block.SetChosenWidth(chosenWidth, 0.5);

        using var document = Open(Export(Note("Image", block)));

        var (_, image) = Assert.Single(Images(document));
        Assert.Equal(ContentWidth / 2, image.BoundingBox.Width, 1);
        Assert.Equal(image.BoundingBox.Width / 2, image.BoundingBox.Height, 0.5);
    }

    [Fact]
    public void AnImageKeepsItsAspectRatioAndIsCentered_AtTheSizeNotesShowsIt()
    {
        var path = Create("wide.png", 400, 200);

        using var document = Open(Export(Note("Image", Text("Before"), Block(path, 400, 200, 300), Text("After"))));

        var (page, image) = Assert.Single(Images(document));
        Assert.Equal(300 * 0.75, image.BoundingBox.Width, 0.5);
        Assert.Equal(image.BoundingBox.Width / 2, image.BoundingBox.Height, 0.5);
        Assert.Equal(A4Width / 2, (image.BoundingBox.Left + image.BoundingBox.Right) / 2, 0.5);
        Assert.Equal(400, image.WidthInSamples);
        Assert.Equal(200, image.HeightInSamples);
        Assert.Equal(["Before", "After"], Lines(page).Select(line => line.Text));
    }

    [Fact]
    public void AnImageIsNeverEnlargedBeyondItsSource()
    {
        var path = Create("small.png", 100, 50);

        using var document = Open(Export(Note("Small", Block(path, 100, 50, 800))));

        var (_, image) = Assert.Single(Images(document));
        Assert.True(image.BoundingBox.Width <= 100 * 0.75 + 0.5, $"{image.BoundingBox.Width}");
        Assert.Equal(2, image.BoundingBox.Width / image.BoundingBox.Height, 2);
    }

    [Fact]
    public void ALargeImageFitsTheContentWidth()
    {
        var path = Create("large.png", 3000, 1000);

        using var document = Open(Export(Note("Large", Block(path, 3000, 1000, 2000))));

        var (_, image) = Assert.Single(Images(document));
        Assert.Equal(ContentWidth, image.BoundingBox.Width, 1);
        Assert.Equal(3, image.BoundingBox.Width / image.BoundingBox.Height, 2);
        Assert.InRange(image.BoundingBox.Left, Margin - 0.5, Margin + 0.5);
    }

    [Fact]
    public void ATallImageIsScaledToFitOnOnePage()
    {
        var path = Create("tall.png", 400, 4000);

        using var document = Open(Export(Note("Tall", Text("Above"), Block(path, 400, 4000, 400))));

        var (_, image) = Assert.Single(Images(document));
        Assert.True(image.BoundingBox.Height <= ContentHeight + 0.5, $"{image.BoundingBox.Height}");
        Assert.Equal(10, image.BoundingBox.Height / image.BoundingBox.Width, 2);
        Assert.InRange(image.BoundingBox.Bottom, Margin - 0.5, A4Height - Margin + 0.5);
    }

    [Fact]
    public void ImageBlocksStayWholeOnTheirPage()
    {
        var blocks = new List<NoteBlock>();
        for (var index = 0; index < 8; index++)
        {
            blocks.Add(Text($"Picture {index + 1}"));
            blocks.Add(Block(Create($"p{index}.png", 600, 450), 600, 450, 600));
        }

        using var document = Open(Export(Note("Pictures", [.. blocks])));

        Assert.True(document.NumberOfPages >= 3);
        var images = Images(document);
        Assert.Equal(8, images.Count);
        foreach (var (_, image) in images)
        {
            Assert.InRange(image.BoundingBox.Bottom, Margin - 0.5, A4Height - Margin);
            Assert.InRange(image.BoundingBox.Top, Margin, A4Height - Margin + 0.5);
            Assert.InRange(image.BoundingBox.Left, Margin - 0.5, A4Width - Margin + 0.5);
            Assert.InRange(image.BoundingBox.Right, Margin - 0.5, A4Width - Margin + 0.5);
        }
    }

    [Fact]
    public void ProseStaysVectorTextWhenImagesArePresent()
    {
        var path = Create("mix.png", 500, 300);

        using var document = Open(Export(Note("Mix", Text("A paragraph\nשורה בעברית"), Block(path, 500, 300, 400), Text("Closing text"))));

        var page = document.GetPage(1);
        Assert.Single(page.GetImages());
        Assert.NotEmpty(page.Letters);
        Assert.Equal(["A paragraph", "שורה בעברית", "Closing text"], Lines(page).Select(line => line.Text));
    }

    [Fact]
    public void AJpegSourceIsEmbeddedWithoutBeingReencoded()
    {
        var path = Create("photo.jpg", 640, 480, SKEncodedImageFormat.Jpeg);
        var original = File.ReadAllBytes(path);

        using var document = Open(Export(Note("Jpeg", Block(path, 640, 480, 640))));

        var (_, image) = Assert.Single(Images(document));
        Assert.Equal(original, image.RawMemory.ToArray());
    }

    [Fact]
    public void ATransparentPngKeepsItsTransparency()
    {
        var path = Create("alpha.png", 300, 200, SKEncodedImageFormat.Png, transparent: true);

        using var document = Open(Export(Note("Alpha", Block(path, 300, 200, 300))));

        var (_, image) = Assert.Single(Images(document));
        Assert.True(image.ImageDictionary.ContainsKey(UglyToad.PdfPig.Tokens.NameToken.Smask));
    }

    [Fact]
    public void AMissingImageIsAPlaceholderAndIsReported()
    {
        var note = Note("Missing", Text("Before"), Block(Path.Combine(_directory, "gone.png"), 100, 100, 100), Text("After"));

        var result = Export(note);

        Assert.True(result.HasMissingOrUnreadableImages);
        using var document = Open(result);
        Assert.Equal(["Before", "Image unavailable", "After"], Lines(document.GetPage(1)).Select(line => line.Text));
        Assert.Empty(document.GetPage(1).GetImages());
    }

    [Fact]
    public void AnUnreadableImageFileIsAPlaceholderAndIsReported()
    {
        var path = Path.Combine(_directory, "broken.png");
        File.WriteAllBytes(path, [1, 2, 3, 4, 5, 6, 7, 8]);

        var result = Export(Note("Broken", Block(path, 10, 10, 10)));

        Assert.True(result.HasMissingOrUnreadableImages);
        using var document = Open(result);
        Assert.Equal("Image unavailable", Assert.Single(Lines(document.GetPage(1))).Text);
    }

    [Fact]
    public void ExportingNeitherLocksNorChangesTheImageFile()
    {
        var path = Create("keep.png", 200, 100);
        var before = File.ReadAllBytes(path);

        Export(Note("Keep", Block(path, 200, 100, 200)));

        Assert.Equal(before, File.ReadAllBytes(path));
        File.Delete(path);
        Assert.False(File.Exists(path));
    }
}
