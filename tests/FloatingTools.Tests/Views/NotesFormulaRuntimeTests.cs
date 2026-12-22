using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FloatingTools.App.Controls;
using FloatingTools.App.Models;
using FloatingTools.App.Notes;
using FloatingTools.App.Services;
using FloatingTools.App.SharedUi.Controls;
using FloatingTools.App.SharedUi.Text;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;

namespace FloatingTools.Tests.Views;

/// <summary>Formula blocks in the real Notes view.</summary>
public sealed class NotesFormulaRuntimeTests
{
    [Theory]
    [InlineData(Key.Enter, ModifierKeys.None, "Commit")]
    [InlineData(Key.Enter, ModifierKeys.Control, "Commit")]
    [InlineData(Key.Enter, ModifierKeys.Shift, "None")]
    [InlineData(Key.Escape, ModifierKeys.None, "Cancel")]
    [InlineData(Key.A, ModifierKeys.None, "None")]
    public void EditorKeys_EnterAndCtrlEnterCommitShiftEnterIsANewLineEscCancels(
        Key key, ModifierKeys modifiers, string expected) =>
        Assert.Equal(expected, NotesToolView.ResolveFormulaEditorKey(key, modifiers).ToString());

    [Fact]
    public void Display_RendersCenteredVectorFormulaLeftToRightBesideHebrewText()
        => Run(f =>
        {
            var view = f.Element<FormulaView>("FormulaDisplayView");
            Assert.True(view.Result.IsRendered);
            Assert.True(view.ActualWidth > 10 && view.ActualHeight > 10);
            Assert.False(view.HasRenderError);
            Assert.Equal(Visibility.Collapsed, f.Element<StackPanel>("FormulaSourceFallback").Visibility);

            // The Hebrew note text is right-to-left; the formula never mirrors.
            Assert.Equal(FlowDirection.RightToLeft, f.TextEditor(f.Before).FlowDirection);
            Assert.Equal(FlowDirection.LeftToRight, f.Element<Grid>("FormulaBlockSurface").FlowDirection);
            Assert.Equal(FlowDirection.LeftToRight, view.FlowDirection);

            var display = f.Element<Border>("FormulaDisplay");
            var center = display.TranslatePoint(new Point(display.ActualWidth / 2, 0), f.Scroll).X;
            Assert.InRange(center, f.Scroll.ViewportWidth / 2 - 3, f.Scroll.ViewportWidth / 2 + 3);
            Assert.Equal(@"Formula: \frac{a}{b}", AutomationProperties.GetName(display));

            f.Vm.BeginFormulaEdit(f.Formula); f.Drain();
            var editor = f.Element<TextBox>("FormulaSourceEditor");
            Assert.Equal(FlowDirection.LeftToRight, editor.FlowDirection);
            Assert.Equal(TextAlignment.Left, editor.TextAlignment);
            Assert.Equal(FlowDirection.LeftToRight, f.Element<FormulaView>("FormulaPreviewView").FlowDirection);
            Assert.Equal("Formula source (LaTeX)", AutomationProperties.GetName(editor));
        });

    [Fact]
    public void Click_SelectsTheFormulaAndNotesOwnsStructuralKeys()
        => Run(f =>
        {
            PressMouse(f.Element<FormulaView>("FormulaDisplayView"), MouseButton.Left); f.Drain();

            Assert.Same(f.Formula, f.Vm.SelectedFormulaBlock);
            Assert.True(f.Formula.IsSelected);
            Assert.Equal(((SolidColorBrush)f.View.FindResource("FloatingToolsBrushSelection")).Color,
                ((SolidColorBrush)f.Element<Border>("FormulaDisplay").BorderBrush).Color);
            Assert.Same(f.View, FocusManager.GetFocusedElement(f.Window));
            Assert.False(f.Formula.IsEditing);
        });

    [Theory]
    [InlineData(Key.Enter)]
    [InlineData(Key.F2)]
    public void SelectedFormula_EnterOrF2_OpensTheEditorWithTheSource(Key key)
        => Run(f =>
        {
            f.Vm.SelectFormula(f.Formula); f.View.Focus(); f.Drain();
            // Modifiers are passed explicitly: the physical keyboard must not affect the test.
            Assert.True(f.View.HandleSelectedFormulaKeyAsync(key, ModifierKeys.None).GetAwaiter().GetResult()); f.Drain();

            Assert.True(f.Formula.IsEditing);
            Assert.Equal(Visibility.Collapsed, f.Element<Border>("FormulaDisplay").Visibility);
            var editor = f.Element<TextBox>("FormulaSourceEditor");
            Assert.True(editor.IsVisible);
            Assert.Equal(@"\frac{a}{b}", editor.Text);
            Assert.Same(editor, FocusManager.GetFocusedElement(f.Window));
        });

    [Fact]
    public void GenuineDoubleClick_OpensTheEditor()
        => Run(f =>
        {
            var view = f.Element<FormulaView>("FormulaDisplayView");
            PressMouse(view, MouseButton.Left, clickCount: 1);
            PressMouse(view, MouseButton.Left, clickCount: 2); f.Drain();
            Assert.True(f.Formula.IsEditing);
        });

