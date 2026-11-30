using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Ai;
using FloatingTools.App.Services;
using FloatingTools.App.Services.OpenAI;
using FloatingTools.App.Services.Pdf.Pdfium;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;
using FloatingTools.Tests.Notes.Ai;
using FloatingTools.Tests.Services.Pdf.Reader;
using FloatingTools.Tests.Views.PdfReader;
using Xunit.Abstractions;

namespace FloatingTools.Tests.Diagnostics;

/// <summary>
/// The memory investigation's measurements (opt-in: FLOATINGTOOLS_MEMORY_PROBE=1, run alone in
/// its own test host). Real Notes views, editors, PDFium and OCR on synthetic data, one phase
/// after another, with the process counters Task Manager and a profiler would show after each:
/// private working set (Task Manager's "Memory" column), working set, private bytes (commit),
/// the managed heap after a full collection, GC-committed bytes, handles, GDI and USER objects.
/// The full collections are the measurement's, never the product's. FLOATINGTOOLS_MEMORY_PROBE_OUT
/// names a file for the table.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NotesMemoryProbeTests(ITestOutputHelper output)
{
    private static bool Enabled => Environment.GetEnvironmentVariable("FLOATINGTOOLS_MEMORY_PROBE") == "1";

    [Fact]
    public void Measure() => WpfTestApplication.Run(() =>
    {
        if (!Enabled) { output.WriteLine("Skipped: set FLOATINGTOOLS_MEMORY_PROBE=1."); return; }
        var table = new StringBuilder();
        table.AppendLine("| phase | private WS MB | WS MB | private bytes MB | managed MB | GC committed MB | handles | GDI | USER |");
        table.AppendLine("|---|---:|---:|---:|---:|---:|---:|---:|---:|");
        void Snap(string phase)
        {
            Settle();
            var m = Counters.Read();
            table.AppendLine($"| {phase} | {m.PrivateWorkingSet / 1048576.0:0.0} | {m.WorkingSet / 1048576.0:0.0} | {m.PrivateBytes / 1048576.0:0.0} | {m.Managed / 1048576.0:0.0} | {m.GcCommitted / 1048576.0:0.0} | {m.Handles} | {m.Gdi} | {m.User} |");
        }

        var root = Path.Combine(Path.GetTempPath(), $"ft-memory-{Guid.NewGuid():N}");
        var assets = Path.Combine(root, "notes-assets");
        Directory.CreateDirectory(assets);
        try
        {
            Snap("1 baseline (test host, WPF ready)");
            var notes = SyntheticNotes(assets, out var large, out var document);
            using var engine = new PdfiumEngine();
            var store = new NotesAssetStore(assets);
            var ai = new NoteAiAssistant(new FakeNoteAiService(), language: ApplicationDisplayLanguage.English);
            var vm = new NotesToolViewModel(new MemoryNotesStore(new NotesStorageState { Notes = notes, LastOpenedNoteId = notes[1].Id }),
                TimeSpan.FromHours(1), imageStore: new LocalNotesImageStore(store), documentStore: new LocalNotesDocumentStore(store),
                pdfEngine: engine, readerState: new JsonNotesReaderStateStore(Path.Combine(root, "reader.json")), ai: ai);
            vm.InitializeAsync().GetAwaiter().GetResult();
            Snap("2 notes loaded (30 notes, view not shown)");

            var (window, view) = Show(vm);
            Snap("3 Notes shown, small note");
            Select(vm, large);
            Snap("4 large note open (160 blocks, 12 images 1920x1080, PDF)");
            var editors = new List<WeakReference>();
            foreach (var editor in Descendants(view).OfType<NoteRichTextEditor>()) editors.Add(new WeakReference(editor));

            for (var cycle = 1; cycle <= 60; cycle++)
            {
                Select(vm, notes[cycle % 10]);
                if (cycle % 20 == 0) Snap($"5 note switching x{cycle}");
            }

            Select(vm, notes[3]);
            Settle();
            table.AppendLine($"| large note's editors still alive after switching away | {editors.Count(reference => reference.IsAlive)} of {editors.Count} | | | | | | | |");

            // Hide and show the Notes view (a panel hide/show or a tool switch removes it from the tree).
            for (var cycle = 1; cycle <= 10; cycle++)
            {
                window.Content = null;
                Settle();
                window.Content = view;
                Settle();
            }
            Snap("6 Notes view hidden/shown x10");

            // The image-heavy note opened and left 20 times (its pictures decoded each time it shows).
            for (var cycle = 0; cycle < 20; cycle++)
            {
                Select(vm, large);
                Select(vm, notes[2]);
            }
            Snap($"6b image-heavy note opened/left x20 (decodes so far: {FloatingTools.App.Converters.NoteImageDecoder.DecodeCount})");
            Select(vm, large);
            var pictures = Descendants(view).OfType<System.Windows.Controls.Image>().Select(image => image.Source).OfType<BitmapSource>().ToList();
            table.AppendLine($"| image-heavy note shown: {pictures.Count} pictures, decoded {pictures.Sum(bitmap => (long)bitmap.PixelWidth * bitmap.PixelHeight * 4) / 1048576.0:0.0} MB (full size would be {pictures.Count * 1920L * 1080 * 4 / 1048576.0:0.0} MB) | | | | | | | | |");
            Select(vm, notes[3]);

            // The PDF reader: open, scroll, zoom, close.
            Select(vm, large);
            for (var cycle = 1; cycle <= 8; cycle++)
            {
                var reader = Wait(view.ReadDocumentAsync(document));
                PdfReaderHarness.Pump(400);
                if (reader is not null)
                {
                    for (var zoom = 0; zoom < 4; zoom++) { reader.ZoomIn(); PdfReaderHarness.Pump(250); }
                    view.NotesPdfReader.Scroller.ScrollToVerticalOffset(view.NotesPdfReader.Scroller.ScrollableHeight / 2);
                    PdfReaderHarness.Pump(400);
                    if (cycle == 1) Snap("7 PDF reader open, zoomed x4 and scrolled");
                    reader.FitWidth();
                }

                Wait(vm.CloseReaderAsync());
                Settle();
            }
            Snap("8 PDF reader opened/closed x8");

            // AI actions with the scripted provider (no network).
            for (var run = 0; run < 40; run++)
                Wait(ai.RunAsync(NoteAiAction.Correct, [new FloatingTools.App.Notes.MathInput.InlineTextSpan("This sentense has a speling mistake.")], null, null, CancellationToken.None));
            Snap("9 AI actions x40 (fake provider)");

            // Quick Chat view open/close.
            var chat = QuickChat(root);
            for (var cycle = 0; cycle < 10; cycle++)
            {
                var chatWindow = new Window { Content = new QuickChatToolView { DataContext = chat }, Width = 420, Height = 600, Left = -10000, Top = -10000, ShowInTaskbar = false, ShowActivated = false };
                chatWindow.Show();
                Settle();
                chatWindow.Close();
            }
            Snap("10 Quick Chat view opened/closed x10");

            // OCR: the models load on first use (released after RapidOcrEngineOptions.IdleRelease).
            var models = Path.Combine(AppContext.BaseDirectory, "models", "v5");
            if (Directory.Exists(models))
            {
                using var ocr = new RapidOcrLocalOcrService(models);
                var image = new CapturedScreenImage(TextImage());
                Wait(ocr.RecognizeAsync(image));
                Snap("11 OCR initialised + 1 recognition");
                for (var run = 0; run < 5; run++) Wait(ocr.RecognizeAsync(image));
                Snap("12 OCR x6");
            }
            else
            {
                table.AppendLine($"| OCR skipped: no models at {models} | | | | | | | | |");
            }
            Snap("13 OCR service disposed");

            window.Close();
            Settle();
            Snap("14 every window closed");
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        output.WriteLine(table.ToString());
        if (Environment.GetEnvironmentVariable("FLOATINGTOOLS_MEMORY_PROBE_OUT") is { Length: > 0 } file) File.WriteAllText(file, table.ToString());
    }, TimeSpan.FromMinutes(10));

    // ------------------------------------------------------------------ the data

    private static List<NoteDocument> SyntheticNotes(string assets, out NoteDocument large, out DocumentNoteBlock document)
    {
        var notes = new List<NoteDocument>();
        for (var index = 0; index < 30; index++)
        {
            notes.Add(new NoteDocument
            {
                Id = Guid.NewGuid(), Title = $"Note {index + 1}", CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow,
                Blocks = new ObservableCollection<NoteBlock>(Enumerable.Range(0, 6).Select(paragraph => (NoteBlock)new TextNoteBlock
                {
                    Text = paragraph % 2 == 0
                        ? $"שורה {paragraph} בעברית עם נוסחה $x^{paragraph}+1$ ומספר 123 בסוף"
                        : $"An English paragraph {paragraph} with a formula $\\frac{{a}}{{b}}$ and more words to wrap the line."
                })),
            });
        }

        var blocks = new List<NoteBlock>();
        for (var index = 0; index < 120; index++)
            blocks.Add(new TextNoteBlock { Text = string.Join("\n", Enumerable.Range(0, 4).Select(line => $"פסקה {index}.{line}: טקסט ארוך בעברית ובאנגלית mixed words $\\sum_{{i=1}}^{{n}} i^{line}$ end")) });
        for (var index = 0; index < 12; index++)
        {
            var name = $"{Guid.NewGuid():N}.png";
            File.WriteAllBytes(Path.Combine(assets, name), Png(1920, 1080, index));
            blocks.Insert(index * 10 + 3, new ImageNoteBlock { AssetFileName = name, NaturalWidth = 1920, NaturalHeight = 1080, DisplayWidth = 360 });
        }

        for (var index = 0; index < 27; index++) blocks.Add(new FormulaNoteBlock { Source = @"\int_0^1 x^2\,dx = \frac{1}{3}" });
        var pdf = $"{Guid.NewGuid():N}.pdf";
        var bytes = PdfFixtures.NumberedPages(40);
        File.WriteAllBytes(Path.Combine(assets, pdf), bytes);
        document = new DocumentNoteBlock { AssetFileName = pdf, FileName = "Lecture.pdf", Size = bytes.Length };
        blocks.Insert(1, document);
        large = new NoteDocument { Id = Guid.NewGuid(), Title = "Large", Blocks = new ObservableCollection<NoteBlock>(blocks), CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow };
        notes[0] = large;
        return notes;
    }

    internal static byte[] Png(int width, int height, int seed)
    {
        // Screenshot-like: flat areas, text-like stripes, a little noise.
        var random = new Random(seed);
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var offset = (y * width + x) * 4;
            var stripe = y % 24 < 3 && x % 300 < 220;
            var value = stripe ? (byte)40 : (byte)(230 + random.Next(8));
            pixels[offset] = value; pixels[offset + 1] = (byte)(value - (x * 20 / width)); pixels[offset + 2] = value; pixels[offset + 3] = 255;
        }

        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static byte[] TextImage()
    {
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawRectangle(Brushes.White, null, new Rect(0, 0, 640, 120));
            var text = new FormattedText("The quick brown fox jumps over the lazy dog 123", System.Globalization.CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, new Typeface("Segoe UI"), 28, Brushes.Black, 1);
            context.DrawText(text, new Point(16, 40));
        }

        var bitmap = new RenderTargetBitmap(640, 120, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static QuickChatViewModel QuickChat(string root)
    {
        var images = new LocalQuickChatImageStore(Path.Combine(root, "chat-assets"));
        var conversation = new ActiveQuickChatConversation(new JsonQuickChatStore(Path.Combine(root, "chat.json")), new SilentChat(), images);
        conversation.InitializeAsync().GetAwaiter().GetResult();
        return new QuickChatViewModel(conversation, images);
    }

    private sealed class SilentChat : IQuickChatOpenAiService
    {
        public async IAsyncEnumerable<QuickChatStreamEvent> StreamResponseAsync(QuickChatConversationState conversation, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            yield break;
        }

        public Task<string> GetResponseAsync(QuickChatConversationState conversation, CancellationToken cancellationToken = default) => Task.FromResult(string.Empty);
    }

    // ------------------------------------------------------------------ the host

    private static (Window Window, NotesToolView View) Show(NotesToolViewModel vm)
    {
        var view = new NotesToolView { DataContext = vm };
        var window = new Window { Content = view, Width = 460, Height = 720, Left = -10000, Top = -10000,
            WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false };
        window.Show();
        Settle();
        return (window, view);
    }

    private static void Select(NotesToolViewModel vm, NoteDocument note)
    {
        Wait(vm.SelectNoteCommand.ExecuteAsync(note));
        Settle();
    }

    private static T Wait<T>(Task<T> task)
    {
        while (!task.IsCompleted) PdfReaderHarness.Pump(10);
        return task.GetAwaiter().GetResult();
    }

    private static void Wait(Task task)
    {
        while (!task.IsCompleted) PdfReaderHarness.Pump(10);
        task.GetAwaiter().GetResult();
    }

    private static void Settle()
    {
        Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });
        PdfReaderHarness.Pump(100);
        Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });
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

    // ------------------------------------------------------------------ the counters

    internal readonly record struct Counters(long PrivateWorkingSet, long WorkingSet, long PrivateBytes, long Managed, long GcCommitted, int Handles, int Gdi, int User)
    {
        public static Counters Read()
        {
            for (var pass = 0; pass < 2; pass++)
            {
                GC.Collect(2, GCCollectionMode.Forced, true, true);
                GC.WaitForPendingFinalizers();
            }

            var managed = GC.GetTotalMemory(false);
            var info = GC.GetGCMemoryInfo(GCKind.Any);
            using var process = Process.GetCurrentProcess();
            var counters = new ProcessMemoryCountersEx2 { Cb = (uint)Marshal.SizeOf<ProcessMemoryCountersEx2>() };
            GetProcessMemoryInfo(process.Handle, ref counters, counters.Cb);
            return new Counters((long)counters.PrivateWorkingSetSize, process.WorkingSet64, process.PrivateMemorySize64, managed,
                info.TotalCommittedBytes, process.HandleCount, (int)GetGuiResources(process.Handle, 0), (int)GetGuiResources(process.Handle, 1));
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessMemoryCountersEx2
    {
        public uint Cb;
        public uint PageFaultCount;
        public nuint PeakWorkingSetSize;
        public nuint WorkingSetSize;
        public nuint QuotaPeakPagedPoolUsage;
        public nuint QuotaPagedPoolUsage;
        public nuint QuotaPeakNonPagedPoolUsage;
        public nuint QuotaNonPagedPoolUsage;
        public nuint PagefileUsage;
        public nuint PeakPagefileUsage;
        public nuint PrivateUsage;
        public nuint PrivateWorkingSetSize;
        public ulong SharedCommitUsage;
    }

    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool GetProcessMemoryInfo(IntPtr process, ref ProcessMemoryCountersEx2 counters, uint size);

    [DllImport("user32.dll")]
    private static extern uint GetGuiResources(IntPtr process, uint flags);
}
