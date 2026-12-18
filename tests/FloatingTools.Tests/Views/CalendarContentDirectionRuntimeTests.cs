using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;
using FloatingTools.Tests.SharedUi.Direction;

namespace FloatingTools.Tests.Views;

/// <summary>
/// Calendar inputs follow the direction of what is typed; an empty field follows the
/// calendar language so its translated placeholder sits on the right side. Saving and
/// searching show the same direction the text had while it was typed.
/// </summary>
[Collection(FloatingTools.Tests.WpfResourceCollection.Name)]
public sealed class CalendarContentDirectionRuntimeTests
{
    private const string English = "Meeting with Dan";
    private const string Hebrew = "פגישה עם דן";
    private static readonly DateOnly Date = new(2026, 9, 17);

    public static TheoryData<CalendarLanguageMode, string, bool> EditorCases()
    {
        var data = new TheoryData<CalendarLanguageMode, string, bool>();
        foreach (var topDocked in new[] { false, true })
        {
            data.Add(CalendarLanguageMode.Hebrew, English, topDocked);
            data.Add(CalendarLanguageMode.English, Hebrew, topDocked);
            data.Add(CalendarLanguageMode.Hebrew, Hebrew, topDocked);
            data.Add(CalendarLanguageMode.English, English, topDocked);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(EditorCases))]
    public void AddEvent_EditorAndSavedEventShowTheTextInItsOwnDirection(
        CalendarLanguageMode language, string text, bool topDocked)
        => WpfTestApplication.Run(() =>
        {
            using var fixture = Fixture.Create(language, topDocked);
            var expected = DirectionOf(text);
            fixture.ViewModel.BeginAddEventCommand.Execute(null);
            fixture.Layout();
            var editor = fixture.Named<TextBox>("EventEditorTextBox");

            editor.Text = text;

            Assert.Equal(expected, editor.FlowDirection);
            Assert.Equal(SideOf(expected), TextInkProbe.Side(fixture.View, editor));

            fixture.ViewModel.SaveEventCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            fixture.Layout();
            var saved = fixture.All<TextBox>()
                .Single(box => box.IsVisible && box.Text == text && box.IsReadOnly);
            Assert.Equal(expected, saved.FlowDirection);
            Assert.Equal(SideOf(expected), TextInkProbe.Side(fixture.View, saved));
        });

    [Theory]
    [InlineData(CalendarLanguageMode.Hebrew, false)]
    [InlineData(CalendarLanguageMode.English, false)]
    [InlineData(CalendarLanguageMode.Hebrew, true)]
    [InlineData(CalendarLanguageMode.English, true)]
    public void EmptyInputsFollowTheCalendarLanguageAndTextReplacesItUntilCleared(
        CalendarLanguageMode language, bool topDocked)
        => WpfTestApplication.Run(() =>
        {
            using var fixture = Fixture.Create(language, topDocked);
            var calendarDirection = fixture.ViewModel.ContentFlowDirection;
            var opposite = language == CalendarLanguageMode.Hebrew ? English : Hebrew;
            fixture.ViewModel.BeginAddEventCommand.Execute(null);
            fixture.ViewModel.ToggleHeaderCommand.Execute(null);
            fixture.Layout();

            foreach (var field in new[]
                     {
                         fixture.Named<TextBox>("EventEditorTextBox"),
                         fixture.Named<TextBox>("CalendarSearchTextBox")
                     })
            {
                Assert.Equal(string.Empty, field.Text);
                Assert.Equal(calendarDirection, field.FlowDirection);

                field.Text = opposite;
                Assert.Equal(DirectionOf(opposite), field.FlowDirection);

                field.Clear();
                Assert.Equal(calendarDirection, field.FlowDirection);
            }

            // The menu search's translated placeholder inherits the field's direction.
            var search = fixture.Named<TextBox>("CalendarSearchTextBox");
            var watermark = (TextBlock)search.Template.FindName("Watermark", search);
            Assert.Equal(calendarDirection, watermark.FlowDirection);
        });

