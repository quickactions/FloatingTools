using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using FloatingTools.App.Controls;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Models;
using FloatingTools.App.Notes;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;
using FloatingTools.App.Platform.Windows;
using FloatingTools.Tests.Controls.NoteRichText;

namespace FloatingTools.Tests.Views;

/// <summary>
/// F2-B blocker: in the real PanelWindow, a click in rich text reports a Run, Paragraph or
/// FlowDocument (content elements, not visuals) as its source. The panel's outside-click
/// focus release must judge such a click by the editor that hosts it, not crash.
/// </summary>
public sealed partial class PanelVisibilityRuntimeTests
{
    public enum RichTextTarget { Run, Paragraph, Document }

    [Theory]
    [InlineData(RichTextTarget.Run)]
    [InlineData(RichTextTarget.Paragraph)]
    [InlineData(RichTextTarget.Document)]
    public void RichNotes_ClickInTheFocusedEditorsText_KeepsFocusInsteadOfCrashing(RichTextTarget target)
        => WpfTestApplication.Run(() =>
        {
            using var panel = RichNotesPanel();
            var editor = RichEditors(panel).First();
            panel.Window.Activate();
            editor.Focus();
            DrainDispatcher();
            Assert.True(editor.IsKeyboardFocusWithin);

            PressLeft(Target(editor, target));
            DrainDispatcher();

            Assert.True(editor.IsKeyboardFocusWithin);
        });

    [Fact]
    public void RichNotes_ClickInAnotherBlocksText_ReleasesTheFocusedEditorLikeAnyOutsideClick()
        => WpfTestApplication.Run(() =>
        {
            using var panel = RichNotesPanel();
            var (first, second) = (RichEditors(panel)[0], RichEditors(panel)[1]);
            panel.Window.Activate();
            first.Focus();
            DrainDispatcher();

            PressLeft(Target(second, RichTextTarget.Paragraph));
            DrainDispatcher();

            Assert.False(first.IsKeyboardFocusWithin);
        });

    [Fact]
    public void RichNotes_TypingShorthandInThePanelConvertsItInline()
        => WpfTestApplication.Run(() =>
        {
            using var panel = RichNotesPanel();
            var editor = RichEditors(panel)[1];
            panel.Window.Activate();
            editor.Focus();
            DrainDispatcher();
            editor.CaretIndex = editor.Text.Length;

            TypeInto(editor, " 4בחירה2 ");

            var block = (TextNoteBlock)editor.DataContext;
            Assert.Equal(2, editor.FormulaElements.Count());
            Assert.Contains(new InlineMathInput(@"\binom{4}{2}", "4בחירה2"), block.MathInputs!);
            Assert.Empty(panel.Notes.ActiveBlocks.OfType<FormulaNoteBlock>()); // inline, never a formula block
        });

    [Fact]
    public void RichNotes_PressingElsewhereInThePanelCommitsTheInspectorWithoutCrashing()
        => WpfTestApplication.Run(() =>
        {
            using var panel = RichNotesPanel();
            var (first, second) = (RichEditors(panel)[0], RichEditors(panel)[1]);
            panel.Window.Activate();
            first.OpenFormulaInspector(first.FormulaElements.First());
            DrainDispatcher();
            var inspector = first.FormulaInspector;
            Assert.True(inspector.Field.IsKeyboardFocused);
            inspector.Field.Text = @"\binom{5}{3}"; // this formula was written as LaTeX: its source is LaTeX

            // A press on another block's prose: the panel's outside-click focus release and the
            // Inspector's click-away commit both see it.
            PressLeft(Target(second, RichTextTarget.Paragraph));
            DrainDispatcher();

            Assert.False(inspector.IsOpen);
            Assert.Equal(@"\binom{5}{3}", first.FormulaElements.First().Latex);
            Assert.Same(second, RichEditors(panel)[1]);
        });