    [Fact]
    public void SelectedFormulaKeys_DeleteCopyCutAndCtrlZ()
        => Run(f =>
        {
            f.Vm.SelectFormula(f.Formula); f.View.Focus();
            Assert.True(f.View.HandleSelectedFormulaKeyAsync(Key.Delete, ModifierKeys.None).GetAwaiter().GetResult()); f.Drain();
            Assert.Empty(f.Vm.ActiveBlocks.OfType<FormulaNoteBlock>());
            Assert.Equal(NotesHistoryAction.DocumentUndo, f.View.ResolveHistoryShortcut(Key.Z, ModifierKeys.Control));
            f.View.ExecuteDocumentHistoryAsync(NotesHistoryAction.DocumentUndo).GetAwaiter().GetResult(); f.Drain();
            Assert.Equal(f.Formula.Id, f.Vm.ActiveBlocks.OfType<FormulaNoteBlock>().Single().Id);
        });

    [Fact]
    public void EditorEnter_CommitsAsOneStepAndEscCancels()
        => Run(f =>
        {
            f.Vm.BeginFormulaEdit(f.Formula); f.Drain();
            var editor = f.Element<TextBox>("FormulaSourceEditor");
            editor.Text = @"\frac{a}{c}";
            Assert.Equal(@"\frac{a}{b}", f.Formula.Source);
            Assert.Equal(NotesHistoryAction.NativeUndo, f.ResolveHistoryWhileFocused(editor));

            f.View.HandleFormulaEditorKeyAsync(f.Vm, f.Formula, Key.Enter, ModifierKeys.None).GetAwaiter().GetResult(); f.Drain();
            Assert.Equal(@"\frac{a}{c}", f.Formula.Source);
            Assert.False(f.Formula.IsEditing);
            Assert.Same(f.Formula, f.Vm.SelectedFormulaBlock);
            Assert.Same(f.View, FocusManager.GetFocusedElement(f.Window));

            f.Vm.BeginFormulaEdit(f.Formula); f.Drain();
            f.Element<TextBox>("FormulaSourceEditor").Text = "discarded";
            f.View.HandleFormulaEditorKeyAsync(f.Vm, f.Formula, Key.Escape, ModifierKeys.None).GetAwaiter().GetResult(); f.Drain();
            Assert.Equal(@"\frac{a}{c}", f.Formula.Source);
            Assert.False(f.Formula.IsEditing);

            f.View.ExecuteDocumentHistoryAsync(NotesHistoryAction.DocumentUndo).GetAwaiter().GetResult(); f.Drain();
            Assert.Equal(@"\frac{a}{b}", f.Vm.ActiveBlocks.OfType<FormulaNoteBlock>().Single().Source);
        });

    [Fact]
    public void ClickAway_CommitsButLeavingTheAppOrOpeningTheMenuKeepsEditing()
        => Run(f =>
        {
            f.Vm.BeginFormulaEdit(f.Formula); f.Drain();
            var editor = f.Element<TextBox>("FormulaSourceEditor");
            editor.Text = "x^3";

            editor.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, 0, editor, null)
                { RoutedEvent = Keyboard.LostKeyboardFocusEvent });
            f.Drain();
            Assert.True(f.Formula.IsEditing);

