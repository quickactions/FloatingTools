using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FloatingTools.App.Controls;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.MathInput;

namespace FloatingTools.Tests.Controls.NoteRichText;

/// <summary>
/// F2-B manual acceptance blocker: Hebrew typed into a NEW empty rich block stayed on the left.
/// These tests create the block the way the user does (the insertion zone's "Add text block"),
/// type through the input system, and check where the text actually appears on screen,
/// against the TextBox editor's direction policy (TextDirectionResolver: first strong letter).
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NotesRichEditorDirectionTests
{
    public enum Side { Left, Right }

    [Theory]
    [InlineData("אני כותבת משפט בעברית", Side.Right)]  // 1. Hebrew
    [InlineData("im writing in english", Side.Left)]    // 2. English
    [InlineData("123 אני כותבת", Side.Right)]           // 3. digits, then Hebrew
    [InlineData("... אני כותבת", Side.Right)]           // 4. punctuation, then Hebrew
    [InlineData("אני writing more", Side.Right)]        // 5. Hebrew, then English: stays RTL
    [InlineData("im writing אני", Side.Left)]           // 6. English, then Hebrew: stays LTR
    public void NewEmptyBlock_TypingDecidesDirectionOnceLikeTheTextBoxEditor(string typed, Side side)
        => Run(f =>
        {
            var (block, editor) = f.AddTextBlock();
            Assert.Equal(FlowDirection.LeftToRight, editor.FlowDirection); // empty: the neutral fallback

            var seen = new List<FlowDirection>();
            foreach (var character in typed)
            {
                f.TypeCharacter(editor, character);
                seen.Add(editor.FlowDirection);
            }

            Assert.Equal(typed, block.Text);
            var expected = side == Side.Right ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            Assert.Equal(expected, editor.FlowDirection);
            Assert.Equal(new NoteDirectionalTextBox { Text = typed }.FlowDirection, editor.FlowDirection);
            // Stable: once the first strong letter is typed, later letters never flip it.
            var first = typed.IndexOfAny([.. "אניim"]);
            Assert.All(seen.Skip(first), direction => Assert.Equal(expected, direction));
            Assert.Equal(side, f.InkSide(editor));
        });

    [Fact]
    public void NewEmptyBlock_AFormulaBeforeHebrewProseDoesNotForceLeftToRight()
        => Run(f =>
        {
            var (block, editor) = f.AddTextBlock();
            editor.InsertSpans([new InlineFormulaSpan(@"\sqrt{x}"), new InlineTextSpan(" אני כותבת")]);
            f.Drain();

            Assert.Equal(@"$\sqrt{x}$ אני כותבת", block.Text);
            Assert.Equal(FlowDirection.RightToLeft, editor.FlowDirection);
            Assert.Equal(FlowDirection.LeftToRight, Assert.Single(editor.FormulaElements).FlowDirection);
            Assert.Equal(Side.Right, f.InkSide(editor));
        });

    [Fact]
    public void LoadedBlocks_KeepTheirDirectionAndSide()
        => Run(f =>
        {
            var hebrew = f.Editor(f.Hebrew);
            var english = f.Editor(f.English);
            Assert.Equal((FlowDirection.RightToLeft, Side.Right), (hebrew.FlowDirection, f.InkSide(hebrew)));
            Assert.Equal((FlowDirection.LeftToRight, Side.Left), (english.FlowDirection, f.InkSide(english)));
        });

    [Theory]
    [InlineData("אני", "im", Side.Left)]
    [InlineData("im", "אני", Side.Right)]
    public void UndoBackToEmpty_ThenTheOtherLanguage_ResolvesAgain(string first, string then, Side side)
        => Run(f =>
        {
            var (block, editor) = f.AddTextBlock();
            foreach (var character in first) f.TypeCharacter(editor, character);
            ApplicationCommands.Undo.Execute(null, editor);
            f.Drain();
            Assert.Equal(string.Empty, block.Text);
            Assert.Equal(FlowDirection.LeftToRight, editor.FlowDirection);

            foreach (var character in then) f.TypeCharacter(editor, character);

            Assert.Equal(then, block.Text);
            Assert.Equal(side == Side.Right ? FlowDirection.RightToLeft : FlowDirection.LeftToRight, editor.FlowDirection);
            Assert.Equal(side, f.InkSide(editor));
        });

    private static void Run(Action<DirectionFixture> test) => WpfTestApplication.Run(() =>
    {
        using var fixture = new DirectionFixture();
        test(fixture);
    });

    private sealed class DirectionFixture : IDisposable
    {
        private readonly NotesRichEditorViewTests.Fixture _view;

        internal DirectionFixture()
        {
            _view = new NotesRichEditorViewTests.Fixture([Hebrew, Image, English], rich: true, width: 380);
        }

        internal TextNoteBlock Hebrew { get; } = new() { Text = "שלום עולם" };
        internal TextNoteBlock English { get; } = new() { Text = "hello world" };
        private ImageNoteBlock Image { get; } = new() { AssetFileName = "missing-image.png" };

        internal NoteRichTextEditor Editor(TextNoteBlock block) => _view.Editor(block);

        internal void Drain() => _view.Drain();

        /// <summary>The user's path: the insertion zone above the image, "Add text block".</summary>
        internal (TextNoteBlock Block, NoteRichTextEditor Editor) AddTextBlock()
        {
            var zone = Descendants(_view.View).OfType<Border>().Single(border => ReferenceEquals(border.Tag, Image));
            var menu = zone.ContextMenu!;
            menu.PlacementTarget = zone;
            var before = _view.Vm.ActiveBlocks.ToList();
            menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Add text block"))
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            _view.Drain();
            _view.Drain();
            var block = _view.Vm.ActiveBlocks.OfType<TextNoteBlock>().Single(text => !before.Contains(text));
            Assert.Empty(block.Text);
            var editor = Editor(block);
            editor.CaretBrush = Brushes.Transparent; // the caret is not text ink
            _view.FocusEditor(editor);
            return (block, editor);
        }

        internal void TypeCharacter(NoteRichTextEditor editor, char character)
        {
            if (character == ' ') _view.Key(editor, Key.Space);
            else _view.Type(editor, character.ToString());
        }

        /// <summary>Which half of the editor the text's ink is in.</summary>
        internal Side InkSide(NoteRichTextEditor editor)
        {
            editor.BringIntoView();
            _view.Drain();
            var window = _view.Window;
            // Only the part of the editor that the page shows (never the header above it).
            var page = _view.Scroll.TransformToAncestor(window).TransformBounds(new Rect(_view.Scroll.RenderSize));
            page.Width = Math.Max(0, page.Width - 16); // the overlay scrollbar is not text
            var bounds = Rect.Intersect(editor.TransformToAncestor(window).TransformBounds(new Rect(editor.RenderSize)), page);
            Assert.False(bounds.IsEmpty, "the editor must be on screen");
            var width = (int)Math.Ceiling(window.ActualWidth);
            var height = (int)Math.Ceiling(window.ActualHeight);
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(window);
            var pixels = new byte[width * height * 4];
            bitmap.CopyPixels(pixels, width * 4, 0);
            int left = int.MaxValue, right = -1;
            for (var y = Math.Max(0, (int)bounds.Top); y < Math.Min(height, (int)bounds.Bottom); y++)
                for (var x = Math.Max(0, (int)bounds.Left); x < Math.Min(width, (int)bounds.Right); x++)
                {
                    var i = (y * width + x) * 4;
                    if (pixels[i + 3] > 200 && pixels[i] + pixels[i + 1] + pixels[i + 2] < 3 * 70) // text ink, not grey chrome
                    {
                        left = Math.Min(left, x);
                        right = Math.Max(right, x);
                    }
                }

            Assert.True(right >= 0, "the editor's text must be drawn");
            return (left + right) / 2.0 < bounds.Left + bounds.Width / 2 ? Side.Left : Side.Right;
        }

        public void Dispose() => _view.Dispose();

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
}
