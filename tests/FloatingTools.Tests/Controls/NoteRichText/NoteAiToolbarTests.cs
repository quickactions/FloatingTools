using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Ai;
using FloatingTools.App.Notes.MathInput;
using FloatingTools.App.Services;
using FloatingTools.Tests.Notes.Ai;
using static FloatingTools.Tests.Controls.NoteRichText.NoteFormattingToolbarTests;
using Fixture = FloatingTools.Tests.Controls.NoteRichText.NotesRichEditorViewTests.Fixture;
using Mode = FloatingTools.App.Controls.NoteRichText.NoteFormattingToolbar.ToolbarMode;
using Flyout = FloatingTools.App.Controls.NoteRichText.NoteFormattingToolbar.ToolbarFlyout;

namespace FloatingTools.Tests.Controls.NoteRichText;

/// <summary>
/// Contextual AI in the Notes formatting toolbar, with a scripted provider (no network): the
/// toolbar's one stable shell across formatting and AI states, the selection it keeps, what
/// each action does with a reply, and that the note changes only on Replace or Insert below,
/// once, as one undo step, and never for stale text.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NoteAiToolbarTests
{
    internal const string Sample = "The quick brown fox jumps over the lazy dog\nA second line with more words here";

    internal sealed class Harness(Fixture fixture, NoteRichTextEditor editor, FakeNoteAiService service, NoteAiAssistant assistant)
    {
        public Fixture F { get; } = fixture;
        public NoteRichTextEditor Editor { get; } = editor;
        public FakeNoteAiService Service { get; } = service;
        public NoteAiAssistant Assistant { get; } = assistant;
        public NoteFormattingToolbar Toolbar => Editor.FormattingToolbar;
        public List<(string Question, string Selection, string Answer)> QuickChat { get; } = [];
        public bool QuickChatAccepts { get; set; } = true;

        public NoteFormattingToolbar Select(int start, int length)
        {
            Editor.Select(start, length);
            F.Drain();
            Assert.True(Toolbar.IsShown, "the toolbar shows for a selection");
            return Toolbar;
        }

        /// <summary>Selects, then opens AI with a click on the AI button.</summary>
        public NoteFormattingToolbar OpenAi(int start, int length)
        {
            var toolbar = Select(start, length);
            Press(F, toolbar.AiButton);
            Assert.Equal(Mode.AiActions, toolbar.Mode);
            return toolbar;
        }

        public void Finish()
        {
            Wait(Toolbar.AiRequestTask);
            F.Drain();
        }

        public void Wait(Task task)
        {
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (!task.IsCompleted && DateTime.UtcNow < deadline) F.Drain();
            Assert.True(task.IsCompleted, "the request did not finish");
        }

        public string ResultText => string.Concat(Toolbar.AiResultText.Inlines.OfType<System.Windows.Documents.Run>().Select(run => run.Text));
    }

    internal static void RunAi(
        Action<Harness> test,
        string text = Sample,
        double width = 460,
        ApplicationDisplayLanguage language = ApplicationDisplayLanguage.English,
        bool quickChat = true,
        TextNoteBlock? block = null) =>
        Run(width, (f, editor) =>
        {
            var service = new FakeNoteAiService();
            Harness? harness = null;
            var assistant = new NoteAiAssistant(
                service,
                isRenderableLatex: null,
                openInQuickChat: quickChat
                    ? (question, selection, answer) =>
                    {
                        if (!harness!.QuickChatAccepts) return Task.FromResult(false);
                        harness.QuickChat.Add((question, selection, answer));
                        return Task.FromResult(true);
                    }
                    : null,
                language: language,
                localInterpreter: () => ShorthandMathInterpreter.Default);
            harness = new Harness(f, editor, service, assistant);
            NoteFormattingToolbar.SetAssistant(f.View, assistant);
            var copy = NoteFormattingToolbar.CopyText;
            try
            {
                test(harness);
            }
            finally
            {
                NoteFormattingToolbar.CopyText = copy;
            }
        }, block ?? new TextNoteBlock { Text = text });

    private static Rect Bounds(FrameworkElement element, Visual relativeTo) =>
        element.TransformToVisual(relativeTo).TransformBounds(new Rect(element.RenderSize));

    private static List<NoteFormattingToolbarButton> ActionButtons(NoteFormattingToolbar toolbar) =>
    [
        toolbar.AiRewriteButton, toolbar.AiCorrectButton, toolbar.AiTranslateButton, toolbar.AiFormulaButton, toolbar.AiOtherButton,
    ];

    // ------------------------------------------------------------------ one stable toolbar

    [Fact]
    public void WithoutAnAssistant_ThereIsNoAiButton_AndTheToolbarIsAsBefore() => Run((f, editor) =>
    {
        editor.Select(4, 5);
        f.Drain();
        var toolbar = editor.FormattingToolbar;
        Assert.True(toolbar.IsShown);
        Assert.Equal(Visibility.Collapsed, toolbar.AiButton.Visibility);
        Assert.Equal(Visibility.Collapsed, toolbar.AiSeparator.Visibility);
        Assert.False(toolbar.EnterAi());
        Assert.Equal(Mode.Formatting, toolbar.Mode);
    }, new TextNoteBlock { Text = Sample });

    [Theory]
    [InlineData(ApplicationDisplayLanguage.English)]
    [InlineData(ApplicationDisplayLanguage.Hebrew)]
    public void EveryAiState_KeepsTheFormattingToolbarsExactSizeAndPlace(ApplicationDisplayLanguage language) => RunAi(h =>
    {
        var toolbar = h.Select(4, 5);
        var formatting = toolbar.StripBounds;
        var actual = new Size(toolbar.Strip.ActualWidth, toolbar.Strip.ActualHeight);
        Assert.Equal(Visibility.Visible, toolbar.AiButton.Visibility);

        void SameFootprint(string state)
        {
            h.F.Drain();
            Assert.True(toolbar.IsShown, state);
            Assert.Equal(formatting, toolbar.StripBounds);
            Assert.Equal(actual.Width, toolbar.Strip.ActualWidth, 3);
            Assert.Equal(actual.Height, toolbar.Strip.ActualHeight, 3);
        }

        Press(h.F, toolbar.AiButton);
        Assert.Equal(Mode.AiActions, toolbar.Mode);
        SameFootprint("AI actions");

        Press(h.F, toolbar.AiOtherButton);
        Assert.Equal(Mode.AiCustom, toolbar.Mode);
        SameFootprint("custom instruction");

        Press(h.F, toolbar.AiBackButton);
        Assert.Equal(Mode.AiActions, toolbar.Mode);
        SameFootprint("back to the actions");

        var pending = h.Service.Holds();
        Press(h.F, toolbar.AiRewriteButton);
        Assert.Equal(Mode.AiBusy, toolbar.Mode);
        SameFootprint("processing");

        pending.SetResult(new NoteAiResponse(NoteAiResponseKind.Replacement, "swift", []));
        h.Finish();
        Assert.Equal(Mode.AiActions, toolbar.Mode);
        Assert.Equal(Flyout.AiResult, toolbar.OpenFlyout);
        SameFootprint("a result is shown");

        Press(h.F, toolbar.AiCloseButton);
        Press(h.F, toolbar.AiBackButton);
        Assert.Equal(Mode.Formatting, toolbar.Mode);
        SameFootprint("formatting again");
        Assert.True(double.IsNaN(toolbar.Strip.Width), "the lock is released with AI");
    }, language: language);

    [Theory]
    [InlineData(ApplicationDisplayLanguage.English, 460)]
    [InlineData(ApplicationDisplayLanguage.Hebrew, 460)]
    [InlineData(ApplicationDisplayLanguage.English, 300)]
    [InlineData(ApplicationDisplayLanguage.Hebrew, 300)]
    public void AiActions_ArePackedNextToEachOther_InsideTheStrip_NothingClipped(ApplicationDisplayLanguage language, double width) => RunAi(h =>
    {
        var toolbar = h.OpenAi(4, 5);
        h.F.Drain();
        var strip = Bounds(toolbar.Strip, toolbar.Strip);
        var visible = ActionButtons(toolbar).Where(button => button.Visibility == Visibility.Visible).ToList();
        if (toolbar.AiMoreButton.Visibility == Visibility.Visible) visible.Add(toolbar.AiMoreButton);
        Assert.True(visible.Count >= 2, "at least an action and a way to the rest");
        Assert.Equal(5, visible.Count(button => !ReferenceEquals(button, toolbar.AiMoreButton)) + toolbar.AiOverflow.Count);

        // In reading order: Back, then every action directly after the one before it.
        var rightToLeft = language == ApplicationDisplayLanguage.Hebrew;
        var row = new List<FrameworkElement> { toolbar.AiBackButton };
        row.AddRange(visible);
        var boxes = row.Select(button => Bounds(button, toolbar.Strip)).ToList();
        for (var index = 1; index < boxes.Count; index++)
        {
            var gap = rightToLeft ? boxes[index - 1].Left - boxes[index].Right : boxes[index].Left - boxes[index - 1].Right;
            Assert.InRange(gap, -0.5, 4); // adjacent: only the buttons' own 1+1 px margins between them
            Assert.Equal(boxes[0].Height, boxes[index].Height, 1);
        }

        // The row starts at the leading edge, and every button is whole inside the strip.
        var leading = rightToLeft ? strip.Right - boxes[0].Right : boxes[0].Left - strip.Left;
        Assert.InRange(leading, 0, 8);
        foreach (var (button, box) in row.Zip(boxes))
        {
            Assert.True(box.Left >= strip.Left - 0.5 && box.Right <= strip.Right + 0.5, $"{button.Name} is inside the strip");
            var label = NoteFormattingToolbarActionTests.Child<TextBlock>(button);
            if (label is { Text.Length: > 0 }) Assert.True(label.ActualWidth <= button.ActualWidth, $"{button.Name}'s label is whole");
        }

        Assert.Equal(rightToLeft ? "נסח" : "Rewrite", toolbar.AiRewriteButton.Content);
        Assert.Equal(rightToLeft ? "תקן" : "Correct", toolbar.AiCorrectButton.Content);
        Assert.Equal(rightToLeft ? "תרגם" : "Translate", toolbar.AiTranslateButton.Content);
        Assert.Equal(rightToLeft ? "נוסחה" : "Formula", toolbar.AiFormulaButton.Content);
        Assert.Equal(rightToLeft ? "אחר" : "Other", toolbar.AiOtherButton.Content);
        Assert.NotNull(toolbar.AiRewriteButton.ToolTip);
    }, language: language, width: width);

    [Fact]
    public void ANarrowStrip_MovesTheLastActionsBehindMore_AndTheyStillWork() => RunAi(h =>
    {
        var toolbar = h.OpenAi(4, 5);
        Assert.NotEmpty(toolbar.AiOverflow); // English labels do not all fit a 300 px page's strip
        Assert.Equal(Visibility.Visible, toolbar.AiMoreButton.Visibility);
        Assert.Contains(NoteAiAction.Custom, toolbar.AiOverflow);
        var before = toolbar.StripBounds;

        Press(h.F, toolbar.AiMoreButton);
        Assert.Equal(Flyout.AiMore, toolbar.OpenFlyout);
        Assert.Equal(before, toolbar.StripBounds);
        var option = ((IEnumerable<NoteFormattingToolbar.ToolbarOption>)toolbar.AiMoreOptions.ItemsSource).Single(item => (NoteAiAction)item.Value! == NoteAiAction.Custom);
        toolbar.AiMoreOptions.UpdateLayout();
        Press(h.F, NoteFormattingToolbarActionTests.Child<NoteFormattingToolbarButton>(toolbar.AiMoreOptions.ItemContainerGenerator.ContainerFromItem(option))!);

        Assert.Equal(Mode.AiCustom, toolbar.Mode);
        Assert.Equal(Flyout.None, toolbar.OpenFlyout);
        Assert.Equal(before, toolbar.StripBounds);
    }, width: 300);

    // ------------------------------------------------------------------ selection and focus

    [Fact]
    public void OpeningAiAndGoingBack_NeverTouchesTheSelectionOrTheKeyboard() => RunAi(h =>
    {
        var toolbar = h.Select(4, 5);
        Press(h.F, toolbar.AiButton);
        Assert.True(h.Editor.IsKeyboardFocusWithin);
        Assert.Equal((4, 5), (h.Editor.SelectionStart, h.Editor.SelectionLength));

        Press(h.F, toolbar.AiBackButton);
        Assert.Equal(Mode.Formatting, toolbar.Mode);
        Assert.True(toolbar.IsShown);
        Assert.True(h.Editor.IsKeyboardFocusWithin);
        Assert.Equal((4, 5), (h.Editor.SelectionStart, h.Editor.SelectionLength));
        Assert.Equal(Sample, h.Editor.Text.Replace("\r\n", "\n"));
        Assert.Empty(h.Service.Requests);

        // Formatting still works on that same selection.
        Press(h.F, toolbar.BoldButton);
        Assert.Equal("bold[4,9)", Marks(h.Editor));
    });

    [Fact]
    public void Other_PutsTheKeyboardInTheInstruction_AndBackReturnsItToTheTextWithItsSelection() => RunAi(h =>
    {
        var toolbar = h.OpenAi(4, 5);
        Press(h.F, toolbar.AiOtherButton);
        h.F.Drain();
        Assert.True(toolbar.AiInstruction.IsKeyboardFocused);
        Assert.Equal((4, 5), (h.Editor.SelectionStart, h.Editor.SelectionLength));

        Press(h.F, toolbar.AiBackButton);
        Assert.Equal(Mode.AiActions, toolbar.Mode);
        Assert.True(h.Editor.IsKeyboardFocusWithin);
        Assert.Equal((4, 5), (h.Editor.SelectionStart, h.Editor.SelectionLength));
        Assert.True(toolbar.IsShown);
    });
}
