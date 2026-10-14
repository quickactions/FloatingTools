using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Models;
using FloatingTools.Tests.Controls.NoteRichText;

namespace FloatingTools.Tests.Views;

/// <summary>
/// N1 in the Notes view: an unknown block shows a quiet, readable compatibility card between
/// its neighbours in both editors and themes, survives navigation and layout, and a newer
/// major format shows an accessible read-only notice with nothing editable.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NotesCompatibilityViewTests
{
    private static UnknownNoteBlock Unknown(string type = "documentV9") =>
        new(JsonDocument.Parse($$"""{ "$type": "{{type}}", "id": "{{Guid.NewGuid()}}", "secret": "never shown" }""").RootElement);

    private static NoteBlock[] TextUnknownText() =>
        [new TextNoteBlock { Text = "Before" }, Unknown(), new TextNoteBlock { Text = "After", PreserveBoundaryBefore = true }];

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    private static TextBlock Card(NotesRichEditorViewTests.Fixture fixture) =>
        Descendants(fixture.View).OfType<TextBlock>().Single(text => text.Name == "UnknownBlockText");

    [Theory]
    [InlineData("Light", false)]
    [InlineData("Light", true)]
    [InlineData("Dark", false)]
    [InlineData("Dark", true)]
    public void AnUnknownBlock_ShowsAReadableCardBetweenItsNeighbours(string theme, bool rich) =>
        WpfTestApplication.RunInTheme(theme, () =>
        {
            using var fixture = new NotesRichEditorViewTests.Fixture(TextUnknownText(), rich, 420);

            var card = Card(fixture);
            Assert.True(card.IsVisible);
            Assert.Equal("This content was created by a newer version of FloatingTools.", card.Text);
            Assert.Contains("newer version of FloatingTools", AutomationProperties.GetName(card));
            Assert.DoesNotContain(Descendants(fixture.View).OfType<TextBlock>(), text => text.Text.Contains("never shown"));
            // Notes paper ink on the white card, whatever the app theme.
            Assert.Equal(Color.FromRgb(0x20, 0x21, 0x24), Assert.IsType<SolidColorBrush>(card.Foreground).Color);
            var surface = Assert.IsType<Border>(Descendants(fixture.View).OfType<Border>().Single(border => border.Name == "UnknownBlockCard"));
            Assert.Equal(Colors.White, Assert.IsType<SolidColorBrush>(surface.Background).Color);

            // Between the two text editors, each still the right kind of editor.
            var editors = fixture.TextEditors().ToList();
            Assert.Equal(2, editors.Count);
            Assert.All(editors, editor => Assert.Equal(rich, editor is NoteRichTextEditor));
            double Top(FrameworkElement element) => element.TranslatePoint(new Point(), fixture.View).Y;
            Assert.True(Top(editors[0]) + editors[0].ActualHeight <= Top(surface) + 0.5);
            Assert.True(Top(surface) + surface.ActualHeight <= Top(editors[1]) + 0.5);
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheCard_SurvivesTypingNavigationAndLayoutChanges(bool rich) => WpfTestApplication.Run(() =>
    {
        using var fixture = new NotesRichEditorViewTests.Fixture(TextUnknownText(), rich, 420);
        var note = fixture.Vm.ActiveNote!;
        var unknown = note.Blocks[1];

        var first = fixture.TextEditors().First();
        fixture.Window.Activate();
        first.Focus();
        fixture.Drain();
        fixture.Type(first, "typed ");
        Assert.Contains("Before", ((TextNoteBlock)note.Blocks[0]).Text);
        Assert.Contains("typed", ((TextNoteBlock)note.Blocks[0]).Text); // the neighbour really was edited
        fixture.Vm.NewNoteCommand.Execute(null);
        fixture.Drain();
        fixture.Vm.SelectNoteCommand.Execute(note);
        fixture.Drain();
        fixture.Window.Width = 300;
        fixture.Drain();
        fixture.Window.Width = 520;
        fixture.Drain();

        Assert.Same(unknown, note.Blocks[1]);
        Assert.Equal(3, note.Blocks.Count);
        Assert.True(Card(fixture).IsVisible);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ANewerMajorFormat_ShowsAnAccessibleReadOnlyNotice_AndNothingIsEditable(bool rich) => WpfTestApplication.Run(() =>
    {
        using var fixture = new NotesRichEditorViewTests.Fixture(TextUnknownText(), rich, 420, readOnlyFutureFormat: true);

        var notice = (TextBlock)fixture.View.FindName("NotesReadOnlyNotice");
        Assert.True(notice.IsVisible);
        Assert.Contains("newer version of FloatingTools", notice.Text);
        Assert.Contains("Read-only", AutomationProperties.GetName(notice));
        Assert.False(((TextBlock)fixture.View.FindName("NotesLoadFailureNotice")).IsVisible);

        var editors = fixture.TextEditors().ToList();
        Assert.All(editors, editor => Assert.True(((TextBoxBase)editor).IsReadOnly));
        Assert.All(Descendants(fixture.View).OfType<Button>().Where(button =>
                button.ToolTip as string is "New note (Ctrl+N)" or "Temporary note (Ctrl+Shift+N)"),
            button => Assert.False(button.IsEnabled));

        var before = ((TextNoteBlock)fixture.Vm.ActiveNote!.Blocks[0]).Text;
        fixture.Type(editors[0], "x");
        Assert.Equal(before, ((TextNoteBlock)fixture.Vm.ActiveNote!.Blocks[0]).Text);
        Assert.True(Card(fixture).IsVisible);
    });

    [Fact]
    public void AnOrdinaryFile_ShowsNoReadOnlyNotice() => WpfTestApplication.Run(() =>
    {
        using var fixture = new NotesRichEditorViewTests.Fixture(TextUnknownText(), rich: true, 420);
        Assert.False(((TextBlock)fixture.View.FindName("NotesReadOnlyNotice")).IsVisible);
        Assert.All(fixture.TextEditors(), editor => Assert.False(((TextBoxBase)editor).IsReadOnly));
    });
}
