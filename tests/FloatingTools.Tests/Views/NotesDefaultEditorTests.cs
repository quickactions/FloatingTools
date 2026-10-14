using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FloatingTools.App.Controls;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Models;
using FloatingTools.App.Notes;
using FloatingTools.App.Services;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;
using FloatingTools.Tests.Controls.NoteRichText;
using Xunit.Abstractions;

namespace FloatingTools.Tests.Views;

/// <summary>
/// N4: the product Notes view, with NO editor pinned anywhere, edits text with the rich text editor.
/// Every test here builds the view without NoteEditorFeatures.SetUseRichTextEditor (rich: null), so it
/// exercises the path users get; only the fallback test pins the legacy editor, explicitly.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NotesDefaultEditorTests(ITestOutputHelper output)
{
    private static void Default(NoteBlock[] blocks, Action<NotesRichEditorViewTests.Fixture> test, double width = 380) =>
        WpfTestApplication.Run(() =>
        {
            using var fixture = new NotesRichEditorViewTests.Fixture(blocks, rich: null, width);
            AssertDefaultIsUnpinned(fixture.View);
            test(fixture);
        });

    private static void AssertDefaultIsUnpinned(NotesToolView view)
    {
        Assert.Equal(DependencyProperty.UnsetValue, view.ReadLocalValue(NoteEditorFeatures.UseRichTextEditorProperty));
        Assert.True(NoteEditorFeatures.GetUseRichTextEditor(view));
    }

    private static List<NoteRichTextEditor> RichEditors(NotesRichEditorViewTests.Fixture fixture) =>
        fixture.TextEditors().Select(editor => Assert.IsType<NoteRichTextEditor>(editor)).ToList();

    // ------------------------------------------------------------------ the default and the fallback

    [Fact]
    public void DefaultView_HostsTheRichEditorForEveryTextBlockAndNoTextBoxEditor() => Default(
        [
            new TextNoteBlock { Text = "first" },
            new FormulaNoteBlock { Source = @"\frac{a}{b}" },
            new TextNoteBlock { Text = "second", PreserveBoundaryBefore = true },
            new ImageNoteBlock { AssetFileName = "missing.png" },
            new TextNoteBlock { Text = "third" }
        ],
        f =>
        {
            Assert.Equal(3, RichEditors(f).Count);
            Assert.Empty(f.TextEditors().OfType<NoteDirectionalTextBox>());
            Assert.Equal(["first", "second", "third"], RichEditors(f).Select(editor => editor.Text));
        });

    [Fact]
    public void LegacyFallback_IsStillAWorkingTextBoxEditorWhenExplicitlySelected() => WpfTestApplication.Run(() =>
    {
        using var f = new NotesRichEditorViewTests.Fixture([new TextNoteBlock { Text = "legacy" }], rich: false, 380);
        var editor = Assert.IsType<NoteDirectionalTextBox>(f.TextEditors().Single());
        Assert.Empty(f.TextEditors().OfType<NoteRichTextEditor>());
        f.Window.Activate();
        editor.Focus();
        editor.CaretIndex = editor.Text.Length;
        f.Type(editor, " ok");
        Assert.Equal("legacy ok", f.First.Text);
    });

    // ------------------------------------------------------------------ text and undo

    [Fact]
    public void Text_TypeDeleteMultilineSelectionAndCaret() => Default([new TextNoteBlock { Text = "abc" }], f =>
    {
        var editor = RichEditors(f).Single();
        f.FocusEditor(editor);
        editor.CaretIndex = 3;
        f.Type(editor, "def");
        Assert.Equal("abcdef", f.First.Text);
        Assert.Equal(6, editor.CaretIndex);

        f.Key(editor, Key.Back);
        Assert.Equal("abcde", f.First.Text);

        EditingCommands.EnterParagraphBreak.Execute(null, editor);
        f.Drain();
        f.Type(editor, "second line");
        // A paragraph break is saved as CRLF, as the TextBox editor saved Enter.
        Assert.Equal("abcde\r\nsecond line", f.First.Text);

        editor.Select(0, 3);
        f.Drain();
        Assert.Equal((0, 3), (editor.SelectionStart, editor.SelectionLength));
        f.Type(editor, "X");
        Assert.Equal("Xde\r\nsecond line", f.First.Text);
        Assert.Equal(1, editor.CaretIndex);
    });

    [Fact]
    public void Undo_GroupsTypingAndRedoRestoresIt() => Default([new TextNoteBlock { Text = "start" }], f =>
    {
        var editor = RichEditors(f).Single();
        f.FocusEditor(editor);
        editor.CaretIndex = 5;
        f.Type(editor, " typed words");
        Assert.Equal("start typed words", f.First.Text);
        Assert.Equal(NotesHistoryAction.NativeUndo, f.View.ResolveHistoryShortcut(Key.Z, ModifierKeys.Control));

        ApplicationCommands.Undo.Execute(null, editor);
        f.Drain();
        Assert.Equal("start", f.First.Text);

        ApplicationCommands.Redo.Execute(null, editor);
        f.Drain();
        Assert.Equal("start typed words", f.First.Text);
    });

    [Fact]
    public void Undo_CrossBlockDeletionIsADocumentStep() => Default(
        [new TextNoteBlock { Text = "keep" }, new ImageNoteBlock { AssetFileName = "missing.png" }, new TextNoteBlock { Text = "after" }],
        f =>
        {
            var image = f.Vm.ActiveBlocks.OfType<ImageNoteBlock>().Single();
            f.Vm.SelectImage(image);
            f.Vm.DeleteSelectedImageAsync().GetAwaiter().GetResult();
            f.Drain();
            Assert.DoesNotContain(f.Vm.ActiveBlocks, block => block is ImageNoteBlock);

            f.View.ExecuteDocumentHistoryAsync(NotesHistoryAction.DocumentUndo).GetAwaiter().GetResult();
            f.Drain();
            Assert.Contains(f.Vm.ActiveBlocks, block => block is ImageNoteBlock);
            Assert.All(f.TextEditors(), editor => Assert.IsType<NoteRichTextEditor>(editor));
        });

    // ------------------------------------------------------------------ inline formulas

    [Fact]
    public void InlineFormulas_ExistingRenderShorthandAndLatexConvertAndTheInspectorCommitsAndCancels() =>
        Default([new TextNoteBlock { Text = "area $x^{2}$ " }], f =>
        {
            var editor = RichEditors(f).Single();
            Assert.Equal("x^{2}", editor.FormulaElements.Single().Latex);

            f.FocusEditor(editor);
            editor.CaretIndex = editor.Text.Length;
            f.Type(editor, "sqrt9");
            f.Key(editor, Key.Space); // a word converts on the Space key, as typed
            Assert.Equal(2, editor.FormulaElements.Count());
            Assert.Contains(f.First.MathInputs!, input => input.Input == "sqrt9" && input.Latex == @"\sqrt{9}");

            f.Type(editor, @"$\frac{a}{b}$");
            Assert.Equal(3, editor.FormulaElements.Count());
            Assert.Equal(@"\frac{a}{b}", editor.FormulaElements.Last().Latex);

            var first = editor.FormulaElements.First();
            editor.OpenFormulaInspector(first);
            f.Drain();
            var inspector = editor.FormulaInspector;
            Assert.True(inspector.IsOpen);
            inspector.Field.Text = "y^{3}";
            Assert.True(inspector.Commit(refocus: true));
            f.Drain();
            Assert.Equal("y^{3}", editor.FormulaElements.First().Latex);
            Assert.Contains("$y^{3}$", f.First.Text);

            editor.OpenFormulaInspector(editor.FormulaElements.First());
            f.Drain();
            inspector.Field.Text = "discarded";
            inspector.Cancel(refocus: true);
            f.Drain();
            Assert.False(inspector.IsOpen);
            Assert.Equal("y^{3}", editor.FormulaElements.First().Latex);
        });

    // ------------------------------------------------------------------ images, capture, links

    [Fact]
    public void Images_ExistingBlockShowsAndCaptureSplitsTheRichTextAtTheCaret() => Default(
        [new TextNoteBlock { Text = "before after" }, new ImageNoteBlock { AssetFileName = "missing.png", Title = "Old" }],
        f =>
        {
            Assert.Single(f.Vm.ActiveBlocks.OfType<ImageNoteBlock>());
            var editor = RichEditors(f).First();
            f.FocusEditor(editor);
            editor.CaretIndex = "before".Length;

            var image = f.Capture(new NotesImageInsertionTarget.Text(f.First, editor.SelectionStart, editor.SelectionLength));

            Assert.NotNull(image);
            var blocks = f.Vm.ActiveBlocks.ToList();
            var index = blocks.IndexOf(image);
            Assert.Equal("before", Assert.IsType<TextNoteBlock>(blocks[index - 1]).Text);
            Assert.Equal(" after", Assert.IsType<TextNoteBlock>(blocks[index + 1]).Text.TrimEnd());
            Assert.All(f.TextEditors(), text => Assert.IsType<NoteRichTextEditor>(text));
        });

    [Fact]
    public void Links_ExistingLinkListRendersBesideRichText() => Default(
        [
            new TextNoteBlock { Text = "see" },
            new LinkListNoteBlock { Items = [new NoteLinkItem { Url = "https://example.com", DisplayName = "Example" }] },
            new TextNoteBlock { Text = "after", PreserveBoundaryBefore = true }
        ],
        f =>
        {
            var links = Descendants(f.View).OfType<LinkListBlockControl>().Single();
            Assert.True(links.IsVisible);
            Assert.Contains(Descendants(links).OfType<TextBlock>(), text => text.Text == "Example");
            Assert.Equal(2, RichEditors(f).Count);
        });

    // ------------------------------------------------------------------ direction and layout

    [Theory]
    [InlineData("שלום עולם", FlowDirection.RightToLeft)]
    [InlineData("Hello world", FlowDirection.LeftToRight)]
    [InlineData("שלום world", FlowDirection.RightToLeft)]
    [InlineData("Hello עולם", FlowDirection.LeftToRight)]
    public void Direction_FollowsTheFirstStrongCharacter(string text, FlowDirection expected) =>
        Default([new TextNoteBlock { Text = text }], f => Assert.Equal(expected, RichEditors(f).Single().FlowDirection));

    [Theory]
    [InlineData(340, false)]
    [InlineData(340, true)]
    [InlineData(720, false)]
    [InlineData(720, true)]
    public void Layout_SideTopStandardLargeAndResizeKeepTheEditorInsideThePage(int width, bool topDocked) => Default(
        [new TextNoteBlock { Text = string.Join(" ", Enumerable.Repeat("words $x_{1}$ שלום", 40)) }],
        f =>
        {
            f.Window.Width = width;
            f.View.SetTopDocked(topDocked);
            f.Drain();
            var editor = RichEditors(f).Single();
            var left = editor.TranslatePoint(new Point(), f.Scroll).X;
            Assert.True(left >= 0);
            Assert.True(left + editor.ActualWidth <= f.Scroll.ViewportWidth + 0.5);
            Assert.Equal(0, f.Scroll.ScrollableWidth);

            f.Window.Width = width == 340 ? 520 : 400;
            f.Drain();
            Assert.Equal(0, f.Scroll.ScrollableWidth);
            Assert.True(editor.TranslatePoint(new Point(editor.ActualWidth, 0), f.Scroll).X <= f.Scroll.ViewportWidth + 0.5);
            Assert.Equal(40, editor.FormulaElements.Count());
        }, width);

    // ------------------------------------------------------------------ persistence and N1

    [Fact]
    public void Persistence_TypedRichTextAndOriginalInputsSaveAndReloadThroughTheJsonStore() => WpfTestApplication.Run(() =>
    {
        var directory = Path.Combine(Path.GetTempPath(), $"notes-default-editor-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "notes.json");
            var block = new TextNoteBlock { Text = "saved" };
            block.ExtensionData = new() { ["futureProperty"] = JsonDocument.Parse("\"kept\"").RootElement.Clone() };
            var note = new NoteDocument { Id = Guid.NewGuid(), Title = "Persisted", CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow, Blocks = new ObservableCollection<NoteBlock>([block]) };
            Wait(new JsonNotesStore(path).SaveAsync(new NotesStorageState { Notes = [note], LastOpenedNoteId = note.Id }));

            var (vm, view, window) = Open(path, note.Id);
            try
            {
                AssertDefaultIsUnpinned(view);
                var editor = Descendants(view).OfType<NoteRichTextEditor>().Single();
                window.Activate();
                editor.Focus();
                editor.CaretIndex = editor.Text.Length;
                var source = PresentationSource.FromVisual(editor)!;
                foreach (var character in " sqrt9 done")
                {
                    // A word converts on the Space key, as typed; other characters arrive as text input.
                    if (character == ' ')
                        InputManager.Current.ProcessInput(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Space) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                    else
                        TextCompositionManager.StartComposition(new TextComposition(InputManager.Current, editor, character.ToString()));
                    Drain(window);
                }
                Wait(vm.SaveNowAsync());
            }
            finally
            {
                window.Close();
            }

            var (reloadedVm, reloadedView, reloadedWindow) = Open(path, note.Id);
            try
            {
                var reloaded = reloadedVm.ActiveBlocks.OfType<TextNoteBlock>().Single();
                Assert.Equal(@"saved $\sqrt{9}$ done", reloaded.Text);
                Assert.Contains(reloaded.MathInputs!, input => input.Input == "sqrt9");
                Assert.Equal("kept", reloaded.ExtensionData!["futureProperty"].GetString());
                var editor = Descendants(reloadedView).OfType<NoteRichTextEditor>().Single();
                Assert.Equal("sqrt9", editor.FormulaElements.Single().Input!.Input);
            }
            finally
            {
                reloadedWindow.Close();
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    });

    [Fact]
    public void N1_UnknownBlockCardSitsBetweenRichEditors() => Default(
        [
            new TextNoteBlock { Text = "Before" },
            new UnknownNoteBlock(JsonDocument.Parse($$"""{ "$type": "documentV9", "id": "{{Guid.NewGuid()}}" }""").RootElement),
            new TextNoteBlock { Text = "After", PreserveBoundaryBefore = true }
        ],
        f =>
        {
            Assert.Single(Descendants(f.View).OfType<TextBlock>(), text => text.Name == "UnknownBlockText" && text.IsVisible);
            Assert.Equal(["Before", "After"], RichEditors(f).Select(editor => editor.Text));
        });

    [Fact]
    public void N1_NewerMajorFormatMakesTheRichEditorReadOnly() => WpfTestApplication.Run(() =>
    {
        using var f = new NotesRichEditorViewTests.Fixture([new TextNoteBlock { Text = "locked" }], rich: null, 380, readOnlyFutureFormat: true);
        AssertDefaultIsUnpinned(f.View);
        var editor = Assert.IsType<NoteRichTextEditor>(f.TextEditors().Single());
        Assert.True(editor.IsReadOnly);
        f.Window.Activate();
        editor.Focus();
        f.Type(editor, "x");
        Assert.Equal("locked", f.First.Text);
    });

    // ------------------------------------------------------------------ the production shell

    [Fact]
    public void PanelWindow_DefaultNotesHostIsTheRichEditor() =>
        PanelVisibilityRuntimeTests.AssertDefaultPanelNotesUseTheRichEditor();

    // ------------------------------------------------------------------ performance on the default path

    [Fact]
    public void Performance_DefaultEditorOpenSwitchTypeAndScrollAgainstTheLegacyFallback()
    {
        var rich = MeasureNotes(rich: null);
        var legacy = MeasureNotes(rich: false);
        output.WriteLine($"default (rich): open {rich.Open} ms, switch {rich.Switch} ms, {rich.Key:0.0} ms/key, scroll {rich.Scroll:0.0} ms/step");
        output.WriteLine($"legacy fallback: open {legacy.Open} ms, switch {legacy.Switch} ms, {legacy.Key:0.0} ms/key, scroll {legacy.Scroll:0.0} ms/step");

        // Busy machines slow both alike, so each budget also allows a multiple of the legacy cost.
        Assert.InRange(rich.Open, 0, Math.Max(2500, legacy.Open * 4));
        Assert.InRange(rich.Switch, 0, Math.Max(1500, legacy.Switch * 4));
        Assert.InRange(rich.Key, 0, Math.Max(40, legacy.Key * 3));
        Assert.InRange(rich.Scroll, 0, Math.Max(150, legacy.Scroll * 3));
    }

    private static (long Open, long Switch, double Key, double Scroll) MeasureNotes(bool? rich)
    {
        var result = (0L, 0L, 0.0, 0.0);
        WpfTestApplication.Run(() =>
        {
            var longText = string.Join("\n", Enumerable.Range(0, 120).Select(i => $"Line {i}: ordinary note text שורה בעברית that wraps in the panel."));
            var open = System.Diagnostics.Stopwatch.StartNew();
            using var f = new NotesRichEditorViewTests.Fixture([new TextNoteBlock { Text = longText }], rich, 380);
            open.Stop();
            if (rich is null) AssertDefaultIsUnpinned(f.View);

            var other = new NoteDocument { Title = "Other", Blocks = new ObservableCollection<NoteBlock>([new TextNoteBlock { Text = longText + " other" }]) };
            var original = f.Vm.ActiveNote!;
            f.Vm.Notes.Add(other);
            var switching = System.Diagnostics.Stopwatch.StartNew();
            f.Vm.SelectNoteCommand.ExecuteAsync(other).GetAwaiter().GetResult();
            f.Drain();
            f.Vm.SelectNoteCommand.ExecuteAsync(original).GetAwaiter().GetResult();
            f.Drain();
            switching.Stop();
            Assert.Same(original, f.Vm.ActiveNote);

            var editor = f.TextEditors().Single();
            f.Window.Activate();
            editor.Focus();
            f.Drain();
            ((INoteTextEditor)editor).CaretIndex = longText.Length / 2;
            f.Type(editor, "w"); // JIT warm-up
            var typing = System.Diagnostics.Stopwatch.StartNew();
            f.Type(editor, "abcdefghij");
            typing.Stop();

            var scrolling = System.Diagnostics.Stopwatch.StartNew();
            for (var i = 0; i < 10; i++)
            {
                f.Scroll.ScrollToVerticalOffset(f.Scroll.VerticalOffset + 200);
                f.Drain();
            }
            scrolling.Stop();
            result = (open.ElapsedMilliseconds, switching.ElapsedMilliseconds / 2, typing.Elapsed.TotalMilliseconds / 10, scrolling.Elapsed.TotalMilliseconds / 10);
        });
        return result;
    }

    // ------------------------------------------------------------------ helpers

    private static (NotesToolViewModel Vm, NotesToolView View, Window Window) Open(string path, Guid noteId)
    {
        var vm = new NotesToolViewModel(new JsonNotesStore(path), TimeSpan.FromHours(1));
        Wait(vm.InitializeAsync());
        // This test is about the saved note, whatever note startup would show.
        Wait(vm.SelectNoteCommand.ExecuteAsync(vm.Notes.Single(note => note.Id == noteId)));
        var view = new NotesToolView { DataContext = vm };
        var window = new Window { Content = view, Width = 380, Height = 420, Left = -10000, Top = -10000,
            WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false };
        window.Show();
        Drain(window);
        return (vm, view, window);
    }

    /// <summary>Real file I/O continues on this dispatcher, so pump it instead of blocking on the task.</summary>
    private static void Wait(Task task)
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        _ = task.ContinueWith(_ => dispatcher.BeginInvoke(new Action(() => frame.Continue = false)), TaskScheduler.Default);
        var timeout = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        timeout.Tick += (_, _) => frame.Continue = false;
        timeout.Start();
        System.Windows.Threading.Dispatcher.PushFrame(frame);
        timeout.Stop();
        Assert.True(task.IsCompleted, "store I/O did not finish");
        task.GetAwaiter().GetResult();
    }

    private static void Drain(Window window)
    {
        System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(() => { }));
        window.UpdateLayout();
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
}
