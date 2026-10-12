using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FloatingTools.App.Controls;
using FloatingTools.App.Models;
using FloatingTools.App.ViewModels;

namespace FloatingTools.App.Views;

/// <summary>Keeps the visible Notes line (or position within a non-text block)
/// in place while the panel changes width. It never follows the end of a note.</summary>
internal sealed class NotesScrollPositionKeeper
{
    internal sealed record Anchor(Guid NoteId, Guid BlockId, int? CharacterIndex,
        double ViewportY, double BlockFraction, Guid? CaretBlockId,
        int CaretIndex, bool CaretWasVisible);

    private readonly NotesToolView _view;
    private readonly ScrollViewer _viewer;
    private readonly Grid _content;
    private readonly ItemsControl _blocks;
    private NotesToolViewModel? _viewModel;
    private INotifyCollectionChanged? _observedBlocks;
    private Guid? _activeNoteId;
    private Anchor? _pending;
    private long _generation;
    private bool _restoring;

    internal NotesScrollPositionKeeper(NotesToolView view, ScrollViewer viewer,
        Grid content, ItemsControl blocks)
    {
        _view = view;
        _viewer = viewer;
        _content = content;
        _blocks = blocks;
        view.DataContextChanged += (_, _) => ObserveViewModel();
        view.Unloaded += (_, _) =>
        {
            if (!view.IsDockTransitionCaptured) Cancel();
        };
        viewer.AddHandler(UIElement.PreviewMouseWheelEvent,
            new MouseWheelEventHandler((_, _) => Cancel()), true);
        viewer.AddHandler(UIElement.PreviewMouseDownEvent,
            new MouseButtonEventHandler((_, e) =>
        {
            // A click into text or an image is just as explicit as dragging the
            // scrollbar; neither should be undone by a delayed layout pass.
            Cancel();
        }), true);
        viewer.AddHandler(UIElement.PreviewKeyDownEvent,
            new KeyEventHandler((_, e) =>
        {
            if (e.Key is Key.PageUp or Key.PageDown or Key.Home or Key.End
                or Key.Up or Key.Down or Key.Space)
                Cancel();
        }), true);
        // Text changes and block edits are explicit user/document actions, not
        // width changes. They must never begin or finish an old restore.
        blocks.AddHandler(TextBoxBase.TextChangedEvent,
            new TextChangedEventHandler((_, _) => Cancel()), true);
        ObserveViewModel();
    }

    internal bool IsPending => _pending is not null;

    internal void Capture()
    {
        ObserveViewModel();
        Cancel();
        if (!_view.IsVisible || _viewModel?.ActiveNote is not { } note
            || _viewer.ViewportHeight <= 0)
            return;

        _pending = CaptureAnchor(note);
        if (_pending is not null)
            CaretScrollMarginBehavior.SetIsSuspended(_content, true);
    }

