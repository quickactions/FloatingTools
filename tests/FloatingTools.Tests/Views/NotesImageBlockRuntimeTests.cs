using System.Reflection;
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
using FloatingTools.App.SharedUi.Text;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;

namespace FloatingTools.Tests.Views;

[Collection(WpfResourceCollection.Name)]
public sealed class NotesImageBlockRuntimeTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GalleryModalPreservesOriginalSelectionCollapseAndNotesScroll(bool clickedCollapsed)
        => Run(f =>
        {
            var first = new ImageNoteBlock { AssetPath = f.Image.AssetPath, AssetFileName = f.Image.AssetFileName,
                Title = "First diagram", IsCollapsed = true, NaturalWidth = 700, NaturalHeight = 700, DisplayWidth = 700 };
            var last = new ImageNoteBlock { AssetPath = f.Image.AssetPath, AssetFileName = f.Image.AssetFileName,
                Title = "Last diagram", NaturalWidth = 700, NaturalHeight = 700, DisplayWidth = 700 };
            f.Vm.ActiveNote!.Blocks.Insert(1, first);
            f.Vm.ActiveNote.Blocks.Add(last);
            f.Image.IsCollapsed = clickedCollapsed;
            f.Image.Title = "Clicked image";
            f.Vm.SelectImage(f.Image); f.View.Focus(); f.Drain();
            f.Scroll.ScrollToVerticalOffset(250); f.Drain();
            var offset = f.Scroll.VerticalOffset;
            var states = f.Vm.ActiveBlocks.OfType<ImageNoteBlock>().Select(image => image.IsCollapsed).ToArray();
            Exception? failure = null;
            bool inspected = false;
            // Run in the real ShowDialog dispatcher frame; no sleeps or live-note updates.
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
            {
                var viewer = Application.Current.Windows.OfType<ImageViewerWindow>().Single();
                try
                {
                    inspected = true;
                    Assert.Equal(1, viewer.CurrentIndex);
                    Assert.Equal("Clicked image", viewer.DisplayTitle);
                    Assert.Equal("2 / 3", viewer.Counter);
                    Assert.NotNull(((Image)viewer.FindName("ViewerImage")).Source);
                    Assert.Same(f.Window, viewer.Owner);
                    Assert.True(((Button)viewer.FindName("CloseButton")).IsKeyboardFocused);
                    viewer.NavigateTo(2); viewer.NavigateTo(0);
                    Assert.Same(f.Image, f.Vm.SelectedImageBlock);
                    Assert.Equal(offset, f.Scroll.VerticalOffset, 1);
                    Assert.Equal(states, f.Vm.ActiveBlocks.OfType<ImageNoteBlock>().Select(image => image.IsCollapsed));
                }
                catch (Exception exception) { failure = exception; }
                finally { viewer.Close(); }
            });
            f.View.OpenImageViewer(f.Image); f.Drain();
            Assert.Null(failure);
            Assert.True(inspected);
            Assert.Equal(offset, f.Scroll.VerticalOffset, 1);
            Assert.Same(f.Image, f.Vm.SelectedImageBlock);
            Assert.True(f.View.IsKeyboardFocused);
            Assert.Equal(states, f.Vm.ActiveBlocks.OfType<ImageNoteBlock>().Select(image => image.IsCollapsed));
            Assert.False(f.View.HasPendingScrollRestore);
        });

    [Fact]
    public void MissingClickedImageNeverOpensAGalleryOrChangesNotesState()
        => Run(f =>
        {
            f.Vm.SelectImage(f.Image);
            f.Image.AssetPath = Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.png");
            var offset = f.Scroll.VerticalOffset;
            f.View.OpenImageViewer(f.Image);
            Assert.Empty(Application.Current.Windows.OfType<ImageViewerWindow>());
            Assert.Same(f.Image, f.Vm.SelectedImageBlock);
            Assert.Equal(offset, f.Scroll.VerticalOffset);
        });

    // Window widths approximate Side Standard (340), Top Standard (460) and Large (620/720).
    [Theory]
    [InlineData(340, 16)]
    [InlineData(340, 120)]
    [InlineData(340, 700)]
    [InlineData(460, 60)]
    [InlineData(460, 700)]
    [InlineData(620, 200)]
    [InlineData(720, 300)]
    [InlineData(720, 700)]
    public void HeaderIsAlwaysAVisibleRowAboveTheImage(int windowWidth, double imageWidth)
        => Run(f =>
        {
            f.Window.Width = windowWidth;
            f.Image.DisplayWidth = imageWidth; f.Drain();
            var header = f.Element<Grid>("ImageHeader");
            var body = f.Element<Grid>("ImageBody");
            var surface = f.Element<Grid>("ImageBlockSurface");
            var headerBox = new Rect(header.TranslatePoint(new Point(), surface), header.RenderSize);
            var bodyBox = new Rect(body.TranslatePoint(new Point(), surface), body.RenderSize);
            Assert.Equal(16, headerBox.X, 1);
            Assert.Equal(5, headerBox.Y, 1);
            Assert.Equal(surface.ActualWidth - 32, headerBox.Width, 1);
            Assert.True(bodyBox.Top >= headerBox.Bottom, $"{bodyBox} overlaps {headerBox}");
            Assert.Equal(1, header.Opacity);
            Assert.True(header.IsHitTestVisible);
            Assert.Equal(Visibility.Visible, f.Element<TextBlock>("ImageHeaderIcon").Visibility);
        });

    [Theory]
    [InlineData(340, 60, false)]
    [InlineData(720, 300, false)]
    [InlineData(340, 700, true)]
    [InlineData(720, 700, true)]
    public void CollapsingKeepsTheHeaderRowExactlyInPlace(int windowWidth, double imageWidth, bool selected)
        => Run(f =>
        {
            f.Window.Width = windowWidth;
            f.Image.DisplayWidth = imageWidth;
            if (selected) f.Vm.SelectImage(f.Image);
            f.Drain();
            var header = f.Element<Grid>("ImageHeader");
            var surface = f.Element<Grid>("ImageBlockSurface");
            var before = new Rect(header.TranslatePoint(new Point(), surface), header.RenderSize);
            f.View.ToggleImageCollapsedAsync(f.Image).GetAwaiter().GetResult(); f.Drain();
            var after = new Rect(header.TranslatePoint(new Point(), surface), header.RenderSize);
            Assert.Equal(before.X, after.X, 1);
            Assert.Equal(before.Y, after.Y, 1);
            Assert.Equal(before.Width, after.Width, 1);
            Assert.Equal(Visibility.Collapsed, f.Element<Grid>("ImageBody").Visibility);
            // The header toggle never changes which image is selected.
            Assert.Equal(selected, ReferenceEquals(f.Vm.SelectedImageBlock, f.Image));
        });

    [Theory]
    [InlineData(340)]
    [InlineData(460)]
    [InlineData(720)]
    public void WhitespaceBesideTheImageBelongsToThePageAndClearsSelection(int windowWidth)
        => Run(f =>
        {
            f.Window.Width = windowWidth;
            f.Image.DisplayWidth = 60; f.Drain();
            var body = f.Element<Border>("ImageSelectionSurface");
            var surface = f.Element<Grid>("ImageBlockSurface");
            f.Scroll.ScrollToVerticalOffset(body.TranslatePoint(new Point(), f.Scroll).Y
                + f.Scroll.VerticalOffset - 60); f.Drain();
            var middle = body.ActualHeight / 2;

            // The image body itself selects the image.
            var onImage = f.Window.InputHitTest(body.TranslatePoint(new Point(body.ActualWidth / 2, middle), f.Window))
                as DependencyObject;
            Assert.True(Ancestor<Border>(onImage, "ImageSelectionSurface") is not null);
            PressMouse((UIElement)onImage!, MouseButton.Left); f.Drain();
            Assert.Same(f.Image, f.Vm.SelectedImageBlock);

            foreach (var x in new[] { -24.0, body.ActualWidth + 24 })
            {
                f.Scroll.ScrollToVerticalOffset(body.TranslatePoint(new Point(), f.Scroll).Y
                    + f.Scroll.VerticalOffset - 60); f.Drain();
                // Left and right margins: not part of the image block's hit area.
                var point = body.TranslatePoint(new Point(x, middle), f.Window);
                var hit = f.Window.InputHitTest(point) as DependencyObject;
                Assert.Null(Ancestor<Grid>(hit, "ImageBlockSurface"));
                Assert.NotNull(hit);
                // A press there is a page press: the image is deselected and the page
                // takes the press (its usual nearest-text behavior).
                f.Vm.SelectImage(f.Image); f.Drain();
                PressMouse((UIElement)hit!, MouseButton.Left, preview: true); f.Drain();
                Assert.Null(f.Vm.SelectedImageBlock);
            }
            Assert.NotNull(surface);
        });

    [Fact]
    public void HeaderClickTogglesWithoutSelectingTheImage()
        => Run(f =>
        {
            f.Image.DisplayWidth = 60; f.Drain();
            var toggle = f.Element<ToggleButton>("ImageDisclosure");
            PressMouse(toggle, MouseButton.Left); f.Drain();
            Assert.Null(f.Vm.SelectedImageBlock);
            toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); f.Drain();
            Assert.True(f.Image.IsCollapsed);
            Assert.Null(f.Vm.SelectedImageBlock);
            // Collapsed: the header row is still the block's interaction surface.
            PressMouse(toggle, MouseButton.Right); f.Drain();
            Assert.Same(f.Image, f.Vm.SelectedImageBlock);
            toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); f.Drain();
            Assert.False(f.Image.IsCollapsed);
        });


    [Fact]
    public void CollapseRemovesBodyAndMovesFollowingTextUpWithoutUndo()
        => Run(f =>
        {
            var items = (ItemsControl)f.View.FindName("NoteBlocksItemsControl");
            var next = (FrameworkElement)items.ItemContainerGenerator.ContainerFromItem(f.After);
            var before = next.TranslatePoint(new Point(), f.Scroll).Y + f.Scroll.VerticalOffset;
            f.View.ToggleImageCollapsedAsync(f.Image).GetAwaiter().GetResult();
            f.Drain();
            Assert.True(f.Image.IsCollapsed);
            Assert.Equal(Visibility.Collapsed, f.Element<Grid>("ImageBody").Visibility);
            Assert.True(next.TranslatePoint(new Point(), f.Scroll).Y + f.Scroll.VerticalOffset < before - 100);
            Assert.False(f.Vm.CanUndoDocumentOperation);
            Assert.Equal("Expand image", AutomationProperties.GetName(f.Element<ToggleButton>("ImageDisclosure")));
            Assert.Equal(28, f.Element<ToggleButton>("ImageDisclosure").ActualHeight);
            f.View.ToggleImageCollapsedAsync(f.Image).GetAwaiter().GetResult(); f.Drain();
            Assert.False(f.Image.IsCollapsed);
            Assert.Equal("Collapse image", AutomationProperties.GetName(f.Element<ToggleButton>("ImageDisclosure")));
        });

    [Theory]
    [InlineData(true, 0.02)]
    [InlineData(true, 0.5)]
    [InlineData(true, 0.98)]
    [InlineData(false, 0.02)]
    [InlineData(false, 0.95)]
    public void ClickingAnywhereOnTheHeaderTogglesTheImage(bool collapsed, double fraction)
        => Run(f =>
        {
            f.Image.IsCollapsed = collapsed; f.Drain();
            var header = f.Element<Grid>("ImageHeader");
            f.Scroll.ScrollToVerticalOffset(header.TranslatePoint(new Point(), f.Scroll).Y
                + f.Scroll.VerticalOffset - 20); f.Drain();
            var point = header.TranslatePoint(
                new Point(header.ActualWidth * fraction, header.ActualHeight / 2), f.Window);
            var hit = f.Window.InputHitTest(point) as DependencyObject;
            var toggle = Ancestor<ToggleButton>(hit);
            Assert.True(toggle is not null, $"hit {hit?.GetType().Name} {(hit as FrameworkElement)?.Name} at {point}");
            Assert.NotNull(toggle);
            Assert.Equal("ImageDisclosure", toggle!.Name);
            Assert.True(Ancestor<Grid>(hit, "ImageHeader") is not null);
            toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); f.Drain();
            Assert.Equal(!collapsed, f.Image.IsCollapsed);
        });

    [Fact]
    public void HeaderDoubleClickNeverStartsRename()
        => Run(f =>
        {
            f.Image.IsCollapsed = true; f.Drain();
            var title = f.Element<TextBlock>("ImageDisplayTitle");
            var args = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                { RoutedEvent = UIElement.MouseLeftButtonDownEvent };
            typeof(MouseButtonEventArgs).GetProperty(nameof(MouseButtonEventArgs.ClickCount))!.SetValue(args, 2);
            title.RaiseEvent(args); f.Drain();
            Assert.False(f.Image.IsRenamingTitle);
            Assert.Empty(Application.Current.Windows.OfType<ImageViewerWindow>());
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ToggleKeepsDisclosureViewportYWhenUnclamped(bool initiallyCollapsed)
        => Run(f =>
        {
            f.Image.IsCollapsed = initiallyCollapsed; f.Drain();
            var chip = f.Element<Grid>("ImageHeader");
            var top = chip.TranslatePoint(new Point(), f.Scroll).Y + f.Scroll.VerticalOffset;
            f.Scroll.ScrollToVerticalOffset(top - 70); f.Drain();
            var y = chip.TranslatePoint(new Point(), f.Scroll).Y;
            f.View.ToggleImageCollapsedAsync(f.Image).GetAwaiter().GetResult(); f.Drain();
            Assert.InRange(Math.Abs(chip.TranslatePoint(new Point(), f.Scroll).Y - y), 0, 1);
            Assert.False(f.View.HasPendingScrollRestore);
        });

    [Fact]
    public void LocalToggleSupersedesPendingPositionRestoreAndBottomClamps()
        => Run(f =>
        {
            f.Scroll.ScrollToEnd(); f.Drain();
            f.View.CaptureLayoutChange(); f.View.RestoreLayoutChange();
            f.View.ToggleImageCollapsedAsync(f.Image).GetAwaiter().GetResult(); f.Drain();
            Assert.False(f.View.HasPendingScrollRestore);
            Assert.InRange(f.Scroll.VerticalOffset, 0, f.Scroll.ScrollableHeight);
        });

    [Theory]
    [InlineData(340, 620, false)]
    [InlineData(620, 340, false)]
    [InlineData(340, 460, true)]
    [InlineData(460, 340, true)]
    public void CollapsedRowSupportsExistingLayoutAndDockPositionKeeper(int from, int to, bool dock)
        => Run(f =>
        {
            f.Window.Width = from;
            f.Image.IsCollapsed = true; f.Drain();
            var chip = f.Element<Grid>("ImageHeader");
            f.Scroll.ScrollToVerticalOffset(chip.TranslatePoint(new Point(), f.Scroll).Y
                + f.Scroll.VerticalOffset - 5); f.Drain();
            var y = chip.TranslatePoint(new Point(), f.Scroll).Y;
            if (dock) f.View.CaptureDockTransitionScroll(); else f.View.CaptureLayoutChange();
            f.Window.Width = to; f.View.SetTopDocked(dock);
            f.View.RestoreLayoutChange(); f.Drain(); f.View.ClearDockTransitionScroll();
            Assert.InRange(Math.Abs(chip.TranslatePoint(new Point(), f.Scroll).Y - y), 0, 2);
            Assert.True(f.Image.IsCollapsed);
        });

    [Fact]
    public void SameNoteHideReopenKeepsCollapsedPosition()
        => Run(f =>
        {
            f.Image.IsCollapsed = true; f.Drain();
            f.Scroll.ScrollToVerticalOffset(200); f.Drain();
            var before = f.Scroll.VerticalOffset;
            f.Window.Hide(); f.Window.Show(); f.Drain();
            Assert.Equal(before, f.Scroll.VerticalOffset, 1);
            Assert.True(f.Image.IsCollapsed);
        });

    [Theory]
    [InlineData(Key.F2)]
    public void SelectedImageKeyboardBeginsRename(Key key)
        => Run(f =>
        {
            f.Vm.SelectImage(f.Image); f.View.Focus();
            f.View.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(f.View)!, 0, key) { RoutedEvent = UIElement.PreviewKeyDownEvent });
            f.Drain();
            Assert.True(f.Image.IsRenamingTitle);
            Assert.True(GroupedTextHistory.GetIsEnabled(f.Element<TextBox>("ImageTitleEditor")));
        });

    [Fact]
    public void ContextMenuRenameAndDynamicCollapseLabelUseTheImage()
        => Run(f =>
        {
            var surface = f.Element<Grid>("ImageBlockSurface");
            var menu = surface.ContextMenu!;
            menu.DataContext = f.Image;
            menu.PlacementTarget = surface;
            var rename = Assert.IsType<MenuItem>(menu.Items[0]);
            Assert.Equal("Rename", rename.Header);
            rename.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); f.Drain();
            Assert.True(f.Image.IsRenamingTitle);
            f.View.CancelImageRename();
            var toggle = Assert.IsType<MenuItem>(menu.Items[1]);
            Assert.Equal("Collapse", toggle.Header);
            f.Image.IsCollapsed = true; f.Drain();
            Assert.Equal("Expand", toggle.Header);
        });

    [Theory]
    [InlineData(Key.Enter, true)]
    [InlineData(Key.Escape, false)]
    public void RenameEnterCommitsAndEscapeCancels(Key key, bool commits)
        => Run(f =>
        {
            f.View.BeginImageRename(f.Image); f.Drain();
            var editor = f.Element<TextBox>("ImageTitleEditor");
            editor.Text = "New name";
            editor.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(editor)!, 0, key) { RoutedEvent = UIElement.PreviewKeyDownEvent });
            f.Drain();
            Assert.False(f.Image.IsRenamingTitle);
            Assert.Equal(commits ? "New name" : null, f.Image.Title);
            Assert.Equal(commits, f.Vm.CanUndoDocumentOperation);
            if (commits)
            {
                f.Vm.UndoDocumentOperationAsync().GetAwaiter().GetResult();
                Assert.Null(f.Vm.ActiveBlocks.OfType<ImageNoteBlock>().Single().Title);
                Assert.False(f.Vm.CanUndoDocumentOperation);
                f.Vm.RedoDocumentOperationAsync().GetAwaiter().GetResult();
                Assert.Equal("New name", f.Vm.ActiveBlocks.OfType<ImageNoteBlock>().Single().Title);
            }
        });

    [Fact]
    public void FocusLossCancelsDraftAndGroupedTextUndoNeverChangesDocument()
        => Run(f =>
        {
            f.View.BeginImageRename(f.Image); f.Drain();
            var editor = f.Element<TextBox>("ImageTitleEditor");
            GroupedTextHistory.ExternalChange(editor, recordAsGroup: true);
            editor.Text = "Draft";
            GroupedTextHistory.CloseGroup(editor);
            Assert.True(ApplicationCommands.Undo.CanExecute(null, editor));
            ApplicationCommands.Undo.Execute(null, editor);
            Assert.Equal("Image 1", editor.Text);
            Assert.False(f.Vm.CanUndoDocumentOperation);
            Assert.Null(f.Image.Title);
            var controller = GroupedTextHistory.GetController(editor)!;
            Assert.True(controller.HandleShortcut(Key.Y, ModifierKeys.Control));
            Assert.Equal("Draft", editor.Text);
            Assert.True(controller.HandleShortcut(Key.Z, ModifierKeys.Control));
            Assert.True(controller.HandleShortcut(Key.Z, ModifierKeys.Control | ModifierKeys.Shift));
            Assert.Equal("Draft", editor.Text);
            Assert.Null(f.Image.Title);
            editor.Text = "Canceled";
            editor.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, 0, editor, f.View)
                { RoutedEvent = Keyboard.LostKeyboardFocusEvent });
            Assert.False(f.Image.IsRenamingTitle);
            Assert.Null(f.Image.Title);
        });

    [Fact]
    public void NoteSwitchCancelsImageRenameSession()
        => Run(f =>
        {
            f.View.BeginImageRename(f.Image); f.Drain();
            f.Image.TitleDraft = "Never saved";
            f.Vm.NewNoteCommand.ExecuteAsync(null).GetAwaiter().GetResult(); f.Drain();
            Assert.False(f.Image.IsRenamingTitle);
            Assert.Null(f.Image.Title);
        });

    [Fact]
    public void SelectedSpaceAndFocusedDisclosureEnterToggleButRenameSpaceDoesNot()
        => Run(f =>
        {
            f.Vm.SelectImage(f.Image); f.View.Focus();
            f.View.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(f.View)!, 0, Key.Space)
                { RoutedEvent = UIElement.PreviewKeyDownEvent });
            f.Drain(); Assert.True(f.Image.IsCollapsed);
            var disclosure = f.Element<ToggleButton>("ImageDisclosure");
            disclosure.Focus();
            disclosure.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(disclosure)!, 0, Key.Enter)
                { RoutedEvent = UIElement.PreviewKeyDownEvent });
            f.Drain(); Assert.False(f.Image.IsCollapsed);
            f.View.BeginImageRename(f.Image); f.Drain();
            var editor = f.Element<TextBox>("ImageTitleEditor");
            editor.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(editor)!, 0, Key.Space)
                { RoutedEvent = UIElement.PreviewKeyDownEvent });
            Assert.False(f.Image.IsCollapsed);
        });

    [Fact]
    public void CollapsedHeaderRightClickSelectsAndKeepsImageAsset()
        => Run(f =>
        {
            f.Image.IsCollapsed = true; f.Drain();
            PressMouse(f.Element<ToggleButton>("ImageDisclosure"), MouseButton.Right); f.Drain();
            Assert.Same(f.Image, f.Vm.SelectedImageBlock);
            Assert.True(File.Exists(f.Vm.SelectedImageBlock!.AssetPath));
            f.Vm.DeleteSelectedImageAsync().GetAwaiter().GetResult();
            Assert.Empty(f.Vm.ActiveBlocks.OfType<ImageNoteBlock>());
            f.Vm.UndoDocumentOperationAsync().GetAwaiter().GetResult();
            Assert.True(f.Vm.ActiveBlocks.OfType<ImageNoteBlock>().Single().IsCollapsed);
        });

    [Theory]
    [InlineData(340)]
    [InlineData(460)]
    [InlineData(720)]
    [InlineData(900)]
    public void RenameFieldKeepsTheCompactLinkEditorWidthAndReplacesOnlyTheTitle(int windowWidth)
        => Run(f =>
        {
            f.Window.Width = windowWidth;
            f.Image.Title = "Diagram"; f.Drain();
            f.View.BeginImageRename(f.Image); f.Drain();
            var editor = f.Element<TextBox>("ImageTitleEditor");
            var header = f.Element<Grid>("ImageHeader");
            var title = f.Element<TextBlock>("ImageDisplayTitle");
            var x = editor.TranslatePoint(new Point(), header).X;
            Assert.Equal(170, editor.ActualWidth, 1);
            Assert.Equal(title.TranslatePoint(new Point(), header).X, x, 1);
            Assert.True(x + editor.ActualWidth <= header.ActualWidth + 0.5);
            Assert.True(GroupedTextHistory.GetIsEnabled(editor));
        });

    [Fact]
    public void RenameFieldShrinksInsideANarrowPanel()
        => Run(f =>
        {
            f.Window.Width = 200;
            f.View.BeginImageRename(f.Image); f.Drain();
            var editor = f.Element<TextBox>("ImageTitleEditor");
            var header = f.Element<Grid>("ImageHeader");
            var right = editor.TranslatePoint(new Point(editor.RenderSize.Width, 0), header).X;
            Assert.True(right <= header.ActualWidth + 0.5, $"editor ends at {right}, header {header.ActualWidth}");
            Assert.True(editor.ActualWidth > 40);
        });

    [Fact]
    public void ClicksAndTypingInsideTheRenameFieldNeverToggle()
        => Run(f =>
        {
            f.View.BeginImageRename(f.Image); f.Drain();
            var editor = f.Element<TextBox>("ImageTitleEditor");
            var header = f.Element<Grid>("ImageHeader");
            var point = editor.TranslatePoint(new Point(10, editor.ActualHeight / 2), f.Window);
            var hit = f.Window.InputHitTest(point) as DependencyObject;
            // A press there reaches the field itself; the toggle is not on its route.
            Assert.Same(editor, Ancestor<TextBox>(hit));
            Assert.Null(Ancestor<ToggleButton>(hit));
            editor.Text = "Graph of Dijkstra example";
            editor.SelectAll(); f.Drain();
            Assert.False(f.Image.IsCollapsed);
            Assert.True(f.Image.IsRenamingTitle);
            // Beside the field, the header stops toggling while a rename is open.
            Assert.False(f.Element<ToggleButton>("ImageDisclosure").IsHitTestVisible);
            Assert.NotNull(header);
        });

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void RepeatPressAfterImageAndScrollIsASingleClickInText(int clickCount)
        => Run(f =>
        {
            f.Window.Activate(); f.Drain();
            var editor = Descendants(f.View).OfType<TextBox>()
                .First(box => box.Name == "TextBlockEditor" && ReferenceEquals(box.DataContext, f.After));
            var body = f.Element<Border>("ImageSelectionSurface");
            // Press the image (once, or twice as a real double-click on the image).
            for (var press = 1; press < clickCount; press++)
                PressMouse(body, MouseButton.Left, clickCount: press);
            f.Drain();
            Assert.Same(f.Image, f.Vm.SelectedImageBlock);

            // Wheel/scrollbar scroll: the pointer stays put while the text moves under it.
            f.Scroll.ScrollToVerticalOffset(f.Scroll.VerticalOffset + 400); f.Drain();

            // WPF reports the next press as a double/triple click; Notes must treat it as
            // a plain click: caret placed, nothing selected, image deselected.
            PressMouse(editor, MouseButton.Left, preview: true, clickCount: clickCount); f.Drain();
            Assert.False(f.View.IsRepeatPressGenuine);
            Assert.Equal(0, editor.SelectionLength);
            Assert.True(editor.IsKeyboardFocusWithin);
            Assert.Null(f.Vm.SelectedImageBlock);
        });

    [Fact]
    public void GenuineRepeatPressesInTheSameTextStillSelectWordAndLine()
        => Run(f =>
        {
            f.Window.Activate(); f.Drain();
            var editor = Descendants(f.View).OfType<TextBox>()
                .First(box => box.Name == "TextBlockEditor" && ReferenceEquals(box.DataContext, f.After));
            editor.Focus(); f.Drain();
            PressMouse(editor, MouseButton.Left, preview: true, clickCount: 1);
            PressMouse(editor, MouseButton.Left, preview: true, clickCount: 2);
            Assert.True(f.View.IsRepeatPressGenuine);
            PressMouse(editor, MouseButton.Left, preview: true, clickCount: 3); f.Drain();
            Assert.True(f.View.IsRepeatPressGenuine);
            // Triple click keeps selecting the whole logical line (an existing Notes behavior).
            Assert.InRange(editor.SelectionLength,
                "Following content".Length, "Following content".Length + 2);

            // Shift+click and Ctrl+A are untouched by the repeat-press rule.
            editor.Select(0, 0);
            editor.SelectAll();
            Assert.Equal(editor.Text.Length, editor.SelectionLength);
        });

    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void ImageControlsResolveThemeBrushesAndCollapsedTitleUsesReadablePaperInk(string theme)
        => WpfTestApplication.RunInTheme(theme, () =>
        {
            using var f = new Fixture();
            f.Vm.SelectImage(f.Image); f.Drain();
            var title = f.Element<TextBlock>("ImageDisplayTitle");
            var chevron = f.Element<System.Windows.Shapes.Path>("ImageChevron");
            // The header always sits on the white note paper, in both themes.
            Assert.Equal(Color.FromRgb(32, 33, 36), Assert.IsType<SolidColorBrush>(title.Foreground).Color);
            Assert.Equal(Color.FromRgb(32, 33, 36), Assert.IsType<SolidColorBrush>(chevron.Stroke).Color);
            f.Image.IsCollapsed = true; f.Drain();
            Assert.Equal(Color.FromRgb(32, 33, 36), Assert.IsType<SolidColorBrush>(title.Foreground).Color);
        });

    [Fact]
    public void ContextMenuDeleteFromTextFocusThenUndoRestoresAndRedoDeletesAgain()
        => Run(f =>
        {
            f.Image.Title = "Diagram";
            f.Image.IsCollapsed = true; f.Drain();
            var imageId = f.Image.Id;
            var beforeText = f.Vm.ActiveBlocks.OfType<TextNoteBlock>().First().Text;
            var editor = Descendants(f.View).OfType<TextBox>()
                .First(box => box.Name == "TextBlockEditor"
                    && ReferenceEquals(box.DataContext, f.Vm.ActiveBlocks[0]));
            f.Window.Activate();
            editor.Focus(); f.Drain();
            Assert.IsAssignableFrom<TextBox>(Keyboard.FocusedElement);

            // Right-click the image, then Delete from its context menu.
            var surface = f.Element<Grid>("ImageBlockSurface");
            surface.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right)
                { RoutedEvent = UIElement.MouseRightButtonDownEvent });
            var menu = surface.ContextMenu!;
            menu.DataContext = f.Image;
            menu.PlacementTarget = surface;
            menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Delete"))
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            f.Drain();
            Assert.Empty(f.Vm.ActiveBlocks.OfType<ImageNoteBlock>());
            Assert.IsNotAssignableFrom<TextBox>(Keyboard.FocusedElement);

            // Ctrl+Z belongs to document history now, and restores the image exactly.
            Assert.Equal(NotesHistoryAction.DocumentUndo,
                f.View.ResolveHistoryShortcut(Key.Z, ModifierKeys.Control));
            f.View.ExecuteDocumentHistoryAsync(NotesHistoryAction.DocumentUndo).GetAwaiter().GetResult();
            f.Drain();
            var blocks = f.Vm.ActiveBlocks.ToArray();
            Assert.Equal(3, blocks.Length);
            var restored = Assert.IsType<ImageNoteBlock>(blocks[1]);
            Assert.Equal(imageId, restored.Id);
            Assert.Equal("Diagram", restored.Title);
            Assert.True(restored.IsCollapsed);
            Assert.True(File.Exists(restored.AssetPath));
            Assert.Equal(beforeText, Assert.IsType<TextNoteBlock>(blocks[0]).Text);
            Assert.Equal(f.After.Text, Assert.IsType<TextNoteBlock>(blocks[2]).Text);

            // Ctrl+Y and Ctrl+Shift+Z both re-apply the delete; Ctrl+Z brings it back again.
            Assert.Equal(NotesHistoryAction.DocumentRedo,
                f.View.ResolveHistoryShortcut(Key.Y, ModifierKeys.Control));
            Assert.Equal(NotesHistoryAction.DocumentRedo,
                f.View.ResolveHistoryShortcut(Key.Z, ModifierKeys.Control | ModifierKeys.Shift));
            f.View.ExecuteDocumentHistoryAsync(NotesHistoryAction.DocumentRedo).GetAwaiter().GetResult();
            f.Drain();
            Assert.Empty(f.Vm.ActiveBlocks.OfType<ImageNoteBlock>());
            f.View.ExecuteDocumentHistoryAsync(NotesHistoryAction.DocumentUndo).GetAwaiter().GetResult();
            f.Drain();
            Assert.Equal(imageId, f.Vm.ActiveBlocks.OfType<ImageNoteBlock>().Single().Id);
        });

    [Fact]
    public void DeleteKeyOnSelectedImageThenUndoAndRedo()
        => Run(f =>
        {
            var surface = f.Element<Grid>("ImageBlockSurface");
            f.Window.Activate();
            surface.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
            f.View.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(f.View)!, 0, Key.Delete) { RoutedEvent = UIElement.PreviewKeyDownEvent });
            f.Drain();
            Assert.Empty(f.Vm.ActiveBlocks.OfType<ImageNoteBlock>());
            Assert.Equal(NotesHistoryAction.DocumentUndo,
                f.View.ResolveHistoryShortcut(Key.Z, ModifierKeys.Control));
            f.View.ExecuteDocumentHistoryAsync(NotesHistoryAction.DocumentUndo).GetAwaiter().GetResult();
            f.Drain();
            Assert.Same(f.Vm.ActiveBlocks[1], f.Vm.ActiveBlocks.OfType<ImageNoteBlock>().Single());
            Assert.Equal(NotesHistoryAction.DocumentRedo,
                f.View.ResolveHistoryShortcut(Key.Y, ModifierKeys.Control));
            f.View.ExecuteDocumentHistoryAsync(NotesHistoryAction.DocumentRedo).GetAwaiter().GetResult();
            Assert.Empty(f.Vm.ActiveBlocks.OfType<ImageNoteBlock>());
        });

    [Fact]
    public void DeletedImageUndoStaysWithItsNoteAcrossNoteSwitches()
        => Run(f =>
        {
            var original = f.Vm.ActiveNote!;
            f.Window.Activate();
            f.Vm.SelectImage(f.Image); f.View.Focus();
            f.Vm.DeleteSelectedImageAsync().GetAwaiter().GetResult(); f.Drain();
            f.Vm.NewNoteCommand.ExecuteAsync(null).GetAwaiter().GetResult(); f.Drain();
            Assert.NotSame(original, f.Vm.ActiveNote);
            f.View.Focus();
            Assert.Equal(NotesHistoryAction.None, f.View.ResolveHistoryShortcut(Key.Z, ModifierKeys.Control));
            f.View.ExecuteDocumentHistoryAsync(NotesHistoryAction.DocumentUndo).GetAwaiter().GetResult();
            Assert.Empty(f.Vm.ActiveBlocks.OfType<ImageNoteBlock>());
            Assert.Empty(original.Blocks.OfType<ImageNoteBlock>());

            f.Vm.SelectNoteCommand.ExecuteAsync(original).GetAwaiter().GetResult(); f.Drain();
            f.View.Focus();
            Assert.Equal(NotesHistoryAction.DocumentUndo, f.View.ResolveHistoryShortcut(Key.Z, ModifierKeys.Control));
            f.View.ExecuteDocumentHistoryAsync(NotesHistoryAction.DocumentUndo).GetAwaiter().GetResult();
            Assert.Equal(f.Image.Id, original.Blocks.OfType<ImageNoteBlock>().Single().Id);
        });

    [Theory]
    [InlineData("image")]
    [InlineData("rightClick")]
    [InlineData("resize")]
    [InlineData("header")]
    public void ImageInteractionThenScrollThenTextFocusKeepsViewportAndSelectsNothing(string interaction)
        => Run(f =>
        {
            f.Window.Activate(); f.Drain();
            // The user was last typing near the top of the long text block below.
            var editor = Descendants(f.View).OfType<TextBox>()
                .First(box => box.Name == "TextBlockEditor" && ReferenceEquals(box.DataContext, f.After));
            editor.Focus();
            editor.CaretIndex = 3;
            f.Drain();
            var body = f.Element<Border>("ImageSelectionSurface");
            switch (interaction)
            {
                case "image":
                    PressMouse(body, MouseButton.Left);
                    Assert.Same(f.Image, f.Vm.SelectedImageBlock);
                    break;
                case "rightClick":
                    PressMouse(body, MouseButton.Right);
                    Assert.Same(f.Image, f.Vm.SelectedImageBlock);
                    break;
                case "resize":
                    PressMouse(body, MouseButton.Left); f.Drain();
                    var thumb = f.Element<Thumb>("ImageResizeThumb");
                    thumb.RaiseEvent(new DragStartedEventArgs(0, 0));
                    thumb.RaiseEvent(new DragCompletedEventArgs(-20, -20, false));
                    break;
                case "header":
                    // A real click focuses the toggle before it toggles.
                    var toggle = f.Element<ToggleButton>("ImageDisclosure");
                    toggle.Focus();
                    toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    f.Drain();
                    toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    break;
            }
            f.Drain();
            Assert.IsNotAssignableFrom<TextBox>(Keyboard.FocusedElement);

            // Scroll into the middle of the tall text block below the image (wheel or bar),
            // leaving its old caret far above the viewport.
            var editorTop = editor.TranslatePoint(new Point(), f.Scroll).Y + f.Scroll.VerticalOffset;
            f.Scroll.ScrollToVerticalOffset(editorTop + 600); f.Drain();
            var offset = f.Scroll.VerticalOffset;

            // A mouse press in that text first gives the editor keyboard focus. The page
            // must not scroll back to the old caret under the still-pressed pointer, or the
            // press becomes a drag selection across everything the page scrolled past.
            var clicked = editor.GetCharacterIndexFromPoint(
                f.Scroll.TranslatePoint(new Point(40, 60), editor), true);
            editor.Focus();
            f.Drain();
            Assert.Equal(offset, f.Scroll.VerticalOffset, 1);
            editor.CaretIndex = clicked;
            f.Drain();
            Assert.Equal(offset, f.Scroll.VerticalOffset, 1);
            Assert.Null(f.Vm.SelectedImageBlock);
            Assert.Equal(clicked, editor.CaretIndex);
            Assert.Equal(0, editor.SelectionLength);
        });

    // Recorded in the real app: image selected, wheel down until the tall text block's top
    // sits below the image, single click in that text. The focus the click gives the
    // editor asked the page to align the editor's top with the viewport top while the
    // button was still down, so the TextBox extended its selection from the clicked
    // character to the one that scrolled under the pointer.
    [Theory]
    [InlineData("topVisible")]
    [InlineData("bottomVisible")]
    public void ClickIntoPartlyVisibleTextAfterImageNeverMovesThePageUnderThePointer(string geometry)
        => Run(f =>
        {
            f.Window.Activate(); f.Drain();
            var editor = Descendants(f.View).OfType<TextBox>()
                .First(box => box.Name == "TextBlockEditor" && ReferenceEquals(box.DataContext, f.After));
            PressMouse(f.Element<Border>("ImageSelectionSurface"), MouseButton.Left); f.Drain();
            Assert.Same(f.Image, f.Vm.SelectedImageBlock);
            Assert.False(editor.IsKeyboardFocusWithin);

            var editorTop = editor.TranslatePoint(new Point(), f.Scroll).Y + f.Scroll.VerticalOffset;
            Assert.True(editor.ActualHeight > f.Scroll.ViewportHeight);
            f.Scroll.ScrollToVerticalOffset(geometry == "topVisible"
                ? editorTop - (f.Scroll.ViewportHeight / 3)
                : editorTop + editor.ActualHeight - (f.Scroll.ViewportHeight * 2 / 3));
            f.Drain();
            var offset = f.Scroll.VerticalOffset;
            var pointer = new Point(60, geometry == "topVisible"
                ? f.Scroll.ViewportHeight * 2 / 3
                : f.Scroll.ViewportHeight / 3);
            var pressed = editor.GetCharacterIndexFromPoint(f.Scroll.TranslatePoint(pointer, editor), true);
            Assert.True(pressed > 0);

            // The press goes through Notes' preview handlers. WPF's own TextBox press reads
            // the physical button state, so a synthetic press cannot run it; its first step,
            // focusing the editor before anchoring and capturing, is performed directly.
            PressMouse(editor, MouseButton.Left, preview: true);
            editor.Focus(); f.Drain();

            // While the button is held, the TextBox selects from the pressed character to
            // whatever is under the pointer; the page must not move that text.
            Assert.Equal(offset, f.Scroll.VerticalOffset, 1);
            var underPointer = editor.GetCharacterIndexFromPoint(f.Scroll.TranslatePoint(pointer, editor), true);
            Assert.Equal(pressed, underPointer);
            editor.CaretIndex = pressed; f.Drain();
            Assert.Equal(offset, f.Scroll.VerticalOffset, 1);
            Assert.True(editor.IsKeyboardFocusWithin);
            Assert.Null(f.Vm.SelectedImageBlock);
            Assert.Equal(pressed, editor.CaretIndex);
            Assert.Equal(0, editor.SelectionLength);
        });

    // Recorded in the real app: a single click on the last visible line of a long block.
    // The caret margin rightly scrolls the page down, but it did so while the TextBox
    // still held the mouse from the click, so the TextBox selected from the clicked
    // character to the text that scrolled under the still pointer (and each extension
    // asked for another caret scroll, running on to the end of the block).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ClickOnTheLastVisibleLineRevealsMoreTextOnReleaseWithoutSelecting(bool afterImage)
        => RunWithStillPointer(f =>
        {
            var editor = LongEditorScrolledBelowTheViewport(f, afterImage);
            var pointer = new Point(60, f.Scroll.ViewportHeight - 6);
            StillPointer = pointer;
            var offset = f.Scroll.VerticalOffset;
            var clicked = editor.GetCharacterIndexFromPoint(f.Scroll.TranslatePoint(pointer, editor), true);

            // WPF's TextBox press: focus, caret at the clicked character, mouse capture,
            // then the caret update asks the page to keep the caret comfortably visible.
            PressMouse(editor, MouseButton.Left, preview: true);
            editor.Focus();
            Assert.True(editor.CaptureMouse());
            editor.CaretIndex = clicked; f.Drain();

            // While the button is held, nothing may move under the pointer.
            Assert.Equal(offset, f.Scroll.VerticalOffset, 1);
            Assert.Equal(clicked, editor.GetCharacterIndexFromPoint(f.Scroll.TranslatePoint(pointer, editor), true));

            // Mouse up: the TextBox releases the mouse and the caret reveal runs.
            editor.ReleaseMouseCapture(); f.Drain();
            Assert.True(f.Scroll.VerticalOffset > offset + 1,
                $"caret margin must still scroll down: {offset} -> {f.Scroll.VerticalOffset}");
            var caret = editor.GetRectFromCharacterIndex(clicked);
            var caretBottom = editor.TranslatePoint(new Point(0, caret.Bottom), f.Scroll).Y;
            // The behavior measures WPF's caret rectangle, a little shorter than the line box.
            Assert.True(caretBottom <= f.Scroll.ViewportHeight - CaretScrollMarginBehavior.DefaultBottomMargin + 6,
                $"caret bottom {caretBottom} in viewport {f.Scroll.ViewportHeight}");
            Assert.Equal(clicked, editor.CaretIndex);
            Assert.Equal(0, editor.SelectionLength);
            Assert.Null(f.Vm.SelectedImageBlock);
        });

    [Fact]
    public void RealDragPastTheViewportEdgeKeepsSelectingAndScrolling()
        => RunWithStillPointer(f =>
        {
            var editor = LongEditorScrolledBelowTheViewport(f, afterImage: false);
            var pointer = new Point(60, f.Scroll.ViewportHeight - 60);
            StillPointer = pointer;
            var offset = f.Scroll.VerticalOffset;
            var pressed = editor.GetCharacterIndexFromPoint(f.Scroll.TranslatePoint(pointer, editor), true);
            PressMouse(editor, MouseButton.Left, preview: true);
            editor.Focus();
            Assert.True(editor.CaptureMouse());
            editor.CaretIndex = pressed; f.Drain();
            Assert.Equal(offset, f.Scroll.VerticalOffset, 1);

            // The pointer itself moves down to the viewport edge; the TextBox extends the
            // selection there and the page follows while the button is still held.
            StillPointer = new Point(pointer.X, f.Scroll.ViewportHeight - 2);
            var dragged = editor.GetCharacterIndexFromPoint(
                f.Scroll.TranslatePoint(StillPointer, editor), true);
            Assert.True(dragged > pressed);
            editor.Select(pressed, dragged - pressed); f.Drain();
            Assert.True(f.Scroll.VerticalOffset > offset + 1,
                $"drag must scroll while held: {offset} -> {f.Scroll.VerticalOffset}");
            Assert.Equal(dragged - pressed, editor.SelectionLength);

            editor.ReleaseMouseCapture(); f.Drain();
            Assert.Equal(pressed, editor.SelectionStart);
            Assert.Equal(dragged - pressed, editor.SelectionLength);
        });

    private static Point StillPointer { get; set; }

    private static void RunWithStillPointer(Action<Fixture> assertion) => Run(f =>
    {
        var original = CaretScrollMarginBehavior.PointerPosition;
        CaretScrollMarginBehavior.PointerPosition = _ => StillPointer;
        try { assertion(f); }
        finally { CaretScrollMarginBehavior.PointerPosition = original; }
    });

    private static TextBox LongEditorScrolledBelowTheViewport(Fixture f, bool afterImage)
    {
        f.Window.Activate(); f.Drain();
        var editor = Descendants(f.View).OfType<TextBox>()
            .First(box => box.Name == "TextBlockEditor" && ReferenceEquals(box.DataContext, f.After));
        if (afterImage)
        {
            PressMouse(f.Element<Border>("ImageSelectionSurface"), MouseButton.Left); f.Drain();
            Assert.Same(f.Image, f.Vm.SelectedImageBlock);
        }
        else
        {
            editor.Focus(); f.Drain();
        }

        // Mid-block: the text continues well below the viewport.
        var editorTop = editor.TranslatePoint(new Point(), f.Scroll).Y + f.Scroll.VerticalOffset;
        f.Scroll.ScrollToVerticalOffset(editorTop + 200); f.Drain();
        Assert.True(editor.TranslatePoint(new Point(0, editor.ActualHeight), f.Scroll).Y
            > f.Scroll.ViewportHeight + 200);
        Assert.Equal(0, editor.SelectionLength);
        return editor;
    }

    // WPF raises MouseLeft/RightButtonDown as direct events on each element of a
    // bubbling MouseDown route, so a synthetic press must start as MouseDown.
    // A preview press tunnels from the window first, as real input does.
    private static void PressMouse(UIElement target, MouseButton button,
        bool preview = false, int clickCount = 1)
    {
        var args = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, button)
            { RoutedEvent = preview ? UIElement.PreviewMouseDownEvent : UIElement.MouseDownEvent };
        typeof(MouseButtonEventArgs).GetProperty(nameof(MouseButtonEventArgs.ClickCount))!
            .SetValue(args, clickCount);
        target.RaiseEvent(args);
        if (preview && !args.Handled)
        {
            var press = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, button)
                { RoutedEvent = UIElement.MouseDownEvent };
            typeof(MouseButtonEventArgs).GetProperty(nameof(MouseButtonEventArgs.ClickCount))!
                .SetValue(press, clickCount);
            target.RaiseEvent(press);
        }
    }

    private static T? Ancestor<T>(DependencyObject? node, string? name = null) where T : FrameworkElement
    {
        for (; node is not null; node = VisualTreeHelper.GetParent(node))
            if (node is T match && (name is null || match.Name == name)) return match;
        return null;
    }

    private static void Run(Action<Fixture> assertion) => WpfTestApplication.Run(() =>
    {
        using var fixture = new Fixture(); assertion(fixture);
    });

    private sealed class Fixture : IDisposable
    {
        private readonly string _path = Path.Combine(Path.GetTempPath(), $"image-I1-{Guid.NewGuid():N}.png");
        internal ImageNoteBlock Image { get; } = new() { NaturalWidth = 700, NaturalHeight = 700, DisplayWidth = 700 };
        internal TextNoteBlock After { get; } = new() { Text = string.Join("\n", Enumerable.Repeat("Following content", 80)) };
        internal NotesToolViewModel Vm { get; }
        internal NotesToolView View { get; }
        internal Window Window { get; }
        internal ScrollViewer Scroll => (ScrollViewer)View.FindName("NotePageScrollViewer");
        internal Fixture()
        {
            File.WriteAllBytes(_path, Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVQIHWP4z8DwHwAFgAI/ScL/nwAAAABJRU5ErkJggg=="));
            Image.AssetFileName = _path;
            var note = new NoteDocument { Title = "Image note", Blocks =
                [new TextNoteBlock { Text = string.Join("\n", Enumerable.Repeat("Before image", 20)) }, Image, After] };
            Vm = new NotesToolViewModel(new Store(new NotesStorageState { Notes = [note], LastOpenedNoteId = note.Id }),
                TimeSpan.FromHours(1), imageStore: new Images());
            Vm.InitializeAsync().GetAwaiter().GetResult();
            View = new NotesToolView { DataContext = Vm };
            Window = new Window { Content = View, Width = 340, Height = 330, Left = -10000, Top = -10000,
                WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false };
            Window.Show(); Drain();
        }
        internal T Element<T>(string name) where T : FrameworkElement =>
            Descendants(View).OfType<T>().Single(element => element.Name == name && ReferenceEquals(element.DataContext, Image));
        internal void Drain()
        {
            Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => { }));
            Window.UpdateLayout();
        }
        public void Dispose() { Window.Close(); File.Delete(_path); }
    }
    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i); yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
    private sealed class Store(NotesStorageState state) : INotesStore
    {
        public Task<NotesStorageState> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(state);
        public Task SaveAsync(NotesStorageState state, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
    private sealed class Images : INotesImageStore
    {
        public string GetAbsolutePath(string name) => name;
        public Task<ManagedNoteImage> ImportFileAsync(string path, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ManagedNoteImage> ImportPngAsync(byte[] bytes, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task DeleteAsync(string name, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