    [Fact]
    public void RichNotes_TheInspectorDeepInTheRealPanelNeverMovesThePage()
        => WpfTestApplication.Run(() =>
        {
            using var panel = RichNotesPanel();
            var (scroll, editor) = DeepBlock(panel);
            var formula = editor.FormulaElements.Single(item => item.Latex == "x_{40}");
            var formulaTop = formula.TranslatePoint(new Point(), scroll).Y;
            scroll.ScrollToVerticalOffset(scroll.VerticalOffset + formulaTop - scroll.ViewportHeight / 2);
            DrainDispatcher();
            var initial = scroll.VerticalOffset;
            var observed = new List<double> { initial };
            scroll.ScrollChanged += (_, e) =>
            {
                if (e.VerticalChange != 0) observed.Add(scroll.VerticalOffset);
            };

            panel.Window.Activate();
            editor.OpenFormulaInspector(formula);
            DrainDispatcher();
            var inspector = editor.FormulaInspector;
            Assert.True(inspector.Field.IsKeyboardFocused);
            Win32KeyInput.Type(panel.Window, "123"); // the real KeyDown → WM_CHAR path, in the panel
            Assert.Equal("x_{40}123", inspector.Field.Text);
            inspector.Field.Text = "x_{41}";
            Win32KeyInput.Press(panel.Window, 0x0D); // Enter
            DrainDispatcher();

            Assert.False(inspector.IsOpen);
            Assert.Contains(editor.FormulaElements, item => item.Latex == "x_{41}");
            Assert.Equal(0, observed.Max(value => Math.Abs(value - initial)));
        });

    [Fact]
    public void RichNotes_RealMessageLoopTypingInThePanel_EditsOnlyTheSource()
        => WpfTestApplication.Run(() =>
        {
            using var panel = RichNotesPanel();
            var editor = RichEditors(panel)[0];
            var saved = ((TextNoteBlock)editor.DataContext).Text;
            panel.Window.Activate();
            editor.OpenFormulaInspector(editor.FormulaElements.ElementAt(1));
            DrainDispatcher();
            var field = editor.FormulaInspector.Field;
            Assert.Equal("x^{2}", field.Text);

            Win32KeyInput.Press(panel.Window, Win32KeyInput.Left);
            Win32KeyInput.Press(panel.Window, Win32KeyInput.Backspace);
            Win32KeyInput.Type(panel.Window, "3");
            Assert.Equal("x^{3}", field.Text);
            Win32KeyInput.Press(panel.Window, Win32KeyInput.Home);
            Win32KeyInput.Press(panel.Window, Win32KeyInput.Delete);
            Win32KeyInput.Type(panel.Window, "2");
            Assert.Equal("2^{3}", field.Text);

            // The clipboard and undo shortcuts' commands act on the field, never on the block.
            ApplicationCommands.SelectAll.Execute(null, field);
            ApplicationCommands.Cut.Execute(null, field);
            Assert.Equal(string.Empty, field.Text);
            ApplicationCommands.Undo.Execute(null, field);
            Assert.Equal("2^{3}", field.Text);
            ApplicationCommands.Redo.Execute(null, field);
            Assert.Equal(string.Empty, field.Text);
            ApplicationCommands.Paste.Execute(null, field);
            Assert.Equal("2^{3}", field.Text);
            Assert.Equal(saved, ((TextNoteBlock)editor.DataContext).Text);

            Win32KeyInput.Press(panel.Window, 0x0D); // Enter
            Assert.Contains("$2^{3}$", ((TextNoteBlock)editor.DataContext).Text);
            ApplicationCommands.Undo.Execute(null, editor); // the commit is one block step
            DrainDispatcher();
            Assert.Equal(saved, ((TextNoteBlock)editor.DataContext).Text);
            ApplicationCommands.Redo.Execute(null, editor);
            DrainDispatcher();
            Assert.Contains("$2^{3}$", ((TextNoteBlock)editor.DataContext).Text);
        });

    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void RichNotes_OneInspectorAcrossBlocks_InvalidAIsCancelledAndPaperInkStaysReadable(string theme) =>
        WpfTestApplication.RunInTheme(theme, () =>
        {
            using var panel = RichNotesPanel();
            var editors = RichEditors(panel);
            var (first, second) = (editors[0], editors[1]);
            var savedFirst = ((TextNoteBlock)first.DataContext).Text;
            var a = first.FormulaElements.First();
            var b = second.FormulaElements.First();
            panel.Window.Activate();
            first.OpenFormulaInspector(a);
            DrainDispatcher();
            var inspector = first.FormulaInspector;
            inspector.Field.Text = @"\notacommand{";
            Win32KeyInput.Press(panel.Window, 0x0D); // Enter: not understood, stays open
            Assert.True(inspector.IsOpen);
            Assert.True(inspector.IsInvalid);

            second.OpenFormulaInspector(b);
            DrainDispatcher();

            Assert.Same(inspector, second.FormulaInspector);
            Assert.Same(b, inspector.Formula);
            Assert.Equal(savedFirst, ((TextNoteBlock)first.DataContext).Text);
            Assert.False(a.IsActive);
            Assert.False(a.IsHighlighted);
            Assert.True(b.IsActive);
            Assert.Single(editors.SelectMany(editor => editor.FormulaElements), formula => formula.IsActive);
            Assert.Equal(Color.FromRgb(32, 33, 36), Assert.IsType<SolidColorBrush>(inspector.Field.Foreground).Color);
            Assert.Equal(Colors.White, Assert.IsType<SolidColorBrush>(((Border)inspector.FindName("InspectorSurface")).Background).Color);
            Assert.True(second.Selection.IsEmpty);
            Assert.True(first.Selection.IsEmpty);
        });