    internal void Restore()
    {
        if (_pending is null) return;
        var generation = _generation;
        _viewer.LayoutUpdated -= OnLayoutUpdated;
        _viewer.LayoutUpdated += OnLayoutUpdated;
        // The immediate pass runs before a hidden docked panel is revealed.
        _viewer.UpdateLayout();
        Apply(generation);
        _viewer.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (generation != _generation || _pending is null) return;
            _viewer.UpdateLayout();
            Apply(generation);
            Finish();
        });
    }

    internal void Cancel()
    {
        _generation++;
        Finish();
    }

    private void Finish()
    {
        _pending = null;
        _viewer.LayoutUpdated -= OnLayoutUpdated;
        CaretScrollMarginBehavior.SetIsSuspended(_content, false);
    }

    private void OnLayoutUpdated(object? sender, EventArgs e) => Apply(_generation);

    private void Apply(long generation)
    {
        if (_restoring || generation != _generation || _pending is not { } anchor)
            return;
        if (_viewModel?.ActiveNote?.Id != anchor.NoteId)
        {
            Cancel();
            return;
        }

        var container = FindBlock(anchor.BlockId);
        if (container is null) return;
        double documentY;
        if (anchor.CharacterIndex is { } index)
        {
            if (TextEditorIn(container) is not { } editor) return;
            var rect = editor.Text.GetRectFromCharacterIndex(Math.Clamp(index, 0, editor.Text.Text.Length), true);
            if (rect.IsEmpty) return;
            documentY = editor.View.TranslatePoint(new Point(0, rect.Top), _content).Y;
        }
        else
        {
            var target = FractionTarget(container);
            var top = target.TranslatePoint(new Point(), _content).Y;
            documentY = top + Math.Clamp(anchor.BlockFraction, 0, 1) * target.ActualHeight;
        }

        var offset = Math.Clamp(documentY - anchor.ViewportY, 0, _viewer.ScrollableHeight);
        if (anchor.CaretWasVisible && anchor.CaretBlockId is { } caretBlockId
            && FindBlock(caretBlockId) is { } caretContainer
            && TextEditorIn(caretContainer) is { } focused
            && focused.View.IsKeyboardFocusWithin)
        {
            var caret = focused.Text.GetRectFromCharacterIndex(
                Math.Clamp(anchor.CaretIndex, 0, focused.Text.Text.Length), true);
            if (!caret.IsEmpty)
            {
                var top = focused.View.TranslatePoint(new Point(0, caret.Top), _content).Y;
                var bottom = top + caret.Height;
                if (bottom < offset || top > offset + _viewer.ViewportHeight)
                {
                    offset = CaretScrollMarginBehavior.CalculateOffset(top, bottom,
                        offset, _viewer.ViewportHeight, _viewer.ScrollableHeight,
                        CaretScrollMarginBehavior.DefaultTopMargin,
                        CaretScrollMarginBehavior.DefaultBottomMargin) ?? offset;
                }
            }
        }

        if (Math.Abs(offset - _viewer.VerticalOffset) < 0.1) return;
        _restoring = true;
        try { _viewer.ScrollToVerticalOffset(offset); }
        finally { _restoring = false; }
    }

    private Anchor? CaptureAnchor(NoteDocument note)
    {
        var viewportTop = _viewer.VerticalOffset;
        foreach (var block in note.Blocks)
        {
            var container = _blocks.ItemContainerGenerator.ContainerFromItem(block) as FrameworkElement;
            if (container is null || container.ActualHeight <= 0) continue;
            var top = container.TranslatePoint(new Point(), _content).Y;
            if (top + container.ActualHeight <= viewportTop) continue;
            if (top >= viewportTop + _viewer.ViewportHeight) break;

            Guid? caretBlockId = null;
            var caretIndex = 0;
            var caretVisible = false;
            foreach (var textBlock in note.Blocks.OfType<TextNoteBlock>())
            {
                if (FindBlock(textBlock.Id) is not { } textContainer) continue;
                if (TextEditorIn(textContainer) is not { } textEditor || !textEditor.View.IsKeyboardFocusWithin) continue;
                caretBlockId = textBlock.Id;
                caretIndex = textEditor.Text.CaretIndex;
                var caretRect = textEditor.Text.GetRectFromCharacterIndex(caretIndex, true);
                if (!caretRect.IsEmpty)
                {
                    var caretY = textEditor.View.TranslatePoint(new Point(0, caretRect.Top), _content).Y;
                    caretVisible = caretY + caretRect.Height > viewportTop
                        && caretY < viewportTop + _viewer.ViewportHeight;
                }
                break;
            }

            if (block is TextNoteBlock
                && TextEditorIn(container) is { } editor)
            {
                var editorPoint = _content.TranslatePoint(
                    new Point(0, Math.Max(viewportTop, top) + 0.5), editor.View);
                var index = editor.Text.GetCharacterIndexFromPoint(
                    new Point(Math.Max(editor.View.Padding.Left + 1, 1), editorPoint.Y), true);
                if (index < 0) index = 0;
                index = editor.Text.GetLineStartIndex(index);
                var rect = editor.Text.GetRectFromCharacterIndex(index, true);
                var lineY = rect.IsEmpty ? top : editor.View.TranslatePoint(new Point(0, rect.Top), _content).Y;
                return new Anchor(note.Id, block.Id, index, lineY - viewportTop, 0,
                    caretBlockId, caretIndex, caretVisible);
            }

            var target = FractionTarget(container);
            var targetTop = target.TranslatePoint(new Point(), _content).Y;
            return new Anchor(note.Id, block.Id, null, 0,
                (viewportTop - targetTop) / target.ActualHeight,
                caretBlockId, caretIndex, caretVisible);
        }
        return null;
    }

    // An image block's fixed header row does not scale with the image, so anchor within
    // the visible image itself; any other block anchors within its whole container.
    private static FrameworkElement FractionTarget(FrameworkElement container) =>
        Descendants(container).OfType<FrameworkElement>()
            .FirstOrDefault(element => element.Name == "ImageBody"
                && element.IsVisible && element.ActualHeight > 0)
        ?? container;

    private FrameworkElement? FindBlock(Guid id)
    {
        if (_viewModel?.ActiveNote?.Blocks.FirstOrDefault(block => block.Id == id) is not { } block)
            return null;
        return _blocks.ItemContainerGenerator.ContainerFromItem(block) as FrameworkElement;
    }

    private void ObserveViewModel()
    {
        if (ReferenceEquals(_viewModel, _view.DataContext)) return;
        if (_viewModel is not null) _viewModel.PropertyChanged -= OnViewModelChanged;
        if (_observedBlocks is not null) _observedBlocks.CollectionChanged -= OnBlocksChanged;
        _viewModel = _view.DataContext as NotesToolViewModel;
        if (_viewModel is not null) _viewModel.PropertyChanged += OnViewModelChanged;
        _activeNoteId = _viewModel?.ActiveNote?.Id;
        _observedBlocks = _viewModel?.ActiveNote?.Blocks;
        if (_observedBlocks is not null) _observedBlocks.CollectionChanged += OnBlocksChanged;
        Cancel();
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(NotesToolViewModel.ActiveNote)) return;
        var id = _viewModel?.ActiveNote?.Id;
        if (id == _activeNoteId) return;
        _activeNoteId = id;
        Cancel();
        if (_observedBlocks is not null) _observedBlocks.CollectionChanged -= OnBlocksChanged;
        _observedBlocks = _viewModel?.ActiveNote?.Blocks;
        if (_observedBlocks is not null) _observedBlocks.CollectionChanged += OnBlocksChanged;
        _viewer.ScrollToTop();
        var generation = _generation;
        _viewer.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (generation == _generation) _viewer.ScrollToTop();
        });
    }

    private void OnBlocksChanged(object? sender, NotifyCollectionChangedEventArgs e) => Cancel();

    // A text block's editor, TextBox or rich text editor, in TextNoteBlock.Text offsets.
    private static (Control View, INoteTextEditor Text)? TextEditorIn(DependencyObject container) =>
        Descendants(container).OfType<Control>().FirstOrDefault(element => element is INoteTextEditor) is { } view
            ? (view, (INoteTextEditor)view)
            : null;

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
