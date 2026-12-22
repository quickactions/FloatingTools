using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FloatingTools.App.Controls;
using FloatingTools.App.Services;
using FloatingTools.App.SharedUi.Controls;
using FloatingTools.App.SharedUi.Scrolling;
using FloatingTools.App.SharedUi.Text;
using FloatingTools.App.ViewModels;

namespace FloatingTools.App.Views;

public partial class TranslationToolView : UserControl
{
    public static readonly DependencyProperty IsTopDockedProperty =
        DependencyProperty.Register(
            nameof(IsTopDocked),
            typeof(bool),
            typeof(TranslationToolView),
            new PropertyMetadata(false));

    /// <summary>
    /// The panel is narrow (Standard at the side): each history row then puts its delete X above its
    /// chevron in one action column, so the text keeps the width.
    /// </summary>
    public static readonly DependencyProperty IsNarrowProperty =
        DependencyProperty.Register(
            nameof(IsNarrow),
            typeof(bool),
            typeof(TranslationToolView),
            new PropertyMetadata(false));

    /// <summary>Narrower than this (in layout pixels, after the panel zoom) is a narrow panel: Standard at the side (300) and at the top (460) are narrow, Large (560) is not.</summary>
    internal const double NarrowWidth = 480;

    public bool IsNarrow
    {
        get => (bool)GetValue(IsNarrowProperty);
        private set
        {
            SetValue(IsNarrowProperty, value);
            // The chevron's own column is only there beside the delete X; in a narrow panel the chevron
            // sits under the X, so its column gives the width back to the text.
            EntryChevronColumnWidth = new GridLength(value ? 0 : 30);
        }
    }

    public static readonly DependencyProperty EntryChevronColumnWidthProperty =
        DependencyProperty.Register(
            nameof(EntryChevronColumnWidth),
            typeof(GridLength),
            typeof(TranslationToolView),
            new PropertyMetadata(new GridLength(30)));

    public GridLength EntryChevronColumnWidth
    {
        get => (GridLength)GetValue(EntryChevronColumnWidthProperty);
        private set => SetValue(EntryChevronColumnWidthProperty, value);
    }

    public bool IsTopDocked
    {
        get => (bool)GetValue(IsTopDockedProperty);
        private set => SetValue(IsTopDockedProperty, value);
    }

    public void SetTopDocked(bool isTopDocked)
    {
        if (IsTopDocked == isTopDocked)
        {
            return;
        }

        IsTopDocked = isTopDocked;
        if (isTopDocked)
        {
            BindingOperations.SetBinding(
                TranslationHeaderExpandedContent,
                MaxHeightProperty,
                new Binding(nameof(ActualHeight)) { Source = TranslationFeedHost });
        }
        else
        {
            BindingOperations.ClearBinding(TranslationHeaderExpandedContent, MaxHeightProperty);
            TranslationHeaderExpandedContent.MaxHeight = double.PositiveInfinity;
        }
    }

    private TranslationToolViewModel? _viewModel;
    private readonly ScrollAnchorController _scrollAnchor;
    private bool _dockTransitionCaptured;

    internal ScrollAnchorController ScrollAnchor => _scrollAnchor;

    public TranslationToolView()
    {
        InitializeComponent();
        SizeChanged += (_, e) => IsNarrow = e.NewSize.Width > 0 && e.NewSize.Width < NarrowWidth;
        _scrollAnchor = new ScrollAnchorController(FeedScrollViewer, FeedItemsControl);
        _scrollAnchor.StateChanged += (_, _) => UpdateReturnButton();
        FeedScrollViewer.AddHandler(UIElement.PreviewMouseWheelEvent,
            new MouseWheelEventHandler(OnFeedWheel), true);
        FeedScrollViewer.AddHandler(UIElement.PreviewKeyDownEvent,
            new KeyEventHandler(OnFeedKeyDown), true);
        FeedScrollViewer.AddHandler(UIElement.PreviewMouseDownEvent,
            new MouseButtonEventHandler(OnFeedMouseDown), true);
        FeedScrollViewer.AddHandler(UIElement.PreviewMouseUpEvent,
            new MouseButtonEventHandler(OnFeedMouseUp), true);
        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += OnIsVisibleChanged;
        InitializeWordMeaning();
        InitializeCompactEntryActions();
        UpdateReturnButton();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        SubscribeToItems(DataContext as TranslationToolViewModel);
        _scrollAnchor.RestoreAfterLayoutChange();
    }