    [Fact]
    public void RichNotes_ResizingThePanelRepositionsTheInspectorInsideIt()
        => WpfTestApplication.Run(() =>
        {
            using var panel = RichNotesPanel();
            var editor = RichEditors(panel)[0];
            var formula = editor.FormulaElements.ElementAt(1);
            panel.Window.Activate();
            editor.OpenFormulaInspector(formula);
            DrainDispatcher();
            var inspector = editor.FormulaInspector;
            inspector.Field.Text = "draft";
            AssertAnchored(inspector, formula);

            panel.Window.Width += 160;
            DrainDispatcher();
            AssertAnchored(inspector, formula);
            panel.Window.Width -= 260;
            panel.Window.Height -= 120;
            DrainDispatcher();
            AssertAnchored(inspector, formula);

            Assert.True(inspector.IsOpen);
            Assert.Equal("draft", inspector.Field.Text);
        });

    [Fact]
    public void RichNotes_ADockChangeKeepsTheDraftAndRepositionsTheInspector()
        => WpfTestApplication.Run(() =>
        {
            using var harness = CreateDockHarness(DockSide.Right, ToolId.Translation);
            harness.Panel.Reveal.AnimationsEnabled = () => false;
            FloatingTools.App.Notes.NoteEditorFeatures.SetUseRichTextEditor(harness.Panel, true);
            harness.ViewModel.SelectToolCommand.Execute(ToolId.Notes);
            DrainDispatcher();
            var blocks = harness.Fixture.Notes.ActiveNote!.Blocks;
            blocks.Clear();
            blocks.Add(new TextNoteBlock { Text = @"נחשב $\binom{4}{2}$ ואז $x^{2}$ ונמשיך" });
            DrainDispatcher();
            harness.Panel.UpdateLayout();
            var editor = RichDescendants(harness.Panel).OfType<NoteRichTextEditor>().Single();
            var formula = editor.FormulaElements.First();
            harness.Panel.Activate();
            editor.OpenFormulaInspector(formula);
            DrainDispatcher();
            var inspector = editor.FormulaInspector;
            inspector.Field.Text = "5בחירה3";
            AssertAnchored(inspector, formula);
            var before = inspector.TransformToAncestor(harness.Panel).Transform(new Point());

            PrepareDrop(harness, DockSide.Top);
            harness.Toolbar.CompletePendingDrag();
            DrainDispatcher();
            harness.Panel.UpdateLayout();
            DrainDispatcher();

            Assert.Equal(DockSide.Top, harness.Settings.WindowPlacement!.DockSide);
            Assert.True(harness.Panel.IsVisible);
            Assert.True(inspector.IsOpen);
            Assert.Equal("5בחירה3", inspector.Field.Text);
            AssertAnchored(inspector, formula);
            Assert.NotEqual(before, inspector.TransformToAncestor(harness.Panel).Transform(new Point()));

            // Standard → Large → Standard: the panel's own size button.
            foreach (var expected in new[] { PanelSizePreset.Large, PanelSizePreset.Standard })
            {
                ((Button)harness.Panel.FindName("PanelSizeButton")).RaiseEvent(
                    new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                DrainDispatcher();
                harness.Panel.UpdateLayout();
                DrainDispatcher();
                Assert.Equal(expected, harness.Settings.ActiveToolPanelSize);
                Assert.True(inspector.IsOpen);
                Assert.Equal("5בחירה3", inspector.Field.Text);
                AssertAnchored(inspector, formula);
            }
        });

    [Fact]
    public void RichNotes_InTheRealPanel_TheInspectorHidesWithItsFormula_AndComesBackByChipOrTyping()
        => WpfTestApplication.Run(() =>
        {
            using var panel = RichNotesPanel();
            var (scroll, editor) = DeepBlock(panel);
            var formula = editor.FormulaElements.Single(item => item.Latex == "x_{40}");
            Rect Anchor() => formula.TransformToAncestor(scroll).TransformBounds(new Rect(formula.RenderSize));
            void FormulaAt(double top)
            {
                scroll.ScrollToVerticalOffset(scroll.VerticalOffset + Anchor().Top - top);
                DrainDispatcher();
                panel.Window.UpdateLayout();
                DrainDispatcher();
            }

            FormulaAt(scroll.ViewportHeight / 2);
            panel.Window.Activate();
            editor.OpenFormulaInspector(formula);
            DrainDispatcher();
            var inspector = editor.FormulaInspector;
            inspector.Field.CaretIndex = 2;

            FormulaAt(-80); // scrolled above the page
            Assert.Equal(FormulaOffscreen.Above, inspector.Offscreen);
            Assert.Equal(0, inspector.Opacity);
            Assert.True(inspector.Chip!.IsShown);
            Assert.True(inspector.Field.IsKeyboardFocused);

            inspector.Chip.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
            DrainDispatcher();
            panel.Window.UpdateLayout();
            DrainDispatcher();
            Assert.Equal(FormulaOffscreen.None, inspector.Offscreen);
            AssertAnchored(inspector, formula);
            Assert.Equal(6, Anchor().Top, 1);
            Assert.Equal(2, inspector.Field.CaretIndex);

            FormulaAt(scroll.ViewportHeight + 60); // below the page; typing brings it back
            Assert.Equal(FormulaOffscreen.Below, inspector.Offscreen);
            Win32KeyInput.Type(panel.Window, "5");
            DrainDispatcher();
            panel.Window.UpdateLayout();
            DrainDispatcher();
            Assert.Equal("x_5{40}", inspector.Field.Text);
            Assert.Equal(FormulaOffscreen.None, inspector.Offscreen);
            AssertAnchored(inspector, formula);
            Assert.Equal(scroll.ViewportHeight - 6, Anchor().Bottom, 1);
        });

    [Fact]
    public void RichNotes_TheWheelOverTheInspectorScrollsTheRealPanelsPage()
        => WpfTestApplication.Run(() =>
        {
            using var panel = RichNotesPanel();
            var (scroll, editor) = DeepBlock(panel);
            var formula = editor.FormulaElements.Single(item => item.Latex == "x_{20}");
            scroll.ScrollToVerticalOffset(scroll.VerticalOffset + formula.TranslatePoint(new Point(), scroll).Y - 40);
            DrainDispatcher();
            panel.Window.Activate();
            editor.OpenFormulaInspector(formula);
            DrainDispatcher();
            var start = scroll.VerticalOffset;

            var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120) { RoutedEvent = UIElement.PreviewMouseWheelEvent };
            editor.FormulaInspector.Field.RaiseEvent(wheel);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (scroll.VerticalOffset <= start && clock.ElapsedMilliseconds < 2000) DrainDispatcher();

            Assert.True(wheel.Handled);
            Assert.True(scroll.VerticalOffset > start, "no dead wheel area over the Inspector");
            Assert.True(editor.FormulaInspector.IsOpen);
        });

