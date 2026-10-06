using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using FloatingTools.App.SharedUi.Scrolling;

namespace FloatingTools.Tests.SharedUi.Scrolling;

[Collection(WpfResourceCollection.Name)]
public sealed class ScrollAnchorControllerTests
{
    [Fact]
    public void AttachedFeed_FollowsAppendsAndViewportChangesWithoutDetaching()
        => WpfTestApplication.Run(() =>
        {
            using var feed = new Feed();
            Assert.True(feed.Controller.IsAttached);
            Assert.Equal(feed.Viewer.ScrollableHeight, feed.Viewer.VerticalOffset, 1);

            feed.AddMessage();
            Assert.True(feed.Controller.IsAttached);
            Assert.Equal(feed.Viewer.ScrollableHeight, feed.Viewer.VerticalOffset, 1);

            foreach (var width in new[] { 510d, 280d })
            {
                feed.Controller.CaptureBeforeLayoutChange();
                feed.Window.Width = width;
                feed.Drain();
                feed.Controller.RestoreAfterLayoutChange();
                feed.Drain();
                Assert.True(feed.Controller.IsAttached);
                Assert.Equal(feed.Viewer.ScrollableHeight, feed.Viewer.VerticalOffset, 1);
            }

            feed.Viewer.ScrollToEnd();
            feed.Drain();
            Assert.True(feed.Controller.IsAttached);
        });

    [Fact]
    public void UserWheelStep_DetachesImmediatelyAndNewContentKeepsReadingPosition()
        => WpfTestApplication.Run(() =>
        {
            using var feed = new Feed();
            feed.Controller.RecordWheel(120);
            Assert.False(feed.Controller.IsAttached);
            feed.Viewer.ScrollToVerticalOffset(feed.Viewer.ScrollableHeight - 20);
            feed.Drain();
            var before = feed.TopVisibleItem();

            feed.AddMessage();

            var after = feed.TopVisibleItem();
            Assert.Same(before.Item, after.Item);
            Assert.InRange(Math.Abs(before.Top - after.Top), 0, 3);
            Assert.False(feed.Controller.IsAttached);
            Assert.True(feed.Controller.HasUnseenContent);
            Assert.True(feed.Controller.IsReturnAvailable);
        });

    [Fact]
    public void UserReturnsWithinTwelveDip_ReattachesAndClearsUnseen()
        => WpfTestApplication.Run(() =>
        {
            using var feed = new Feed();
            feed.Controller.RecordWheel(120);
            feed.Viewer.ScrollToVerticalOffset(feed.Viewer.ScrollableHeight - 30);
            feed.Drain();
            feed.AddMessage();
            Assert.True(feed.Controller.HasUnseenContent);

            feed.Controller.RecordWheel(-120);
            feed.Viewer.ScrollToVerticalOffset(feed.Viewer.ScrollableHeight - 12);
            feed.Drain();

            Assert.True(feed.Controller.IsAttached);
            Assert.False(feed.Controller.HasUnseenContent);
            Assert.False(feed.Controller.IsReturnAvailable);
        });

    [Fact]
    public void ReturnAndOwnSend_RevealLatestWhileResetClearsOldContext()
        => WpfTestApplication.Run(() =>
        {
            using var feed = new Feed();
            feed.Controller.RecordWheel(120);
            feed.Viewer.ScrollToVerticalOffset(80);
            feed.Drain();
            feed.AddMessage();

            feed.Controller.ReturnToAnchor();
            Assert.True(feed.Controller.IsAttached);
            Assert.False(feed.Controller.HasUnseenContent);
            // Own Send takes the immediate path; streaming thereafter stays attached.
            feed.Controller.RecordWheel(120);
            feed.Viewer.ScrollToVerticalOffset(80);
            feed.Drain();
            feed.Controller.RevealNewContent();
            feed.Drain();
            Assert.Equal(feed.Viewer.ScrollableHeight, feed.Viewer.VerticalOffset, 1);
            feed.AddMessage();
            Assert.Equal(feed.Viewer.ScrollableHeight, feed.Viewer.VerticalOffset, 1);

            feed.Controller.RecordWheel(120);
            feed.Controller.NotifyContentAdded();
            feed.Controller.ResetForNewContext();
            feed.Drain();
            Assert.True(feed.Controller.IsAttached);
            Assert.False(feed.Controller.HasUnseenContent);
            Assert.Equal(feed.Viewer.ScrollableHeight, feed.Viewer.VerticalOffset, 1);
        });

