using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using FloatingTools.App.Controls;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Formatting;
using FloatingTools.App.Services;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;
using FloatingTools.Tests.Notes.Formatting;
using static FloatingTools.Tests.Controls.NoteRichText.NoteFormattingToolbarTests;

namespace FloatingTools.Tests.Controls.NoteRichText;

/// <summary>
/// N7 in the real Notes view: the Notes defaults are how text without explicit formatting
/// looks, live. Changing them re-renders that text at once; explicit formatting keeps its own
/// values; "Default" in the toolbar removes the explicit value; nothing in a note is
/// rewritten; formulas are drawn as before.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NotesDefaultFormattingTests
{
    private const double Dips = 96d / 72d;

    private static Run RunOf(NoteRichTextEditor editor, string text) =>
        editor.Document.Blocks.OfType<Paragraph>().SelectMany(paragraph => paragraph.Inlines.OfType<Run>())
            .First(run => run.Text.Contains(text, StringComparison.Ordinal));

    private static void Defaults(NotesRichEditorViewTests.Fixture f, NotesDefaultsScope scope, string family, double points,
        NoteParagraphAlignment alignment = NoteParagraphAlignment.Auto)
    {
        scope.Set(family, points, alignment);
        f.Drain();
    }

    // ------------------------------------------------------------------ font

    [Fact]
    public void Font_UnformattedTextFollowsTheDefault_ExplicitFontStays_DefaultInTheToolbarReturnsToIt() => WpfTestApplication.Run(() =>
    {
        using var scope = new NotesDefaultsScope("Segoe UI", 11.25);
        using var f = new NotesRichEditorViewTests.Fixture(
            [NoteRichTextFormattingTests.Formatted(TwoLines, [NoteTextMark.FontFamily(32, 4, "Courier New")])], rich: null, 460);
        var editor = f.Editor(f.First);
        f.FocusEditor(editor);
        Assert.Equal("Segoe UI", RunOf(editor, "A first").FontFamily.Source);

        Defaults(f, scope, "Georgia", 11.25);
        Assert.Equal("Georgia, Segoe UI", RunOf(editor, "A first").FontFamily.Source);       // live
        Assert.StartsWith("Courier New", RunOf(editor, "Bold").FontFamily.Source, StringComparison.Ordinal); // explicit wins

        editor.Select(32, 4);
        f.Drain();
        var toolbar = editor.FormattingToolbar;
        Assert.Equal("Courier New", toolbar.FontLabel.Text);
        toolbar.Open(NoteFormattingToolbar.ToolbarFlyout.Font);
        f.Drain();
        Assert.Equal("Default (Georgia)", toolbar.FontChoices[0].Label);
        Assert.True(toolbar.ChooseFont("Default (Georgia)"));
        f.Drain();
        Assert.Equal(string.Empty, Marks(editor));                                              // the mark is gone...
        Assert.Equal("Georgia, Segoe UI", RunOf(editor, "Bold").FontFamily.Source);             // ...and it is the default now
        Assert.Equal("Font", toolbar.FontLabel.Text);
        Assert.Equal("Font: Default (Georgia)", toolbar.FontButton.ToolTip);

        Defaults(f, scope, "Arial", 11.25); // still unformatted: it follows the next default too
        Assert.Equal("Arial, Segoe UI", RunOf(editor, "Bold").FontFamily.Source);
    });

    // ------------------------------------------------------------------ size

    [Fact]
    public void Size_UnformattedTextFollowsTheDefault_Explicit18Stays_FormulasFollowTheDefault() => WpfTestApplication.Run(() =>
    {
        using var scope = new NotesDefaultsScope("Segoe UI", 11.25);
        var text = "Plain words $x^{2}$ and big words";
        var bigUnit = TextUnits.FromBlock(new TextNoteBlock { Text = text }).Text.IndexOf("big", StringComparison.Ordinal);
        using var f = new NotesRichEditorViewTests.Fixture(
            [NoteRichTextFormattingTests.Formatted(text, [NoteTextMark.FontSize(bigUnit, 3, 18)])], rich: null, 460);
        var editor = f.Editor(f.First);
        f.FocusEditor(editor);
        var formula = editor.FormulaElements.Single();
        var formulaHeight = formula.ActualHeight;
        Assert.Equal(15, RunOf(editor, "Plain").FontSize, 3);
        Assert.Equal(15, formula.FontSize);

        Defaults(f, scope, "Segoe UI", 14);
        Assert.Equal(14 * Dips, RunOf(editor, "Plain").FontSize, 3);
        Assert.Equal(18 * Dips, RunOf(editor, "big").FontSize, 3);
        var redrawn = editor.FormulaElements.Single();
        Assert.Equal(14 * Dips, redrawn.FontSize, 3);            // inline formulas follow the Notes default...
        Assert.True(redrawn.ActualHeight > formulaHeight, $"{redrawn.ActualHeight} > {formulaHeight}");
        Assert.Equal(text, f.First.Text);                        // ...and nothing about the formula is rewritten

        editor.Select(text.IndexOf("big", StringComparison.Ordinal), 3);
        f.Drain();
        var toolbar = editor.FormattingToolbar;
        Assert.Equal("18", toolbar.SizeLabel.Text);
        toolbar.Open(NoteFormattingToolbar.ToolbarFlyout.Size);
        f.Drain();
        Assert.Equal("Default (14)", toolbar.SizeChoices[0].Label);
        toolbar.ApplyFontSize(null);
        f.Drain();
        Assert.Equal(14 * Dips, RunOf(editor, "big").FontSize, 3);
        Assert.Equal("Font size: Default (14 pt)", toolbar.SizeButton.ToolTip);
        Assert.Equal(string.Empty, Marks(editor));
    });

    [Fact]
    public void AnInlineFormula_InsideExplicitlySizedText_StillFollowsTheDefault_NotTheMark() => WpfTestApplication.Run(() =>
    {
        using var scope = new NotesDefaultsScope("Segoe UI", 12);
        var text = "Huge $y=mx+b$ words";
        var units = TextUnits.FromBlock(new TextNoteBlock { Text = text }).Text.Length;
        using var f = new NotesRichEditorViewTests.Fixture(
            [NoteRichTextFormattingTests.Formatted(text, [NoteTextMark.FontSize(0, units, 28)])], rich: null, 460);
        var editor = f.Editor(f.First);
        f.FocusEditor(editor);
        Assert.Equal(28 * Dips, RunOf(editor, "Huge").FontSize, 3);
        Assert.Equal(12 * Dips, editor.FormulaElements.Single().FontSize, 3);   // opened at a non-built-in default

        Defaults(f, scope, "Segoe UI", 16);
        Assert.Equal(16 * Dips, editor.FormulaElements.Single().FontSize, 3);
        Assert.Equal(28 * Dips, RunOf(editor, "Huge").FontSize, 3);
        Assert.Equal(text, f.First.Text);
        Assert.Null(f.First.MathInputs);
    });

    [Fact]
    public void TypedText_UsesTheDefaults_WithoutWritingAnyFormatting() => WpfTestApplication.Run(() =>
    {
        using var scope = new NotesDefaultsScope("Georgia", 14);
        using var f = new NotesRichEditorViewTests.Fixture([new TextNoteBlock { Text = "start" }], rich: null, 460);
        var editor = f.Editor(f.First);
        f.FocusEditor(editor);
        editor.CaretIndex = 5;
        f.Type(editor, " typed");
        Assert.Equal("start typed", f.First.Text);
        Assert.Null(f.First.Formatting);
        Assert.All(editor.Document.Blocks.OfType<Paragraph>().SelectMany(paragraph => paragraph.Inlines.OfType<Run>()), run =>
        {
            Assert.Equal("Georgia, Segoe UI", run.FontFamily.Source);
            Assert.Equal(14 * Dips, run.FontSize, 3);
        });

        Defaults(f, scope, "Arial", 12); // typed text is unformatted too: it follows
        Assert.All(editor.Document.Blocks.OfType<Paragraph>().SelectMany(paragraph => paragraph.Inlines.OfType<Run>()),
            run => Assert.Equal(12 * Dips, run.FontSize, 3));
    });

    // ------------------------------------------------------------------ alignment

    private static string Physical(NoteRichTextEditor editor, int paragraph)
    {
        var block = editor.Document.Blocks.OfType<Paragraph>().ElementAt(paragraph);
        var rightToLeft = editor.FlowDirection == FlowDirection.RightToLeft;
        return block.TextAlignment switch
        {
            TextAlignment.Center => "center",
            TextAlignment.Left => rightToLeft ? "right" : "left",
            TextAlignment.Right => rightToLeft ? "left" : "right",
            _ => "justify",
        };
    }

    /// <summary>Where a paragraph's text actually is, as a fraction of the editor's width (0 = left edge, 1 = right edge).</summary>
    private static (double Left, double Right) InkFraction(NoteRichTextEditor editor, int paragraph)
    {
        var block = editor.Document.Blocks.OfType<Paragraph>().ElementAt(paragraph);
        var xs = new List<double>();
        for (var position = block.ContentStart.GetInsertionPosition(LogicalDirection.Forward);
             position is not null && position.CompareTo(block.ContentEnd) <= 0;
             position = position.GetNextInsertionPosition(LogicalDirection.Forward))
        {
            foreach (var direction in new[] { LogicalDirection.Forward, LogicalDirection.Backward })
            {
                var rect = position.GetCharacterRect(direction);
                if (!rect.IsEmpty) xs.Add(editor.TransformToAncestor(Window.GetWindow(editor)!).Transform(rect.TopLeft).X);
            }

            if (position.CompareTo(block.ContentEnd) == 0) break;
        }

        var bounds = editor.TransformToAncestor(Window.GetWindow(editor)!).TransformBounds(new Rect(editor.RenderSize));
        return ((xs.Min() - bounds.Left) / bounds.Width, (xs.Max() - bounds.Left) / bounds.Width);
    }

    /// <summary>Where the editor's ink actually is, rendered (pixels from its left edge).</summary>
    private static (int Left, int Right) PixelInk(FrameworkElement element)
    {
        var width = (int)Math.Ceiling(element.ActualWidth);
        var height = (int)Math.Ceiling(element.ActualHeight);
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(width, height, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render(element);
        var pixels = new byte[width * height * 4];
        bitmap.CopyPixels(pixels, width * 4, 0);
        var (left, right) = (width, -1);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var i = (y * width + x) * 4;
                if (pixels[i + 3] > 0 && pixels[i] < 120 && pixels[i + 1] < 120 && pixels[i + 2] < 120)
                {
                    left = Math.Min(left, x);
                    right = Math.Max(right, x);
                }
            }
        }

        return (left, right);
    }

    private static void AssertSits(string where, (double Left, double Right) ink, string label)
    {
        switch (where)
        {
            case "left": Assert.True(ink.Left < 0.1, $"{label}: at the left ({ink})"); break;
            case "right": Assert.True(ink.Right > 0.9, $"{label}: at the right ({ink})"); break;
            default: Assert.True(Math.Abs((ink.Left + ink.Right) / 2 - 0.5) < 0.03, $"{label}: centred ({ink})"); break;
        }
    }

    // N7D: the user saw no change. Every path reproduced moves the text as specified (see the
    // report); these pin it where it is seen — the text's position on screen, in the real Notes
    // view, set through the Settings page — so a regression can never hide behind a property.
    [Fact]
    public void Alignment_VisiblyMovesUnformattedText_ThroughTheSettingsPage_ExplicitKeepsItsOwn_NothingIsWritten() => WpfTestApplication.Run(() =>
    {
        using var scope = new NotesDefaultsScope("Segoe UI", 11.25);
        var english = new TextNoteBlock { Text = "Short English\nSecond line" };
        var hebrew = new TextNoteBlock { Text = "שורה קצרה\nעוד שורה" };
        var mixed = new TextNoteBlock { Text = "שורה\nEnglish line" };                     // a Hebrew block holding an English line
        var explicitRight = NoteRichTextFormattingTests.Formatted("Left by default\nExplicitly right", [], [new NoteParagraphFormat { Index = 1, Align = "right" }]);
        var blocks = new List<NoteBlock> { english, new ImageNoteBlock { AssetFileName = "a.png" }, hebrew, new ImageNoteBlock { AssetFileName = "b.png" }, mixed, new ImageNoteBlock { AssetFileName = "c.png" }, explicitRight };
        var note = new NoteDocument { Id = Guid.NewGuid(), Title = "t", HasManualTitle = true, Blocks = new ObservableCollection<NoteBlock>(blocks) };
        var store = new CountingStore(new NotesStorageState { Notes = [note], LastOpenedNoteId = note.Id });
        var vm = new NotesToolViewModel(store, TimeSpan.FromMilliseconds(1));
        vm.InitializeAsync().GetAwaiter().GetResult();
        var view = new NotesToolView { DataContext = vm };
        var window = new Window { Content = view, Width = 320, Height = 700, Left = -10000, Top = -10000, WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            window.Show();
            void Drain() { System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () => { }); window.UpdateLayout(); }
            Drain();
            var editors = Descendants(view).OfType<NoteRichTextEditor>().ToList();
            Assert.Equal(4, editors.Count);
            var (e, h, m, x) = (editors[0], editors[1], editors[2], editors[3]);
            var texts = blocks.OfType<TextNoteBlock>().Select(block => (block.Text, block.Formatting)).ToList();
            var saves = store.Saves;

            vm.IsMenuOpen = true; Drain();
            vm.OpenSettingsCommand.Execute(null); Drain();
            var combo = (ComboBox)view.FindName("NotesDefaultAlignmentComboBox");
            foreach (var (alignment, englishAt, hebrewAt) in new[]
            {
                (NoteParagraphAlignment.Auto, "left", "right"),
                (NoteParagraphAlignment.Center, "center", "center"),
                (NoteParagraphAlignment.Right, "right", "right"),
                (NoteParagraphAlignment.Left, "left", "left"),
                (NoteParagraphAlignment.Auto, "left", "right")
            })
            {
                combo.SelectedValue = alignment;
                vm.BackToNoteCommand.Execute(null);            // look at the note itself
                Drain();
                Assert.True(e.IsVisible);
                foreach (var paragraph in new[] { 0, 1 })
                {
                    AssertSits(englishAt, InkFraction(e, paragraph), $"{alignment} English {paragraph}");
                    AssertSits(hebrewAt, InkFraction(h, paragraph), $"{alignment} Hebrew {paragraph}");
                    AssertSits(hebrewAt, InkFraction(m, paragraph), $"{alignment} mixed {paragraph}");
                }

                AssertSits(englishAt, InkFraction(x, 0), $"{alignment} unaligned beside an explicit one");
                AssertSits("right", InkFraction(x, 1), $"{alignment} explicit right");    // explicit always wins
                vm.IsMenuOpen = true; Drain();
                vm.OpenSettingsCommand.Execute(null); Drain();
            }

            // The rendered pixels agree with the layout: Center really moves the ink.
            combo.SelectedValue = NoteParagraphAlignment.Center;
            vm.BackToNoteCommand.Execute(null); Drain();
            var centred = PixelInk(h);
            combo.SelectedValue = NoteParagraphAlignment.Auto; Drain();
            var start = PixelInk(h);
            Assert.True(start.Right - centred.Right > 40, $"Center moved the Hebrew text away from its start edge ({centred} vs {start})");

            Assert.Equal(texts, blocks.OfType<TextNoteBlock>().Select(block => (block.Text, block.Formatting)).ToList()); // nothing rewritten
            Assert.Equal(saves, store.Saves);                                                                                // nothing saved
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void Alignment_ANoteOpenedAfterTheDefaultChanged_AndTextTypedInANewNote_FollowIt() => WpfTestApplication.Run(() =>
    {
        // As after a restart: the default is already Center when the notes are shown.
        using var scope = new NotesDefaultsScope("Segoe UI", 11.25, NoteParagraphAlignment.Center);
        var notes = new[] { "שורה קצרה\nעוד שורה", "Short English\nline two" }.Select(text => new NoteDocument
        {
            Id = Guid.NewGuid(), Title = text[..4], HasManualTitle = true,
            Blocks = new ObservableCollection<NoteBlock>([new TextNoteBlock { Text = text }])
        }).ToList();
        var vm = new NotesToolViewModel(new CountingStore(new NotesStorageState { Notes = notes, LastOpenedNoteId = notes[0].Id }), TimeSpan.FromHours(1));
        vm.InitializeAsync().GetAwaiter().GetResult();
        var view = new NotesToolView { DataContext = vm };
        var window = new Window { Content = view, Width = 300, Height = 500, Left = -10000, Top = -10000, WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            window.Show();
            void Drain() { System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () => { }); window.UpdateLayout(); }
            Drain();
            AssertSits("center", InkFraction(Descendants(view).OfType<NoteRichTextEditor>().Single(), 0), "Hebrew note, opened");
            vm.SelectNoteCommand.ExecuteAsync(notes[1]).GetAwaiter().GetResult();
            Drain();
            AssertSits("center", InkFraction(Descendants(view).OfType<NoteRichTextEditor>().Single(), 1), "English note, switched to");
        }
        finally
        {
            window.Close();
        }

        using var f = new NotesRichEditorViewTests.Fixture([new TextNoteBlock { Text = string.Empty }], rich: null, 460);
        var editor = f.Editor(f.First);
        f.FocusEditor(editor);
        f.Type(editor, "typed in a new note");
        AssertSits("center", InkFraction(editor, 0), "typed text");
        Assert.Null(f.First.Formatting);                                                // still unformatted
    });

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    [Theory]
    [InlineData(NoteParagraphAlignment.Auto, "left", "right")]
    [InlineData(NoteParagraphAlignment.Center, "center", "center")]
    [InlineData(NoteParagraphAlignment.Left, "left", "left")]
    [InlineData(NoteParagraphAlignment.Right, "right", "right")]
    public void Alignment_TheDefaultAlignsUnalignedParagraphs_PhysicallyInBothDirections_ExplicitOnesKeepTheirs(
        NoteParagraphAlignment alignment, string english, string hebrew) => WpfTestApplication.Run(() =>
    {
        using var scope = new NotesDefaultsScope("Segoe UI", 11.25);
        using var f = new NotesRichEditorViewTests.Fixture(
            [
                NoteRichTextFormattingTests.Formatted("An English line\nExplicitly right", [], [new NoteParagraphFormat { Index = 1, Align = "right" }]),
                new ImageNoteBlock { AssetFileName = "missing.png" },
                NoteRichTextFormattingTests.Formatted("שורה בעברית\nבמפורש לשמאל", [], [new NoteParagraphFormat { Index = 1, Align = "left" }])
            ], rich: null, 460);
        var editors = f.TextEditors().OfType<NoteRichTextEditor>().ToList();
        var (englishEditor, hebrewEditor) = (editors[0], editors[1]);
        Assert.Equal(("left", "right"), (Physical(englishEditor, 0), Physical(hebrewEditor, 0))); // Auto: the direction's start

        Defaults(f, scope, "Segoe UI", 11.25, alignment);
        Assert.Equal((english, hebrew), (Physical(englishEditor, 0), Physical(hebrewEditor, 0)));
        Assert.Equal(("right", "left"), (Physical(englishEditor, 1), Physical(hebrewEditor, 1))); // explicit wins
        Assert.Equal(FlowDirection.LeftToRight, englishEditor.FlowDirection);                    // direction never changes
        Assert.Equal(FlowDirection.RightToLeft, hebrewEditor.FlowDirection);

        Defaults(f, scope, "Segoe UI", 11.25, NoteParagraphAlignment.Auto);
        Assert.Equal(("left", "right"), (Physical(englishEditor, 0), Physical(hebrewEditor, 0)));
    });

    [Fact]
    public void Alignment_DefaultInTheToolbar_IsTheNotesDefault() => WpfTestApplication.Run(() =>
    {
        using var scope = new NotesDefaultsScope("Segoe UI", 11.25, NoteParagraphAlignment.Center);
        using var f = new NotesRichEditorViewTests.Fixture(
            [NoteRichTextFormattingTests.Formatted(TwoLines, [], [new NoteParagraphFormat { Index = 1, Align = "left" }])], rich: null, 460);
        var editor = f.Editor(f.First);
        f.FocusEditor(editor);
        Assert.Equal("center", Physical(editor, 0));
        editor.Select(32, 4);
        f.Drain();
        var toolbar = editor.FormattingToolbar;
        toolbar.Open(NoteFormattingToolbar.ToolbarFlyout.Alignment);
        f.Drain();
        Assert.Equal(["Default (Center)", "Left", "Center", "Right"], toolbar.AlignmentChoices.Select(option => option.Label));
        Assert.True(toolbar.AlignmentChoices[1].IsCurrent);
        toolbar.ApplyAlignment(NoteParagraphAlignment.Auto); // "Default"
        f.Drain();
        Assert.Empty(editor.Formatting.Paragraphs);
        Assert.Equal("center", Physical(editor, 1));
        Assert.Equal("Alignment: Default (Center)", toolbar.AlignButton.ToolTip);
    });

    // ------------------------------------------------------------------ notes are never rewritten

    [Fact]
    public void ChangingTheDefaults_RewritesNoNote_AndSavesNothing() => WpfTestApplication.Run(() =>
    {
        using var scope = new NotesDefaultsScope("Segoe UI", 11.25);
        var folder = Path.Combine(Path.GetTempPath(), $"n7-prenotes-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            // A notes file written before N7: format 1.1, plain text, no formatting anywhere.
            var path = Path.Combine(folder, "notes.json");
            var id = Guid.NewGuid();
            File.WriteAllText(path, $$"""
                { "formatVersion": "1.1", "lastOpenedNoteId": "{{id}}", "notes": [ { "id": "{{id}}", "title": "Old note", "hasManualTitle": true,
                  "createdAt": "2026-10-14T10:00:00+00:00", "updatedAt": "2026-10-14T10:00:00+00:00", "blocks": [
                  { "$type": "text", "id": "{{Guid.NewGuid()}}", "text": "An old note\nשורה ישנה" } ] } ] }
                """);
            // Loaded by the real store (off this thread: it reads asynchronously); saves are counted.
            var loaded = Task.Run(() => new JsonNotesStore(path).LoadAsync()).GetAwaiter().GetResult();
            var store = new CountingStore(loaded);
            var vm = new NotesToolViewModel(store, TimeSpan.Zero);
            vm.InitializeAsync().GetAwaiter().GetResult();
            var view = new NotesToolView { DataContext = vm };
            var window = new Window { Content = view, Width = 460, Height = 420, Left = -10000, Top = -10000,
                WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false };
            window.Show();
            try
            {
                void Drain()
                {
                    System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () => { });
                    window.UpdateLayout();
                }

                Drain();
                var block = vm.ActiveBlocks.OfType<TextNoteBlock>().Single();
                var editor = Descendants((DependencyObject)view.FindName("NotePageScrollViewer")).OfType<NoteRichTextEditor>().Single();
                var before = File.ReadAllBytes(path);
                var saves = store.Saves; // whatever opening the note saved, before the defaults change
                var changes = new List<string?>();
                PropertyChangedEventHandler listener = (_, e) => changes.Add(e.PropertyName);
                block.PropertyChanged += listener;

                scope.Set("Georgia", 16, NoteParagraphAlignment.Center);
                Drain();
                Thread.Sleep(50); // past any save the change could have scheduled
                Drain();

                Assert.Equal("Georgia, Segoe UI", RunOf(editor, "An old").FontFamily.Source); // the old text looks new
                Assert.Equal(16 * Dips, RunOf(editor, "An old").FontSize, 3);
                Assert.Equal(TextAlignment.Center, editor.Document.Blocks.OfType<Paragraph>().First().TextAlignment);
                Assert.Empty(changes);                                                         // the note itself is untouched
                Assert.Null(block.Formatting);
                Assert.Equal(saves, store.Saves);                                              // and nothing was saved
                Assert.Equal(before, File.ReadAllBytes(path));
                block.PropertyChanged -= listener;
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    });


    private sealed class CountingStore(NotesStorageState state) : INotesStore
    {
        public int Saves { get; private set; }
        public Task<NotesStorageState> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(state);

        public Task SaveAsync(NotesStorageState state, CancellationToken cancellationToken = default)
        {
            Saves++;
            return Task.CompletedTask;
        }
    }

    // ------------------------------------------------------------------ legacy

    [Fact]
    public void TheLegacyEditor_FollowsTheDefaultFontAndSize_ButNotTheDefaultAlignment() => WpfTestApplication.Run(() =>
    {
        using var scope = new NotesDefaultsScope("Georgia", 14, NoteParagraphAlignment.Center);
        using var f = new NotesRichEditorViewTests.Fixture([new TextNoteBlock { Text = TwoLines }], rich: false, 460);
        var box = Assert.IsType<NoteDirectionalTextBox>(f.TextEditors().Single());
        Assert.Equal("Georgia, Segoe UI", box.FontFamily.Source);
        Assert.Equal(14 * Dips, box.FontSize, 3);
        Assert.Equal(TextAlignment.Left, box.TextAlignment); // its own direction policy: the temporary fallback has no alignment

        Defaults(f, scope, "Arial", 12);
        Assert.Equal("Arial, Segoe UI", box.FontFamily.Source);
        Assert.Equal(12 * Dips, box.FontSize, 3);
    });
}
