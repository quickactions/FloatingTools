using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Languages;
using FloatingTools.App.SharedUi.Controls;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;
using FloatingTools.Tests.Services.Operations;

namespace FloatingTools.Tests.Views;

/// <summary>The word-meaning popup of the Translation feed, driven directly (no real pointer). No provider calls.</summary>
[Collection(WpfResourceCollection.Name)]
public sealed class TranslationWordMeaningRuntimeTests
{
    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void AWord_ShowsItsMeaning_OnceAskedThenFromTheCache(string theme)
        => WpfTestApplication.RunInTheme(theme, () =>
        {
            var (view, viewModel, service, window) = Create("I will apply for the job");
            try
            {
                var box = SourceBox(view, "I will apply for the job");
                Assert.True(EnglishWordHitTest.TryResolveIndex(box, box.Text.IndexOf("apply", StringComparison.Ordinal), out var word));
                Assert.Equal("apply", word.Word);
                var before = service.CallCount;

                view.ShowWordMeaning(box, word);
                Assert.True(view.IsWordMeaningOpen);
                Wait(view.WordMeaningRequest!);

                Assert.Equal("[he] apply", view.WordMeaningText);
                var request = service.Requests[^1];
                Assert.Equal(("apply", "en", "he", "I will apply for the job"),
                    (request.Text, request.SourceLanguage, request.TargetLanguage, request.Context));

                view.CloseWordMeaning();
                Assert.False(view.IsWordMeaningOpen);
                view.ShowWordMeaning(box, word);
                Assert.Equal("[he] apply", view.WordMeaningText); // at once, from the cache
                Assert.Equal(before + 1, service.CallCount);
                Assert.Equal(1, viewModel.HoverTranslation.ProviderRequestCount);
            }
            finally
            {
                window.Close();
            }
        });

    [Fact]
    public void ClosingBeforeTheAnswer_CancelsTheRequestAndShowsNothing()
        => WpfTestApplication.Run(() =>
        {
            var (view, _, service, window) = Create("Read the manual first");
            try
            {
                var box = SourceBox(view, "Read the manual first");
                Assert.True(EnglishWordHitTest.TryResolveIndex(box, 10, out var word));
                service.Gate = new TaskCompletionSource();

                view.ShowWordMeaning(box, word);
                var pending = view.WordMeaningRequest!;
                view.CloseWordMeaning();
                Wait(pending);

                Assert.False(view.IsWordMeaningOpen);
                Assert.True(service.Tokens[^1].IsCancellationRequested);
            }
            finally
            {
                window.Close();
            }
        });

    [Fact]
    public void HebrewForAnEnglishSpeaker_LooksUpHebrewWords()
        => WpfTestApplication.Run(() =>
        {
            var (view, _, _, window) = Create("אני הולך הביתה", new LanguageSettings { Primary = "en", Secondary = "he" });
            try
            {
                var box = SourceBox(view, "אני הולך הביתה");

                Assert.Equal(WritingScript.Hebrew, EnglishWordHitTest.GetLookupScript(box));
                Assert.True(EnglishWordHitTest.TryResolveIndex(box, 5, out var word));
                Assert.Equal("הולך", word.Word);
            }
            finally
            {
                window.Close();
            }
        });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RestingOnAWord_OpensThePopupAfterTheDelay_OnlyWhenHoverIsOn(bool enabled)
        => WpfTestApplication.Run(() =>
        {
            var (view, viewModel, service, window) = Create("Take the next train");
            var delay = TranslationToolView.WordMeaningDelay;
            try
            {
                TranslationToolView.WordMeaningDelay = TimeSpan.FromMilliseconds(30);
                Assert.True(viewModel.Languages.TryUpdate(current => current with { TranslateWordsOnHover = enabled }));
                var box = SourceBox(view, "Take the next train");
                Assert.True(EnglishWordHitTest.TryResolveIndex(box, 15, out var word));
                var before = service.CallCount;

                box.RaiseEvent(new HoveredWordChangedEventArgs(EnglishWordHoverBehavior.HoveredWordChangedEvent, box, word));
                Assert.False(view.IsWordMeaningOpen); // never at once: only after the pointer rests
                Wait(Task.Delay(200));

                Assert.Equal(enabled, view.IsWordMeaningOpen);
                if (enabled) Wait(view.WordMeaningRequest!);
                Assert.Equal(before + (enabled ? 1 : 0), service.CallCount);

                // Leaving the word closes it.
                box.RaiseEvent(new HoveredWordChangedEventArgs(EnglishWordHoverBehavior.HoveredWordChangedEvent, box, null));
                Assert.False(view.IsWordMeaningOpen);
            }
            finally
            {
                TranslationToolView.WordMeaningDelay = delay;
                window.Close();
            }
        });

