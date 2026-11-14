using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FloatingTools.App.Controls.PdfReader;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Pdf;
using FloatingTools.App.Services.Pdf.Pdfium;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;
using FloatingTools.Tests.ViewModels;

namespace FloatingTools.Tests.Views.PdfReader;

internal sealed class RecordingClipboard : IClipboardService
{
    public List<string> Texts { get; } = [];
    public void SetText(string text) => Texts.Add(text);
}

internal sealed class MemoryNotesStore(NotesStorageState state) : INotesStore
{
    public Task<NotesStorageState> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(state);
    public Task SaveAsync(NotesStorageState state, CancellationToken cancellationToken = default) => Task.CompletedTask;
}

/// <summary>
/// The product Notes view with one note holding a Notes-owned PDF, a real PDFium engine and
/// stores in a temp folder; the external launcher and the clipboard are test doubles.
/// </summary>
internal sealed class PdfReaderHarness : IDisposable
{
    private readonly bool _ownsEngine;
    private readonly bool _ownsRoot;

    public PdfReaderHarness(byte[]? pdf, double width = 420, double height = 640, string fileName = "Lecture.pdf",
        bool readOnly = false, string? root = null, PdfiumEngine? engine = null, Guid? documentId = null, string? assetFileName = null,
        FlowDirection direction = FlowDirection.LeftToRight)
    {
        _ownsRoot = root is null;
        Root = root ?? Path.Combine(Path.GetTempPath(), $"ft-reader-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Assets);
        _ownsEngine = engine is null;
        Engine = engine ?? new PdfiumEngine();
        var asset = assetFileName ?? $"{Guid.NewGuid():N}.pdf";
        if (pdf is not null) File.WriteAllBytes(Path.Combine(Assets, asset), pdf);
        Document = new DocumentNoteBlock { Id = documentId ?? Guid.NewGuid(), AssetFileName = asset, FileName = fileName, Size = pdf?.Length ?? 0 };
        Note = new NoteDocument
        {
            Title = "Lectures",
            Blocks = new ObservableCollection<NoteBlock>([new TextNoteBlock { Text = "Before the document" }, Document, new TextNoteBlock { Text = "After" }])
        };
        State = new JsonNotesReaderStateStore(StatePath);
        var store = new NotesAssetStore(Assets);
        Vm = new NotesToolViewModel(new MemoryNotesStore(new NotesStorageState { Notes = [Note], LastOpenedNoteId = Note.Id, IsReadOnlyFutureFormat = readOnly }),
            TimeSpan.FromHours(1), clipboardService: Clipboard,
            imageStore: new LocalNotesImageStore(store), documentStore: new LocalNotesDocumentStore(store),
            documentService: Documents, pdfEngine: Engine, readerState: State);
        Wait(Vm.InitializeAsync());
        View = new NotesToolView { DataContext = Vm, FlowDirection = direction };
        Window = new Window
        {
            Content = View, Width = width, Height = height, Left = -10000, Top = -10000,
            WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false
        };
        Window.Show();
        Drain();
        ReaderView.ModifierKeysProvider = () => Modifiers;
        ReaderView.PointerPositionProvider = _ => _pointer ?? new Point(Scroller.ViewportWidth / 2, Scroller.ViewportHeight / 2);
    }

    public string Root { get; }
    public string Assets => Path.Combine(Root, "notes-assets");
    public string StatePath => Path.Combine(Root, "notes-reader-state.json");
    public string AssetPath => Path.Combine(Assets, Document.AssetFileName);
    public PdfiumEngine Engine { get; }
    public JsonNotesReaderStateStore State { get; }
    public NotesDocumentTests.FakeDocuments Documents { get; } = new();
    public RecordingClipboard Clipboard { get; } = new();
    public DocumentNoteBlock Document { get; }
    public NoteDocument Note { get; }
    public NotesToolViewModel Vm { get; }
    public NotesToolView View { get; }
    public Window Window { get; }

    /// <summary>The modifier keys the reader believes are held.</summary>
    public ModifierKeys Modifiers { get; set; }

    public NotePdfReaderView ReaderView => View.NotesPdfReader;
    public NotePdfReaderViewModel? Reader => Vm.ActiveReader;
    public ScrollViewer Scroller => ReaderView.Scroller;
    public PdfPagesSurface Pages => ReaderView.Pages;

    /// <summary>Opens the document in the reader and waits until its first visible pages are drawn.</summary>
    public NotePdfReaderViewModel Open(bool waitForPages = true)
    {
        var reader = Wait(View.ReadDocumentAsync(Document));
        Assert.NotNull(reader);
        Drain();
        if (waitForPages && reader!.IsReady) WaitForVisiblePages();
        return reader!;
    }

    public void WaitForVisiblePages(TimeSpan? timeout = null) =>
        WaitUntil(() => VisiblePages().All(page => Pages.Cache?.Get(page)?.Base is not null) && VisiblePages().Any(), timeout ?? TimeSpan.FromSeconds(20),
            () => $"visible {string.Join(",", VisiblePages())}, cached {string.Join(",", Pages.Cache?.CachedPages ?? [])}");

    public IEnumerable<int> VisiblePages()
    {
        if (Pages.Layout is not { } layout) yield break;
        var (first, last) = layout.PagesBetween(Scroller.VerticalOffset, Scroller.VerticalOffset + Scroller.ViewportHeight);
        if (first < 0) yield break;
        for (var page = first; page <= last; page++) yield return page;
    }

    public void ScrollToPage(int page, double fraction = 0)
    {
        var rect = Pages.Layout!.PageRect(page);
        Scroller.ScrollToVerticalOffset(rect.Y + fraction * rect.Height);
        Drain();
    }

    /// <summary>A wheel notch over the reader, as WPF delivers it: PreviewMouseWheel from the window down.</summary>
    public void Wheel(int delta, Point? inViewport = null, ModifierKeys modifiers = ModifierKeys.None)
    {
        Modifiers = modifiers;
        var target = (IInputElement)Pages;
        var args = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta) { RoutedEvent = UIElement.PreviewMouseWheelEvent };
        _pointer = inViewport;
        Pages.RaiseEvent(args);
        if (!args.Handled) Pages.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta) { RoutedEvent = UIElement.MouseWheelEvent });
        Modifiers = ModifierKeys.None;
        Drain();
        _ = target;
    }

    private Point? _pointer;

    /// <summary>A key press routed from the window down (PreviewKeyDown), then KeyDown if unhandled.</summary>
    public bool Key(Key key, ModifierKeys modifiers = ModifierKeys.None, IInputElement? target = null)
    {
        Modifiers = modifiers;
        target ??= Keyboard.FocusedElement ?? Pages;
        var source = PresentationSource.FromVisual(Window)!;
        var preview = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        target.RaiseEvent(preview);
        if (!preview.Handled)
        {
            var down = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key) { RoutedEvent = Keyboard.KeyDownEvent };
            target.RaiseEvent(down);
            preview.Handled = down.Handled;
        }

        Modifiers = ModifierKeys.None;
        Drain();
        return preview.Handled;
    }

    /// <summary>Clicks a button the way UI Automation (and a user) does: Click handlers and its Command run.</summary>
    public void Click(System.Windows.Controls.Button button)
    {
        Assert.True(button.IsEnabled, $"{button.Name} is disabled");
        ((System.Windows.Automation.Provider.IInvokeProvider)new System.Windows.Automation.Peers.ButtonAutomationPeer(button)
            .GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)!).Invoke();
        Drain();
    }

    public void Drain()
    {
        Window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });
        Window.UpdateLayout();
    }

    public void WaitUntil(Func<bool> condition, TimeSpan? timeout = null, Func<string>? describe = null)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.Elapsed > (timeout ?? TimeSpan.FromSeconds(15)))
                Assert.Fail($"timed out after {watch.ElapsedMilliseconds} ms{(describe is null ? "" : ": " + describe())}");
            Pump(10);
        }

        Drain();
    }

    public static void Pump(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    public static void Wait(Task task, TimeSpan? timeout = null)
    {
        var watch = Stopwatch.StartNew();
        while (!task.IsCompleted)
        {
            if (watch.Elapsed > (timeout ?? TimeSpan.FromSeconds(30))) Assert.Fail("timed out waiting for a task");
            Pump(10);
        }

        task.GetAwaiter().GetResult();
    }

    public static T Wait<T>(Task<T> task, TimeSpan? timeout = null)
    {
        Wait((Task)task, timeout);
        return task.Result;
    }

    public static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    public Border Card()
    {
        Drain();
        return View.FindDocumentCard(Document) ?? throw new InvalidOperationException("no document card");
    }

    public void Dispose()
    {
        try
        {
            Wait(Vm.CloseReaderAsync());
        }
        finally
        {
            Window.Close();
            if (_ownsEngine) Engine.Dispose();
            State.Dispose();
            if (_ownsRoot)
            {
                for (var attempt = 0; attempt < 5 && Directory.Exists(Root); attempt++)
                {
                    try { Directory.Delete(Root, recursive: true); }
                    catch (IOException) { Thread.Sleep(100); }
                }
            }
        }
    }
}
