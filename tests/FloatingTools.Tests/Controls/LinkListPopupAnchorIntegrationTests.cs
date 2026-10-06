using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FloatingTools.App.Controls;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.SharedUi.Direction;
using FloatingTools.App.SharedUi.Popups;
using FloatingTools.App.ViewModels;
using FloatingTools.Tests.SharedUi.Direction;

namespace FloatingTools.Tests.Controls;

[Collection(FloatingTools.Tests.WpfResourceCollection.Name)]
public sealed class LinkListPopupAnchorIntegrationTests
{
    [Fact]
    public void RealLinkItemSingleClick_OpensTheConnectedProductionPopupHost()
        => RunSta(() =>
        {
            var clipboard = new RecordingClipboard();
            var viewModel = new NotesToolViewModel(
                new RecordingStore(), TimeSpan.Zero, clipboardService: clipboard);
            viewModel.InitializeAsync().GetAwaiter().GetResult();
            var block = Assert.IsType<LinkListNoteBlock>(viewModel
                .InsertLinkListBlockBeforeAsync(null).GetAwaiter().GetResult());
            viewModel.CommitLinkTokens(block, "https://first.test https://second.test");
            block.Items[0].DisplayName = "A deliberately wide link caption";

            var control = new LinkListBlockControl
            {
                Owner = viewModel,
                DataContext = block
            };
            var host = new AnchoredPopupHost { IsHitTestVisible = false };
            var scrollViewer = new ScrollViewer { Content = control };
            var layout = new Grid();
            layout.Children.Add(scrollViewer);
            layout.Children.Add(host);
            var surface = new Border
            {
                Width = 300,
                Height = 220,
                Background = Brushes.White,
                Child = layout
            };
            control.ClampBoundsElement = surface;
            control.PopupHost = host;

            var window = new Window
            {
                Content = surface,
                Width = 320,
                Height = 260,
                Left = -10000,
                Top = -10000,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None
            };

            try
            {
                window.Show();
                window.UpdateLayout();
                var link = FindDescendant<TextBlock>(
                    control, element => ReferenceEquals(element.DataContext, block.Items[0]));
                Assert.NotNull(link);

                link!.RaiseEvent(new MouseButtonEventArgs(
                    Mouse.PrimaryDevice,
                    Environment.TickCount,
                    MouseButton.Left)
                {
                    RoutedEvent = UIElement.MouseLeftButtonDownEvent
                });

                window.UpdateLayout();
                Assert.True(control.PopupAnchorService.IsOpen);
                Assert.True(host.IsOpen);
                Assert.True(host.IsPopupOpen);
                Assert.True(host.IsAttachedToVisualTree);

                var anchorBounds = link.TransformToVisual(surface).TransformBounds(
                    new Rect(new Point(), link.RenderSize));
                var expectedPopupLeft = anchorBounds.Left
                    + (anchorBounds.Width / 2)
                    - (host.MeasuredPopupSize.Width / 2);
                Assert.Equal(expectedPopupLeft, host.CurrentPlacement.Position.X, 3);
            }
            finally
            {
                control.PopupAnchorService.Close();
                window.Close();
            }
        });

    [Fact]
    public void ActionRequest_UsesExactAnchorNotesSurfaceAndAncestorScrollViewer()
        => RunSta(() =>
        {
            var fixture = CreateFixture();
            var anchor = new TextBlock { DataContext = fixture.Block.Items[0] };

            fixture.Control.OpenActionToolbar(fixture.Block.Items[0], anchor);

            var request = Assert.IsType<PopupAnchorRequest>(
                fixture.Control.PopupAnchorService.ActiveRequest);
            Assert.Same(anchor, request.Target);
            Assert.Equal(PopupAnchorPreferredPlacement.Below, request.PreferredPlacement);
            Assert.Same(fixture.ClampSurface, request.ClampBoundsElement);
            Assert.Same(fixture.ScrollViewer, request.CloseOnScrollOf);
            Assert.True(request.CloseOnExternalClick);
            Assert.True(request.SingleInstance);
            Assert.Null(request.BeforeImplicitDismiss);
            Assert.False(request.CloseOnApplicationDeactivation);
            fixture.Control.PopupAnchorService.Close();
        });

    [Fact]
    public void DifferentLinks_CreateRequestsForTheirExactAnchorElements()
        => RunSta(() =>
        {
            var fixture = CreateFixture();
            var firstAnchor = new TextBlock { DataContext = fixture.Block.Items[0] };
            var secondAnchor = new TextBlock { DataContext = fixture.Block.Items[1] };

            fixture.Control.OpenActionToolbar(fixture.Block.Items[0], firstAnchor);
            var firstRequest = fixture.Control.PopupAnchorService.ActiveRequest;
            fixture.Control.OpenActionToolbar(fixture.Block.Items[1], secondAnchor);
            var secondRequest = fixture.Control.PopupAnchorService.ActiveRequest;

            Assert.Same(firstAnchor, firstRequest!.Target);
            Assert.Same(secondAnchor, secondRequest!.Target);
            Assert.NotSame(firstRequest.Target, secondRequest.Target);
            Assert.False(fixture.HostFactory.Hosts[0].IsOpen);
            Assert.True(fixture.HostFactory.Hosts[1].IsOpen);
            fixture.Control.PopupAnchorService.Close();
        });

