using FloatingTools.App.Services;

namespace FloatingTools.Tests.Services;

/// <summary>
/// N7: a note's title is now any first line (up to 60 characters) or a manual title (up to
/// 80), so it is made a safe Windows file name before it is offered for export.
/// </summary>
public sealed class NoteExportFileNameTests
{
    [Theory]
    [InlineData("Shopping list", "Shopping list")]
    [InlineData("פגישה עם דנה", "פגישה עם דנה")]
    [InlineData("a/b: c*d?\"e\"<f>|g\\h", "a_b_ c_d__e__f__g_h")]
    [InlineData("  padded title  ", "padded title")]
    [InlineData("Ends with dots...", "Ends with dots")]
    [InlineData("Price 5$ and x^2", "Price 5$ and x^2")]
    [InlineData("Tab\there", "Tab_here")]
    public void ATitle_BecomesASafeFileName(string title, string expected) =>
        Assert.Equal(expected, WindowsNoteExportService.SanitizeFileName(title));

    [Theory]
    [InlineData("CON")]
    [InlineData("nul")]
    [InlineData("Aux")]
    [InlineData("COM1")]
    [InlineData("lpt9")]
    [InlineData("PRN")]
    public void AWindowsDeviceName_IsNeverUsedAsIs(string title) =>
        Assert.Equal(title + "_", WindowsNoteExportService.SanitizeFileName(title));

    [Theory]
    [InlineData("CONSOLE notes")]
    [InlineData("COM10")]
    [InlineData("nul pointer")]
    public void ANameThatOnlyStartsLikeADevice_IsKept(string title) =>
        Assert.Equal(title, WindowsNoteExportService.SanitizeFileName(title));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("...")]
    public void NothingUsable_IsUntitledNote(string title) =>
        Assert.Equal("Untitled note", WindowsNoteExportService.SanitizeFileName(title));

    [Fact]
    public void TheLongestManualTitle_StaysAShortFileName()
    {
        var name = WindowsNoteExportService.SanitizeFileName(new string('x', NoteTitleGenerator.MaximumManualTitleLength));
        Assert.True(name.Length + ".docx".Length < 255);
        Assert.DoesNotContain(Path.GetInvalidFileNameChars(), name.Contains);
    }
}
