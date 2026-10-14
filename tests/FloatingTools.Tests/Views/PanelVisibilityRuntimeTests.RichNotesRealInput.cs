using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Models;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;
using FloatingTools.Tests.Controls.NoteRichText;
using Xunit.Abstractions;
using RealKey = FloatingTools.Tests.Controls.NoteRichText.NoteRichTextRealInputTests.Key;

namespace FloatingTools.Tests.Views;

/// <summary>
/// F2-C real input in the production PanelWindow: typing shorthand with real OS keys,
/// undo/redo, and the Formula Inspector through real double-clicks, Enter, Esc, click-away, Alt+Tab and the
/// context menu. It moves the pointer and types for real, so it runs only with
/// FLOATINGTOOLS_REAL_INPUT=1 (results also go to FLOATINGTOOLS_REAL_INPUT_LOG when set).
/// </summary>
public sealed partial class PanelVisibilityRuntimeTests
{
    [Fact]
    public void RichNotes_RealKeyboardAndMouse_AuthorAndEditInlineFormulas()
    {
        if (Environment.GetEnvironmentVariable("FLOATINGTOOLS_REAL_INPUT") != "1") return;

        WpfTestApplication.Run(() =>
        {
            var toolbar = new FloatingToolbarViewModel(ToolId.Notes);
            toolbar.SelectToolCommand.Execute(ToolId.Notes);
            using var panel = PanelFixture.Create(toolbar); // N4: the product default editor, not a pinned one
            var blocks = panel.Notes.ActiveNote!.Blocks;
            blocks.Clear();
            var typed = new TextNoteBlock { Text = string.Empty };
            blocks.Add(typed);
            blocks.Add(new ImageNoteBlock { AssetFileName = "missing-image.png" });
            blocks.Add(new TextNoteBlock { Text = "second block $y$ text" });
            panel.Window.Left = 120;
            panel.Window.Top = 120;
            panel.Window.Topmost = true;
            DrainDispatcher();
            var output = new CapturedOutput();
            var run = new NoteRichTextRealInputTests.Run(panel.Window, output);
            var previousLanguage = InputLanguageManager.Current.CurrentInputLanguage;
            try
            {
                Assert.True(run.EnsureForeground(), "the panel could not take the foreground");
                var editor = RichEditors(panel)[0];
                var second = RichEditors(panel)[1];
                List<InlineFormulaElement> Formulas() => editor.FormulaElements.ToList();

                run.ClickElement(editor);
                run.Check("a click focuses the empty rich block", editor.IsKeyboardFocusWithin, "");
                try { InputLanguageManager.Current.CurrentInputLanguage = new CultureInfo("he-IL"); } catch (ArgumentException) { }
                run.Pump(200);

                run.Type("4בחירה2 ");
                run.Check("1. Hebrew 4בחירה2 + Space converts", Formulas().Count == 1 && Formulas()[0].Latex == @"\binom{4}{2}"
                    && Formulas()[0].Input?.Input == "4בחירה2" && typed.Text.EndsWith(' '), typed.Text);
                run.Type("sqrt9 ");
                run.Check("2. sqrt9 + Space converts", Formulas().Count == 2 && Formulas()[1].Latex == @"\sqrt{9}", typed.Text);
                run.Type("7איקס ");
                run.Check("3. 7איקס + Space converts", Formulas().Count == 3 && Formulas()[2].Latex == "7x", typed.Text);
                run.Type("H2O ");
                run.Check("4. H2O + Space stays prose", Formulas().Count == 3 && typed.Text.EndsWith("H2O ", StringComparison.Ordinal), typed.Text);
                run.TypeFast("4בחירה2 sqrt9 איקסבריבוע ");
                run.Check("5. a fast sequence converts every word", Formulas().Count == 6, $"{Formulas().Count} formulas");

                run.Chord(RealKey.Control, RealKey.Z);
                run.Check("6. Ctrl+Z restores the last word as typed text", Formulas().Count == 5
                    && typed.Text.EndsWith("איקסבריבוע ", StringComparison.Ordinal), typed.Text);
                run.Chord(RealKey.Control, RealKey.Y);
                run.Check("7. Ctrl+Y converts it again", Formulas().Count == 6, $"{Formulas().Count} formulas");

                var inspector = editor.FormulaInspector;
                bool Editing(InlineFormulaElement formula) => inspector.IsOpen && ReferenceEquals(inspector.Formula, formula);

                run.ClickElement(Formulas()[0], clicks: 2);
                run.Pump(400);
                var first = Formulas()[0];
                run.Check("8a. the Inspector uses dark Notes-paper ink, and the text has no block selection",
                    editor.Selection.IsEmpty && !first.IsHighlighted
                    && inspector.Field.Foreground is SolidColorBrush sourceInk
                    && sourceInk.Color == Color.FromRgb(32, 33, 36), inspector.Field.Foreground);
                run.Check("8. a double-click opens the Inspector on the original input, and it stays open", Editing(first)
                    && inspector.Field.IsKeyboardFocused && inspector.Field.Text == "4בחירה2", inspector.Field.Text);
                run.TypeKeys("12");
                run.Check("8b. real virtual-key typing inserts characters", inspector.Field.Text == "4בחירה212", inspector.Field.Text);
                run.Chord(RealKey.Back);
                run.Chord(RealKey.Back);
                run.Check("8c. Backspace deletes", inspector.Field.Text == "4בחירה2", inspector.Field.Text);
                run.Chord(RealKey.Control, RealKey.A);
                run.Type("5בחירה3");
                run.Check("9. Ctrl+A then typing replaces the source", inspector.Field.Text == "5בחירה3", inspector.Field.Text);
                run.Chord(RealKey.Control, RealKey.Z);
                run.Check("9b. Ctrl+Z undoes inside the field only", inspector.Field.Text != "5בחירה3" && Formulas()[0].Latex == @"\binom{4}{2}", inspector.Field.Text);
                run.Chord(RealKey.Control, RealKey.Y);
                run.Check("9c. Ctrl+Y redoes inside the field", inspector.Field.Text == "5בחירה3", inspector.Field.Text);
                run.Chord(RealKey.Enter);
                run.Check("10. Enter commits and renders", !inspector.IsOpen && Formulas()[0].Latex == @"\binom{5}{3}", Formulas()[0].Latex);

                run.ClickElement(Formulas()[0], clicks: 2);
                run.TypeKeys("9");
                run.Chord(RealKey.Escape);
                run.Check("11. Esc cancels the draft", !inspector.IsOpen && Formulas()[0].Latex == @"\binom{5}{3}"
                    && Formulas()[0].Input?.Input == "5בחירה3" && panel.Window.IsVisible, Formulas()[0].Latex);

                run.ClickElement(Formulas()[1], clicks: 2);
                run.Chord(RealKey.Control, RealKey.A);
                run.Type("sqrt16");
                run.ClickElement(second);
                run.Check("12. a click elsewhere commits", !inspector.IsOpen && Formulas()[1].Latex == @"\sqrt{16}", Formulas()[1].Latex);

                run.ClickElement(Formulas()[0], clicks: 2);
                run.Chord(RealKey.Control, RealKey.A);
                run.Type("6בחירה2");
                run.ClickElement(Formulas()[2], clicks: 2);
                run.Check("13. double-clicking formula B commits A and edits B", Formulas()[0].Latex == @"\binom{6}{2}"
                    && Editing(Formulas()[2]), $"{Formulas()[0].Latex}; editing {inspector.Formula?.Latex}; focus {Keyboard.FocusedElement?.GetType().Name}");
                run.Chord(RealKey.Escape);

                run.ClickElement(Formulas()[0], clicks: 2);
                run.Chord(RealKey.Control, RealKey.A);
                run.Type("4בחירה");
                run.Chord(RealKey.Enter);
                run.Check("14. an invalid edit stays open and marked", Editing(Formulas()[0]) && inspector.IsInvalid
                    && inspector.Field.Text == "4בחירה", inspector.Field.Text);
                var sourceInB = second.FormulaElements.First();
                run.ClickElement(sourceInB, clicks: 2);
                run.Check("14b. double-clicking B while A is invalid reverts A and opens B at once",
                    Formulas()[0].Latex == @"\binom{6}{2}" && Editing(sourceInB) && !inspector.IsInvalid
                    && !Formulas()[0].IsActive && sourceInB.IsActive, inspector.Formula?.Latex);
                run.Chord(RealKey.Escape);

                run.ClickElement(Formulas()[0], clicks: 2);
                run.Chord(RealKey.Control, RealKey.A);
                run.Type("7בחירה2");
                var elsewhere = new Window { Width = 200, Height = 120, Left = panel.Window.Left + panel.Window.ActualWidth + 40, Top = panel.Window.Top, Title = "elsewhere" };
                elsewhere.Show();
                var switched = run.SwitchTo(elsewhere);
                run.Check("14c. leaving the app keeps the Inspector and its draft", !switched || Editing(Formulas()[0]) && inspector.Field.Text == "7בחירה2", switched ? "switched" : "Windows kept the foreground");
                elsewhere.Close();
                run.EnsureForeground();
                run.Pump(200);
                run.Check("14d. coming back returns to the field with the draft", Editing(Formulas()[0])
                    && inspector.Field.IsKeyboardFocused && inspector.Field.Text == "7בחירה2", Keyboard.FocusedElement?.GetType().Name);
                run.Chord(RealKey.Escape);

                var count = Formulas().Count;
                run.ClickElement(Formulas()[1], right: true);
                var convert = editor.ContextMenu?.Items.OfType<MenuItem>().FirstOrDefault(item => Equals(item.Header, "Convert to text"));
                if (convert is not null && convert.IsVisible) run.ClickElement(convert);
                run.Check("15. Convert to text turns the formula into its source text", Formulas().Count == count - 1
                    && typed.Text.Contains("sqrt16", StringComparison.Ordinal), typed.Text);

                var deep = new TextNoteBlock
                {
                    Text = string.Join("\n", Enumerable.Range(0, 82)
                        .Select(i => $"Line {i} with $x_{{{i}}}$ and enough words to wrap שלום end."))
                };
                blocks.Insert(0, deep);
                blocks.Insert(1, new ImageNoteBlock { AssetFileName = "missing-image.png" }); // two adjacent text blocks would be merged
                run.Pump(300);
                var deepEditor = RichEditors(panel).Single(item => ReferenceEquals(item.DataContext, deep));
                var deepFormula = deepEditor.FormulaElements.Single(item => item.Latex == "x_{40}");
                var view = Assert.IsType<NotesToolView>(panel.HostContent(ToolId.Notes));
                var scroll = Assert.IsType<ScrollViewer>(view.FindName("NotePageScrollViewer"));
                var formulaTop = deepFormula.TranslatePoint(new Point(), scroll).Y;
                scroll.ScrollToVerticalOffset(scroll.VerticalOffset + formulaTop - scroll.ViewportHeight / 2);
                run.Pump(200);
                var initialOffset = scroll.VerticalOffset;
                var observedOffsets = new List<double> { initialOffset };
                scroll.ScrollChanged += (_, e) =>
                {
                    if (e.VerticalChange != 0) observedOffsets.Add(scroll.VerticalOffset);
                };
                run.ClickElement(deepFormula, clicks: 2);
                run.Pump(400);
                run.TypeKeys("1");
                run.Check("16. a deep formula's Inspector never moves the Notes page",
                    Editing(deepFormula) && inspector.Field.Text == "x_{40}1"
                    && observedOffsets.Max(value => Math.Abs(value - initialOffset)) == 0,
                    string.Join(", ", observedOffsets.Select(value => value.ToString("0.0", CultureInfo.InvariantCulture))));

                var beforeWheel = scroll.VerticalOffset;
                run.Wheel(inspector.Field, -120);
                run.Check("16b. a real wheel over the Inspector scrolls the Notes page", scroll.VerticalOffset > beforeWheel,
                    $"{beforeWheel:0.0} -> {scroll.VerticalOffset:0.0}");
                for (var notch = 0; notch < 12 && inspector.Offscreen == FormulaOffscreen.None; notch++)
                    run.Wheel(inspector.IsHitTestVisible ? inspector.Field : deepEditor, -120);
                run.Check("16c. scrolled out of view, the Inspector hides and the chip appears",
                    inspector.Offscreen == FormulaOffscreen.Above && inspector.Opacity == 0 && inspector.Chip?.IsShown == true
                    && inspector.Field.Text == "x_{40}1", inspector.Offscreen);
                if (inspector.Chip is { IsShown: true } chip) run.ClickElement(chip);
                run.Check("16d. a real click on the chip brings the formula and its draft back",
                    inspector.Offscreen == FormulaOffscreen.None && inspector.Opacity == 1 && Editing(deepFormula)
                    && inspector.Field.IsKeyboardFocused && inspector.Field.Text == "x_{40}1", inspector.Offscreen);
                run.Chord(RealKey.Escape);
                run.Check("the panel and Notes are still there", panel.Window.IsVisible && editor.IsLoaded, "");

                scroll.ScrollToTop();
                run.Pump(200);
                var topFormula = deepEditor.FormulaElements.First();
                run.ClickElement(topFormula);
                run.Check("17. a single formula click places a caret with no sticky selection",
                    deepEditor.Selection.IsEmpty && !topFormula.IsHighlighted && !topFormula.IsActive, "");
                run.ClickElement(topFormula, clicks: 2);
                run.Pump(200);
                run.Check("18. double-click after a single click opens only the Inspector",
                    topFormula.IsActive && Editing(topFormula) && deepEditor.Selection.IsEmpty && !topFormula.IsHighlighted, "");
                run.Chord(RealKey.Escape);

                editor.BringIntoView();
                run.Pump(300);
                var target = Formulas().First(formula => formula.Input?.Input == "6בחירה2");
                var before = Formulas().Count;
                run.ClickElement(target, clicks: 2);
                run.Check("19. the Inspector shows its Convert to text action", Editing(target) && inspector.ConvertButton.IsVisible, "");
                run.ClickElement(inspector.ConvertButton);
                var converted = typed.Text.IndexOf("6בחירה2", StringComparison.Ordinal);
                run.Check("20. a real click on Convert to text leaves the source as prose, caret after it",
                    !inspector.IsOpen && Formulas().Count == before - 1 && converted >= 0
                    && editor.IsKeyboardFocused && editor.CaretIndex == converted + "6בחירה2".Length, typed.Text);
                run.Type(" ");
                run.Check("21. an immediate Space converts it again (no never-convert flag)",
                    Formulas().Count == before && Formulas().Any(formula => formula.Input?.Input == "6בחירה2"), typed.Text);

                // A long LaTeX source: the thin bar, the real horizontal wheel, a real thumb drag.
                const string longLatex = @"\frac{1234567890123}{4567890123456789}\frac{1234567890}{12345}";
                var wide = new TextNoteBlock { Text = $"wide ${longLatex}$ end" };
                blocks.Insert(0, wide);
                blocks.Insert(1, new ImageNoteBlock { AssetFileName = "missing-image.png" });
                run.Pump(300);
                scroll.ScrollToTop();
                run.Pump(300);
                var wideEditor = RichEditors(panel).Single(item => ReferenceEquals(item.DataContext, wide));
                var wideFormula = wideEditor.FormulaElements.Single();
                run.ClickElement(wideFormula, clicks: 2);
                var line = inspector.SourceLine!;
                var bar = inspector.SourceScrollBar!;
                run.Check("22. a long source shows the thin horizontal bar; the Inspector stays 232 wide",
                    Editing(wideFormula) && bar.IsVisible && bar.ActualHeight <= 4 && inspector.ActualWidth == 232, $"{bar.Visibility} {inspector.ActualWidth}");
                run.Chord(RealKey.Home);
                run.Check("23. Home brings the line and its bar to the start", line.HorizontalOffset < 1 && bar.Value < 1, line.HorizontalOffset);
                var pageBefore = scroll.VerticalOffset;
                run.HorizontalWheel(inspector.Field, 120);
                var afterWheel = line.HorizontalOffset;
                run.Check("24. a real horizontal wheel (WM_MOUSEHWHEEL) over the source scrolls it right, not the page",
                    afterWheel > 10 && scroll.VerticalOffset == pageBefore && Editing(wideFormula), $"{afterWheel:0.0}, page {scroll.VerticalOffset - pageBefore:0.0}");
                run.HorizontalWheel(inspector.Field, -120);
                run.Check("25. and back left", line.HorizontalOffset < afterWheel, line.HorizontalOffset);
                run.HorizontalWheel(inspector.Field, 120, shiftVertical: true);
                run.Check("26. Shift + the vertical wheel over the source scrolls it sideways too", line.HorizontalOffset > 10, line.HorizontalOffset);
                run.Chord(RealKey.Home);
                var thumb = ((System.Windows.Controls.Primitives.Track)bar.Template.FindName("PART_Track", bar)).Thumb;
                run.DragSideways(thumb, 60);
                run.Check("27. dragging the thumb with the real mouse scrolls the source; nothing closes or commits",
                    line.HorizontalOffset > 10 && Editing(wideFormula) && inspector.Field.Text == longLatex
                    && wide.Text == $"wide ${longLatex}$ end" && scroll.VerticalOffset == pageBefore, line.HorizontalOffset);
                var pageBeforeVertical = scroll.VerticalOffset;
                run.Wheel(inspector.Field, -120);
                run.Check("28. the real vertical wheel over the same field still scrolls the Notes page",
                    scroll.VerticalOffset > pageBeforeVertical, $"{pageBeforeVertical:0.0} -> {scroll.VerticalOffset:0.0}");
                run.Chord(RealKey.Escape);
            }
            finally
            {
                InputLanguageManager.Current.CurrentInputLanguage = previousLanguage;
                var log = Environment.GetEnvironmentVariable("FLOATINGTOOLS_REAL_INPUT_LOG");
                if (!string.IsNullOrEmpty(log)) File.WriteAllLines(log, run.Results);
            }

            Assert.False(run.Aborted, string.Join(Environment.NewLine, run.Results));
            Assert.DoesNotContain(run.Results, line => line.StartsWith("FAIL", StringComparison.Ordinal));
        }, TimeSpan.FromMinutes(2)); // real pointer and keys take longer than the shared 20 s
    }

    private sealed class CapturedOutput : ITestOutputHelper
    {
        public List<string> Lines { get; } = [];
        public void WriteLine(string message) => Lines.Add(message);
        public void WriteLine(string format, params object[] args) => Lines.Add(string.Format(CultureInfo.InvariantCulture, format, args));
    }
}