    [Fact]
    public void Edit_ReplacesActionRequestAtSameAnchorWithMeasuredEditContent()
        => RunSta(() =>
        {
            var fixture = CreateFixture();
            var anchor = new TextBlock { DataContext = fixture.Block.Items[0] };
            fixture.Control.OpenActionToolbar(fixture.Block.Items[0], anchor);
            var actionHost = fixture.HostFactory.Hosts[0];

            fixture.Control.Edit_OnClick(new Button(), new RoutedEventArgs());

            var editHost = fixture.HostFactory.Hosts[1];
            Assert.False(actionHost.IsOpen);
            Assert.True(editHost.IsOpen);
            Assert.Same(anchor, editHost.Request!.Target);
            Assert.Same(fixture.ClampSurface, editHost.Request.ClampBoundsElement);
            Assert.NotNull(editHost.Request.BeforeImplicitDismiss);
            Assert.True(editHost.Request.CloseOnApplicationDeactivation);
            Assert.True(editHost.MeasuredSize.Width > actionHost.MeasuredSize.Width);
            Assert.True(editHost.MeasuredSize.Height > actionHost.MeasuredSize.Height);
            fixture.Control.PopupAnchorService.Close();
        });

    [Fact]
    public void EditTabs_PreserveTemporaryNameAndUrlValues()
        => RunSta(() =>
        {
            var fixture = CreateFixture();
            OpenEdit(fixture);

            fixture.Control.ActiveEditInput!.Text = "Temporary name";
            fixture.Control.UrlTab_OnClick(new Button(), new RoutedEventArgs());
            Assert.Equal(fixture.Block.Items[0].Url, fixture.Control.ActiveEditInput.Text);
            fixture.Control.ActiveEditInput.Text = "https://temporary.test/path";

            fixture.Control.NameTab_OnClick(new Button(), new RoutedEventArgs());
            Assert.Equal("Temporary name", fixture.Control.ActiveEditInput.Text);
            fixture.Control.UrlTab_OnClick(new Button(), new RoutedEventArgs());
            Assert.Equal("https://temporary.test/path", fixture.Control.ActiveEditInput.Text);
            fixture.Control.PopupAnchorService.Close();
        });

    [Theory]
    [InlineData("מדריך WPF", FlowDirection.RightToLeft, TextAlignment.Left)]
    [InlineData("שלום", FlowDirection.RightToLeft, TextAlignment.Left)]
    [InlineData("hello", FlowDirection.LeftToRight, TextAlignment.Left)]
    [InlineData("WPF Guide", FlowDirection.LeftToRight, TextAlignment.Left)]
    [InlineData("123 !?", FlowDirection.LeftToRight, TextAlignment.Left)]
    public void EditName_UsesSharedFirstStrongDirection(
        string name,
        FlowDirection expectedDirection,
        TextAlignment expectedAlignment)
        => RunSta(() =>
        {
            var fixture = CreateFixture();
            OpenEdit(fixture);

            fixture.Control.ActiveEditInput!.Text = name;

            Assert.True(ContentDirection.GetIsEnabled(fixture.Control.ActiveEditInput));
            Assert.Equal(expectedDirection, fixture.Control.ActiveEditInput.FlowDirection);
            Assert.Equal(expectedAlignment, fixture.Control.ActiveEditInput.TextAlignment);
            fixture.Control.PopupAnchorService.Close();
        });

    [Fact]
    public void EditUrl_RemainsLeftToRightEvenWhenTheNameIsHebrew()
        => RunSta(() =>
        {
            var fixture = CreateFixture();
            OpenEdit(fixture);
            fixture.Control.ActiveEditInput!.Text = "שם קישור";

            fixture.Control.UrlTab_OnClick(new Button(), new RoutedEventArgs());
            fixture.Control.ActiveEditInput.Text = "https://example.test/שלום";

            Assert.False(ContentDirection.GetIsEnabled(fixture.Control.ActiveEditInput));
            Assert.Equal(FlowDirection.LeftToRight, fixture.Control.ActiveEditInput.FlowDirection);
            Assert.Equal(TextAlignment.Left, fixture.Control.ActiveEditInput.TextAlignment);
            fixture.Control.PopupAnchorService.Close();
        });

