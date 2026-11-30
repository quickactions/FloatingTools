using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FloatingTools.App.Services;
using FloatingTools.App.SharedUi.Controls;
using FloatingTools.App.SharedUi.Direction;
using FloatingTools.App.ViewModels;

namespace FloatingTools.App.Views;

/// <summary>
/// Hover translation in the Translation feed: when the pointer has rested on the highlighted
/// word for <see cref="WordMeaningDelay"/>, a small popup under the word shows its meaning in
/// context. Moving to another word, leaving, scrolling, clicking or hiding the panel closes
/// it and cancels the request. Ctrl+D does the same for the word at the caret (keyboard).
/// Only the feed of this tool takes part: nothing outside FloatingTools is hovered.
/// </summary>
public partial class TranslationToolView
{
    internal static TimeSpan WordMeaningDelay { get; set; } = TimeSpan.FromMilliseconds(550);

    private DispatcherTimer? _wordMeaningTimer;
    private CancellationTokenSource? _wordMeaningCancellation;
    private (TextBox Box, EnglishWordSelection Word)? _pendingWord;
    private Popup? _wordMeaningPopup;
    private TextBlock? _wordMeaningWord;
    private TextBlock? _wordMeaningText;

    /// <summary>The popup's current text (tests and accessibility).</summary>
    internal string? WordMeaningText => _wordMeaningPopup?.IsOpen == true ? _wordMeaningText?.Text : null;

    internal bool IsWordMeaningOpen => _wordMeaningPopup?.IsOpen == true;

    /// <summary>The request behind the popup (tests await it).</summary>
    internal Task? WordMeaningRequest { get; private set; }

