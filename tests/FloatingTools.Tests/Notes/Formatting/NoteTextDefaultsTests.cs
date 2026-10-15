using System.ComponentModel;
using FloatingTools.App.Notes.Formatting;

namespace FloatingTools.Tests.Notes.Formatting;

/// <summary>Sets the live Notes defaults for one test and always restores the built-in ones.</summary>
internal sealed class NotesDefaultsScope : IDisposable
{
    public NotesDefaultsScope(string family, double points, NoteParagraphAlignment alignment = NoteParagraphAlignment.Auto) =>
        Set(family, points, alignment);

    public void Set(string family, double points, NoteParagraphAlignment alignment = NoteParagraphAlignment.Auto) =>
        NotesTextDefaults.Shared.Apply(new NoteTextDefaults(family, points, alignment));

    public void Dispose() => NotesTextDefaults.Shared.Apply(NoteTextDefaults.BuiltIn);
}

/// <summary>N7: the Notes default values, their safe normalization, and the one live source.</summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NoteTextDefaultsTests
{
    [Fact]
    public void TheBuiltInDefaults_AreHowNotesLookedBefore()
    {
        Assert.Equal(new NoteTextDefaults("Segoe UI", 11.25, NoteParagraphAlignment.Auto), NoteTextDefaults.BuiltIn);
        Assert.Equal(15, NoteTextDefaults.BuiltIn.Dips, 6); // the Notes editor's 15 DIP
        Assert.True(NoteTextDefaults.BuiltIn.IsBuiltInFontFamily && NoteTextDefaults.BuiltIn.IsBuiltInSize);
    }

    [Theory]
    [InlineData(null, "Segoe UI")]
    [InlineData("", "Segoe UI")]
    [InlineData("  Georgia  ", "Georgia")]
    [InlineData(@"C:\Windows\Fonts\evil.ttf", "Segoe UI")]
    [InlineData("file:///C:/font.ttf#X", "Segoe UI")]
    [InlineData("Arial, Wingdings", "Segoe UI")]
    [InlineData("A Font That Is Not Installed", "A Font That Is Not Installed")] // drawn with the built-in font behind it
    public void FontNames_AreNamesOnly_ElseTheBuiltInFont(string? input, string expected) =>
        Assert.Equal(expected, NoteTextDefaults.Normalize(input, 12, NoteParagraphAlignment.Auto).FontFamily);

    [Theory]
    [InlineData(null, 11.25)]
    [InlineData(double.NaN, 11.25)]
    [InlineData(double.PositiveInfinity, 11.25)]
    [InlineData(0d, 11.25)]
    [InlineData(-4d, 11.25)]
    [InlineData(2d, 6)]
    [InlineData(500d, 72)]
    [InlineData(14d, 14)]
    [InlineData(13.3, 13.25)]
    [InlineData(11.25, 11.25)]
    public void Sizes_AreClampedToSixToSeventyTwoPoints_InQuarterPoints(double? input, double expected) =>
        Assert.Equal(expected, NoteTextDefaults.Normalize("Arial", input, NoteParagraphAlignment.Auto).Points);

    [Theory]
    [InlineData(NoteParagraphAlignment.Auto)]
    [InlineData(NoteParagraphAlignment.Left)]
    [InlineData(NoteParagraphAlignment.Center)]
    [InlineData(NoteParagraphAlignment.Right)]
    public void EveryAlignment_IsKept_AndAnUnknownOneIsAuto(NoteParagraphAlignment alignment)
    {
        Assert.Equal(alignment, NoteTextDefaults.Normalize("Arial", 12, alignment).Alignment);
        Assert.Equal(NoteParagraphAlignment.Auto, NoteTextDefaults.Normalize("Arial", 12, (NoteParagraphAlignment)42).Alignment);
    }

    [Fact]
    public void TheLiveSource_TellsOnlyWhatChanged_AndNothingForTheSameValues() => WpfTestApplication.Run(() =>
    {
        var shared = NotesTextDefaults.Shared;
        var heard = new List<string?>();
        PropertyChangedEventHandler listener = (_, e) => heard.Add(e.PropertyName);
        shared.PropertyChanged += listener;
        using var scope = new NotesDefaultsScope("Segoe UI", 11.25);
        try
        {
            scope.Set("Georgia", 11.25);
            Assert.Equal(["FontFamily", "Value"], heard);
            Assert.Equal("Georgia, Segoe UI", shared.FontFamily.Source); // a missing font falls back to the built-in one
            heard.Clear();

            scope.Set("Georgia", 14, NoteParagraphAlignment.Center);
            Assert.Equal(["FontSize", "Alignment", "Value"], heard);
            Assert.Equal(14 * 96d / 72d, shared.FontSize, 6);
            Assert.Equal(NoteParagraphAlignment.Center, shared.Alignment);
            heard.Clear();

            scope.Set("Georgia", 14, NoteParagraphAlignment.Center);
            Assert.Empty(heard);
        }
        finally
        {
            shared.PropertyChanged -= listener;
        }
    });
}
