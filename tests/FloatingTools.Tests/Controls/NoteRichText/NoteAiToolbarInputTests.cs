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
using static FloatingTools.Tests.Controls.NoteRichText.NoteAiToolbarTests;
using static FloatingTools.Tests.Controls.NoteRichText.NoteFormattingToolbarTests;
using Fixture = FloatingTools.Tests.Controls.NoteRichText.NotesRichEditorViewTests.Fixture;
using Mode = FloatingTools.App.Controls.NoteRichText.NoteFormattingToolbar.ToolbarMode;
using Flyout = FloatingTools.App.Controls.NoteRichText.NoteFormattingToolbar.ToolbarFlyout;

namespace FloatingTools.Tests.Controls.NoteRichText;

/// <summary>
/// Notes AI by keyboard and by routed mouse input, in Hebrew and English, light and dark, and
/// in a read-only note: no critical action needs the mouse, no page handler eats a toolbar
/// press, Esc and Back step out one state at a time, and focus always ends somewhere real.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NoteAiToolbarInputTests
{
    private static void Press(Harness h, Key key)
    {
        var focused = Assert.IsAssignableFrom<IInputElement>(Keyboard.FocusedElement);
        NoteFormattingToolbarActionTests.Key(h.F, focused, key);
    }

    // ------------------------------------------------------------------ keyboard

    [Fact]
    public void TheWholeFlow_WorksFromTheKeyboardAlone() => RunAi(h =>
    {
        var toolbar = h.Select(4, 5);
        Assert.True(toolbar.EnterKeyboardMode()); // Alt+F10
        Assert.True(toolbar.BoldButton.IsKeyboardFocused);
        toolbar.AiButton.Focus();
        Assert.True(toolbar.AiButton.IsKeyboardFocused);

        Press(h, Key.Enter);
        Assert.Equal(Mode.AiActions, toolbar.Mode);
        Assert.True(toolbar.AiRewriteButton.IsKeyboardFocused);

        // Arrow to Correct, Enter: the keyboard waits on Cancel while the request runs.
        toolbar.AiCorrectButton.Focus();
        var pending = h.Service.Holds();
        Press(h, Key.Enter);
        Assert.True(toolbar.IsAiBusy);
        Assert.True(toolbar.AiBackButton.IsKeyboardFocused);

        // The result arrives: Enter on Replace applies it and the keyboard is back in the text.
        pending.SetResult(new NoteAiResponse(NoteAiResponseKind.Replacement, "swift", []));
        h.Finish();
        Assert.True(toolbar.AiReplaceButton.IsKeyboardFocused);
        Press(h, Key.Enter);
        Assert.Equal(Sample.Replace("quick", "swift"), h.Editor.Text);
        Assert.True(h.Editor.IsKeyboardFocusWithin);
        Assert.Equal(9, h.Editor.CaretIndex);
    });

    [Fact]
    public void Escape_InTheToolbar_StepsBackOneStateAtATime() => RunAi(h =>
    {
        var toolbar = h.Select(4, 5);
        toolbar.EnterKeyboardMode();
        toolbar.AiButton.Focus();
        Press(h, Key.Enter);
        toolbar.AiRewriteButton.Focus();
        h.Service.Replies(NoteAiResponseKind.Replacement, "swift");
        Press(h, Key.Enter);
        h.Finish();
        Assert.Equal(Flyout.AiResult, toolbar.OpenFlyout);

        Press(h, Key.Escape); // the result
        Assert.Equal(Flyout.None, toolbar.OpenFlyout);
        Assert.Equal(Mode.AiActions, toolbar.Mode);
        Assert.True(toolbar.AiRewriteButton.IsKeyboardFocused);

        Press(h, Key.Escape); // AI
        Assert.Equal(Mode.Formatting, toolbar.Mode);
        Assert.True(toolbar.AiButton.IsKeyboardFocused);

        Press(h, Key.Escape); // the toolbar's keyboard mode
        Assert.True(h.Editor.IsKeyboardFocusWithin);
        Assert.True(toolbar.IsShown);
        Assert.Equal((4, 5), (h.Editor.SelectionStart, h.Editor.SelectionLength));
        Assert.Equal(Sample, h.Editor.Text);
    });

    [Fact]
    public void Escape_InTheText_ClosesTheResult_ThenAi_ThenTheToolbar() => RunAi(h =>
    {
        var toolbar = h.OpenAi(4, 5);
        h.Service.Replies(NoteAiResponseKind.Replacement, "swift");
        NoteFormattingToolbarTests.Press(h.F, toolbar.AiRewriteButton);
        h.Finish();
        Assert.True(h.Editor.IsKeyboardFocusWithin);

        Press(h, Key.Escape);
        Assert.Equal(Flyout.None, toolbar.OpenFlyout);
        Assert.Equal(Mode.AiActions, toolbar.Mode);
        Press(h, Key.Escape);
        Assert.Equal(Mode.Formatting, toolbar.Mode);
        Assert.True(toolbar.IsShown);
        Press(h, Key.Escape);
        Assert.False(toolbar.IsShown); // as before AI existed: Esc hides the toolbar for this selection
        Assert.Equal(Sample, h.Editor.Text);
        Assert.Equal((4, 5), (h.Editor.SelectionStart, h.Editor.SelectionLength));
    });

    [Fact]
    public void Escape_InTheText_CancelsARunningRequest() => RunAi(h =>
    {
        var toolbar = h.OpenAi(4, 5);
        h.Service.Holds();
        NoteFormattingToolbarTests.Press(h.F, toolbar.AiRewriteButton);
        Assert.True(toolbar.IsAiBusy);

        Press(h, Key.Escape);
        Assert.True(h.Service.Tokens[0].IsCancellationRequested);
        Assert.Equal(Mode.AiActions, toolbar.Mode);
        Assert.True(h.Editor.IsKeyboardFocusWithin);
    });

    [Fact]
    public void TheInstruction_IsTypedAndSentWithEnter_AndEscLeavesItForTheText() => RunAi(h =>
    {
        var toolbar = h.OpenAi(4, 5);
        NoteFormattingToolbarTests.Press(h.F, toolbar.AiOtherButton);
        h.F.Drain();
        Assert.True(toolbar.AiInstruction.IsKeyboardFocused);
        h.F.Type(toolbar.AiInstruction, "How many letters?");
        Assert.Equal("How many letters?", toolbar.AiInstruction.Text);
        Assert.Equal(Sample, h.Editor.Text); // typed into the instruction, not into the note

        h.Service.Replies(NoteAiResponseKind.Answer, "Five.");
        Press(h, Key.Enter);
        h.Finish();
        Assert.Equal("How many letters?", Assert.Single(h.Service.Requests).Instruction);
        Assert.Equal("Five.", h.ResultText);
        // An answer is only read: the keyboard is on Close, so Enter cannot change the note.
        Assert.True(toolbar.AiCloseButton.IsKeyboardFocused);
        Press(h, Key.Enter);
        Assert.Equal(Flyout.None, toolbar.OpenFlyout);
        Assert.True(toolbar.AiInstruction.IsKeyboardFocused); // back in the instruction, to ask again
        Assert.Equal(Sample, h.Editor.Text);

        Press(h, Key.Escape);
        Assert.Equal(Mode.AiActions, toolbar.Mode);
        Press(h, Key.Escape);
        Assert.Equal(Mode.Formatting, toolbar.Mode);
        Assert.True(toolbar.IsShown);
    });

    [Fact]
    public void EscapeInTheInstruction_WithoutKeyboardMode_ReturnsTheKeyboardToTheText() => RunAi(h =>
    {
        var toolbar = h.OpenAi(4, 5);
        NoteFormattingToolbarTests.Press(h.F, toolbar.AiOtherButton);
        h.F.Drain();
        Assert.True(toolbar.AiInstruction.IsKeyboardFocused);

        Press(h, Key.Escape);
        h.F.Drain();
        Assert.Equal(Mode.AiActions, toolbar.Mode);
        Assert.True(h.Editor.IsKeyboardFocusWithin);
        Assert.Equal((4, 5), (h.Editor.SelectionStart, h.Editor.SelectionLength));
        Assert.True(toolbar.IsShown);
    });

    [Fact]
    public void CtrlK_DuringAi_GoesBackToFormattingForTheLink() => RunAi(h =>
    {
        var toolbar = h.OpenAi(4, 5);
        Assert.True(h.Editor.EditLink());
        h.F.Drain();
        Assert.Equal(Mode.Formatting, toolbar.Mode);
        Assert.Equal(Flyout.Link, toolbar.OpenFlyout);
        Assert.True(double.IsNaN(toolbar.Strip.Width));
    });

    // ------------------------------------------------------------------ routed mouse input

    [Fact]
    public void APressOnAnyAiControl_IsNotEatenByThePage_AndNeverMovesTheSelection() => RunAi(h =>
    {
        var toolbar = h.Select(4, 5);

        void PressIsFree(UIElement control, string name)
        {
            // The press as the mouse sends it: tunnelling from the window down to the control.
            var press = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseDownEvent };
            control.RaiseEvent(press);
            Assert.False(press.Handled, $"{name}: a handler above the toolbar consumed the press");
            var down = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = Mouse.MouseDownEvent };
            control.RaiseEvent(down);
            h.F.Drain();
            Assert.True(toolbar.IsShown, $"{name}: the toolbar is still there");
            Assert.Equal((4, 5), (h.Editor.SelectionStart, h.Editor.SelectionLength));
            Assert.True(h.Editor.IsKeyboardFocusWithin, $"{name}: the text keeps the keyboard");
        }

        PressIsFree(toolbar.AiButton, "AI");
        NoteFormattingToolbarTests.Press(h.F, toolbar.AiButton);
        foreach (var button in new[] { toolbar.AiBackButton, toolbar.AiRewriteButton, toolbar.AiCorrectButton, toolbar.AiTranslateButton, toolbar.AiFormulaButton, toolbar.AiOtherButton })
            PressIsFree(button, button.Name);

        h.Service.Replies(NoteAiResponseKind.Formula, "", @"\frac{1}{2}", @"\frac{2}{1}");
        NoteFormattingToolbarTests.Press(h.F, toolbar.AiFormulaButton);
        h.Finish();
        Assert.Equal(Flyout.AiResult, toolbar.OpenFlyout);
        foreach (var button in new[] { toolbar.AiReplaceButton, toolbar.AiInsertButton, toolbar.AiCloseButton })
        {
            PressIsFree(button, button.Name);
            Assert.Equal(Flyout.AiResult, toolbar.OpenFlyout); // a press inside the result does not dismiss it
        }

        var choice = ((IEnumerable<NoteFormattingToolbarButton>)toolbar.AiFormulaChoices.ItemsSource).Last();
        PressIsFree(choice, "a formula choice");
        Assert.Equal(Flyout.AiResult, toolbar.OpenFlyout);
        Assert.Equal(Sample, h.Editor.Text);
    });

    [Fact]
    public void APressElsewhere_DismissesTheResult_WithoutApplyingIt() => RunAi(h =>
    {
        var toolbar = h.OpenAi(4, 5);
        h.Service.Replies(NoteAiResponseKind.Replacement, "swift");
        NoteFormattingToolbarTests.Press(h.F, toolbar.AiRewriteButton);
        h.Finish();

        h.F.Scroll.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseDownEvent });
        h.F.Drain();
        Assert.Equal(Flyout.None, toolbar.OpenFlyout);
        Assert.Null(toolbar.AiOutcome);
        Assert.Equal(Sample, h.Editor.Text);
    });

    [Fact]
    public void TheWheelOverTheToolbar_StillScrollsThePage_DuringAi() => RunAi(h =>
    {
        var toolbar = h.OpenAi(4, 5);
        var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120) { RoutedEvent = UIElement.MouseWheelEvent };
        toolbar.AiRewriteButton.RaiseEvent(wheel);
        Assert.True(wheel.Handled); // forwarded to the page, as for the formatting buttons
        Assert.Equal(Mode.AiActions, toolbar.Mode);
    });

    // ------------------------------------------------------------------ Hebrew interface

    [Fact]
    public void InHebrew_TheAiControlsReadRightToLeft_WithTheShortHebrewLabels() => RunAi(h =>
    {
        var toolbar = h.OpenAi(0, 9);
        Assert.Equal(FlowDirection.RightToLeft, toolbar.AiStrip.FlowDirection);
        Assert.Equal("חזרה לעיצוב", toolbar.AiBackButton.ToolTip);
        // Back is at the right edge, the actions follow it leftwards.
        var back = toolbar.AiBackButton.TransformToVisual(toolbar.Strip).TransformBounds(new Rect(toolbar.AiBackButton.RenderSize));
        var rewrite = toolbar.AiRewriteButton.TransformToVisual(toolbar.Strip).TransformBounds(new Rect(toolbar.AiRewriteButton.RenderSize));
        Assert.True(back.Left > rewrite.Right - 0.5, $"{back} / {rewrite}");

        NoteFormattingToolbarTests.Press(h.F, toolbar.AiOtherButton);
        Assert.Equal("מה לעשות, או שאלה", toolbar.AiInstruction.Tag);
        Assert.Equal(FlowDirection.RightToLeft, toolbar.AiInstruction.FlowDirection);
        NoteFormattingToolbarTests.Press(h.F, toolbar.AiBackButton);

        h.Service.Replies(NoteAiResponseKind.Replacement, "Hello world");
        NoteFormattingToolbarTests.Press(h.F, toolbar.AiTranslateButton);
        h.Finish();
        Assert.Equal("English", Assert.Single(h.Service.Requests).TargetLanguage);
        Assert.Equal("Hebrew", h.Service.Requests[0].AnswerLanguage);
        Assert.Equal("החלף", toolbar.AiReplaceButton.Content);
        Assert.Equal("הוסף מתחת", toolbar.AiInsertButton.Content);
        Assert.Equal("ביטול", toolbar.AiCloseButton.Content);
        Assert.Equal(FlowDirection.RightToLeft, toolbar.AiResultPanel.FlowDirection);
        Assert.Equal(FlowDirection.LeftToRight, toolbar.AiResultText.FlowDirection); // the English translation reads left to right

        NoteFormattingToolbarTests.Press(h.F, toolbar.AiReplaceButton);
        Assert.StartsWith("Hello world", h.Editor.Text);
    }, text: "שלום עולם זה טקסט בעברית", language: ApplicationDisplayLanguage.Hebrew);

    [Fact]
    public void InHebrew_AFailureIsSaidInHebrew() => RunAi(h =>
    {
        var toolbar = h.OpenAi(0, 4);
        h.Service.Fails(NoteAiFailureKind.NotConfigured);
        NoteFormattingToolbarTests.Press(h.F, toolbar.AiRewriteButton);
        h.Finish();
        Assert.Equal("כדי להשתמש ב-AI יש להוסיף בהגדרות מפתח API לספק שנבחר.", h.ResultText);
        Assert.Equal("ניסיון נוסף", toolbar.AiRetryButton.Content);
        Assert.Equal("סגירה", toolbar.AiCloseButton.Content);
    }, text: "שלום עולם", language: ApplicationDisplayLanguage.Hebrew);

    [Fact]
    public void TheLanguageFollowsTheApp_WhileNotesIsOpen() => RunAi(h =>
    {
        var toolbar = h.OpenAi(4, 5);
        Assert.Equal("Rewrite", toolbar.AiRewriteButton.Content);
        NoteFormattingToolbarTests.Press(h.F, toolbar.AiBackButton);

        h.Assistant.Language = ApplicationDisplayLanguage.Hebrew; // changed in Settings
        NoteFormattingToolbarTests.Press(h.F, toolbar.AiButton);
        Assert.Equal("נסח", toolbar.AiRewriteButton.Content);
        Assert.Equal(FlowDirection.RightToLeft, toolbar.AiStrip.FlowDirection);
    });

    // ------------------------------------------------------------------ themes

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void TheAiControls_AreNotesPaperInBothThemes(string theme) => WpfTestApplication.RunInTheme(theme, () =>
    {
        using var f = new Fixture([new TextNoteBlock { Text = Sample }], rich: null, 460);
        var service = new FakeNoteAiService().Replies(NoteAiResponseKind.Replacement, "swift");
        NoteFormattingToolbar.SetAssistant(f.View, new NoteAiAssistant(service));
        var editor = f.Editor(f.First);
        f.FocusEditor(editor);
        editor.Select(4, 5);
        f.Drain();
        var toolbar = editor.FormattingToolbar;
        var formatting = toolbar.StripBounds;
        NoteFormattingToolbarTests.Press(f, toolbar.AiButton);
        NoteFormattingToolbarTests.Press(f, toolbar.AiRewriteButton);
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!toolbar.AiRequestTask.IsCompleted && DateTime.UtcNow < deadline) f.Drain();
        f.Drain();

        // White paper and dark ink, whatever the app theme: the toolbar belongs to the note.
        var paper = ((SolidColorBrush)Application.Current.FindResource("NotesPaperBackground")).Color;
        var ink = ((SolidColorBrush)Application.Current.FindResource("NotesPaperInk")).Color;
        Assert.Equal(Colors.White, paper);
        Assert.Equal(paper, ((SolidColorBrush)toolbar.Strip.Background).Color);
        Assert.Equal(paper, ((SolidColorBrush)toolbar.Flyout.Background).Color);
        Assert.Equal(ink, ((SolidColorBrush)toolbar.AiCorrectButton.Foreground).Color);
        // The action whose result is shown is marked like an active formatting button.
        Assert.Equal(FormattingButtonState.On, toolbar.AiRewriteButton.State);
        Assert.Equal(((SolidColorBrush)Application.Current.FindResource("NotesPaperControlActiveInk")).Color, ((SolidColorBrush)toolbar.AiRewriteButton.Foreground).Color);
        Assert.Equal(ink, ((SolidColorBrush)toolbar.AiReplaceButton.Foreground).Color);
        Assert.True(Contrast(ink, paper) >= 7, "labels are AAA on the paper");
        var muted = ((SolidColorBrush)Application.Current.FindResource("NotesPaperMutedInk")).Color;
        Assert.True(Contrast(muted, paper) >= 4.5, "hints and notes are AA on the paper");
        Assert.Equal(formatting, toolbar.StripBounds);
        Assert.Equal(Flyout.AiResult, toolbar.OpenFlyout);
    });

    private static double Contrast(Color a, Color b)
    {
        static double Channel(byte value)
        {
            var c = value / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        static double Luminance(Color c) => 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
        var (l1, l2) = (Luminance(a), Luminance(b));
        return (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);
    }

    // ------------------------------------------------------------------ read-only

    [Fact]
    public void AReadOnlyNote_HasNoAiPathToItsText() => WpfTestApplication.Run(() =>
    {
        using var f = new Fixture([new TextNoteBlock { Text = Sample }], rich: null, 460, readOnlyFutureFormat: true);
        var service = new FakeNoteAiService().Replies(NoteAiResponseKind.Replacement, "swift");
        NoteFormattingToolbar.SetAssistant(f.View, new NoteAiAssistant(service));
        var editor = f.Editor(f.First);
        editor.Focus();
        f.Drain();
        editor.Select(4, 5);
        f.Drain();

        var toolbar = editor.FormattingToolbar;
        Assert.True(editor.IsReadOnly);
        Assert.False(toolbar.IsShown); // as before: a note that cannot be edited has no editing toolbar
        Assert.False(toolbar.EnterAi());
        Assert.Empty(service.Requests);
        // And the editor's own apply operations refuse, whoever calls them.
        Assert.False(editor.ReplaceRange(4, 5, [new InlineTextSpan("swift")]));
        Assert.False(editor.InsertBelow(4, 5, [new InlineTextSpan("swift")]));
        Assert.Equal(Sample, f.First.Text);
    });

    // ------------------------------------------------------------------ narrow pages

    [Theory]
    [InlineData(260)]
    [InlineData(300)]
    [InlineData(340)]
    [InlineData(520)]
    public void AtAnyPageWidth_TheStripAndTheResultStayInsideThePage(double width) => RunAi(h =>
    {
        var toolbar = h.OpenAi(4, 5);
        AssertInsidePage(h.F, toolbar);
        var strip = toolbar.StripBounds;
        NoteFormattingToolbarTests.Press(h.F, toolbar.AiOtherButton.Visibility == Visibility.Visible ? toolbar.AiOtherButton : toolbar.AiMoreButton);
        if (toolbar.OpenFlyout == Flyout.AiMore) toolbar.RunAiAction(NoteAiAction.Custom);
        h.F.Drain();
        Assert.Equal(Mode.AiCustom, toolbar.Mode);
        Assert.Equal(strip, toolbar.StripBounds);
        // Back, the input and Send share the strip: the input takes what is left, never less than a usable field.
        Assert.True(toolbar.AiInstruction.ActualWidth >= 90, $"input {toolbar.AiInstruction.ActualWidth} at {width}");
        Assert.True(toolbar.AiSendButton.IsVisible);

        toolbar.AiInstruction.Text = "Explain";
        h.Service.Replies(NoteAiResponseKind.Answer, "A short answer that still needs a couple of lines to be shown in a narrow page.");
        toolbar.SendInstruction();
        h.Finish();
        Assert.Equal(Flyout.AiResult, toolbar.OpenFlyout);
        var flyout = toolbar.FlyoutBounds;
        Assert.True(flyout.Left >= 0 && flyout.Right <= h.F.Scroll.ViewportWidth + 0.5, $"{flyout} in {h.F.Scroll.ViewportWidth}");
        Assert.True(flyout.Top >= 0 && flyout.Bottom <= h.F.Scroll.ViewportHeight + 0.5, $"{flyout} in {h.F.Scroll.ViewportHeight}");
        Assert.False(flyout.IntersectsWith(Rect.Inflate(strip, -1, -1)), "the result does not cover the strip");
        Assert.Equal(strip, toolbar.StripBounds);
        // Every result action is whole inside the result surface.
        foreach (var button in toolbar.AiResultActions.Children.OfType<NoteFormattingToolbarButton>().Where(button => button.IsVisible))
        {
            var box = button.TransformToVisual(toolbar.Flyout).TransformBounds(new Rect(button.RenderSize));
            Assert.True(box.Left >= -0.5 && box.Right <= toolbar.Flyout.ActualWidth + 0.5, $"{button.Name} {box} in {toolbar.Flyout.ActualWidth} at {width}");
        }
    }, width: width);
}