    [Fact]
    public void RichNotes_LeavingTheAppKeepsTheDraftAndReturnsToTheField()
        => WpfTestApplication.Run(() =>
        {
            using var panel = RichNotesPanel();
            var editor = RichEditors(panel)[0];
            panel.Window.Activate();
            editor.OpenFormulaInspector(editor.FormulaElements.First());
            DrainDispatcher();
            var inspector = editor.FormulaInspector;
            inspector.Field.Text = @"\binom{5}{3}";
            inspector.Field.CaretIndex = 2;

            // Alt+Tab: the window deactivates and keyboard focus goes nowhere.
            Keyboard.ClearFocus();
            DrainDispatcher();
            Assert.True(inspector.IsOpen);
            Assert.Equal(@"\binom{5}{3}", inspector.Field.Text);
            // What WPF restores on reactivation: the window's focused element is still the field.
            Assert.Same(inspector.Field, FocusManager.GetFocusedElement(panel.Window));

            panel.Window.Activate();
            inspector.Field.Focus(); // the activation restore (FocusManager) does this for a real window
            DrainDispatcher();
            Assert.True(inspector.Field.IsKeyboardFocused);
            Assert.Equal(2, inspector.Field.CaretIndex);
            Win32KeyInput.Press(panel.Window, 0x0D);
            Assert.Equal(@"\binom{5}{3}", editor.FormulaElements.First().Latex);
        });