    [Theory]
    [InlineData("מדריך WPF", FlowDirection.RightToLeft, InkSide.Right)]
    [InlineData("שלום", FlowDirection.RightToLeft, InkSide.Right)]
    [InlineData("WPF Guide", FlowDirection.LeftToRight, InkSide.Left)]
    [InlineData("Hello", FlowDirection.LeftToRight, InkSide.Left)]
    [InlineData("123 !?", FlowDirection.LeftToRight, InkSide.Left)]
    public void EditSaveAndReopen_NameUsesTheSameDirectionAndPhysicalSide(
        string name, FlowDirection direction, InkSide side)
        => RunSta(() =>
        {
            var fixture = CreateFixture();
            using var view = new LinkView(fixture);
            OpenEdit(fixture);
            var editor = fixture.Control.ActiveEditInput!;
            editor.Text = name;
            Assert.Equal(direction, editor.FlowDirection);
            Assert.Equal(TextAlignment.Left, editor.TextAlignment);
            Assert.Equal(side, MeasureEditor(fixture, editor));

            fixture.Control.SaveEditAsync().GetAwaiter().GetResult();
            view.Layout();
            var display = FindDescendant<TextBlock>(fixture.Control,
                block => ReferenceEquals(block.DataContext, fixture.Block.Items[0]));
            Assert.NotNull(display);
            Assert.Equal(name, display!.Text);
            Assert.Equal(direction, display.FlowDirection);
            Assert.Equal(TextAlignment.Left, display.TextAlignment);
            Assert.Equal(side == InkSide.Right
                ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                display.HorizontalAlignment);
            var host = FindDescendant<ItemsControl>(fixture.Control,
                items => items.Name == "LinkItemsHost")!;
            var displayBounds = display.TransformToAncestor(host)
                .TransformBounds(new Rect(display.RenderSize));
            var distanceFromLeft = displayBounds.Left;
            var distanceFromRight = host.ActualWidth - displayBounds.Right;
            Assert.True(side == InkSide.Right
                    ? distanceFromRight < distanceFromLeft
                    : distanceFromLeft < distanceFromRight,
                $"Name bounds {displayBounds} are not on the {side} of {host.ActualWidth}-DIP host.");

            OpenEdit(fixture);
            Assert.Equal(name, fixture.Control.ActiveEditInput!.Text);
            Assert.Equal(direction, fixture.Control.ActiveEditInput.FlowDirection);
            Assert.Equal(side, MeasureEditor(fixture, fixture.Control.ActiveEditInput));
            fixture.Control.PopupAnchorService.Close();
        });

    [Fact]
    public void BareUrlDisplay_AndUrlTab_RemainLeftToRight()
        => RunSta(() =>
        {
            var fixture = CreateFixture();
            using var view = new LinkView(fixture);
            var link = FindDescendant<TextBlock>(fixture.Control,
                block => ReferenceEquals(block.DataContext, fixture.Block.Items[0]));
            Assert.NotNull(link);
            Assert.Equal(fixture.Block.Items[0].Url, link!.Text);
            Assert.Equal(FlowDirection.LeftToRight, link.FlowDirection);
            Assert.Equal(HorizontalAlignment.Left, link.HorizontalAlignment);
            OpenEdit(fixture);
            fixture.Control.UrlTab_OnClick(new Button(), new RoutedEventArgs());
            fixture.Control.ActiveEditInput!.Text = "https://example.test/שלום";
            Assert.Equal(FlowDirection.LeftToRight, fixture.Control.ActiveEditInput.FlowDirection);
            Assert.Equal(InkSide.Left,
                MeasureEditor(fixture, fixture.Control.ActiveEditInput));
            fixture.Control.PopupAnchorService.Close();
        });

    [Theory]
    [InlineData(300)]
    [InlineData(460)]
    public void LongRtlName_WrapsFromRight_WhileShortNameKeepsContentSizedTarget(
        double surfaceWidth)
        => RunSta(() =>
        {
            var fixture = CreateFixture();
            fixture.ClampSurface.Width = surfaceWidth;
            using var view = new LinkView(fixture, surfaceWidth);
            var item = fixture.Block.Items[0];
            var display = FindDescendant<TextBlock>(fixture.Control,
                block => ReferenceEquals(block.DataContext, item))!;
            var host = FindDescendant<ItemsControl>(fixture.Control,
                items => items.Name == "LinkItemsHost")!;

            item.DisplayName = "שלום";
            view.Layout();
            Assert.True(display.ActualWidth < host.ActualWidth / 2);
            Assert.Equal(HorizontalAlignment.Right, display.HorizontalAlignment);

            item.DisplayName = string.Concat(Enumerable.Repeat(
                "מדריך WPF ארוך עם מילים נוספות ומספרים 123 ", 5));
            view.Layout();
            Assert.Equal(FlowDirection.RightToLeft, display.FlowDirection);
            Assert.Equal(TextAlignment.Left, display.TextAlignment);
            Assert.Equal(TextWrapping.Wrap, display.TextWrapping);
            Assert.True(display.ActualHeight > display.FontSize * 2);
            Assert.True(display.ActualWidth <= host.ActualWidth + 1);
            Assert.Equal(HorizontalAlignment.Right, display.HorizontalAlignment);
        });