    [Fact]
    public void DetachedReflow_PreservesTopVisibleItemAndItsPosition()
        => WpfTestApplication.Run(() =>
        {
            using var feed = new Feed();
            feed.Controller.RecordWheel(120);
            feed.Viewer.ScrollToVerticalOffset(410);
            feed.Drain();
            var before = feed.TopVisibleItem();

            feed.Controller.CaptureBeforeLayoutChange();
            feed.Window.Width = 510;
            feed.Drain();
            feed.Controller.RestoreAfterLayoutChange();
            feed.Drain();

            var after = feed.TopVisibleItem();
            Assert.Same(before.Item, after.Item);
            Assert.InRange(Math.Abs(before.Top - after.Top), 0, 3);
            Assert.False(feed.Controller.IsAttached);
        });

    [Fact]
    public void UserKeyboardAndScrollbarMovement_ChangeAttachmentOnlyForUserInput()
        => WpfTestApplication.Run(() =>
        {
            using var feed = new Feed();
            feed.Viewer.ScrollToVerticalOffset(feed.Viewer.ScrollableHeight - 40);
            feed.Drain();
            Assert.True(feed.Controller.IsAttached); // app-driven movement is not user intent

            feed.Controller.RecordKeyboardScroll(System.Windows.Input.Key.PageUp);
            Assert.False(feed.Controller.IsAttached);
            feed.Controller.RecordScrollbarPointerDown();
            feed.Viewer.ScrollToEnd();
            feed.Drain();
            feed.Controller.RecordScrollbarPointerUp();
            Assert.True(feed.Controller.IsAttached);
        });

    private sealed class Feed : IDisposable
    {
        private readonly ObservableCollection<string> _messages = new(
            Enumerable.Range(0, 30).Select(index =>
                $"Message {index}: wrapping content for a narrow conversation panel "
                + "with enough words to change height when the panel changes width."));

        public Window Window { get; }
        public ScrollViewer Viewer { get; }
        public ItemsControl Items { get; }
        public ScrollAnchorController Controller { get; }

        public Feed()
        {
            var text = new FrameworkElementFactory(typeof(TextBlock));
            text.SetBinding(TextBlock.TextProperty, new Binding("."));
            text.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
            text.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 4, 0, 4));
            Items = new ItemsControl { ItemsSource = _messages, ItemTemplate = new DataTemplate { VisualTree = text } };
            Viewer = new ScrollViewer { Content = Items, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            Controller = new ScrollAnchorController(Viewer, Items);
            Viewer.ScrollChanged += (_, e) => Controller.OnScrollChanged(e);
            Window = new Window { Content = Viewer, Width = 280, Height = 220,
                ShowInTaskbar = false, ShowActivated = false, Left = -10000, Top = -10000 };
            Window.Show();
            Drain();
            Controller.ResetForNewContext();
            Drain();
            Assert.True(Viewer.ScrollableHeight > 500);
        }

        public void AddMessage()
        {
            _messages.Add($"New message {_messages.Count} with streaming content.");
            Controller.NotifyContentAdded();
            Drain();
        }

        public (object Item, double Top) TopVisibleItem()
        {
            for (var i = 0; i < Items.Items.Count; i++)
            {
                if (Items.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement container) continue;
                var top = container.TransformToAncestor(Viewer).Transform(new Point()).Y;
                if (top + container.ActualHeight > Viewer.Padding.Top)
                    return (Items.Items[i], top - Viewer.Padding.Top);
            }
            throw new InvalidOperationException("No visible feed item.");
        }

        public void Drain()
        {
            Window.UpdateLayout();
            Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => { }));
        }

        public void Dispose() => Window.Close();
    }
}