    private static (ScrollViewer Scroll, NoteRichTextEditor Editor) DeepBlock(PanelFixture panel)
    {
        var longBlock = new TextNoteBlock
        {
            Text = string.Join("\n", Enumerable.Range(0, 82)
                .Select(i => $"Line {i} with words and $x_{{{i}}}$ and more wrapping text שלום end."))
        };
        panel.Notes.ActiveNote!.Blocks.Clear();
        panel.Notes.ActiveNote.Blocks.Add(longBlock);
        DrainDispatcher();
        panel.Window.UpdateLayout();
        var view = Assert.IsType<NotesToolView>(panel.HostContent(ToolId.Notes));
        return (Assert.IsType<ScrollViewer>(view.FindName("NotePageScrollViewer")), RichEditors(panel).Single());
    }

    /// <summary>Next to its formula (below, else above) and wholly inside the visible page.</summary>
    private static void AssertAnchored(FormulaInspector inspector, InlineFormulaElement formula)
    {
        var host = (ScrollViewer)inspector.Host;
        var anchor = formula.TransformToAncestor(host).TransformBounds(new Rect(formula.RenderSize));
        var placement = inspector.Placement;
        Assert.True(placement.Width > 0, "the Inspector is placed");
        Assert.True(Math.Abs(placement.Top - anchor.Bottom) <= 8 || Math.Abs(anchor.Top - placement.Bottom) <= 8,
            $"next to the formula: {placement} / {anchor}");
        Assert.InRange(placement.Left, 0, host.ViewportWidth - placement.Width);
        Assert.InRange(placement.Top, 0, host.ViewportHeight - placement.Height);
        Assert.Equal(1, inspector.Opacity);
    }