    private void OnDataContextChanged(
        object sender,
        DependencyPropertyChangedEventArgs e)
    {
        UnsubscribeFromItems();
        SubscribeToItems(e.NewValue as TranslationToolViewModel);
    }

    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            _scrollAnchor.ResetForNewContext();
            return;
        }
        if (e.Action == NotifyCollectionChangedAction.Add)
            _scrollAnchor.NotifyContentAdded();
    }

    private void OnUserResultAdded(object? sender, EventArgs e) =>
        _scrollAnchor.RevealNewContent();

    private void FeedScrollViewer_OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        _scrollAnchor?.OnScrollChanged(e);
        if (e.VerticalChange != 0)
            EnglishWordHoverBehavior.ClearIn(FeedItemsControl);
    }

    private void OnFeedWheel(object sender, MouseWheelEventArgs e) =>
        _scrollAnchor.RecordWheel(e.Delta);

    private void OnFeedKeyDown(object sender, KeyEventArgs e)
    {
        if (FindAncestor<TextBoxBase>(e.OriginalSource as DependencyObject) is null)
            _scrollAnchor.RecordKeyboardScroll(e.Key);
    }

    private void OnFeedMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (FindAncestor<ScrollBar>(e.OriginalSource as DependencyObject) is not null)
            _scrollAnchor.RecordScrollbarPointerDown();
    }

    private void OnFeedMouseUp(object sender, MouseButtonEventArgs e) =>
        _scrollAnchor.RecordScrollbarPointerUp();

    private static T? FindAncestor<T>(DependencyObject? source) where T : DependencyObject
    {
        for (var current = source; current is not null;
             current = current is FrameworkContentElement content
                 ? content.Parent : VisualTreeHelper.GetParent(current))
            if (current is T match) return match;
        return null;
    }

    private void UpdateReturnButton()
    {
        ScrollToLatestButton.Visibility = _scrollAnchor.IsReturnAvailable
            ? Visibility.Visible : Visibility.Collapsed;
        ScrollToAnchor.SetHasUnseenContent(ScrollToLatestButton, _scrollAnchor.HasUnseenContent);
    }

    private void ScrollToLatestButton_OnClick(object sender, RoutedEventArgs e) =>
        _scrollAnchor.ReturnToAnchor();

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is false)
        {
            _scrollAnchor?.CaptureBeforeLayoutChange();
            return;
        }
        _scrollAnchor?.RestoreOnShow();
        _dockTransitionCaptured = false;
    }

    internal void CaptureDockTransitionScroll()
    {
        _dockTransitionCaptured = true;
        _scrollAnchor.CaptureBeforeLayoutChange();
    }

    internal void ClearDockTransitionScroll() => _dockTransitionCaptured = false;

    internal void CaptureLayoutChange()
    {
        if (!_dockTransitionCaptured && IsVisible)
            _scrollAnchor.CaptureBeforeLayoutChange();
    }

    internal void RestoreLayoutChange()
    {
        if (!_dockTransitionCaptured && IsVisible)
            _scrollAnchor.RestoreAfterLayoutChange();
    }

    private void MoreActionsButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { ContextMenu: { } menu } button) return;
        menu.DataContext = button.DataContext;
        SharedUi.Controls.AnchoredMenu.Open(menu, button);
    }

    private void EntryTextBox_OnPreviewMouseDoubleClick(
        object sender,
        MouseButtonEventArgs e)
    {
        if (sender is not TextBox textBox
            || textBox.DataContext is not TranslationEntryViewModel entry
            || _viewModel is null
            || _viewModel.IsTranslating)
        {
            return;
        }

        if (!TryCreateContextualWordTranslationRequest(
                textBox,
                e.GetPosition(textBox),
                out var request))
        {
            return;
        }

        if (_viewModel.TranslateEnglishWordInContextCommand.CanExecute(request))
        {
            _viewModel.TranslateEnglishWordInContextCommand.Execute(request);
        }
    }
    internal static bool TryCreateContextualWordTranslationRequest(
        TextBox textBox,
        Point pointerPosition,
        out ContextualWordTranslationRequest? request)
    {
        ArgumentNullException.ThrowIfNull(textBox);
        request = null;
        if (textBox.DataContext is not TranslationEntryViewModel entry)
        {
            return false;
        }

        if (!EnglishWordHitTest.TryResolve(textBox, pointerPosition, out var selection))
        {
            return false;
        }

        var context = Equals(textBox.Tag, "Source")
            ? entry.SourceText
            : entry.MainTranslation;
        request = new ContextualWordTranslationRequest(selection.Word, context);
        return true;
    }

    private void ComposerTextBox_OnPreviewKeyDown(
        object sender,
        KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        if ((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift)
        {
            return;
        }

        GroupedTextHistory.CloseGroup(ComposerTextBox);
        e.Handled = true;
        if (_viewModel?.SendCommand.CanExecute(null) == true)
        {
            _viewModel.SendCommand.Execute(null);
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e.Key == Key.Escape && _viewModel?.IsAppMenuOpen == true)
        {
            _viewModel.ToggleAppMenuCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        // The retained view must keep tracking results while the panel is hidden.
        SmoothWheelScrollBehavior.Cancel(FeedScrollViewer);
    }

    private void UnsubscribeFromItems()
    {
        if (_viewModel is not null)
        {
            _viewModel.Items.CollectionChanged -= OnItemsChanged;
            _viewModel.ComposerFocusRequested -= OnComposerFocusRequested;
            _viewModel.UserResultAdded -= OnUserResultAdded;
            _viewModel.UndoableComposerChangeRequested -= OnUndoableComposerChangeRequested;
            _viewModel = null;
        }
    }

    private void SubscribeToItems(TranslationToolViewModel? viewModel)
    {
        if (viewModel is null || ReferenceEquals(_viewModel, viewModel))
        {
            return;
        }

        _viewModel = viewModel;
        _viewModel.Items.CollectionChanged += OnItemsChanged;
        _viewModel.ComposerFocusRequested += OnComposerFocusRequested;
        _viewModel.UserResultAdded += OnUserResultAdded;
        _viewModel.UndoableComposerChangeRequested += OnUndoableComposerChangeRequested;
    }

    private void OnUndoableComposerChangeRequested(object? sender, EventArgs e) =>
        GroupedTextHistory.ExternalChange(ComposerTextBox, recordAsGroup: true);

    private void OnComposerFocusRequested(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(
            DispatcherPriority.Input,
            () =>
            {
                ComposerTextBox.Focus();
                ComposerTextBox.CaretIndex = ComposerTextBox.Text.Length;
            });
    }

    public void FocusSearch()
    {
        _viewModel?.OpenSavedWordsCommand.Execute(null);
        Dispatcher.BeginInvoke(
            DispatcherPriority.Input,
            () =>
            {
                SavedWordsSearchTextBox.Focus();
                SavedWordsSearchTextBox.SelectAll();
            });
    }
}