    [Theory]
    [InlineData(0, 300)]
    [InlineData(1, 300)]
    [InlineData(3, 300)]
    [InlineData(1, 460)]
    public void AddLinkRow_IsFullWidthAndFocusesTheExistingDraftOnFirstClick(
        int linkCount, double surfaceWidth)
        => RunSta(() =>
        {
            var fixture = CreateFixture();
            SetLinkCount(fixture.Block, linkCount);
            fixture.ClampSurface.Width = surfaceWidth;
            using var view = new LinkView(fixture, surfaceWidth);
            var row = FindDescendant<Grid>(fixture.Control, grid => grid.Name == "AddLinkRow")!;
            var draft = FindDescendant<TextBox>(fixture.Control, box => box.Name == "DraftToken")!;
            var hint = FindDescendant<TextBlock>(fixture.Control, text => text.Name == "AddLinkHint")!;
            var items = FindDescendant<ItemsControl>(fixture.Control,
                control => control.Name == "LinkItemsHost")!;

            Assert.Equal(linkCount, fixture.Block.Items.Count);
            Assert.Equal(items.ActualWidth, row.ActualWidth, 1);
            Assert.True(row.ActualWidth > draft.ActualWidth * 4);
            Assert.True(row.ActualHeight >= 24);
            Assert.True(hint.IsVisible);
            Assert.False(hint.IsHitTestVisible);
            Assert.Equal(FlowDirection.LeftToRight, draft.FlowDirection);
            Assert.Equal(FlowDirection.LeftToRight, hint.FlowDirection);
            Assert.Equal(HorizontalAlignment.Left, draft.HorizontalAlignment);

            // The original TextBox occupies the left edge. Its internal TextBoxView
            // receives native mouse input, which RaiseEvent cannot reproduce here.
            var leftHit = Assert.IsAssignableFrom<UIElement>(
                row.InputHitTest(new Point(3, row.ActualHeight / 2)));
            Assert.True(draft.IsAncestorOf(leftHit));

            foreach (var x in new[] { row.ActualWidth / 2, row.ActualWidth - 3 })
            {
                Keyboard.ClearFocus();
                view.ClearLogicalFocus();
                view.Layout();
                var target = Assert.IsAssignableFrom<UIElement>(
                    row.InputHitTest(new Point(x, row.ActualHeight / 2)));
                target.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,
                    Environment.TickCount, MouseButton.Left)
                {
                    RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent
                });
                Assert.True(draft.IsFocused,
                    $"x={x}, target={target.GetType().Name}, logical={view.FocusedElement?.GetType().Name ?? "null"}");
                Assert.False(hint.IsVisible);
            }