    private static void TypeInto(NoteRichTextEditor editor, string text)
    {
        var source = PresentationSource.FromVisual(editor)!;
        foreach (var character in text)
        {
            if (character == ' ')
                InputManager.Current.ProcessInput(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Space) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            else TextCompositionManager.StartComposition(new TextComposition(InputManager.Current, editor, character.ToString()));
            DrainDispatcher();
        }
    }


    /// <summary>
    /// N4: the real PanelWindow, with no editor pinned anywhere, hosts Notes text in the rich editor
    /// and still types, converts shorthand and splits around images there.
    /// </summary>
    internal static void AssertDefaultPanelNotesUseTheRichEditor() => WpfTestApplication.Run(() =>
    {
        var toolbar = new FloatingToolbarViewModel(ToolId.Notes);
        toolbar.SelectToolCommand.Execute(ToolId.Notes);
        using var panel = PanelFixture.Create(toolbar);
        Assert.Equal(DependencyProperty.UnsetValue, panel.Window.ReadLocalValue(NoteEditorFeatures.UseRichTextEditorProperty));
        var blocks = panel.Notes.ActiveNote!.Blocks;
        blocks.Clear();
        blocks.Add(new TextNoteBlock { Text = "שלום $x^{2}$ world" });
        blocks.Add(new ImageNoteBlock { AssetFileName = "missing-image.png" });
        blocks.Add(new TextNoteBlock { Text = "second" });
        DrainDispatcher();
        panel.Window.UpdateLayout();

        var editors = RichEditors(panel);
        Assert.Equal(2, editors.Count);
        Assert.DoesNotContain(RichDescendants(panel.Window).OfType<NoteDirectionalTextBox>(), box => box.Name == "TextBlockEditor");
        Assert.Equal("x^{2}", editors[0].FormulaElements.Single().Latex);

        panel.Window.Activate();
        editors[1].Focus();
        DrainDispatcher();
        editors[1].CaretIndex = editors[1].Text.Length;
        TypeInto(editors[1], " sqrt9 ");
        Assert.Equal(@"second $\sqrt{9}$ ", blocks.OfType<TextNoteBlock>().Last().Text);
        Assert.Single(editors[1].FormulaElements);
    });

    private static PanelFixture RichNotesPanel()
    {
        var toolbar = new FloatingToolbarViewModel(ToolId.Notes);
        toolbar.SelectToolCommand.Execute(ToolId.Notes);
        var panel = PanelFixture.Create(toolbar); // N4: the product default editor, not a pinned one
        var blocks = panel.Notes.ActiveNote!.Blocks;
        blocks.Clear();
        blocks.Add(new TextNoteBlock { Text = @"נחשב $\binom{4}{2}$ ואז $x^{2}$ ונמשיך" });
        blocks.Add(new ImageNoteBlock { AssetFileName = "missing-image.png" });
        blocks.Add(new TextNoteBlock { Text = "second block $y$ text" });
        DrainDispatcher();
        panel.Window.UpdateLayout();
        Assert.Equal(2, RichEditors(panel).Count);
        return panel;
    }

    private static List<NoteRichTextEditor> RichEditors(PanelFixture panel) =>
        RichDescendants(panel.Window).OfType<NoteRichTextEditor>().ToList();

    private static ContentElement Target(NoteRichTextEditor editor, RichTextTarget target)
    {
        var paragraph = (Paragraph)editor.Document.Blocks.FirstBlock;
        return target switch
        {
            RichTextTarget.Run => paragraph.Inlines.OfType<Run>().First(),
            RichTextTarget.Paragraph => paragraph,
            _ => editor.Document,
        };
    }

    // What the input manager does for a real press on rich text: PreviewMouseDown from the
    // content element, re-raised by WPF as PreviewMouseLeftButtonDown through the window.
    private static void PressLeft(ContentElement target) =>
        target.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            { RoutedEvent = UIElement.PreviewMouseDownEvent });

    private static IEnumerable<DependencyObject> RichDescendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in RichDescendants(child)) yield return descendant;
        }
    }
}