    [Theory]
    [InlineData(300, true)]   // standard side dock
    [InlineData(460, false)]  // standard top dock
    [InlineData(560, false)]  // large side dock
    public void EveryEntryAction_FitsOnTheRow(double width, bool compact)
        => WpfTestApplication.Run(() =>
        {
            var (view, viewModel, _, window) = Create("Release notes: the reader opens large documents faster.");
            try
            {
                window.Width = width;
                viewModel.Items[0].IsExpanded = true;
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                window.UpdateLayout();

                Assert.Equal(compact, view.UsesCompactEntryActions);
                var more = Descendants(view).OfType<Button>().Single(button => button.IsVisible && (button.ToolTip as string) == "More actions");
                var row = (Panel)more.Parent;
                var buttons = row.Children.OfType<Button>().Where(button => button.IsVisible).ToArray();
                Assert.Equal(4, buttons.Length); // Copy, Save, Alternative, More actions (delete is the entry's X)
                var delete = Descendants(view).OfType<Button>().Single(button => button.Name == "DeleteTranslationButton");
                var entry = (FrameworkElement)delete.Parent;
                var x = delete.TransformToAncestor(entry).TransformBounds(new Rect(delete.RenderSize));
                Assert.True(x.Right <= entry.ActualWidth + 0.5, $"the X ends at {x.Right:0.0} of {entry.ActualWidth:0.0}");
                foreach (var button in buttons)
                {
                    var bounds = button.TransformToAncestor(row).TransformBounds(new Rect(button.RenderSize));
                    Assert.True(bounds.Right <= row.ActualWidth + 0.5, $"{button.ToolTip} ends at {bounds.Right:0.0} of {row.ActualWidth:0.0}");
                    Assert.False(string.IsNullOrEmpty(button.ToolTip as string)); // icon-only buttons still say what they do
                }
            }
            finally
            {
                window.Close();
            }
        });

    private static (TranslationToolView View, TranslationToolViewModel ViewModel, RequestRecordingTranslationService Service, Window Window)
        Create(string entryText, LanguageSettings? languages = null)
    {
        var service = new RequestRecordingTranslationService();
        var settings = new AppSettings { Languages = languages };
        var viewModel = new TranslationToolViewModel(
            service,
            new InMemoryTranslationHistoryStore(),
            new NullClipboardService(),
            new SavedWordsService(new InMemorySavedWordsStore()),
            new NullSavedWordsExportService(),
            new FrequentWordsService(new InMemoryFrequentWordsStore()),
            appSettings: settings,
            languagePreferences: new LanguagePreferencesService(settings));
        viewModel.InputText = entryText;
        Wait(viewModel.SendCommand.ExecuteAsync(null));
        var view = new TranslationToolView { DataContext = viewModel };
        var window = new Window
        {
            Content = view, Width = 420, Height = 600, Left = -10000,
            ShowInTaskbar = false, ShowActivated = false
        };
        window.Show();
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        window.UpdateLayout();
        return (view, viewModel, service, window);
    }

    private static TextBox SourceBox(DependencyObject root, string text) =>
        Descendants(root).OfType<TextBox>().First(box => box.Text == text && box.IsVisible);

    private static void Wait(Task task)
    {
        var frame = new DispatcherFrame();
        task.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
        var timer = new DispatcherTimer(TimeSpan.FromSeconds(10), DispatcherPriority.Normal, (_, _) => frame.Continue = false, Dispatcher.CurrentDispatcher);
        Dispatcher.PushFrame(frame);
        timer.Stop();
        Assert.True(task.IsCompleted, "Timed out waiting.");
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
}
