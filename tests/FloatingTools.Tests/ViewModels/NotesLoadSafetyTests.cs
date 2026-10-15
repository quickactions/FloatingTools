using System.IO;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.ViewModels;

namespace FloatingTools.Tests.ViewModels;

/// <summary>
/// A notes file this build cannot read (malformed JSON, or a known block that breaks its
/// contract) must never be replaced by an empty collection.
/// </summary>
public sealed class NotesLoadSafetyTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(), "FloatingTools.Tests", Guid.NewGuid().ToString("N"));

    private const string FutureBlockNotes = """
        {
          "notes": [
            {
              "id": "6f1c2c8e-8c39-4d43-9a3e-1b1c2d3e4f50",
              "title": "Written by a newer build",
              "blocks": [
                { "$type": "text", "id": "1a2b3c4d-0000-4000-8000-000000000001", "text": "Before" },
                { "$type": "futureBlock", "id": "1a2b3c4d-0000-4000-8000-000000000002", "source": "x^2" },
                { "$type": "text", "id": "1a2b3c4d-0000-4000-8000-000000000003", "text": "After" }
              ]
            }
          ],
          "lastOpenedNoteId": "6f1c2c8e-8c39-4d43-9a3e-1b1c2d3e4f50"
        }
        """;

    [Fact]
    public async Task MalformedKnownBlock_InitializeReportsFailureAndNeverOverwritesTheFile()
    {
        // A KNOWN block that breaks its own contract is malformed (an unknown block type is
        // not: it loads and is kept, see NotesTolerantPersistenceTests).
        var path = await WriteNotesAsync(FutureBlockNotes.Replace("\"$type\": \"futureBlock\"", "\"$type\": \"text\"").Replace("\"source\": \"x^2\"", "\"text\": 42"));
        var original = await File.ReadAllBytesAsync(path);
        var vm = new NotesToolViewModel(new JsonNotesStore(path), TimeSpan.FromMilliseconds(1));

        await vm.InitializeAsync();

        Assert.True(vm.HasLoadFailure);
        Assert.NotNull(vm.LoadFailure!.PreservedCopyPath);
        Assert.Equal(original, await File.ReadAllBytesAsync(path));

        // Ordinary use of the (empty) session afterwards still never writes.
        vm.ActiveBlocks.OfType<TextNoteBlock>().First().Text = "typed after the failure";
        await vm.NewNoteCommand.ExecuteAsync(null);
        await vm.LeaveAsync();
        await Task.Delay(50);

        Assert.Equal(original, await File.ReadAllBytesAsync(path));
        Assert.Equal(original, await File.ReadAllBytesAsync(vm.LoadFailure.PreservedCopyPath!));
    }

    [Fact]
    public async Task MissingFile_IsNoNotesYetAndSavesNormally()
    {
        var path = Path.Combine(_directory, "notes.json");
        var vm = new NotesToolViewModel(new JsonNotesStore(path), TimeSpan.FromHours(1));

        await vm.InitializeAsync();

        Assert.False(vm.HasLoadFailure);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task BlankFile_IsALegitimateEmptyCollectionAndSavesNormally()
    {
        var path = await WriteNotesAsync(" ");
        var vm = new NotesToolViewModel(new JsonNotesStore(path), TimeSpan.FromHours(1));

        await vm.InitializeAsync();

        Assert.False(vm.HasLoadFailure);
        Assert.Contains("\"notes\"", await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task ValidFile_LoadsExactlyAsBefore()
    {
        var path = await WriteNotesAsync(FutureBlockNotes.Replace("futureBlock", "text").Replace("\"source\": \"x^2\"", "\"text\": \"Middle\""));
        var vm = new NotesToolViewModel(new JsonNotesStore(path), TimeSpan.FromHours(1));

        await vm.InitializeAsync();

        Assert.False(vm.HasLoadFailure);
        // An automatic title is derived from the content on load (the adjacent text blocks join).
        Assert.Equal("BeforeMiddleAfter", vm.ActiveNote!.Title);
        Assert.Contains("Middle", string.Concat(vm.ActiveBlocks.OfType<TextNoteBlock>().Select(block => block.Text)));
    }

    private async Task<string> WriteNotesAsync(string json)
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "notes.json");
        await File.WriteAllTextAsync(path, json);
        return path;
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