            Keyboard.ClearFocus();
            view.ClearLogicalFocus();
            view.Layout();
            Assert.True(hint.IsVisible);
        });

    [Fact]
    public void AddLinkRow_TypingAndCommitKeepAnotherAddRowBelowSavedLink()
        => RunSta(() =>
        {
            var fixture = CreateFixture();
            fixture.Block.Items.Clear();
            using var view = new LinkView(fixture);
            var row = FindDescendant<Grid>(fixture.Control, grid => grid.Name == "AddLinkRow")!;
            var draft = FindDescendant<TextBox>(fixture.Control, box => box.Name == "DraftToken")!;
            var hint = FindDescendant<TextBlock>(fixture.Control, text => text.Name == "AddLinkHint")!;
            row.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,
                Environment.TickCount, MouseButton.Left)
            {
                RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent
            });
            Assert.True(draft.IsFocused);

            draft.Text = "https://added.test";
            Assert.False(hint.IsVisible);
            draft.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(draft), Environment.TickCount, Key.Enter)
            {
                RoutedEvent = Keyboard.PreviewKeyDownEvent
            });
            view.Layout();

            Assert.Equal("https://added.test", Assert.Single(fixture.Block.Items).Url);
            Assert.Equal(string.Empty, draft.Text);
            Assert.True(row.TranslatePoint(new Point(), fixture.Control).Y
                > FindDescendant<TextBlock>(fixture.Control,
                    text => ReferenceEquals(text.DataContext, fixture.Block.Items[0]))!
                    .TranslatePoint(new Point(), fixture.Control).Y);
            Keyboard.ClearFocus();
            view.ClearLogicalFocus();
            view.Layout();
            Assert.True(hint.IsVisible);
        });

    [Fact]
    public void ExistingHebrewLinkStillOpensActions_WhileAddRowStaysLtr()
        => RunSta(() =>
        {
            var fixture = CreateFixture();
            fixture.Block.Items[0].DisplayName = "מדריך WPF";
            using var view = new LinkView(fixture);
            var link = FindDescendant<TextBlock>(fixture.Control,
                text => ReferenceEquals(text.DataContext, fixture.Block.Items[0]))!;
            var row = FindDescendant<Grid>(fixture.Control, grid => grid.Name == "AddLinkRow")!;
            var draft = FindDescendant<TextBox>(fixture.Control, box => box.Name == "DraftToken")!;
            Assert.Equal(FlowDirection.RightToLeft, link.FlowDirection);
            Assert.Equal(HorizontalAlignment.Right, link.HorizontalAlignment);
            Assert.Equal(FlowDirection.LeftToRight, row.FlowDirection);

            link.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,
                Environment.TickCount, MouseButton.Left)
            {
                RoutedEvent = UIElement.MouseLeftButtonDownEvent
            });
            Assert.True(fixture.Control.PopupAnchorService.IsOpen);
            fixture.Control.PopupAnchorService.Close();

            row.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,
                Environment.TickCount, MouseButton.Left)
            {
                RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent
            });
            Assert.True(draft.IsFocused);
            Assert.False(fixture.Control.PopupAnchorService.IsOpen);
        });

    [Fact]
    public void DraftError_DoesNotOverlapAddLinkHint()
        => RunSta(() =>
        {
            var fixture = CreateFixture();
            fixture.Block.Items.RemoveAt(1);
            using var view = new LinkView(fixture);
            var error = FindDescendant<TextBlock>(fixture.Control,
                text => text.Name == "DraftError")!;
            var hint = FindDescendant<TextBlock>(fixture.Control,
                text => text.Name == "AddLinkHint")!;
            error.Visibility = Visibility.Visible;
            view.Layout();
            var errorBounds = error.TransformToAncestor(fixture.Control)
                .TransformBounds(new Rect(error.RenderSize));
            var hintBounds = hint.TransformToAncestor(fixture.Control)
                .TransformBounds(new Rect(hint.RenderSize));
            Assert.False(errorBounds.IntersectsWith(hintBounds));
        });

    private static void SetLinkCount(LinkListNoteBlock block, int count)
    {
        while (block.Items.Count > count) block.Items.RemoveAt(block.Items.Count - 1);
        while (block.Items.Count < count)
        {
            block.Items.Add(new NoteLinkItem
            {
                Url = $"https://extra-{block.Items.Count}.test",
                DisplayName = $"Extra {block.Items.Count}"
            });
        }
    }

    private static InkSide MeasureEditor(Fixture fixture, TextBox editor)
    {
        var content = fixture.HostFactory.Hosts[^1].Content!;
        var window = new Window
        {
            Content = content,
            Width = 220,
            Height = 100,
            Left = -10000,
            Top = -10000,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None
        };
        try
        {
            window.Show();
            window.UpdateLayout();
            return TextInkProbe.Side(content, editor);
        }
        finally
        {
            window.Content = null;
            window.Close();
        }
    }

    private sealed class LinkView : IDisposable
    {
        private readonly Window _window;

        public LinkView(Fixture fixture, double surfaceWidth = 300)
        {
            _window = new Window
            {
                Content = fixture.ClampSurface,
                Width = surfaceWidth + 20,
                Height = 260,
                Left = -10000,
                Top = -10000,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None
            };
            _window.Show();
            Layout();
        }

        public void Layout() => _window.UpdateLayout();

        public void ClearLogicalFocus() => FocusManager.SetFocusedElement(_window, _window);

        public IInputElement? FocusedElement => FocusManager.GetFocusedElement(_window);

        public void Dispose() => _window.Close();
    }

    [Fact]
    public void EnterCommitPath_SavesTemporaryNameAndUrl()
        => RunSta(() =>
        {
            var fixture = CreateFixture();
            OpenEdit(fixture);
            fixture.Control.ActiveEditInput!.Text = "Saved name";
            fixture.Control.UrlTab_OnClick(new Button(), new RoutedEventArgs());
            fixture.Control.ActiveEditInput.Text = "https://saved.test/path";

            fixture.Control.SaveEditAsync().GetAwaiter().GetResult();

            Assert.Equal("Saved name", fixture.Block.Items[0].DisplayName);
            Assert.Equal("https://saved.test/path", fixture.Block.Items[0].Url);
            Assert.False(fixture.Control.PopupAnchorService.IsOpen);
        });

    [Fact]
    public void OutsideInteraction_SavesValidEdit_AndUndoRestoresOriginal()
        => RunSta(() =>
        {
            var fixture = CreateFixture();
            var originalName = fixture.Block.Items[0].DisplayName;
            OpenEdit(fixture);
            fixture.Control.ActiveEditInput!.Text = "Saved on click-away";

            fixture.HostFactory.Hosts[^1].Dismiss(PopupDismissReason.OutsideInteraction);

            Assert.Equal("Saved on click-away", fixture.Block.Items[0].DisplayName);
            Assert.Null(fixture.Control.ActiveEditInput);
            fixture.ViewModel.UndoDocumentOperationAsync().GetAwaiter().GetResult();
            var restored = Assert.Single(fixture.ViewModel.ActiveBlocks.OfType<LinkListNoteBlock>());
            Assert.Equal(originalName, restored.Items[0].DisplayName);
        });

    [Theory]
    [InlineData(PopupDismissReason.Scroll)]
    [InlineData(PopupDismissReason.ApplicationDeactivation)]
    public void ScrollOrDeactivation_SavesValidEdit_AndReopenStartsFromSavedValue(
        PopupDismissReason reason)
        => RunSta(() =>
        {
            var fixture = CreateFixture();
            OpenEdit(fixture);
            fixture.Control.ActiveEditInput!.Text = "Saved on dismissal";

            fixture.HostFactory.Hosts[^1].Dismiss(reason);

            Assert.Equal("Saved on dismissal", fixture.Block.Items[0].DisplayName);
            Assert.False(fixture.Control.PopupAnchorService.IsOpen);
            Assert.Null(fixture.Control.ActiveEditInput);
            OpenEdit(fixture);
            Assert.Equal("Saved on dismissal", fixture.Control.ActiveEditInput!.Text);
            fixture.Control.PopupAnchorService.Close();
        });

    [Fact]
    public void EscapeOrExplicitClose_CancelsDrafts()
        => RunSta(() =>
        {
            var fixture = CreateFixture();
            var originalName = fixture.Block.Items[0].DisplayName;
            OpenEdit(fixture);
            fixture.Control.ActiveEditInput!.Text = "Unsaved name";

            fixture.Control.PopupAnchorService.Close();

            Assert.Equal(originalName, fixture.Block.Items[0].DisplayName);
            Assert.Null(fixture.Control.ActiveEditInput);
        });

    [Fact]
    public void EscapeKey_CancelsEditWithoutImplicitSave()
        => RunSta(() =>
        {
            var fixture = CreateFixture();
            var originalName = fixture.Block.Items[0].DisplayName;
            OpenEdit(fixture);
            var editor = fixture.Control.ActiveEditInput!;
            editor.Text = "Temporary name";
            var window = new Window
            {
                Content = fixture.HostFactory.Hosts[^1].Content,
                Width = 220,
                Height = 100,
                Left = -10000,
                Top = -10000,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None
            };
            try
            {
                window.Show();
                editor.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
                    PresentationSource.FromVisual(editor), Environment.TickCount, Key.Escape)
                {
                    RoutedEvent = Keyboard.PreviewKeyDownEvent
                });
            }
            finally
            {
                window.Content = null;
                window.Close();
            }

            Assert.False(fixture.Control.PopupAnchorService.IsOpen);
            Assert.Equal(originalName, fixture.Block.Items[0].DisplayName);
        });

    [Fact]
    public void UnchangedEdit_DismissalDoesNotCreateUndoSnapshot()
        => RunSta(() =>
        {
            var fixture = CreateFixture();
            OpenEdit(fixture);
            fixture.HostFactory.Hosts[^1].Dismiss(PopupDismissReason.OutsideInteraction);

            Assert.False(fixture.Control.PopupAnchorService.IsOpen);
            fixture.ViewModel.UndoDocumentOperationAsync().GetAwaiter().GetResult();
            var restored = Assert.Single(fixture.ViewModel.ActiveBlocks.OfType<LinkListNoteBlock>());
            Assert.Empty(restored.Items);
        });

    [Theory]
    [InlineData(PopupDismissReason.OutsideInteraction)]
    [InlineData(PopupDismissReason.Scroll)]
    [InlineData(PopupDismissReason.ApplicationDeactivation)]
    public void InvalidUrl_CancelsWholeEditOnImplicitDismiss(PopupDismissReason reason)
        => RunSta(() =>
        {
            var fixture = CreateFixture();
            var item = fixture.Block.Items[0];
            var originalName = item.DisplayName;
            var originalUrl = item.Url;
            OpenEdit(fixture);
            fixture.Control.ActiveEditInput!.Text = "Changed Name";
            fixture.Control.UrlTab_OnClick(new Button(), new RoutedEventArgs());
            fixture.Control.ActiveEditInput!.Text = "not a URL";

            fixture.HostFactory.Hosts[^1].Dismiss(reason);

            Assert.Equal(originalName, item.DisplayName);
            Assert.Equal(originalUrl, item.Url);
            Assert.False(fixture.Control.PopupAnchorService.IsOpen);
            Assert.Null(fixture.Control.ActiveEditInput);
            OpenEdit(fixture);
            Assert.Equal(originalName, fixture.Control.ActiveEditInput!.Text);
            fixture.Control.PopupAnchorService.Close();
        });

    [Fact]
    public void ValidUrlChangedOnUrlTab_IsSavedWithNameOnOutsideInteraction()
        => RunSta(() =>
        {
            var fixture = CreateFixture();
            OpenEdit(fixture);
            fixture.Control.ActiveEditInput!.Text = "Changed Name";
            fixture.Control.UrlTab_OnClick(new Button(), new RoutedEventArgs());
            fixture.Control.ActiveEditInput!.Text = "https://changed.test/path";

            fixture.HostFactory.Hosts[^1].Dismiss(PopupDismissReason.OutsideInteraction);

            Assert.Equal("Changed Name", fixture.Block.Items[0].DisplayName);
            Assert.Equal("https://changed.test/path", fixture.Block.Items[0].Url);
        });

    [Fact]
    public void InvalidUrl_EnterRetainsEditorAndValidationError()
        => RunSta(() =>
        {
            var fixture = CreateFixture();
            OpenEdit(fixture);
            fixture.Control.UrlTab_OnClick(new Button(), new RoutedEventArgs());
            fixture.Control.ActiveEditInput!.Text = "invalid";

            fixture.Control.SaveEditAsync().GetAwaiter().GetResult();

            Assert.True(fixture.Control.PopupAnchorService.IsOpen);
            var error = (TextBlock)fixture.HostFactory.Hosts[^1].Content!.FindName("EditError")!;
            Assert.Equal(Visibility.Visible, error.Visibility);
            fixture.Control.PopupAnchorService.Close();
        });

    [Fact]
    public void EmptyName_RemainsValidAndUsesUrlAsVisibleFallback()
        => RunSta(() =>
        {
            var fixture = CreateFixture();
            fixture.Block.Items[0].DisplayName = "Custom Name";
            OpenEdit(fixture);
            fixture.Control.ActiveEditInput!.Clear();

            fixture.HostFactory.Hosts[^1].Dismiss(PopupDismissReason.OutsideInteraction);

            Assert.Equal(fixture.Block.Items[0].Url, fixture.Block.Items[0].VisibleName);
        });

    [Fact]
    public void OpenCopyAndDelete_KeepExistingDomainActions()
        => RunSta(() =>
        {
            var fixture = CreateFixture();
            var first = fixture.Block.Items[0];
            var anchor = new TextBlock { DataContext = first };

            fixture.Control.OpenActionToolbar(first, anchor);
            fixture.Control.OpenSelectedItemAsync().GetAwaiter().GetResult();
            Assert.Equal([first.Url], fixture.Launcher.Opened);

            fixture.Control.OpenActionToolbar(first, anchor);
            fixture.Control.Copy_OnClick(new Button(), new RoutedEventArgs());
            Assert.Equal(first.Url, fixture.Clipboard.Text);

            fixture.Control.OpenActionToolbar(first, anchor);
            fixture.Control.DeleteSelectedItemAsync().GetAwaiter().GetResult();
            Assert.Single(fixture.Block.Items);
            Assert.DoesNotContain(first, fixture.Block.Items);
        });

    [Fact]
    public void ActionTemplateButton_RemainsClickableInsideHostedContent()
        => RunSta(() =>
        {
            var fixture = CreateFixture();
            var first = fixture.Block.Items[0];
            fixture.Control.OpenActionToolbar(
                first, new TextBlock { DataContext = first });
            var content = fixture.HostFactory.Hosts[^1].Content!;
            var toolbar = Assert.IsType<StackPanel>(content.FindName("ActionToolbar"));
            var copyButton = toolbar.Children.OfType<Button>()
                .Single(button => Equals(button.ToolTip, "Copy"));

            copyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            Assert.Equal(first.Url, fixture.Clipboard.Text);
            Assert.False(fixture.Control.PopupAnchorService.IsOpen);
        });

    [Fact]
    public void DoubleClickAndControlClick_OpenDirectlyWithoutActionPopup()
        => RunSta(() =>
        {
            var fixture = CreateFixture();
            var first = fixture.Block.Items[0];
            var second = fixture.Block.Items[1];

            fixture.Control.HandleLinkActivationAsync(
                    first, new TextBlock(), 2, ModifierKeys.None)
                .GetAwaiter().GetResult();
            fixture.Control.HandleLinkActivationAsync(
                    second, new TextBlock(), 1, ModifierKeys.Control)
                .GetAwaiter().GetResult();

            Assert.Equal([first.Url, second.Url], fixture.Launcher.Opened);
            Assert.False(fixture.Control.PopupAnchorService.IsOpen);
            Assert.Empty(fixture.HostFactory.Hosts);
        });

    [Fact]
    public void SingleClick_OpensTheActionToolbarWithoutLaunchingTheUrl()
        => RunSta(() =>
        {
            var fixture = CreateFixture();
            var item = fixture.Block.Items[0];

            fixture.Control.HandleLinkActivationAsync(
                    item,
                    new TextBlock { DataContext = item },
                    clickCount: 1,
                    modifiers: ModifierKeys.None)
                .GetAwaiter()
                .GetResult();

            Assert.True(fixture.Control.PopupAnchorService.IsOpen);
            Assert.True(fixture.HostFactory.Hosts[^1].IsOpen);
            Assert.Empty(fixture.Launcher.Opened);
            fixture.Control.PopupAnchorService.Close();
        });

    private static void OpenEdit(Fixture fixture)
    {
        var anchor = new TextBlock { DataContext = fixture.Block.Items[0] };
        fixture.Control.OpenActionToolbar(fixture.Block.Items[0], anchor);
        fixture.Control.Edit_OnClick(new Button(), new RoutedEventArgs());
    }

    private static Fixture CreateFixture()
    {
        var clipboard = new RecordingClipboard();
        var launcher = new RecordingLauncher();
        var viewModel = new NotesToolViewModel(
            new RecordingStore(),
            TimeSpan.Zero,
            clipboardService: clipboard,
            linkLauncher: launcher);
        viewModel.InitializeAsync().GetAwaiter().GetResult();
        var block = Assert.IsType<LinkListNoteBlock>(viewModel
            .InsertLinkListBlockBeforeAsync(null).GetAwaiter().GetResult());
        viewModel.CommitLinkTokens(
            block, "https://first.test https://second.test");

        var hostFactory = new RecordingHostFactory();
        var service = new PopupAnchorService(hostFactory.Create);
        var control = new LinkListBlockControl(service)
        {
            Owner = viewModel,
            DataContext = block
        };
        var scrollViewer = new ScrollViewer { Content = control };
        var clampSurface = new Border
        {
            Width = 300,
            Height = 220,
            Background = System.Windows.Media.Brushes.White,
            Child = scrollViewer
        };
        control.ClampBoundsElement = clampSurface;
        clampSurface.Measure(new Size(300, 220));
        clampSurface.Arrange(new Rect(0, 0, 300, 220));
        clampSurface.UpdateLayout();

        return new Fixture(
            control,
            viewModel,
            block,
            clampSurface,
            scrollViewer,
            hostFactory,
            clipboard,
            launcher);
    }

    private static void RunSta(Action action) => WpfTestApplication.Run(action);

    private static T? FindDescendant<T>(
        DependencyObject root,
        Func<T, bool> predicate)
        where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match && predicate(match))
            {
                return match;
            }

            if (FindDescendant(child, predicate) is { } nested)
            {
                return nested;
            }
        }

        return null;
    }

    private sealed record Fixture(
        LinkListBlockControl Control,
        NotesToolViewModel ViewModel,
        LinkListNoteBlock Block,
        Border ClampSurface,
        ScrollViewer ScrollViewer,
        RecordingHostFactory HostFactory,
        RecordingClipboard Clipboard,
        RecordingLauncher Launcher);

    private sealed class RecordingHostFactory
    {
        public List<RecordingHost> Hosts { get; } = [];

        public IPopupAnchorHost Create()
        {
            var host = new RecordingHost();
            Hosts.Add(host);
            return host;
        }
    }

    private sealed class RecordingHost : IPopupAnchorHost
    {
        public event EventHandler? Closed;

        public bool IsOpen { get; private set; }

        public PopupAnchorRequest? Request { get; private set; }

        public FrameworkElement? Content { get; private set; }

        public Size MeasuredSize { get; private set; }

        public void Show(PopupAnchorRequest request)
        {
            Request = request;
            Content = request.CreateContent();
            Content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            MeasuredSize = Content.DesiredSize;
            IsOpen = true;
        }

        public void Close()
        {
            if (!IsOpen)
            {
                return;
            }

            IsOpen = false;
            Closed?.Invoke(this, EventArgs.Empty);
        }

        public void Dismiss(PopupDismissReason reason)
        {
            if (!IsOpen || (reason == PopupDismissReason.ApplicationDeactivation
                            && Request?.CloseOnApplicationDeactivation != true))
            {
                return;
            }

            Request?.BeforeImplicitDismiss?.Invoke(reason);
            Close();
        }
    }

    private sealed class RecordingClipboard : IClipboardService
    {
        public string? Text { get; private set; }

        public void SetText(string text) => Text = text;
    }

    private sealed class RecordingLauncher : INoteLinkLauncher
    {
        public List<string> Opened { get; } = [];

        public Task<bool> TryOpenAsync(
            string url,
            CancellationToken cancellationToken = default)
        {
            Opened.Add(url);
            return Task.FromResult(true);
        }
    }

    private sealed class RecordingStore : INotesStore
    {
        public Task<NotesStorageState> LoadAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new NotesStorageState());

        public Task SaveAsync(
            NotesStorageState state,
            CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }
}
