using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using FloatingTools.App.SharedUi.Scrolling;

namespace FloatingTools.Tests.Views;

[Collection(WpfResourceCollection.Name)]
public sealed class KeyedScrollAnchorRuntimeTests
{
    private sealed record Item(Guid Id);

    [Fact]
    public void RebuiltObjectsKeepTheirStableKeyAtTheSameViewportPosition()
        => WpfTestApplication.Run(() =>
        {
            using var fixture = new Fixture(Enumerable.Range(0, 12)
                .Select(_ => new Item(Guid.NewGuid())).ToArray());
            fixture.Scroll.ScrollToVerticalOffset(105);
            fixture.Drain();
            var anchor = Assert.IsType<KeyedScrollAnchor<Guid>>(
                KeyedScrollAnchor<Guid>.Capture(fixture.Scroll, fixture.Items,
                    item => ((Item)item).Id));
            var replacement = fixture.Items.Items.Cast<Item>()
                .Select(item => new Item(item.Id)).ToArray();
            fixture.Items.ItemsSource = replacement;
            fixture.Drain();
            fixture.Scroll.ScrollToVerticalOffset(anchor.ResolveOffset(
                fixture.Scroll, fixture.Items, item => ((Item)item).Id));
            fixture.Drain();
            Assert.Equal(anchor.Key, KeyedScrollAnchor<Guid>.Capture(
                fixture.Scroll, fixture.Items, item => ((Item)item).Id)?.Key);
        });

    [Fact]
    public void DeletedAnchorChoosesNextSurvivingItemBeforePrevious()
        => WpfTestApplication.Run(() =>
        {
            using var fixture = new Fixture(Enumerable.Range(0, 12)
                .Select(_ => new Item(Guid.NewGuid())).ToArray());
            fixture.Scroll.ScrollToVerticalOffset(85);
            fixture.Drain();
            var anchor = Assert.IsType<KeyedScrollAnchor<Guid>>(
                KeyedScrollAnchor<Guid>.Capture(fixture.Scroll, fixture.Items,
                    item => ((Item)item).Id));
            var oldOrder = fixture.Items.Items.Cast<Item>().ToArray();
            var next = oldOrder[Array.FindIndex(oldOrder,
                item => item.Id == anchor.Key) + 1].Id;
            fixture.Items.ItemsSource = oldOrder.Where(item => item.Id != anchor.Key).ToArray();
            fixture.Drain();
            fixture.Scroll.ScrollToVerticalOffset(anchor.ResolveOffset(
                fixture.Scroll, fixture.Items, item => ((Item)item).Id));
            fixture.Drain();
            Assert.Equal(next, KeyedScrollAnchor<Guid>.Capture(
                fixture.Scroll, fixture.Items, item => ((Item)item).Id)?.Key);
        });

    [Fact]
    public void EmptyListFallsBackToClampedOffset()
        => WpfTestApplication.Run(() =>
        {
            using var fixture = new Fixture(Enumerable.Range(0, 12)
                .Select(_ => new Item(Guid.NewGuid())).ToArray());
            fixture.Scroll.ScrollToVerticalOffset(100);
            fixture.Drain();
            var anchor = Assert.IsType<KeyedScrollAnchor<Guid>>(
                KeyedScrollAnchor<Guid>.Capture(fixture.Scroll, fixture.Items,
                    item => ((Item)item).Id));
            fixture.Items.ItemsSource = Array.Empty<Item>();
            fixture.Drain();
            Assert.Equal(0, anchor.ResolveOffset(fixture.Scroll, fixture.Items,
                item => ((Item)item).Id));
        });

    private sealed class Fixture : IDisposable
    {
        internal ItemsControl Items { get; }
        internal ScrollViewer Scroll { get; }
        private readonly Window _window;

        internal Fixture(Item[] items)
        {
            Items = new ItemsControl { ItemsSource = items };
            var row = new FrameworkElementFactory(typeof(Border));
            row.SetValue(FrameworkElement.HeightProperty, 40d);
            Items.ItemTemplate = new DataTemplate { VisualTree = row };
            Scroll = new ScrollViewer
            {
                Content = Items,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };
            _window = new Window
            {
                Content = Scroll, Width = 200, Height = 130, Left = -10000,
                Top = -10000, ShowInTaskbar = false, ShowActivated = false
            };
            _window.Show();
            Drain();
        }

        internal void Drain()
        {
            Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle,
                new Action(() => { }));
            _window.UpdateLayout();
        }

        public void Dispose() => _window.Close();
    }
}