            editor.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, 0, editor, new ContextMenu())
                { RoutedEvent = Keyboard.LostKeyboardFocusEvent });
            f.Drain();
            Assert.True(f.Formula.IsEditing);

            editor.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, 0, editor, f.TextEditor(f.After).Control)
                { RoutedEvent = Keyboard.LostKeyboardFocusEvent });
            f.Drain();
            Assert.False(f.Formula.IsEditing);
            Assert.Equal("x^3", f.Formula.Source);
        });

    [Fact]
    public void DraftTyping_UsesTheEditorsOwnUndoAndNeverTheDocument()
        => Run(f =>
        {
            f.Vm.BeginFormulaEdit(f.Formula); f.Drain();
            var editor = f.Element<TextBox>("FormulaSourceEditor");
            Assert.True(GroupedTextHistory.GetIsEnabled(editor));
            var history = Assert.IsType<GroupedTextUndoController>(GroupedTextHistory.GetController(editor));
            editor.CaretIndex = editor.Text.Length;
            foreach (var character in " + 1")
            {
                history.PrepareEdit(GroupedTextEditKind.Typing);
                var at = editor.SelectionStart;
                editor.SelectedText = character.ToString();
                editor.Select(at + 1, 0);
            }
            f.Drain();
            Assert.Equal(@"\frac{a}{b} + 1", f.Formula.SourceDraft);

            // Ctrl+Z in the editor is the editor's grouped text undo, never document undo.
            Assert.Equal(NotesHistoryAction.NativeUndo, f.ResolveHistoryWhileFocused(editor));
            Assert.True(history.Undo());
            Assert.Equal(@"\frac{a}{b}", editor.Text);
            Assert.True(history.Redo());
            Assert.Equal(@"\frac{a}{b} + 1", editor.Text);
            Assert.False(f.Vm.CanUndoDocumentOperation);
            Assert.Equal(@"\frac{a}{b}", f.Formula.Source);
        });

    [Fact]
    public void InvalidDraft_KeepsTheLastPreviewDimmedWithARestrainedMessageAndRecovers()
        => Run(f =>
        {
            f.Vm.BeginFormulaEdit(f.Formula); f.Drain();
            var preview = f.Element<FormulaView>("FormulaPreviewView");
            var message = f.Element<TextBlock>("FormulaEditorMessage");
            var width = preview.ActualWidth;
            Assert.True(width > 0);

            f.Formula.SourceDraft = @"\frac{a}{\nosuchcommand"; f.Drain();
            Assert.True(preview.IsShowingStale);
            Assert.Equal(0.35, preview.Opacity, 2);
            Assert.Equal(width, preview.ActualWidth, 1);
            Assert.Equal(Visibility.Visible, message.Visibility);
            Assert.Equal("Can't render this formula", message.Text);
            Assert.Equal(@"\frac{a}{\nosuchcommand", f.Element<TextBox>("FormulaSourceEditor").Text);

            f.Formula.SourceDraft = @"\sqrt{x}"; f.Drain();
            Assert.False(preview.IsShowingStale);
            Assert.Equal(1, preview.Opacity, 2);
            Assert.Equal(Visibility.Collapsed, message.Visibility);
        });

    [Theory]
    [InlineData(@"\frac{a}{\nosuchcommand", "latex", "Can't render this formula")]
    [InlineData("1 + 1", "asciimath", "Unsupported formula syntax")]
    public void CommittedSourceThatCannotRender_ShowsTheSourceAndStaysSelectable(
        string source, string syntax, string message)
        => Run(f =>
        {
            f.Formula.Syntax = syntax;
            f.Vm.BeginFormulaEdit(f.Formula);
            f.Formula.SourceDraft = source;
            f.Vm.CommitFormulaEditAsync(f.Formula).GetAwaiter().GetResult(); f.Drain();

            var view = f.Element<FormulaView>("FormulaDisplayView");
            Assert.True(view.HasRenderError);
            Assert.Equal(message, view.RenderMessage);
            Assert.Equal(Visibility.Visible, f.Element<StackPanel>("FormulaSourceFallback").Visibility);
            Assert.Equal(source, f.Element<TextBlock>("FormulaSourceText").Text);
            Assert.Equal(message, AutomationProperties.GetHelpText(f.Element<Border>("FormulaDisplay")));

            PressMouse(f.Element<TextBlock>("FormulaSourceText"), MouseButton.Left); f.Drain();
            Assert.Same(f.Formula, f.Vm.SelectedFormulaBlock);
            Assert.Equal(source, f.Formula.Source);
        });

    [Fact]
    public void WideFormula_ScrollsInsideItsBlockAndTheWheelStillScrollsThePage()
        => Run(f =>
        {
            f.Formula.Source = string.Join(" + ", Enumerable.Range(1, 60).Select(i => $"x_{{{i}}}^{{2}}"));
            f.Drain();
            var scroller = f.Element<ScrollViewer>("FormulaScroller");
            Assert.True(scroller.ScrollableWidth > 100, $"formula scrollable {scroller.ScrollableWidth}");
            Assert.True(f.Element<Border>("FormulaDisplay").ActualWidth <= f.Scroll.ViewportWidth);
            Assert.Equal(0, f.Scroll.ScrollableWidth);
            Assert.Equal(ScrollBarVisibility.Disabled, f.Scroll.HorizontalScrollBarVisibility);

            var offset = f.Scroll.VerticalOffset;
            var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120)
                { RoutedEvent = UIElement.PreviewMouseWheelEvent };
            scroller.RaiseEvent(wheel);
            Assert.True(wheel.Handled);
            f.Pump(TimeSpan.FromMilliseconds(400));
            Assert.True(f.Scroll.VerticalOffset > offset, $"{offset} -> {f.Scroll.VerticalOffset}");
            Assert.Equal(0, scroller.VerticalOffset);
        });

    [Theory]
    [InlineData(340, false)]
    [InlineData(340, true)]
    [InlineData(720, false)]
    [InlineData(720, true)]
    public void StandardLargeTopAndSideLayouts_KeepTheFormulaInsideThePage(int width, bool topDocked)
        => Run(f =>
        {
            f.Window.Width = width; f.View.SetTopDocked(topDocked); f.Drain();
            var display = f.Element<Border>("FormulaDisplay");
            var left = display.TranslatePoint(new Point(), f.Scroll).X;
            Assert.True(left >= 0);
            Assert.True(left + display.ActualWidth <= f.Scroll.ViewportWidth + 0.5);
            Assert.Equal(0, f.Scroll.ScrollableWidth);
            Assert.True(f.Element<FormulaView>("FormulaDisplayView").Result.IsRendered);
        });

    [Fact]
    public void EnteringAndLeavingEdit_DoesNotMoveTheTextAboveTheFormula()
        => Run(f =>
        {
            var anchor = f.TextEditor(f.Before);
            // The formula sits comfortably mid-page, so opening its editor needs no reveal.
            var display = f.Element<Border>("FormulaDisplay");
            f.Scroll.ScrollToVerticalOffset(display.TranslatePoint(new Point(), f.Scroll).Y
                + f.Scroll.VerticalOffset - f.Scroll.ViewportHeight / 4); f.Drain();
            var top = anchor.TranslatePoint(new Point(), f.Scroll).Y;

            f.Vm.BeginFormulaEdit(f.Formula); f.Drain();
            Assert.Equal(top, anchor.TranslatePoint(new Point(), f.Scroll).Y, 1);
            f.Formula.SourceDraft = @"\frac{\frac{1}{2}}{\frac{3}{4}}"; f.Drain();
            Assert.Equal(top, anchor.TranslatePoint(new Point(), f.Scroll).Y, 1);
            f.View.HandleFormulaEditorKeyAsync(f.Vm, f.Formula, Key.Enter, ModifierKeys.None).GetAwaiter().GetResult(); f.Drain();
            Assert.Equal(top, anchor.TranslatePoint(new Point(), f.Scroll).Y, 1);
        });

    [Theory]
    [InlineData(340, 620, false)]
    [InlineData(620, 340, false)]
    [InlineData(340, 460, true)]
    public void ResizeAndDock_KeepTheFormulaWhereTheReaderLeftIt(int from, int to, bool dock)
        => Run(f =>
        {
            f.Window.Width = from; f.Drain();
            var display = f.Element<Border>("FormulaDisplay");
            f.Scroll.ScrollToVerticalOffset(display.TranslatePoint(new Point(), f.Scroll).Y + f.Scroll.VerticalOffset - 20);
            f.Drain();
            var y = display.TranslatePoint(new Point(), f.Scroll).Y;

            if (dock) f.View.CaptureDockTransitionScroll(); else f.View.CaptureLayoutChange();
            f.Window.Width = to; f.View.SetTopDocked(dock);
            f.View.RestoreLayoutChange(); f.Drain(); f.View.ClearDockTransitionScroll();

            Assert.InRange(Math.Abs(display.TranslatePoint(new Point(), f.Scroll).Y - y), 0, 3);
        });

    [Fact]
    public void Rendering_IsCachedPerSourceAndCoalescedPerLayoutPass()
        => Run(f =>
        {
            var view = f.Element<FormulaView>("FormulaDisplayView");
            var renders = view.RenderCount;

            var log = $"start {renders}";
            view.InvalidateMeasure(); f.Drain(); log += $" invalidate {view.RenderCount}";
            f.Window.Width += 20; f.Drain(); log += $" width {view.RenderCount}";
            f.Scroll.ScrollToVerticalOffset(80); f.Drain(); log += $" scroll {view.RenderCount}";
            Assert.True(renders == view.RenderCount, log);

            f.Formula.Source = "x";
            f.Formula.Source = "x^";
            f.Formula.Source = "x^2";
            f.Drain();
            Assert.Equal(renders + 1, view.RenderCount);
            Assert.True(view.Result.IsRendered);
        });

    [Fact]
    public void ImageGallery_NeverIncludesFormulaBlocks()
        => Run(f =>
        {
            Assert.Empty(ImageViewerItem.Snapshot(f.Vm.ActiveNote!));
        });

    [Fact]
    public void HideAndReopen_KeepsTheReadingPosition()
        => Run(f =>
        {
            f.Scroll.ScrollToVerticalOffset(150); f.Drain();
            var before = f.Scroll.VerticalOffset;
            f.Window.Hide(); f.Window.Show(); f.Drain();
            Assert.Equal(before, f.Scroll.VerticalOffset, 1);
            Assert.True(f.Element<FormulaView>("FormulaDisplayView").Result.IsRendered);
        });

    [Fact]
    public void InsertedFormula_OpensItsFocusedEditorAndEmptyCancelLeavesNothing()
        => Run(f =>
        {
            var focusLog = new List<string>();
            KeyboardFocusChangedEventHandler log = (_, e) => focusLog.Add(
                $"{(e.OldFocus as FrameworkElement)?.Name}({e.OldFocus?.GetType().Name})->{(e.NewFocus as FrameworkElement)?.Name}({e.NewFocus?.GetType().Name})");
            f.Window.AddHandler(Keyboard.PreviewLostKeyboardFocusEvent, log, true);
            var formula = f.Vm.InsertFormulaBeforeAsync(f.After).GetAwaiter().GetResult()!; f.Drain();
            Assert.True(f.Vm.ActiveBlocks.Contains(formula) && formula.IsEditing,
                $"inserted={f.Vm.ActiveBlocks.Contains(formula)} editing={formula.IsEditing} active={f.Window.IsActive} focus: {string.Join(" | ", focusLog)}");
            var editor = f.Element<TextBox>("FormulaSourceEditor", formula);
            Assert.True(editor.IsVisible);
            Assert.Same(editor, FocusManager.GetFocusedElement(f.Window));
            Assert.Equal(string.Empty, editor.Text);

            f.View.HandleFormulaEditorKeyAsync(f.Vm, formula, Key.Escape, ModifierKeys.None).GetAwaiter().GetResult(); f.Drain();
            Assert.DoesNotContain(formula, f.Vm.ActiveBlocks);
            Assert.False(f.Vm.CanUndoDocumentOperation);
        });

    [Theory]
    [InlineData(220, false)]
    [InlineData(340, false)]
    [InlineData(720, false)]
    [InlineData(1100, false)]
    [InlineData(720, true)]
    [InlineData(1100, true)]
    public void SourceEditor_IsACenteredColumnNoWiderThan320WithThePreviewBelowIt(int width, bool topDocked)
        => Run(f =>
        {
            f.Window.Width = width; f.View.SetTopDocked(topDocked);
            f.Vm.BeginFormulaEdit(f.Formula);
            f.Formula.SourceDraft = @"\frac{a}{\nosuchcommand"; f.Drain();
            var editor = f.Element<TextBox>("FormulaSourceEditor");
            var surface = f.Element<Grid>("FormulaBlockSurface");
            double Left(FrameworkElement element) => element.TranslatePoint(new Point(), f.Scroll).X;
            double Center(FrameworkElement element) => Left(element) + element.ActualWidth / 2;

            Assert.InRange(editor.ActualWidth, Math.Min(surface.ActualWidth, 320) - 0.5, 320.5);
            Assert.True(Left(editor) >= 0 && Left(editor) + editor.ActualWidth <= f.Scroll.ViewportWidth + 0.5);
            Assert.Equal(0, f.Scroll.ScrollableWidth);
            var page = f.Scroll.ViewportWidth / 2;
            Assert.InRange(Center(editor), page - 3, page + 3);
            Assert.Equal(Center(editor), Center(f.Element<ScrollViewer>("FormulaPreviewScroller")), 1);
            Assert.Equal(editor.ActualWidth, f.Element<ScrollViewer>("FormulaPreviewScroller").ActualWidth, 1);
            Assert.InRange(Center(f.Element<FormulaView>("FormulaPreviewView")), page - 3, page + 3);
            var message = f.Element<TextBlock>("FormulaEditorMessage");
            Assert.Equal(Visibility.Visible, message.Visibility);
            Assert.InRange(Center(message), page - 3, page + 3);

            // Multi-line source grows the editor downward, never sideways.
            var height = editor.ActualHeight;
            f.Formula.SourceDraft = "x\n= 1\n+ 2\n+ 3"; f.Drain();
            Assert.True(editor.ActualHeight > height + 20, $"{height} -> {editor.ActualHeight}");
            Assert.InRange(editor.ActualWidth, Math.Min(surface.ActualWidth, 320) - 0.5, 320.5);
        });

    [Theory]
    [InlineData("preview")]
    [InlineData("text")]
    [InlineData("image")]
    [InlineData("insertion zone")]
    [InlineData("trailing zone")]
    [InlineData("empty page")]
    [InlineData("footer")]
    [InlineData("header")]
    [InlineData("page scrollbar")]
    public void PressAnywhereElseInNotes_CommitsTheEditingFormulaFirst(string target)
    {
        var image = new ImageNoteBlock { Title = "Diagram", AssetFileName = "missing.png", IsCollapsed = true,
            NaturalWidth = 100, NaturalHeight = 50, DisplayWidth = 100 };
        Run(f =>
        {
            f.Vm.BeginFormulaEdit(f.Formula); f.Drain();
            f.Element<TextBox>("FormulaSourceEditor").Text = "x^3"; f.Drain();
            UIElement element = target switch
            {
                "preview" => f.Element<FormulaView>("FormulaPreviewView"),
                "text" => f.TextEditor(f.After),
                "image" => f.Element<TextBlock>("ImageDisplayTitle", image),
                "insertion zone" => f.Element<Border>("InsertionZone", f.After),
                "trailing zone" => (Border)f.View.FindName("TrailingInsertionZone"),
                "empty page" => f.Scroll,
                "footer" => Descendants(f.View).OfType<Button>().Single(button => button.Name == "NewTemporaryNoteButton"),
                "header" => Descendants(f.View).OfType<ToolHeaderControl>().Single(),
                _ => Descendants(f.Scroll).OfType<ScrollBar>()
                    .Single(bar => bar.Orientation == Orientation.Vertical && ReferenceEquals(bar.TemplatedParent, f.Scroll))
            };
            Assert.True(element.IsVisible, target);

            PressMouse(element, MouseButton.Left); f.Drain();

            Assert.False(f.Formula.IsEditing);
            Assert.Equal("x^3", f.Formula.Source);
            Assert.Equal(Visibility.Visible, f.Element<Border>("FormulaDisplay").Visibility);
            Assert.True(f.Vm.CanUndoDocumentOperation);
        }, image);
    }

    [Fact]
    public void PressesInTheSourceEditorOrItsMenu_AndLeavingTheApp_KeepTheDraftOpen()
        => Run(f =>
        {
            f.Vm.BeginFormulaEdit(f.Formula); f.Drain();
            var editor = f.Element<TextBox>("FormulaSourceEditor");
            editor.Text = "x^3"; f.Drain();

            // Only the Notes-wide tunnel press: a real TextBox handles its own press, but a
            // synthetic one would bubble on to the page, which takes focus.
            PreviewPress(editor, MouseButton.Left); f.Drain();
            Assert.True(f.Formula.IsEditing, "left");
            PreviewPress(Descendants(editor).OfType<ScrollViewer>().First(), MouseButton.Left, clickCount: 2); f.Drain();
            Assert.True(f.Formula.IsEditing, "inside");
            PreviewPress(editor, MouseButton.Right); f.Drain();
            Assert.True(f.Formula.IsEditing, "right");

            var item = new MenuItem { Header = "Copy" };
            var menu = new ContextMenu { Items = { item } };
            editor.ContextMenu = menu;
            menu.PlacementTarget = editor;
            menu.IsOpen = true; f.Drain();
            PressMouse(item, MouseButton.Left); f.Drain();
            menu.IsOpen = false; f.Drain();
            Assert.True(f.Formula.IsEditing);

            // Alt+Tab or a click in another app: focus leaves the window without a Notes press.
            editor.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, 0, editor, null)
                { RoutedEvent = Keyboard.LostKeyboardFocusEvent });
            f.Drain();
            Assert.True(f.Formula.IsEditing);

            // Another FloatingTools window (toolbar, image viewer) taking focus is leaving Notes too.
            var elsewhere = new TextBox();
            var other = new Window { Content = elsewhere, Width = 100, Height = 60, Left = -10000, Top = -10000,
                WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false };
            other.Show();
            try
            {
                editor.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, 0, editor, elsewhere)
                    { RoutedEvent = Keyboard.LostKeyboardFocusEvent });
                f.Drain();
                Assert.True(f.Formula.IsEditing);
            }
            finally { other.Close(); }
            Assert.Equal("x^3", editor.Text);
            Assert.Equal(@"\frac{a}{b}", f.Formula.Source);
        });

    [Fact]
    public void EditingA_ClickOnB_CommitsAAndSelectsBFromTheSamePress()
    {
        var other = new FormulaNoteBlock { Source = "y^2" };
        Run(f =>
        {
            f.Vm.BeginFormulaEdit(f.Formula); f.Drain();
            f.Element<TextBox>("FormulaSourceEditor").Text = "x^3"; f.Drain();

            PressMouse(f.Element<FormulaView>("FormulaDisplayView", other), MouseButton.Left); f.Drain();

            Assert.Equal("x^3", f.Formula.Source);
            Assert.False(f.Formula.IsEditing);
            Assert.Same(other, f.Vm.SelectedFormulaBlock);
            Assert.False(other.IsEditing);
            Assert.Same(f.View, FocusManager.GetFocusedElement(f.Window));
        }, other);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EditingA_DoubleClickOnB_CommitsAAndOpensB(bool closingAMovedB)
    {
        var other = new FormulaNoteBlock { Source = "y^2" };
        Run(f =>
        {
            f.Vm.BeginFormulaEdit(f.Formula); f.Drain();
            f.Element<TextBox>("FormulaSourceEditor").Text = "x^3"; f.Drain();
            var target = f.Element<FormulaView>("FormulaDisplayView", other);

            PressMouse(target, MouseButton.Left, clickCount: 1); f.Drain();
            // Closing A can move B; the second press then lands on whatever moved under the pointer.
            PressMouse(closingAMovedB ? f.TextEditor(f.After) : target, MouseButton.Left, clickCount: 2); f.Drain();

            Assert.Equal("x^3", f.Formula.Source);
            Assert.False(f.Formula.IsEditing);
            Assert.True(other.IsEditing);
            Assert.Equal("y^2", f.Element<TextBox>("FormulaSourceEditor", other).Text);
        }, other);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void EmptyNewFormula_PressOnB_RemovesItWithoutHistoryAndKeepsThePress(int clicks)
    {
        var other = new FormulaNoteBlock { Source = "y^2" };
        Run(f =>
        {
            var created = f.Vm.InsertFormulaBeforeAsync(other).GetAwaiter().GetResult()!; f.Drain();
            Assert.True(created.IsEditing);
            var target = f.Element<FormulaView>("FormulaDisplayView", other);

            PressMouse(target, MouseButton.Left, clickCount: 1); f.Drain();
            Assert.DoesNotContain(created, f.Vm.ActiveBlocks);
            // The surviving blocks are the same instances in the same containers.
            Assert.Equal(new NoteBlock[] { f.Before, f.Formula, other, f.After }, f.Vm.ActiveBlocks);
            Assert.True(target.IsVisible);
            Assert.Same(other, f.Vm.SelectedFormulaBlock);
            Assert.False(f.Vm.CanUndoDocumentOperation);
            Assert.False(f.Vm.CanRedoDocumentOperation);

            if (clicks == 2)
            {
                // Removing A moved B up; the second press is still B's double-click.
                PressMouse(f.TextEditor(f.After), MouseButton.Left, clickCount: 2); f.Drain();
                Assert.True(other.IsEditing);
                Assert.False(f.Vm.CanUndoDocumentOperation);
            }
        }, other);
    }

    [Fact]
    public void EmptyFormulaInsertedIntoText_PressOnTheSecondHalf_RejoinsTheTextAndKeepsTheCaretThere()
        => Run(f =>
        {
            var original = f.After.Text;
            var split = original.IndexOf('\n', 100);
            var created = f.Vm.InsertFormulaIntoTextAsync(f.After, split, 0).GetAwaiter().GetResult()!; f.Drain();
            var suffix = f.Vm.ActiveBlocks.OfType<TextNoteBlock>().Last();
            Assert.NotSame(f.After, suffix);

            PressMouse(f.TextEditor(suffix), MouseButton.Left); f.Drain();

            Assert.DoesNotContain(created, f.Vm.ActiveBlocks);
            Assert.Equal(new NoteBlock[] { f.Before, f.Formula, f.After }, f.Vm.ActiveBlocks);
            Assert.Equal(original, f.After.Text);
            var editor = f.TextEditor(f.After);
            Assert.Same(editor.Control, FocusManager.GetFocusedElement(f.Window));
            Assert.InRange(editor.CaretIndex, split + 1, original.Length);
            Assert.False(f.Vm.CanUndoDocumentOperation);
        });

    [Fact]
    public void MultiLineAlignDerivation_RendersAsADisplayFormula()
        => Run(f =>
        {
            var view = f.Element<FormulaView>("FormulaDisplayView");
            var singleLine = view.ActualHeight;

            f.Formula.Source = @"\begin{align}" + "\n" + @"x &= 1 \\" + "\n" + @"y &= 2 \\" + "\n"
                + @"z &= x + y" + "\n" + @"\end{align}";
            f.Drain();

            Assert.True(view.Result.IsRendered, view.RenderMessage);
            Assert.False(view.HasRenderError);
            Assert.True(view.ActualHeight > singleLine * 1.5, $"{singleLine} -> {view.ActualHeight}");
        });

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void SourceEditor_IsWhiteNotesPaperWithReadableInkSelectionAndFocusInBothThemes(string theme)
        => RunIn(theme, f =>
        {
            f.Vm.BeginFormulaEdit(f.Formula); f.Drain();
            var editor = f.Element<TextBox>("FormulaSourceEditor");

            Assert.Same(Application.Current.FindResource("NotesPaperTextBoxStyle"), editor.Style);
            Assert.NotSame(Application.Current.FindResource("FloatingToolsBrushSurfaceInput"), editor.Background);
            var surface = (Border)editor.Template.FindName("PaperInputSurface", editor);
            Assert.Equal(Colors.White, ((SolidColorBrush)surface.Background).Color);
            Assert.Equal(Paper("NotesPaperInk"), ((SolidColorBrush)editor.Foreground).Color);
            Assert.Equal(Paper("NotesPaperInk"), ((SolidColorBrush)editor.CaretBrush).Color);
            Assert.Equal(Paper("NotesPaperInk"), ((SolidColorBrush)editor.SelectionTextBrush).Color);
            Assert.Equal(Paper("NotesTextSelectionBrush"), ((SolidColorBrush)editor.SelectionBrush).Color);

            // WCAG: body text AAA on paper; selected text stays readable on the blended highlight.
            Assert.True(Contrast(Paper("NotesPaperInk"), Colors.White) >= 7);
            var highlight = Blend(Paper("NotesTextSelectionBrush"), Colors.White, editor.SelectionOpacity);
            Assert.True(Contrast(Paper("NotesPaperInk"), highlight) >= 4.5);

            // Focus, caret, name and direction are what they always were; focus shows as an accent border.
            Assert.Same(editor, FocusManager.GetFocusedElement(f.Window));
            Assert.Equal(Paper("NotesPaperAccent"), ((SolidColorBrush)surface.BorderBrush).Color);
            Assert.Equal("Formula source (LaTeX)", AutomationProperties.GetName(editor));
            Assert.Equal(FlowDirection.LeftToRight, editor.FlowDirection);
            Assert.True(editor.AcceptsReturn);
        });

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void InvalidDraftMessage_UsesReadablePaperWarningInBothThemes(string theme)
        => RunIn(theme, f =>
        {
            f.Vm.BeginFormulaEdit(f.Formula); f.Drain();
            f.Formula.SourceDraft = @"\frac{a}{\nosuchcommand"; f.Drain();
            var message = f.Element<TextBlock>("FormulaEditorMessage");
            Assert.Equal(Visibility.Visible, message.Visibility);
            Assert.Equal(Paper("NotesPaperWarningText"), ((SolidColorBrush)message.Foreground).Color);
            Assert.True(Contrast(Paper("NotesPaperWarningText"), Colors.White) >= 4.5);
            Assert.True(f.Element<FormulaView>("FormulaPreviewView").IsShowingStale);
        });

    [Theory]
    [InlineData("Dark", 340, false)]
    [InlineData("Dark", 720, true)]
    [InlineData("Light", 260, true)]
    [InlineData("Light", 720, false)]
    public void PaperStyling_LeavesEnterEscRenderingAcrossResizeAndDockUnchanged(string theme, int width, bool topDocked)
        => RunIn(theme, f =>
        {
            f.Vm.BeginFormulaEdit(f.Formula); f.Drain();
            f.Window.Width = width; f.View.SetTopDocked(topDocked); f.Drain();
            var editor = f.Element<TextBox>("FormulaSourceEditor");
            Assert.Same(Application.Current.FindResource("NotesPaperTextBoxStyle"), editor.Style);
            Assert.True(editor.TranslatePoint(new Point(editor.ActualWidth, 0), f.Scroll).X <= f.Scroll.ViewportWidth + 0.5);

            editor.Text = @"\sqrt{x}"; f.Drain();
            Assert.True(f.Element<FormulaView>("FormulaPreviewView").Result.IsRendered);
            f.View.HandleFormulaEditorKeyAsync(f.Vm, f.Formula, Key.Enter, ModifierKeys.None).GetAwaiter().GetResult(); f.Drain();
            Assert.Equal(@"\sqrt{x}", f.Formula.Source);
            Assert.False(f.Formula.IsEditing);
            Assert.True(f.Element<FormulaView>("FormulaDisplayView").Result.IsRendered);

            f.Vm.BeginFormulaEdit(f.Formula); f.Drain();
            f.Element<TextBox>("FormulaSourceEditor").Text = "discarded";
            f.View.HandleFormulaEditorKeyAsync(f.Vm, f.Formula, Key.Escape, ModifierKeys.None).GetAwaiter().GetResult(); f.Drain();
            Assert.Equal(@"\sqrt{x}", f.Formula.Source);
            Assert.False(f.Formula.IsEditing);
        });

    [Fact]
    public void SearchWatermark_NamesTheWholeNoteScopeAndSearchStillMatchesBodyText()
        => Run(f =>
        {
            var search = (TextBox)f.View.FindName("NotesSearchTextBox");
            Assert.Equal("Search notes", TextBoxWatermark.GetText(search));
            Assert.DoesNotContain("title", TextBoxWatermark.GetText(search)!, StringComparison.OrdinalIgnoreCase);

            // Title is "Formula note"; these terms only occur in body text and formula source.
            f.Vm.SearchQuery = "Following"; f.Drain();
            Assert.Single(f.Vm.FilteredNotes);
            f.Vm.SearchQuery = @"\frac"; f.Drain();
            Assert.Single(f.Vm.FilteredNotes);
            f.Vm.SearchQuery = "nothing-matches-this"; f.Drain();
            Assert.Empty(f.Vm.FilteredNotes);
        });

    [Fact]
    public void FormulaInspector_KeepsItsOwnAcceptedPaperResources()
    {
        // Option B: N2 introduces shared Notes-paper tokens without migrating the accepted Inspector.
        var inspector = File.ReadAllText(SourcePath("Controls/NoteRichText/FormulaInspector.xaml"));
        Assert.Contains("x:Key=\"FormulaInspectorPaper\" Color=\"#FFFFFFFF\"", inspector);
        Assert.Contains("x:Key=\"FormulaInspectorInk\" Color=\"#FF202124\"", inspector);
        Assert.Contains("x:Key=\"FormulaInspectorAccent\" Color=\"#99607F9F\"", inspector);
        Assert.DoesNotContain("NotesPaper", inspector);
    }

    private static Color Paper(string key) => ((SolidColorBrush)Application.Current.FindResource(key)).Color;

    private static Color Blend(Color top, Color bottom, double opacity) => Color.FromRgb(
        (byte)Math.Round(top.R * opacity + bottom.R * (1 - opacity)),
        (byte)Math.Round(top.G * opacity + bottom.G * (1 - opacity)),
        (byte)Math.Round(top.B * opacity + bottom.B * (1 - opacity)));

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

    private static string SourcePath(string relativePath)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "FloatingTools.sln")))
            directory = directory.Parent;
        return Path.Combine(directory?.FullName ?? throw new FileNotFoundException("FloatingTools.sln"),
            "src", "FloatingTools.App", relativePath.Replace('/', Path.DirectorySeparatorChar));
    }

    private static void RunIn(string theme, Action<Fixture> test) => WpfTestApplication.RunInTheme(theme, () =>
    {
        using var fixture = new Fixture([]);
        test(fixture);
    });

    private static void PreviewPress(UIElement target, MouseButton button, int clickCount = 1)
    {
        var args = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, button) { RoutedEvent = UIElement.PreviewMouseDownEvent };
        typeof(MouseButtonEventArgs).GetProperty(nameof(MouseButtonEventArgs.ClickCount))!.SetValue(args, clickCount);
        target.RaiseEvent(args);
    }

    private static void PressMouse(UIElement target, MouseButton button, int clickCount = 1)
    {
        foreach (var routed in new[] { UIElement.PreviewMouseDownEvent, UIElement.MouseDownEvent })
        {
            var args = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, button) { RoutedEvent = routed };
            typeof(MouseButtonEventArgs).GetProperty(nameof(MouseButtonEventArgs.ClickCount))!
                .SetValue(args, clickCount);
            target.RaiseEvent(args);
            if (args.Handled) return;
        }
    }

    private static void Run(Action<Fixture> test, params NoteBlock[] extra) => WpfTestApplication.Run(() =>
    {
        using var fixture = new Fixture(extra);
        test(fixture);
    });

    private sealed class Fixture : IDisposable
    {
        internal Fixture(NoteBlock[] extra)
        {
            var note = new NoteDocument
            {
                Id = Guid.NewGuid(),
                Title = "Formula note",
                Blocks = new ObservableCollection<NoteBlock>([Before, Formula, .. extra, After])
            };
            Vm = new NotesToolViewModel(new Store(new NotesStorageState { Notes = [note], LastOpenedNoteId = note.Id }),
                TimeSpan.FromHours(1));
            Vm.InitializeAsync().GetAwaiter().GetResult();
            View = new NotesToolView { DataContext = Vm };
            Window = new Window { Content = View, Width = 340, Height = 330, Left = -10000, Top = -10000,
                WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false };
            Window.Show();
            Window.Activate();
            Drain();
        }

        internal TextNoteBlock Before { get; } = new() { Text = string.Join("\n", Enumerable.Repeat("שורה בעברית לפני הנוסחה", 14)) };
        internal FormulaNoteBlock Formula { get; } = new() { Source = @"\frac{a}{b}" };
        internal TextNoteBlock After { get; } = new() { Text = string.Join("\n", Enumerable.Repeat("Following content", 60)), PreserveBoundaryBefore = true };
        internal NotesToolViewModel Vm { get; }
        internal NotesToolView View { get; }
        internal Window Window { get; }
        internal ScrollViewer Scroll => (ScrollViewer)View.FindName("NotePageScrollViewer");

        internal T Element<T>(string name, NoteBlock? block = null) where T : FrameworkElement =>
            Descendants(View).OfType<T>().Single(element => element.Name == name
                && ReferenceEquals(element.DataContext, block ?? Formula));

        /// <summary>A text block's editor: the product default (rich), as N4 ships it.</summary>
        internal NoteTextEditorHandle TextEditor(TextNoteBlock block) => NoteTextEditorHandle.For(View, block);

        internal NotesHistoryAction ResolveHistoryWhileFocused(TextBox editor)
        {
            editor.Focus();
            return View.ResolveHistoryShortcut(System.Windows.Input.Key.Z, ModifierKeys.Control);
        }

        internal void Pump(TimeSpan duration)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer { Interval = duration };
            timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
            timer.Start();
            Dispatcher.PushFrame(frame);
            Drain();
        }

        internal void Drain()
        {
            Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => { }));
            Window.UpdateLayout();
        }

        public void Dispose() => Window.Close();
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

    private sealed class Store(NotesStorageState state) : INotesStore
    {
        public Task<NotesStorageState> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(state);
        public Task SaveAsync(NotesStorageState state, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