    [Theory]
    [InlineData(CalendarLanguageMode.Hebrew, "meeting", false)]
    [InlineData(CalendarLanguageMode.English, "פגישה", false)]
    [InlineData(CalendarLanguageMode.Hebrew, "meeting", true)]
    [InlineData(CalendarLanguageMode.English, "פגישה", true)]
    public void MenuSearch_FieldAndResultTitlesFollowTheirOwnText(
        CalendarLanguageMode language, string query, bool topDocked)
        => WpfTestApplication.Run(() =>
        {
            using var fixture = Fixture.Create(language, topDocked, English, Hebrew,
                "Meeting notes", "פגישה שנייה");
            fixture.ViewModel.ToggleHeaderCommand.Execute(null);
            fixture.Layout();
            var search = fixture.Named<TextBox>("CalendarSearchTextBox");

            search.Text = query;
            fixture.Layout();

            Assert.Equal(DirectionOf(query), search.FlowDirection);
            Assert.Equal(SideOf(DirectionOf(query)), TextInkProbe.Side(fixture.View, search));
            var titles = fixture.All<TextBlock>()
                .Where(text => text.Name == "SearchResultEventText" && text.IsVisible)
                .ToArray();
            Assert.Equal(2, titles.Length);
            Assert.All(titles, title =>
            {
                Assert.Equal(DirectionOf(title.Text), title.FlowDirection);
                Assert.Equal(TextAlignment.Left, title.TextAlignment);
                Assert.Equal(SideOf(DirectionOf(title.Text)), TextInkProbe.Side(fixture.View, title));
            });

            // The date line is calendar chrome and keeps the calendar's direction.
            Assert.All(fixture.All<TextBlock>().Where(text => text.Name == "SearchResultDateText"),
                date => Assert.Equal(fixture.ViewModel.ContentFlowDirection, date.FlowDirection));
        });

    [Theory]
    [InlineData(CalendarLanguageMode.Hebrew, English)]
    [InlineData(CalendarLanguageMode.English, Hebrew)]
    [InlineData(CalendarLanguageMode.Hebrew, Hebrew)]
    [InlineData(CalendarLanguageMode.English, English)]
    public void FullEventsSearch_FollowsItsTextAndKeepsTheCloseButtonGutterClear(
        CalendarLanguageMode language, string text)
        => WpfTestApplication.Run(() =>
        {
            using var fixture = Fixture.Create(language, topDocked: false, English, Hebrew);
            fixture.ViewModel.OpenEventsCommand.Execute(null);
            fixture.Layout();
            fixture.View.FocusSearch();
            fixture.Layout();
            var search = fixture.Named<TextBox>("FullEventsSearchTextBox");
            var close = fixture.Named<Button>("FullEventsCloseSearchButton");
            Assert.True(search.IsVisible);
            Assert.Equal(fixture.ViewModel.ContentFlowDirection, search.FlowDirection);

            search.Text = text;
            fixture.Layout();

            var expected = DirectionOf(text);
            Assert.Equal(expected, search.FlowDirection);
            // The button is drawn over the field; hide it so only the text counts as ink.
            close.Visibility = Visibility.Hidden;
            var (side, ink) = TextInkProbe.Measure(fixture.View, search);
            close.Visibility = Visibility.Visible;
            Assert.Equal(SideOf(expected), side);
            // The gutter stays under the close button on the calendar's trailing side.
            var mirrored = expected != fixture.ViewModel.ContentFlowDirection;
            Assert.Equal(mirrored ? new Thickness(30, 0, 7, 0) : new Thickness(7, 0, 30, 0),
                search.Padding);
            var closeBounds = close.TransformToAncestor(fixture.View)
                .TransformBounds(new Rect(close.RenderSize));
            Assert.False(ink.IntersectsWith(closeBounds),
                $"Search text {ink} runs under the close button {closeBounds}.");
        });

    [Theory]
    [InlineData(CalendarLanguageMode.Hebrew, CalendarLanguageMode.English, English)]
    [InlineData(CalendarLanguageMode.English, CalendarLanguageMode.Hebrew, Hebrew)]
    // The switch moves the calendar away from the text's direction: the containers
    // change direction under the field, which must keep its own.
    [InlineData(CalendarLanguageMode.Hebrew, CalendarLanguageMode.English, Hebrew)]
    [InlineData(CalendarLanguageMode.English, CalendarLanguageMode.Hebrew, English)]
    public void CalendarLanguageSwitch_KeepsTypedTextInItsOwnDirection(
        CalendarLanguageMode initial, CalendarLanguageMode switched, string text)
        => WpfTestApplication.Run(() =>
        {
            using var fixture = Fixture.Create(initial, topDocked: false);
            fixture.ViewModel.BeginAddEventCommand.Execute(null);
            fixture.ViewModel.ToggleHeaderCommand.Execute(null);
            fixture.Layout();
            var editor = fixture.Named<TextBox>("EventEditorTextBox");
            var search = fixture.Named<TextBox>("CalendarSearchTextBox");
            editor.Text = text;
            search.Text = text;
            editor.Select(3, 4);
            search.CaretIndex = 5;
            var expected = DirectionOf(text);

            fixture.ViewModel.SelectedLanguage = switched;
            fixture.Layout();

            Assert.Equal(switched == CalendarLanguageMode.Hebrew
                ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
                fixture.ViewModel.ContentFlowDirection);
            foreach (var field in new[] { editor, search })
            {
                Assert.Equal(text, field.Text);
                Assert.Equal(expected, field.FlowDirection);
                Assert.Equal(SideOf(expected), TextInkProbe.Side(fixture.View, field));
            }

            Assert.Equal(3, editor.SelectionStart);
            Assert.Equal(4, editor.SelectionLength);
            Assert.Equal(5, search.CaretIndex);

            // Once emptied, the fields follow the new calendar language.
            editor.Clear();
            search.Clear();
            Assert.Equal(fixture.ViewModel.ContentFlowDirection, editor.FlowDirection);
            Assert.Equal(fixture.ViewModel.ContentFlowDirection, search.FlowDirection);
        });

