using System.Collections.ObjectModel;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.SharedUi.Controls;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;

namespace FloatingTools.Tests.Views;

/// <summary>
/// Renders the final style/template chain and samples composited pixels, so a
/// background change from any BasedOn level, template or host is caught.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class InteractionStateMatrixRuntimeTests
{
    private static readonly DependencyPropertyKey IsMouseOverKey =
        (DependencyPropertyKey)typeof(UIElement)
            .GetField("IsMouseOverPropertyKey", BindingFlags.Static | BindingFlags.NonPublic)!
            .GetValue(null)!;

    private static readonly MethodInfo SetIsPressedMethod =
        typeof(ButtonBase).GetMethod("SetIsPressed", BindingFlags.Instance | BindingFlags.NonPublic)!;

    public static TheoryData<string, string, string, string> TopMenus => new()
    {
        { "Dark", "Translation", "TranslationToolHeaderStyle", "MenuItemButtonStyle" },
        { "Light", "Translation", "TranslationToolHeaderStyle", "MenuItemButtonStyle" },
        { "Dark", "QuickChat", "QuickChatToolHeaderStyle", "QuickChatMenuItemButtonStyle" },
        { "Light", "QuickChat", "QuickChatToolHeaderStyle", "QuickChatMenuItemButtonStyle" },
        { "Dark", "Calendar", "CalendarToolHeaderStyle", "CalendarMenuItemButtonStyle" },
        { "Light", "Calendar", "CalendarToolHeaderStyle", "CalendarMenuItemButtonStyle" },
        { "Dark", "Notes", "NotesToolHeaderStyle", "" },
        { "Light", "Notes", "NotesToolHeaderStyle", "" }
    };

    [Theory]
    [MemberData(nameof(TopMenus))]
    public void TopMenuHeaderAndRows_RenderOneSurfaceForIdleHoverPressed_AndActiveChangesOnlyText(
        string theme, string tool, string headerStyle, string rowStyle)
        => WpfTestApplication.RunInTheme(theme, () =>
        {
            UserControl view = tool switch
            {
                "Translation" => new TranslationToolView(),
                "QuickChat" => new QuickChatToolView(),
                "Calendar" => new CalendarToolView(),
                _ => new NotesToolView()
            };
            var header = new ToolHeaderControl
            {
                Style = (Style)view.FindResource(headerStyle),
                Title = "Tool",
                Width = 300
            };
            var menu = new StackPanel();
            menu.Children.Add(header);
            Button? row = null;
            if (rowStyle.Length > 0)
            {
                row = new Button { Style = (Style)view.FindResource(rowStyle), Content = "Saved words" };
                menu.Children.Add(row);
            }

            var host = new Border
            {
                Background = (Brush)Application.Current.FindResource("FloatingToolsBrushSurfaceHeader"),
                Child = menu
            };
            var window = Show(host, 320, 120);
            try
            {
                var headerStates = Sample(window, header);
                AssertSingleSurface(headerStates, $"{tool} header");
                if (row is null) return;

                var inactive = Sample(window, row);
                AssertSingleSurface(inactive, $"{tool} inactive row");
                var inactiveForeground = ((SolidColorBrush)row.Foreground).Color;
                Assert.Equal(FontWeights.Normal, row.FontWeight);

                InteractionState.SetIsNavigationActive(row, true);
                var active = Sample(window, row);
                AssertSingleSurface(active, $"{tool} active row");
                Assert.Equal(inactive.Idle, active.Idle);
                Assert.Equal(Brush("FloatingToolsBrushAccent"), ((SolidColorBrush)row.Foreground).Color);
                Assert.NotEqual(inactiveForeground, ((SolidColorBrush)row.Foreground).Color);
                Assert.Equal(FontWeights.SemiBold, row.FontWeight);

                // Mouse-down on the active row leaves foreground and weight intact too.
                SetIsPressedMethod.Invoke(row, [true]);
                Assert.Equal(Brush("FloatingToolsBrushAccent"), ((SolidColorBrush)row.Foreground).Color);
                Assert.Equal(FontWeights.SemiBold, row.FontWeight);
                SetIsPressedMethod.Invoke(row, [false]);
            }
            finally
            {
                window.Close();
            }
        });

    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void TranslationOpenMenu_RealHeaderAndRowsDoNotFlashOnMouseDown(string theme)
        => WpfTestApplication.RunInTheme(theme, () =>
        {
            var viewModel = new TranslationToolViewModel(
                new UnconfiguredTranslationService(),
                new InMemoryTranslationHistoryStore(),
                new NullClipboardService(),
                new TestOpenAiConfigurationProvider());
            var view = new TranslationToolView { DataContext = viewModel };
            var window = Show(view, 420, 600);
            try
            {
                viewModel.ToggleAppMenuCommand.Execute(null);
                window.UpdateLayout();
                var header = Descendants(view).OfType<ToolHeaderControl>().Single();
                AssertSingleSurface(Sample(window, header), "Translation header");
                var rows = Descendants(view).OfType<Button>()
                    .Where(button => button is not ToolHeaderControl
                        && button.IsVisible && button.ToolTip is string tip
                        && tip.StartsWith("Open ", StringComparison.Ordinal))
                    .ToArray();
                Assert.Equal(4, rows.Length);
                foreach (var row in rows)
                {
                    AssertSingleSurface(Sample(window, row), (string)row.ToolTip);
                }
            }
            finally
            {
                window.Close();
            }
        });

    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void NotesRows_InactiveHasHoverAndPress_ActiveIsStable_DotsKeepTheirOwnStates(string theme)
        => WpfTestApplication.RunInTheme(theme, () =>
        {
            var active = Note("Active note");
            var inactive = Note("Inactive note");
            var viewModel = new NotesToolViewModel(new StaticNotesStore(new NotesStorageState
            {
                Notes = [active, inactive],
                LastOpenedNoteId = active.Id
            }), TimeSpan.Zero);
            viewModel.InitializeAsync().GetAwaiter().GetResult();
            var view = new NotesToolView { DataContext = viewModel };
            var window = Show(view, 360, 480);
            try
            {
                viewModel.IsMenuOpen = true;
                window.UpdateLayout();
                var activeRow = RowButton(view, active);
                var inactiveRow = RowButton(view, inactive);
                var selected = Brush("FloatingToolsBrushSurfaceSelected");

                var inactiveStates = Sample(window, inactiveRow);
                Assert.NotEqual(inactiveStates.Idle, inactiveStates.Hover);
                Assert.Equal(Brush("FloatingToolsBrushSurfaceHover"), inactiveStates.Hover);
                Assert.NotEqual(inactiveStates.Idle, inactiveStates.Pressed);
                Assert.Equal(Brush("FloatingToolsBrushSurfacePressed"), inactiveStates.Pressed);

                var activeStates = Sample(window, activeRow);
                Assert.Equal(selected, activeStates.Idle);
                Assert.Equal(activeStates.Idle, activeStates.Hover);
                Assert.Equal(activeStates.Idle, activeStates.Pressed);

                var dots = DotsButton(activeRow);
                var dotsStates = Sample(window, dots);
                Assert.NotEqual(dotsStates.Idle, dotsStates.Hover);
                Assert.NotEqual(dotsStates.Idle, dotsStates.Pressed);
                Assert.NotEqual(dotsStates.Hover, dotsStates.Pressed);

                // The real click handler opens the real ContextMenu and its Opened handler.
                dots.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, dots));
                Assert.True(dots.ContextMenu!.IsOpen);
                window.UpdateLayout();
                Assert.Equal(selected, Rendered(window, dots));
                Assert.NotEqual(dotsStates.Idle, Rendered(window, dots));
                Assert.False(InteractionState.GetIsSelected(DotsRow(dots)));
                Assert.Equal(selected, Rendered(window, activeRow));

                // Open persists after the pointer leaves the dots.
                dots.SetValue(IsMouseOverKey, true);
                dots.SetValue(IsMouseOverKey, false);
                Assert.Equal(selected, Rendered(window, dots));

                var closedFired = false;
                dots.ContextMenu.Closed += (_, _) => closedFired = true;
                dots.ContextMenu.IsOpen = false;
                Flush();
                Assert.False(dots.ContextMenu.IsOpen);
                Assert.True(closedFired, "Closed did not fire");
                Assert.False(InteractionState.GetIsSelected(dots),
                    $"dots still selected; placement={dots.ContextMenu.PlacementTarget?.GetType().Name}");
                Assert.Equal(dotsStates.Idle, Rendered(window, dots));
            }
            finally
            {
                window.Close();
            }
        });

    private readonly record struct States(Color Idle, Color Hover, Color Pressed);

    private static void AssertSingleSurface(States states, string name)
    {
        Assert.True(states.Idle == states.Hover, $"{name}: hover changed {states.Idle} -> {states.Hover}");
        Assert.True(states.Idle == states.Pressed, $"{name}: pressed changed {states.Idle} -> {states.Pressed}");
    }

    private static States Sample(Window window, FrameworkElement element)
    {
        var idle = Rendered(window, element);
        element.SetValue(IsMouseOverKey, true);
        var hover = Rendered(window, element);
        SetIsPressedMethod.Invoke(element, [true]);
        var pressed = Rendered(window, element);
        SetIsPressedMethod.Invoke(element, [false]);
        element.SetValue(IsMouseOverKey, false);
        Assert.Equal(idle, Rendered(window, element));
        return new States(idle, hover, pressed);
    }

    // Samples the composited window at a point inside the element's top inset,
    // clear of text, glyphs and rounded corners.
    private static Color Rendered(Window window, FrameworkElement element)
    {
        window.UpdateLayout();
        var root = (FrameworkElement)VisualTreeHelper.GetChild(window, 0);
        var bitmap = new RenderTargetBitmap(
            (int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight),
            96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);
        var point = element.TranslatePoint(new Point(element.ActualWidth / 2, 3), root);
        var pixel = new byte[4];
        bitmap.CopyPixels(new Int32Rect((int)point.X, (int)point.Y, 1, 1), pixel, 4, 0);
        return Color.FromArgb(pixel[3], pixel[2], pixel[1], pixel[0]);
    }

    private static void Flush()
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.SystemIdle,
            (sender, _) => { ((DispatcherTimer)sender!).Stop(); frame.Continue = false; },
            Dispatcher.CurrentDispatcher);
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private static Color Brush(string key) =>
        ((SolidColorBrush)Application.Current.FindResource(key)).Color;

    private static Window Show(FrameworkElement content, double width, double height)
    {
        var window = new Window
        {
            Content = content,
            Width = width,
            Height = height,
            Left = -10000,
            Top = -10000,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            Background = (Brush)Application.Current.FindResource("FloatingToolsBrushSurfaceBase")
        };
        window.Show();
        window.UpdateLayout();
        return window;
    }

    private static Button RowButton(DependencyObject root, NoteDocument note)
    {
        var rows = Descendants(root).OfType<Button>().Where(button => button.Name == "NoteRowButton").ToArray();
        return rows.SingleOrDefault(button => button.DataContext is NoteDocument row && row.Id == note.Id)
            ?? throw new InvalidOperationException(
                $"Row for '{note.Title}' not found among {rows.Length}: "
                + string.Join(", ", rows.Select(row => (row.DataContext as NoteDocument)?.Title)));
    }

    private static Button DotsButton(Button rowButton) =>
        Descendants(DotsRow(rowButton)).OfType<Button>().Single(button => button.Name == "NoteActionsButton");

    private static Border DotsRow(DependencyObject element)
    {
        for (var current = VisualTreeHelper.GetParent(element); current is not null;
             current = VisualTreeHelper.GetParent(current))
        {
            if (current is Border { Margin.Left: 10, Margin.Top: 1 } row) return row;
        }

        throw new InvalidOperationException("Note row border not found.");
    }

    private static NoteDocument Note(string title) => new()
    {
        Id = Guid.NewGuid(),
        Title = title,
        Blocks = new ObservableCollection<NoteBlock>([new TextNoteBlock { Text = title }]),
        CreatedAt = DateTimeOffset.UtcNow,
        UpdatedAt = DateTimeOffset.UtcNow
    };

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    private sealed class StaticNotesStore(NotesStorageState state) : INotesStore
    {
        public Task<NotesStorageState> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(state);

        public Task SaveAsync(NotesStorageState state, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }
}
