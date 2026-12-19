using System.IO;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.MathInput;

namespace FloatingTools.Tests.Controls.NoteRichText;

/// <summary>
/// Removing a picture through the real editor: paragraphs it stood between stay apart, and a
/// line it was inserted into the middle of is one line again. (Notes pictures are always blocks
/// of their own; there is no picture inside a line of text.)
/// </summary>
public sealed partial class NotesRichEditorViewTests
{
    private static readonly byte[] Pixel = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    private static string Shape(Fixture f) => string.Join(" | ", f.Vm.ActiveBlocks.Select(block => block switch
    {
        TextNoteBlock text => text.Text,
        ImageNoteBlock => "[image]",
        _ => block.GetType().Name
    }));

    private static TResult Await<TResult>(Fixture f, Task<TResult> task)
    {
        Await(f, (Task)task);
        return task.Result;
    }

    private static void Await(Fixture f, Task task)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!task.IsCompleted && DateTime.UtcNow < until) f.Drain();
        Assert.True(task.IsCompletedSuccessfully, task.Exception?.ToString() ?? "timed out");
    }

    private static void History(Fixture f, FloatingTools.App.Notes.NotesHistoryAction action)
    {
        Await(f, f.View.ExecuteDocumentHistoryAsync(action));
        f.Drain();
    }

    private static void DeleteOnlyImage(Fixture f)
    {
        f.Vm.SelectImage(f.Vm.ActiveBlocks.OfType<ImageNoteBlock>().Single());
        Await(f, f.Vm.DeleteSelectedImageAsync());
        f.Drain();
    }

    [Theory]
    [InlineData("first", "second")]
    [InlineData("ראשון", "שני")]
    public void TextAddedAboveAPicture_StaysItsOwnParagraph_WhenThePictureGoes_AndThroughUndoRedo(string above, string below)
        => Run(f =>
        {
            // A picture pasted at the top of a paragraph, then a line written above it.
            f.Editor(f.First).CaretIndex = 0;
            Await(f, f.Vm.InsertClipboardImageAsync(f.First, 0, 0, Pixel, 300));
            f.Drain();
            var added = Await(f, f.Vm.InsertTextBlockBeforeAsync(f.Vm.ActiveBlocks.OfType<ImageNoteBlock>().Single()))!;
            f.Drain();
            f.Editor(added).InsertSpans(InlineMathText.Parse(above).ToList());
            f.Drain();
            Assert.Equal($"{above} | [image] | {below}", Shape(f));

            DeleteOnlyImage(f);
            Assert.Equal($"{above} | {below}", Shape(f));
            Assert.Equal([above, below], f.Vm.ActiveBlocks.OfType<TextNoteBlock>().Select(block => f.Editor(block).Text));

            History(f, FloatingTools.App.Notes.NotesHistoryAction.DocumentUndo);
            Assert.Equal($"{above} | [image] | {below}", Shape(f));
            History(f, FloatingTools.App.Notes.NotesHistoryAction.DocumentRedo);
            Assert.Equal($"{above} | {below}", Shape(f));
        }, true, new TextNoteBlock { Text = below });

    [Theory]
    [InlineData("p1\np2", 2, "p1 | p2")]
    [InlineData("p1\np2", 3, "p1 | p2")]
    [InlineData("שלום\nעולם", 4, "שלום | עולם")]
    [InlineData("שלום\nworld", 5, "שלום | world")]
    [InlineData("Hello world", 6, "Hello world")]
    [InlineData("שלום עולם", 5, "שלום עולם")]
    public void APictureRemoved_LeavesParagraphsAsTheyWere_AndALineItSplitWhole(string text, int caret, string expected)
        => Run(f =>
        {
            Await(f, f.Vm.InsertClipboardImageAsync(f.First, caret, 0, Pixel, 300));
            f.Drain();
            var split = Shape(f);

            DeleteOnlyImage(f);
            Assert.Equal(expected, Shape(f));

            History(f, FloatingTools.App.Notes.NotesHistoryAction.DocumentUndo);
            Assert.Equal(split, Shape(f));
            History(f, FloatingTools.App.Notes.NotesHistoryAction.DocumentRedo);
            Assert.Equal(expected, Shape(f));
        }, true, new TextNoteBlock { Text = text });
}