    private void InitializeWordMeaning()
    {
        EnglishWordHoverBehavior.AddHoveredWordChangedHandler(FeedItemsControl, OnHoveredWordChanged);
        FeedItemsControl.PreviewKeyDown += OnFeedWordMeaningKeyDown;
        FeedItemsControl.PreviewMouseDown += (_, _) => CloseWordMeaning();
        // The popup is anchored to the word's place: when the feed scrolls it would point at
        // another word, so it closes (resting on a word again reopens it where it is).
        AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) =>
        {
            if (e.VerticalChange != 0 || e.HorizontalChange != 0) CloseWordMeaning();
        }));
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is false) CloseWordMeaning();
        };
        Unloaded += (_, _) => CloseWordMeaning();
    }

    private void OnHoveredWordChanged(object? sender, HoveredWordChangedEventArgs e)
    {
        CloseWordMeaning();
        if (e.Word is not { } word || _viewModel is not { IsWordHoverTranslationEnabled: true } || _viewModel.IsTranslating)
            return;

        _pendingWord = (e.TextBox, word);
        _wordMeaningTimer ??= CreateWordMeaningTimer();
        _wordMeaningTimer.Interval = WordMeaningDelay;
        _wordMeaningTimer.Start();
    }

    private DispatcherTimer CreateWordMeaningTimer()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Input, Dispatcher);
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (_pendingWord is { } pending) ShowWordMeaning(pending.Box, pending.Word);
        };
        return timer;
    }

    /// <summary>Opens the popup for <paramref name="word"/> of <paramref name="box"/> and fills it in.</summary>
    internal void ShowWordMeaning(TextBox box, EnglishWordSelection word)
    {
        if (_viewModel is null || !box.IsVisible) return;
        _wordMeaningCancellation?.Cancel();
        var cancellation = new CancellationTokenSource();
        _wordMeaningCancellation = cancellation;
        var hover = _viewModel.HoverTranslation;
        var cached = hover.TryGetCached(word.Word, box.Text, word.Start);
        OpenWordMeaning(box, word, cached?.Meaning ?? cached?.Message ?? "…");
        if (cached is not null) return;

        WordMeaningRequest = FillAsync();

        async Task FillAsync()
        {
            try
            {
                var result = await hover.TranslateAsync(word.Word, box.Text, word.Start, cancellation.Token);
                if (cancellation.IsCancellationRequested || !ReferenceEquals(_wordMeaningCancellation, cancellation)) return;
                SetWordMeaningText(result.Meaning ?? result.Message ?? string.Empty);
            }
            catch (OperationCanceledException)
            {
                // The pointer moved on.
            }
            catch (Exception)
            {
                if (ReferenceEquals(_wordMeaningCancellation, cancellation)) SetWordMeaningText("Translation failed.");
            }
        }
    }

    private void OpenWordMeaning(TextBox box, EnglishWordSelection word, string text)
    {
        EnsureWordMeaningPopup();
        var first = box.GetRectFromCharacterIndex(word.Start);
        var last = box.GetRectFromCharacterIndex(word.Start + word.Length - 1, trailingEdge: true);
        var anchor = first.IsEmpty || last.IsEmpty
            ? new Rect(0, 0, box.ActualWidth, box.ActualHeight)
            : new Rect(new Point(Math.Min(first.Left, last.Left), first.Top), new Point(Math.Max(first.Left, last.Right), Math.Max(first.Bottom, last.Bottom)));
        _wordMeaningPopup!.PlacementTarget = box;
        _wordMeaningPopup.PlacementRectangle = anchor;
        _wordMeaningWord!.Text = word.Word;
        _wordMeaningWord.FlowDirection = TextDirectionResolver.Resolve(word.Word).ToFlowDirection();
        SetWordMeaningText(text);
        _wordMeaningPopup.IsOpen = true;
    }

    private void SetWordMeaningText(string text)
    {
        if (_wordMeaningText is null || _wordMeaningPopup is null) return;
        _wordMeaningText.Text = text;
        _wordMeaningText.FlowDirection = TextDirectionResolver.Resolve(text).ToFlowDirection();
        _wordMeaningText.TextAlignment = TextDirectionResolver.Resolve(text).ToPhysicalTextAlignment();
        AutomationProperties.SetName(_wordMeaningPopup.Child, $"{_wordMeaningWord?.Text}: {text}");
    }

    internal void CloseWordMeaning()
    {
        _wordMeaningTimer?.Stop();
        _pendingWord = null;
        _wordMeaningCancellation?.Cancel();
        _wordMeaningCancellation = null;
        if (_wordMeaningPopup is not null) _wordMeaningPopup.IsOpen = false;
    }

    private void OnFeedWordMeaningKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && IsWordMeaningOpen)
        {
            CloseWordMeaning();
            e.Handled = true;
            return;
        }

        if (e.Key != Key.D || Keyboard.Modifiers != ModifierKeys.Control
            || e.OriginalSource is not TextBox box || _viewModel is null)
            return;
        var index = box.SelectionLength > 0 ? box.SelectionStart : box.CaretIndex;
        if (!EnglishWordHitTest.TryResolveIndex(box, index, out var word)
            && !(index > 0 && EnglishWordHitTest.TryResolveIndex(box, index - 1, out word)))
            return;
        e.Handled = true;
        CloseWordMeaning();
        ShowWordMeaning(box, word);
    }

    private void EnsureWordMeaningPopup()
    {
        if (_wordMeaningPopup is not null) return;
        _wordMeaningWord = new TextBlock { FontSize = 11, Margin = new Thickness(0, 0, 0, 2), TextWrapping = TextWrapping.Wrap };
        _wordMeaningWord.SetResourceReference(TextBlock.ForegroundProperty, "FloatingToolsBrushForegroundMuted");
        _wordMeaningText = new TextBlock { FontSize = 13, FontWeight = FontWeights.Medium, TextWrapping = TextWrapping.Wrap };
        _wordMeaningText.SetResourceReference(TextBlock.ForegroundProperty, "FloatingToolsBrushForegroundPrimary");
        var content = new StackPanel { Children = { _wordMeaningWord, _wordMeaningText } };
        var surface = new Border
        {
            Child = content,
            Padding = new Thickness(9, 6, 9, 7),
            BorderThickness = new Thickness(1),
            MaxWidth = 280,
            Margin = new Thickness(0, 4, 0, 0)
        };
        surface.SetResourceReference(Border.CornerRadiusProperty, "FloatingToolsRadiusMenu");
        surface.SetResourceReference(Border.BackgroundProperty, "FloatingToolsBrushSurfaceElevated");
        surface.SetResourceReference(Border.BorderBrushProperty, "FloatingToolsBrushBorderDefault");
        AutomationProperties.SetLiveSetting(surface, AutomationLiveSetting.Polite);
        _wordMeaningPopup = new Popup
        {
            Child = surface,
            AllowsTransparency = true,
            Placement = PlacementMode.Bottom,
            StaysOpen = true,
            Focusable = false,
            IsHitTestVisible = false,
            PopupAnimation = PopupAnimation.None
        };
    }
}