    private static FlowDirection DirectionOf(string text) =>
        text.Any(character => character is >= 'א' and <= 'ת')
        && !char.IsAsciiLetter(text.First(character =>
            char.IsAsciiLetter(character) || character is >= 'א' and <= 'ת'))
            ? FlowDirection.RightToLeft
            : FlowDirection.LeftToRight;

    private static InkSide SideOf(FlowDirection direction) =>
        direction == FlowDirection.RightToLeft ? InkSide.Right : InkSide.Left;

    [Theory]
    [InlineData(CalendarLanguageMode.English, false)]
    [InlineData(CalendarLanguageMode.Hebrew, true)]
    public void EventEditor_KeepsItsSizeAndInset_WithTheSharedBorderedTemplate(CalendarLanguageMode language, bool topDocked)
        => WpfTestApplication.Run(() =>
        {
            // The editor overrode the shared padding (7,0) to escape the clipped line; the shared
            // template's fix must leave it exactly where it was: 30 high, text 17 in, line centred.
            using var fixture = Fixture.Create(language, topDocked);
            fixture.ViewModel.BeginAddEventCommand.Execute(null);
            fixture.Layout();
            var editor = fixture.Named<TextBox>("EventEditorTextBox");
            editor.Text = language == CalendarLanguageMode.Hebrew ? Hebrew : English;
            fixture.Layout();
            var host = (ScrollViewer)editor.Template.FindName("PART_ContentHost", editor);
            Assert.Equal(30, editor.ActualHeight, 1);
            Assert.True(host.ViewportHeight >= host.ExtentHeight - 0.5);
            var caret = editor.GetRectFromCharacterIndex(0);
            Assert.Equal(17, caret.X, 1);
            Assert.Equal(editor.ActualHeight / 2, caret.Top + caret.Height / 2, 1);
        });

    private sealed class Fixture : IDisposable
    {
        private readonly Window _window;

        private Fixture(Window window, CalendarToolView view, CalendarToolViewModel viewModel)
        {
            _window = window;
            View = view;
            ViewModel = viewModel;
        }

        public CalendarToolView View { get; }

        public CalendarToolViewModel ViewModel { get; }

        public static Fixture Create(
            CalendarLanguageMode language, bool topDocked, params string[] events)
        {
            var viewModel = new CalendarToolViewModel(
                new CalendarSettings
                {
                    Language = language,
                    FirstDayOfWeek = FirstDayOfWeekMode.Sunday
                },
                new CalendarLanguageResolver(() => new CultureInfo("en-US")),
                new HebrewCalendarHolidayProvider(),
                () => Date,
                new CultureInfo("en-US"));
            viewModel.SelectDateCommand.Execute(Date);
            foreach (var text in events)
            {
                viewModel.BeginAddEventCommand.Execute(null);
                viewModel.EventDraftText = text;
                viewModel.SaveEventCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            }

            var view = new CalendarToolView { DataContext = viewModel };
            view.SetTopDocked(topDocked, PanelSizePreset.Standard);
            var window = new Window
            {
                Content = view,
                Width = topDocked ? 720 : 300,
                Height = topDocked ? 520 : 640,
                Left = -10_000,
                Top = -10_000,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStyle = WindowStyle.None
            };
            window.Show();
            var fixture = new Fixture(window, view, viewModel);
            fixture.Layout();
            return fixture;
        }

        public void Layout()
        {
            Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });
            _window.UpdateLayout();
        }

        public T Named<T>(string name)
            where T : FrameworkElement => All<T>().Single(element => element.Name == name);

        public IEnumerable<T> All<T>()
            where T : DependencyObject => Descendants<T>(View);

        private static IEnumerable<T> Descendants<T>(DependencyObject root)
            where T : DependencyObject
        {
            for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
            {
                var child = VisualTreeHelper.GetChild(root, index);
                if (child is T match)
                {
                    yield return match;
                }

                foreach (var nested in Descendants<T>(child))
                {
                    yield return nested;
                }
            }
        }

        public void Dispose() => _window.Close();
    }
}
