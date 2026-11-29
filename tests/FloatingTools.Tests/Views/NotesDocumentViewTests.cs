using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Models;
using FloatingTools.App.Notes;
using FloatingTools.App.Services;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;
using FloatingTools.Tests.Services;
using FloatingTools.Tests.ViewModels;

namespace FloatingTools.Tests.Views;

/// <summary>
/// N9 in the product Notes view: Add PDF… in the insertion menus, the document card (name in
/// its own direction, kind and size, Open externally), its missing state, keyboard use and
/// automation, and a card that stays compact in a wide pane and in either interface direction.
/// Real stores in a temp folder; the picker and launcher are a test double.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NotesDocumentViewTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"notes-n9-view-{Guid.NewGuid():N}");

    private readonly Xunit.Abstractions.ITestOutputHelper _output;

    public NotesDocumentViewTests(Xunit.Abstractions.ITestOutputHelper output)
    {
        _output = output;
        Directory.CreateDirectory(Assets);
        Directory.CreateDirectory(Sources);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private string NotesPath => Path.Combine(_root, "notes.json");
    private string Assets => Path.Combine(_root, "notes-assets");
    private string Sources => Path.Combine(_root, "downloads");

    private sealed class Harness : IDisposable
    {
        public Harness(string notesPath, string assets, double width = 380, FlowDirection direction = FlowDirection.LeftToRight,
            INotesStore? notesStore = null, bool? rich = null)
        {
            Documents = new NotesDocumentTests.FakeDocuments();
            Vm = CreateViewModel(notesStore ?? new JsonNotesStore(notesPath), assets, Documents);
            View = new NotesToolView { DataContext = Vm, FlowDirection = direction };
            if (rich is { } pinned) NoteEditorFeatures.SetUseRichTextEditor(View, pinned);
            Window = new Window { Content = View, Width = width, Height = 480, Left = -10000, Top = -10000,
                WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false };
            Window.Show();
            Window.Activate();
            Drain();
        }

        public static NotesToolViewModel CreateViewModel(INotesStore notesStore, string assets, INoteDocumentService documents)
        {
            var store = new NotesAssetStore(assets);
            var vm = new NotesToolViewModel(notesStore, TimeSpan.FromHours(1),
                imageStore: new LocalNotesImageStore(store),
                documentStore: new LocalNotesDocumentStore(store),
                documentService: documents);
            Wait(vm.InitializeAsync());
            return vm;
        }

        public NotesToolViewModel Vm { get; private set; }

        /// <summary>Shows another view model in the same view (e.g. read-only, then editable).</summary>
        public void Show(NotesToolViewModel vm)
        {
            Vm = vm;
            View.DataContext = vm;
            Drain();
        }

        public NotesDocumentTests.FakeDocuments Documents { get; }
        public NotesToolView View { get; }
        public Window Window { get; }

        public Border Card(DocumentNoteBlock document)
        {
            Drain();
            return Descendants(View).OfType<Border>().Single(border => border.Name == "DocumentCard" && ReferenceEquals(border.DataContext, document));
        }

        public T Part<T>(Border card, string name) where T : FrameworkElement =>
            Descendants(card).OfType<T>().Single(element => element.Name == name);

        public void Drain()
        {
            Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });
            Window.UpdateLayout();
        }

        public void Dispose() => Window.Close();
    }

    private static void Wait(Task task)
    {
        var watch = Stopwatch.StartNew();
        while (!task.IsCompleted)
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(15), "timed out");
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(10) };
            timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
            timer.Start();
            Dispatcher.PushFrame(frame);
        }

        task.GetAwaiter().GetResult();
    }

    private static T Wait<T>(Task<T> task)
    {
        Wait((Task)task);
        return task.Result;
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

    private string Pdf(string name, int extra = 100)
    {
        var path = Path.Combine(Sources, name);
        File.WriteAllBytes(path, NotesAssetStoreTests.PdfBytes(extra));
        return path;
    }

    private DocumentNoteBlock Add(Harness h, string name = "Lecture.pdf")
    {
        h.Documents.Picks.Enqueue(Pdf(name));
        var document = Wait(h.View.AddPdfDocumentAsync(new NotesImageInsertionTarget.Boundary(null)));
        Assert.NotNull(document);
        h.Drain();
        return document!;
    }

    private static void Invoke(Button button) =>
        ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();

    // ------------------------------------------------------------------ the action

    [Fact]
    public void AddPdf_IsInTheInsertionMenu_AndInTheTextMenu() => WpfTestApplication.Run(() =>
    {
        using var h = new Harness(NotesPath, Assets);

        var insertion = (ContextMenu)h.View.FindResource("NotesInsertionContextMenu");
        Assert.Contains(insertion.Items.OfType<MenuItem>(), item => Equals(item.Header, "Add PDF…"));
        var editor = Descendants(h.View).OfType<NoteRichTextEditor>().First();
        Assert.Contains(editor.ContextMenu!.Items.OfType<MenuItem>(), item => Equals(item.Header, "Add PDF…"));
    });

    [Fact]
    public void AddPdfFromTheInsertionMenu_AddsACardThere_SelectedWithTheKeyboard() => WpfTestApplication.Run(() =>
    {
        using var h = new Harness(NotesPath, Assets);
        h.Documents.Picks.Enqueue(Pdf("Discrete Probability.pdf", extra: 3000));
        var zone = Descendants(h.View).OfType<Border>().First(border => border.Name == "InsertionZone");
        var menu = (ContextMenu)zone.ContextMenu;
        menu.PlacementTarget = zone;
        var item = menu.Items.OfType<MenuItem>().Single(entry => Equals(entry.Header, "Add PDF…"));

        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var watch = Stopwatch.StartNew();
        while (!h.Vm.ActiveBlocks.OfType<DocumentNoteBlock>().Any() && watch.Elapsed < TimeSpan.FromSeconds(10)) Wait(Task.Delay(20));
        h.Drain();

        var document = Assert.Single(h.Vm.ActiveBlocks.OfType<DocumentNoteBlock>());
        Assert.Equal(1, h.Documents.PickCount);
        var card = h.Card(document);
        Assert.True(card.IsKeyboardFocusWithin);
        Assert.Same(document, h.Vm.SelectedDocumentBlock);
        Assert.Equal("Discrete Probability.pdf", h.Part<TextBlock>(card, "DocumentName").Text);
        Assert.StartsWith("PDF · ", h.Part<TextBlock>(card, "DocumentStatus").Text);
        Assert.Equal("Discrete Probability", h.Vm.ActiveTitle);
    });

    // ------------------------------------------------------------------ read-only

    private static MemoryStore NotesState(bool readOnly)
    {
        var note = new NoteDocument
        {
            Title = "Lectures",
            Blocks = new ObservableCollection<NoteBlock>([new TextNoteBlock { Text = "first" }, new TextNoteBlock { Text = "second" }])
        };
        return new MemoryStore(new NotesStorageState { Notes = [note], LastOpenedNoteId = note.Id, IsReadOnlyFutureFormat = readOnly });
    }

    /// <summary>Opens the surface's menu (as a right-click does) and reads its "Add PDF…" entry.</summary>
    private static (bool Enabled, double Opacity) OpenAndReadAddPdf(Harness h, string surface)
    {
        var item = AddPdfItem(h, surface);
        var menu = (ContextMenu)item.Parent;
        menu.IsOpen = true;
        h.Drain();
        try
        {
            return (item.IsEnabled, item.Opacity);
        }
        finally
        {
            menu.IsOpen = false;
            h.Drain();
        }
    }

    /// <summary>The "Add PDF…" entry of one N9 insertion surface, its menu placed there.</summary>
    private static MenuItem AddPdfItem(Harness h, string surface)
    {
        h.Drain();
        FrameworkElement target = surface switch
        {
            "insertion" => Descendants(h.View).OfType<Border>().First(border => border.Name == "InsertionZone"),
            "rich" => Descendants(h.View).OfType<NoteRichTextEditor>().First(),
            "legacy" => Descendants(h.View).OfType<FloatingTools.App.Controls.NoteDirectionalTextBox>().First(box => box.Name == "TextBlockEditor"), // the note's editor (not the find box)
            _ => throw new ArgumentOutOfRangeException(nameof(surface))
        };
        var menu = target.ContextMenu!;
        menu.PlacementTarget = target;
        var item = menu.Items.OfType<MenuItem>().Single(entry => Equals(entry.Header, "Add PDF…"));
        h.Drain();
        return item;
    }

    private static bool? EditorFor(string surface) => surface switch { "rich" => true, "legacy" => false, _ => null };

    [Theory]
    [InlineData("insertion", false)]
    [InlineData("insertion", true)]
    [InlineData("rich", false)]
    [InlineData("rich", true)]
    [InlineData("legacy", false)]
    [InlineData("legacy", true)]
    public void AddPdf_IsDisabled_AndLooksIt_OnlyWhileReadOnly(string surface, bool readOnly) => WpfTestApplication.Run(() =>
    {
        using var h = new Harness(NotesPath, Assets, notesStore: NotesState(readOnly), rich: EditorFor(surface));
        Assert.Equal(readOnly, h.Vm.IsReadOnly);

        var item = OpenAndReadAddPdf(h, surface);

        Assert.Equal(!readOnly, item.Enabled);
        if (readOnly) Assert.True(item.Opacity < 1, $"{surface}: a disabled Add PDF… must look disabled");
        else Assert.Equal(1, item.Opacity);
    });

    [Theory]
    [InlineData("insertion")]
    [InlineData("rich")]
    [InlineData("legacy")]
    public void AddPdf_FollowsTheNotes_FromReadOnlyToEditableAndBack(string surface) => WpfTestApplication.Run(() =>
    {
        using var h = new Harness(NotesPath, Assets, notesStore: NotesState(readOnly: true), rich: EditorFor(surface));
        Assert.False(OpenAndReadAddPdf(h, surface).Enabled);

        h.Show(Harness.CreateViewModel(NotesState(readOnly: false), Assets, h.Documents));
        Assert.True(OpenAndReadAddPdf(h, surface).Enabled);

        h.Show(Harness.CreateViewModel(NotesState(readOnly: true), Assets, h.Documents));
        Assert.False(OpenAndReadAddPdf(h, surface).Enabled);
    });

    [Theory]
    [InlineData("insertion")]
    [InlineData("rich")]
    [InlineData("legacy")]
    public void AddPdf_WhileReadOnly_DoesNothing_EvenIfItsHandlerRuns(string surface) => WpfTestApplication.Run(() =>
    {
        using var h = new Harness(NotesPath, Assets, notesStore: NotesState(readOnly: true), rich: EditorFor(surface));
        h.Documents.Picks.Enqueue(Pdf("Lecture.pdf"));
        var before = h.Vm.ActiveBlocks.ToList();

        // A disabled item cannot be clicked by the user; raise its Click anyway (defense in depth).
        AddPdfItem(h, surface).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Wait(Task.Delay(100));
        Assert.Null(Wait(h.View.AddPdfDocumentAsync(new NotesImageInsertionTarget.Boundary(null))));
        h.Drain();

        Assert.Equal(0, h.Documents.PickCount);
        Assert.Equal(before, h.Vm.ActiveBlocks);
        Assert.Empty(Directory.EnumerateFiles(Assets));
    });

    private sealed class MemoryStore(NotesStorageState state) : INotesStore
    {
        public Task<NotesStorageState> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(state);
        public Task SaveAsync(NotesStorageState state, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    // ------------------------------------------------------------------ the card

    [Fact]
    public void TheCard_ShowsTheName_AndOpenExternallyOpensTheNotesCopy() => WpfTestApplication.Run(() =>
    {
        using var h = new Harness(NotesPath, Assets);
        var document = Add(h);
        var card = h.Card(document);
        var open = h.Part<Button>(card, "DocumentOpenButton");

        Assert.Equal("Open externally", open.Content);
        Assert.Equal("Open externally", AutomationProperties.GetName(open));
        Assert.Equal("Document: Lecture.pdf", AutomationProperties.GetName(card));
        Assert.True(open.IsEnabled);
        Assert.Equal("Lecture.pdf", h.Part<TextBlock>(card, "DocumentName").ToolTip);
        Assert.Empty(h.Documents.Opened); // nothing opens by itself

        Invoke(open);
        var watch = Stopwatch.StartNew();
        while (h.Documents.Opened.Count == 0 && watch.Elapsed < TimeSpan.FromSeconds(5)) Wait(Task.Delay(20));

        Assert.Equal(Path.Combine(Assets, document.AssetFileName), Assert.Single(h.Documents.Opened));
    });

    [Fact]
    public void AMissingCopy_KeepsTheCard_WithTheName_AndNothingToOpen() => WpfTestApplication.Run(() =>
    {
        Guid noteId;
        string assetName;
        using (var h = new Harness(NotesPath, Assets))
        {
            var document = Add(h);
            Wait(h.Vm.SaveNowAsync());
            noteId = h.Vm.ActiveNote!.Id;
            assetName = document.AssetFileName;
        }

        File.Delete(Path.Combine(Assets, assetName));
        using var restarted = new Harness(NotesPath, Assets);
        var missing = restarted.Vm.ActiveBlocks.OfType<DocumentNoteBlock>().Single();
        var card = restarted.Card(missing);

        Assert.Equal(noteId, restarted.Vm.ActiveNote!.Id);
        Assert.Equal("Lecture.pdf", restarted.Part<TextBlock>(card, "DocumentName").Text);
        Assert.Equal("Document unavailable", restarted.Part<TextBlock>(card, "DocumentStatus").Text);
        Assert.Equal("Document unavailable", AutomationProperties.GetItemStatus(card));
        Assert.False(restarted.Part<Button>(card, "DocumentOpenButton").IsEnabled);
        Assert.Empty(restarted.Documents.Opened);
    });

    [Fact]
    public void TheCard_IsKeyboardUsable_DeleteRemovesIt() => WpfTestApplication.Run(() =>
    {
        using var h = new Harness(NotesPath, Assets);
        var document = Add(h);
        var card = h.Card(document);
        var open = h.Part<Button>(card, "DocumentOpenButton");

        Assert.True(card.Focusable);
        card.Focus();
        h.Drain();
        Assert.Same(document, h.Vm.SelectedDocumentBlock);
        Assert.True(card.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next)));
        h.Drain();
        Assert.True(open.IsKeyboardFocused); // Tab reaches Open externally (Enter/Space press it)

        card.Focus();
        h.Drain();
        var source = PresentationSource.FromVisual(card)!;
        InputManager.Current.ProcessInput(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Delete) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        var watch = Stopwatch.StartNew();
        while (h.Vm.ActiveBlocks.Contains(document) && watch.Elapsed < TimeSpan.FromSeconds(5)) Wait(Task.Delay(20));

        Assert.DoesNotContain(document, h.Vm.ActiveBlocks);
        Wait(h.Vm.UndoDocumentOperationAsync());
        h.Drain();
        Assert.Single(h.Vm.ActiveBlocks.OfType<DocumentNoteBlock>());
    });

    [Fact]
    public void ClickingTheCard_SelectsIt() => WpfTestApplication.Run(() =>
    {
        using var h = new Harness(NotesPath, Assets);
        var document = Add(h);
        h.Vm.SelectDocument(null);
        var card = h.Card(document);

        card.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonDownEvent, Source = card });
        h.Drain();

        Assert.Same(document, h.Vm.SelectedDocumentBlock);
        Assert.True(document.IsSelected);
        Assert.Equal(((SolidColorBrush)card.FindResource("FloatingToolsBrushSelection")).Color, ((SolidColorBrush)card.BorderBrush).Color);
    });

    // ------------------------------------------------------------------ real mouse presses

    /// <summary>
    /// A normal left click as WPF's input system routes it to the element under the pointer:
    /// PreviewMouseDown tunnels from the window through the Notes page's press handlers, then
    /// (unless one of them handled it) MouseDown bubbles from the element, where a Button
    /// presses. A synthetic press cannot capture the real mouse, so for a Button the release
    /// half is its Click: but only once its own press handler really received the press
    /// unhandled (which the page's press handling used to prevent). The real-input harness
    /// (NotesDocumentRealInputTests) drives the whole click with the OS mouse.
    /// </summary>
    private static void LeftClick(Harness h, UIElement underPointer)
    {
        var button = FindParentButton(underPointer);
        var buttonPressed = false;
        MouseButtonEventHandler? reached = null;
        if (button is not null)
        {
            reached = (_, e) => buttonPressed |= e.ChangedButton == MouseButton.Left;
            button.AddHandler(UIElement.MouseLeftButtonDownEvent, reached, handledEventsToo: true);
        }

        try
        {
            var press = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseDownEvent };
            underPointer.RaiseEvent(press);
            if (!press.Handled)
                underPointer.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = Mouse.MouseDownEvent });
            var release = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseUpEvent };
            underPointer.RaiseEvent(release);
            if (!release.Handled)
                underPointer.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = Mouse.MouseUpEvent });

            if (button is not null)
            {
                Assert.False(press.Handled, "something took the press before the button did");
                Assert.True(buttonPressed, "the button never received the press");
                Assert.True(button.IsKeyboardFocused, "the pressed button takes the keyboard");
                if (button.IsEnabled) button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));
            }
        }
        finally
        {
            if (button is not null) button.RemoveHandler(UIElement.MouseLeftButtonDownEvent, reached);
        }

        h.Drain();
    }


    private static Button? FindParentButton(DependencyObject? d)
    {
        while (d is not null && d is not Button) d = VisualTreeHelper.GetParent(d);
        return d as Button;
    }

    /// <summary>What the pointer is over on the visible "Open externally": its text.</summary>
    private static TextBlock OpenButtonText(Harness h, Border card) =>
        Descendants(h.Part<Button>(card, "DocumentOpenButton")).OfType<TextBlock>().Single(text => text.Text == "Open externally");

    private static void WaitForLaunches(Harness h, int count)
    {
        var watch = Stopwatch.StartNew();
        while (h.Documents.Opened.Count < count && watch.Elapsed < TimeSpan.FromSeconds(5)) Wait(Task.Delay(20));
        Wait(Task.Delay(50)); // and nothing more
        h.Drain();
    }

    [Fact]
    public void OpenExternally_ANormalLeftClick_OpensTheNotesCopyOnce() => WpfTestApplication.Run(() =>
    {
        using var h = new Harness(NotesPath, Assets);
        var source = Pdf("Lecture.pdf");
        h.Documents.Picks.Enqueue(source);
        var document = Wait(h.View.AddPdfDocumentAsync(new NotesImageInsertionTarget.Boundary(null)))!;
        h.Vm.SelectDocument(null); // not selected first
        var card = h.Card(document);
        var button = h.Part<Button>(card, "DocumentOpenButton");
        Assert.True(button.IsVisible && button.IsEnabled);

        LeftClick(h, OpenButtonText(h, card));
        WaitForLaunches(h, 1);

        var launched = Assert.Single(h.Documents.Opened);
        Assert.Equal(Path.Combine(Assets, document.AssetFileName), launched);
        Assert.NotEqual(source, launched);
        Assert.DoesNotContain(h.Documents.Opened, path => path.StartsWith(Sources, StringComparison.OrdinalIgnoreCase));
        Assert.Empty(h.Documents.Problems);
    });

    [Fact]
    public void OpenExternally_RepeatedClicks_LaunchOncePerClick() => WpfTestApplication.Run(() =>
    {
        using var h = new Harness(NotesPath, Assets);
        var document = Add(h);
        var card = h.Card(document);

        for (var click = 1; click <= 3; click++)
        {
            LeftClick(h, OpenButtonText(h, card));
            WaitForLaunches(h, click);
            Assert.Equal(click, h.Documents.Opened.Count);
        }

        Assert.All(h.Documents.Opened, path => Assert.Equal(Path.Combine(Assets, document.AssetFileName), path));
    });

    [Fact]
    public void ANormalClickOnTheCardBody_SelectsIt_AndOpensNothing() => WpfTestApplication.Run(() =>
    {
        using var h = new Harness(NotesPath, Assets);
        var document = Add(h);
        h.Vm.SelectDocument(null);
        h.View.Focus();
        var card = h.Card(document);

        LeftClick(h, h.Part<TextBlock>(card, "DocumentName"));
        WaitForLaunches(h, 0);

        Assert.Same(document, h.Vm.SelectedDocumentBlock);
        Assert.True(card.IsKeyboardFocused, "the card takes the keyboard (not a text block)");
        Assert.Empty(h.Documents.Opened);
    });

    [Fact]
    public void OpenExternally_FromTheCardMenu_StillOpensOnce() => WpfTestApplication.Run(() =>
    {
        using var h = new Harness(NotesPath, Assets);
        var document = Add(h);
        var card = h.Card(document);
        var menu = card.ContextMenu!;
        menu.PlacementTarget = card;
        menu.IsOpen = true;
        h.Drain();

        menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Open externally")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.IsOpen = false;
        WaitForLaunches(h, 1);

        Assert.Equal(Path.Combine(Assets, document.AssetFileName), Assert.Single(h.Documents.Opened));
    });

    [Fact]
    public void AMissingCopy_ANormalClickWhereTheButtonIs_LaunchesNothing() => WpfTestApplication.Run(() =>
    {
        using var h = new Harness(NotesPath, Assets);
        var document = Add(h);
        File.Delete(Path.Combine(Assets, document.AssetFileName));
        h.Vm.SelectDocument(document); // checks availability again
        Wait(h.Vm.OpenDocumentExternallyAsync(document)); // reports it once, launches nothing
        h.Documents.Problems.Clear();
        var card = h.Card(document);
        var button = h.Part<Button>(card, "DocumentOpenButton");
        Assert.False(document.IsAvailable);
        Assert.False(button.IsEnabled);

        // Windows gives a press on a disabled button to its enabled parent: the card.
        LeftClick(h, card);
        WaitForLaunches(h, 0);

        Assert.Empty(h.Documents.Opened);
    });

    [Fact]
    public void ReadOnlyNotes_ANormalClickOnOpenExternally_StillOpensTheCopy() => WpfTestApplication.Run(() =>
    {
        var assetName = $"{Guid.NewGuid():N}.pdf";
        File.WriteAllBytes(Path.Combine(Assets, assetName), NotesAssetStoreTests.PdfBytes(100));
        var document = new DocumentNoteBlock { AssetFileName = assetName, FileName = "Lecture.pdf", Size = 200 };
        var note = new NoteDocument { Title = "Lectures", Blocks = new ObservableCollection<NoteBlock>([new TextNoteBlock { Text = "first" }, document]) };
        using var h = new Harness(NotesPath, Assets,
            notesStore: new MemoryStore(new NotesStorageState { Notes = [note], LastOpenedNoteId = note.Id, IsReadOnlyFutureFormat = true }));
        Assert.True(h.Vm.IsReadOnly);
        var card = h.Card(document);

        LeftClick(h, OpenButtonText(h, card));
        WaitForLaunches(h, 1);

        Assert.Equal(Path.Combine(Assets, assetName), Assert.Single(h.Documents.Opened));
        Assert.Contains(h.Vm.ActiveBlocks, block => ReferenceEquals(block, document)); // opening changes nothing
    });

    // ------------------------------------------------------------------ layout and direction

    [Theory]
    [InlineData(380, FlowDirection.LeftToRight)]
    [InlineData(900, FlowDirection.LeftToRight)]
    [InlineData(900, FlowDirection.RightToLeft)]
    public void TheCard_StaysCompact_AtTheStartSide(double width, FlowDirection direction) => WpfTestApplication.Run(() =>
    {
        using var h = new Harness(NotesPath, Assets, width, direction);
        var document = Add(h, "A very long lecture file name that would never fit in a small card at all, really.pdf");
        var card = h.Card(document);
        var bounds = card.TransformToAncestor(h.Window).TransformBounds(new Rect(card.RenderSize));
        var name = h.Part<TextBlock>(card, "DocumentName");

        Assert.True(card.ActualWidth <= 460.5, $"{card.ActualWidth}");
        Assert.True(bounds.Left >= -0.5 && bounds.Right <= h.Window.ActualWidth + 0.5, $"{bounds}");
        if (direction == FlowDirection.LeftToRight) Assert.True(bounds.Left < h.Window.ActualWidth / 2, $"{bounds}");
        else Assert.True(bounds.Right > h.Window.ActualWidth / 2, $"{bounds}");
        Assert.Equal(TextTrimming.CharacterEllipsis, name.TextTrimming);
        Assert.True(name.ActualWidth < card.ActualWidth, "the name is trimmed inside the card");
        Assert.True(h.Part<Button>(card, "DocumentOpenButton").ActualWidth > 0, "Open externally stays visible");
    });

    [Theory]
    [InlineData("סיכום הרצאה.pdf", FlowDirection.RightToLeft)]
    [InlineData("סיכום Lecture 3.pdf", FlowDirection.RightToLeft)]
    [InlineData("Lecture 3 סיכום.pdf", FlowDirection.LeftToRight)]
    public void TheName_ReadsInItsOwnDirection(string fileName, FlowDirection expected) => WpfTestApplication.Run(() =>
    {
        using var h = new Harness(NotesPath, Assets);
        var document = Add(h, fileName);

        Assert.Equal(expected, h.Part<TextBlock>(h.Card(document), "DocumentName").FlowDirection);
        Assert.Equal(FlowDirection.LeftToRight, h.Card(document).FlowDirection); // the card follows the interface
    });

    // ------------------------------------------------------------------ responsiveness

    [Theory]
    [InlineData(1)]
    [InlineData(20)]
    [InlineData(120)]
    public void AddingALargePdf_KeepsTheInterfaceResponsive(int megabytes) => WpfTestApplication.Run(() =>
    {
        using var h = new Harness(NotesPath, Assets);
        var source = Path.Combine(Sources, $"large-{megabytes}.pdf");
        using (var file = new FileStream(source, FileMode.CreateNew))
        {
            file.Write(NotesAssetStoreTests.PdfBytes());
            var chunk = new byte[1024 * 1024];
            for (var index = 0; index < megabytes; index++) file.Write(chunk);
        }

        Add(h, "warm-up.pdf"); // first use: code and the card template load once, not part of a copy
        h.Documents.Picks.Enqueue(source);
        // The longest the UI thread is ever busy in one go while the copy runs.
        var longest = TimeSpan.Zero;
        var last = Stopwatch.StartNew();
        var probe = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(5) };
        probe.Tick += (_, _) =>
        {
            if (last.Elapsed > longest) longest = last.Elapsed;
            last.Restart();
        };
        var total = Stopwatch.StartNew();
        probe.Start();
        var document = Wait(h.View.AddPdfDocumentAsync(new NotesImageInsertionTarget.Boundary(null)));
        probe.Stop();
        total.Stop();

        Assert.NotNull(document);
        Assert.Equal(new FileInfo(source).Length, new FileInfo(document!.AssetPath).Length);
        var throughput = new FileInfo(source).Length / 1024d / 1024d / Math.Max(total.Elapsed.TotalSeconds, 0.001);
        _output.WriteLine($"N9 copy {megabytes} MB: {total.ElapsedMilliseconds} ms ({throughput:0} MB/s), longest UI stall {longest.TotalMilliseconds:0} ms");
        Assert.True(longest < TimeSpan.FromMilliseconds(400), $"the UI was busy for {longest.TotalMilliseconds:0} ms");
    }, TimeSpan.FromSeconds(60));

    [Fact]
    public void InTheDarkTheme_TheCardIsStillOnLightPaper() => WpfTestApplication.RunInTheme("Dark", () =>
    {
        using var h = new Harness(NotesPath, Assets);
        var card = h.Card(Add(h));

        Assert.Equal(Colors.White, ((SolidColorBrush)card.Background).Color);
        var ink = ((SolidColorBrush)h.Part<TextBlock>(card, "DocumentName").Foreground).Color;
        Assert.True(ink.R < 80 && ink.G < 80 && ink.B < 80, $"{ink}");
    });
}
