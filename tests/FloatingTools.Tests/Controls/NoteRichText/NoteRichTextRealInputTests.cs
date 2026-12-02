using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Threading;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Models;
using FloatingTools.App.Notes;
using FloatingTools.App.Services;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;
using Xunit.Abstractions;

namespace FloatingTools.Tests.Controls.NoteRichText;

/// <summary>
/// F2-B real input: the rich editor inside the Notes view driven by real OS input (SendInput
/// keys, Unicode characters and mouse buttons), the path a keyboard and mouse take through
/// HwndSource, including Ctrl shortcuts and mouse drag selection that routed-event tests
/// cannot fake. It moves the real pointer and uses the real clipboard, so it runs only when
/// FLOATINGTOOLS_REAL_INPUT=1. Every step first checks that the test window is in the
/// foreground and under the pointer; otherwise it stops, so no input reaches another app.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NoteRichTextRealInputTests(ITestOutputHelper output)
{
    private const string Text = @"נחשב $\binom{4}{2}$ ואז $x^{2}$ ונמשיך";
    private static readonly int First = Text.IndexOf('$');                          // 5
    private static readonly int FirstEnd = Text.IndexOf("$ ", First + 1, StringComparison.Ordinal) + 1; // 19
    private static readonly int SecondEnd = Text.LastIndexOf('$') + 1;

    [Fact]
    public void RealKeyboardAndMouse_EditAroundInlineFormulas()
    {
        if (Environment.GetEnvironmentVariable("FLOATINGTOOLS_REAL_INPUT") != "1")
        {
            output.WriteLine("Skipped: set FLOATINGTOOLS_REAL_INPUT=1 to drive real OS input.");
            return;
        }

        WpfTestApplication.Run(() =>
        {
            var clipboard = SavedClipboardText();
            var block = new TextNoteBlock { Text = Text, MathInputs = [new(@"\binom{4}{2}", "4בחירה2"), new("x^{2}", "xבריבוע")] };
            var note = new NoteDocument { Title = "Real input", Blocks = new ObservableCollection<NoteBlock>([block]) };
            var vm = new NotesToolViewModel(new Store(new NotesStorageState { Notes = [note], LastOpenedNoteId = note.Id }), TimeSpan.FromHours(1));
            vm.InitializeAsync().GetAwaiter().GetResult();
            var view = new NotesToolView { DataContext = vm };
            // N4: no editor is pinned, so this drives the product default (the rich editor).
            var window = new Window { Content = view, Width = 520, Height = 360, Left = 120, Top = 120,
                WindowStyle = WindowStyle.None, ShowInTaskbar = false, Topmost = true };
            var run = new Run(window, output);
            try
            {
                window.Show();
                run.Pump(500);
                var editor = Descendants(view).OfType<NoteRichTextEditor>().Single();
                Assert.True(run.EnsureForeground(), "the test window could not take the foreground");

                // Typing (Unicode and Space), then grouped Ctrl+Z / Ctrl+Y.
                run.ClickAt(editor, editor.Document.ContentEnd);
                run.Check("click at the end puts the caret at the saved end", editor.CaretIndex == Text.Length, editor.CaretIndex);
                run.Type(" סוף");
                run.Check("typing appends", block.Text == Text + " סוף", block.Text);
                run.Chord(Key.Control, Key.Z);
                run.Check("Ctrl+Z undoes the typed word in one step", block.Text == Text, block.Text);
                run.Chord(Key.Control, Key.Y);
                run.Check("Ctrl+Y redoes it", block.Text == Text + " סוף", block.Text);
                run.Chord(Key.Control, Key.Z);

                // Arrows cross a formula in one step (RTL: Left is forward), Shift selects it whole.
                editor.CaretIndex = First;
                run.Chord(Key.Left);
                run.Check("Left crosses the formula", editor.CaretIndex == FirstEnd, editor.CaretIndex);
                run.Chord(Key.Right);
                run.Check("Right crosses it back", editor.CaretIndex == First, editor.CaretIndex);
                run.Chord(Key.Shift, Key.Left);
                run.Check("Shift+Left selects the whole formula", (editor.SelectionStart, editor.SelectionLength) == (First, FirstEnd - First),
                    (editor.SelectionStart, editor.SelectionLength));

                // Ctrl+C / Ctrl+X / Ctrl+Z / Ctrl+V.
                run.Chord(Key.Control, Key.C);
                run.Check("Ctrl+C gives other apps the $latex$", ClipboardText() == @"$\binom{4}{2}$", ClipboardText());
                run.Chord(Key.Control, Key.X);
                run.Check("Ctrl+X removes the formula", block.Text == "נחשב  ואז $x^{2}$ ונמשיך", block.Text);
                run.Chord(Key.Control, Key.Z);
                run.Check("Ctrl+Z restores it with its original", block.Text == Text && block.MathInputs?.Count == 2, block.Text);
                run.Chord(Key.Control, Key.End);
                run.Chord(Key.Control, Key.V);
                run.Check("Ctrl+V pastes the formula with its original", block.Text == Text + @"$\binom{4}{2}$"
                    && block.MathInputs?.LastOrDefault()?.Input == "4בחירה2", block.Text);

                // Backspace / Delete remove a formula whole.
                run.Chord(Key.Back);
                run.Check("Backspace removes the pasted formula whole", block.Text == Text, block.Text);
                editor.CaretIndex = First;
                run.Chord(Key.Delete);
                run.Check("Delete removes the next formula whole", block.Text == "נחשב  ואז $x^{2}$ ונמשיך", block.Text);
                run.Chord(Key.Control, Key.Z);
                run.Check("Ctrl+Z restores it", block.Text == Text, block.Text);

                // Ctrl+A, then a mouse drag through both formulas.
                run.Chord(Key.Control, Key.A);
                run.Check("Ctrl+A selects everything", (editor.SelectionStart, editor.SelectionLength) == (0, Text.Length),
                    (editor.SelectionStart, editor.SelectionLength));
                run.Drag(editor, PointerAt(editor, 2), PointerAt(editor, Text.Length - 2));
                var (start, end) = (editor.SelectionStart, editor.SelectionStart + editor.SelectionLength);
                run.Check("dragging through formulas selects them whole", start <= First && end >= SecondEnd
                    && !InsideFormula(start) && !InsideFormula(end), (start, end));
                run.Check("the selection holds both formulas", editor.FormulaElements.All(formula => formula.IsHighlighted), "");
                run.Check("nothing was lost along the way", block.Text == Text, block.Text);
            }
            finally
            {
                window.Close();
                RestoreClipboardText(clipboard);
            }

            output.WriteLine(string.Join(Environment.NewLine, run.Results));
            Assert.False(run.Aborted, "real input stopped: " + string.Join("; ", run.Results.Where(line => line.StartsWith("ABORTED", StringComparison.Ordinal))));
            Assert.DoesNotContain(run.Results, line => line.StartsWith("FAIL", StringComparison.Ordinal));
        });
    }

    private static bool InsideFormula(int offset) =>
        offset > First && offset < FirstEnd || offset > Text.IndexOf("$x", StringComparison.Ordinal) && offset < SecondEnd;

    private static TextPointer PointerAt(NoteRichTextEditor editor, int offset)
    {
        editor.Select(offset, 0);
        return editor.CaretPosition;
    }

    private static string ClipboardText() => NoteRichTextEditorTests.Retry(() => Clipboard.ContainsText() ? Clipboard.GetText() : "");

    private static string? SavedClipboardText()
    {
        try { return Clipboard.ContainsText() ? Clipboard.GetText() : null; }
        catch (COMException) { return null; }
    }

    private static void RestoreClipboardText(string? text)
    {
        if (text is null) return;
        try { NoteRichTextEditorTests.Retry(() => Clipboard.SetText(text)); }
        catch (COMException) { }
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    internal enum Key : ushort
    {
        Back = 0x08, Shift = 0x10, Control = 0x11, End = 0x23, Home = 0x24, Left = 0x25, Right = 0x27, Delete = 0x2E,
        A = 0x41, C = 0x43, V = 0x56, X = 0x58, Y = 0x59, Z = 0x5A, Space = 0x20, Enter = 0x0D, Escape = 0x1B, F2 = 0x71,
        Alt = 0x12, B = 0x42, I = 0x49, K = 0x4B, F10 = 0x79,
        F = 0x46, PageDown = 0x22, D0 = 0x30, OemPlus = 0xBB, OemMinus = 0xBD,
        Tab = 0x09, Up = 0x26, Down = 0x28,
    }

    /// <summary>Sends input only while the test window is the foreground window under the pointer.</summary>
    internal sealed class Run(Window window, ITestOutputHelper output)
    {
        public List<string> Results { get; } = [];
        public bool Aborted { get; private set; }

        public void Check(string label, bool passed, object? actual) =>
            Results.Add($"{(Aborted ? "SKIPPED" : passed ? "PASS" : "FAIL")} {label} ({actual})");

        public bool EnsureForeground()
        {
            var handle = new WindowInteropHelper(window).Handle;
            window.Activate();
            SetForegroundWindow(handle);
            Pump(200);
            return GetForegroundWindow() == handle || Abort("the test window is not in the foreground");
        }

        public void ClickAt(FrameworkElement editor, TextPointer position)
        {
            if (Aborted || PresentationSource.FromVisual(editor) is null) return; // nothing to aim at once a run has stopped
            var point = ScreenPoint(editor, position);
            if (!Safe(point)) return;
            SetCursorPos(point.X, point.Y);
            Pump(60);
            if (!Safe(point)) return;
            Mouse(LeftDown);
            Pump(60);
            Mouse(LeftUp);
            Pump(200);
        }

        public void Drag(FrameworkElement editor, TextPointer from, TextPointer to)
        {
            if (Aborted || PresentationSource.FromVisual(editor) is null) return; // nothing to aim at once a run has stopped
            var (start, end) = (ScreenPoint(editor, from), ScreenPoint(editor, to));
            if (!Safe(start) || !Safe(end)) return;
            SetCursorPos(start.X, start.Y);
            Pump(80);
            Mouse(LeftDown);
            Pump(80);
            for (var step = 1; step <= 10; step++)
            {
                if (!Safe()) { Mouse(LeftUp); return; }
                SetCursorPos(start.X + (end.X - start.X) * step / 10, start.Y + (end.Y - start.Y) * step / 10);
                Pump(30);
            }

            Mouse(LeftUp);
            Pump(250);
        }

        public void Type(string text)
        {
            foreach (var character in text)
            {
                if (!Safe()) return;
                if (character == ' ') Send(KeyInput((ushort)Key.Space, false), KeyInput((ushort)Key.Space, true));
                else Send(new Input { Type = 1, Keyboard = new KeyboardInput { Scan = character, Flags = Unicode } },
                    new Input { Type = 1, Keyboard = new KeyboardInput { Scan = character, Flags = Unicode | KeyUp } });
                Pump(30);
            }

            Pump(150);
        }

        /// <summary>
        /// Digits as real virtual keys: WM_KEYDOWN, then the WM_CHAR that TranslateMessage makes
        /// only when the app leaves the key unhandled (Unicode packets skip that step).
        /// </summary>
        public void TypeKeys(string digits)
        {
            foreach (var digit in digits)
            {
                if (!Safe()) return;
                Send(KeyInput(digit, false), KeyInput(digit, true));
                Pump(30);
            }

            Pump(150);
        }

        /// <summary>A real wheel notch (negative scrolls down) with the pointer over an element's centre.</summary>
        public void Wheel(FrameworkElement element, int delta)
        {
            if (Aborted || PresentationSource.FromVisual(element) is null) return; // nothing to aim at once a run has stopped
            var centre = element.PointToScreen(new Point(element.ActualWidth / 2, element.ActualHeight / 2));
            var point = new NativePoint { X = (int)Math.Round(centre.X), Y = (int)Math.Round(centre.Y) };
            if (!Safe(point)) return;
            SetCursorPos(point.X, point.Y);
            Pump(80);
            if (!Safe(point)) return;
            Send(new Input { Type = 0, Mouse = new MouseInput { Flags = WheelFlag, Data = unchecked((uint)delta) } });
            Pump(500);
        }

        /// <summary>
        /// A real Ctrl+wheel notch at a point of an element — exactly what a touchpad pinch sends
        /// (N3: Ctrl down, WM_MOUSEWHEEL ±120, Ctrl up, all injected by Windows).
        /// </summary>
        public void CtrlWheelAt(FrameworkElement element, Point at, int delta)
        {
            if (Aborted || PresentationSource.FromVisual(element) is null) return;
            var point = ToScreen(element, at);
            if (!Safe(point)) return;
            SetCursorPos(point.X, point.Y);
            Pump(80);
            if (!Safe(point)) return;
            Send(KeyInput((ushort)Key.Control, false),
                new Input { Type = 0, Mouse = new MouseInput { Flags = WheelFlag, Data = unchecked((uint)delta) } },
                KeyInput((ushort)Key.Control, true));
            Pump(400);
        }

        /// <summary>A real left click at a point of an element.</summary>
        public void ClickAt(FrameworkElement element, Point at, int clicks = 1)
        {
            if (Aborted || PresentationSource.FromVisual(element) is null) return;
            var point = ToScreen(element, at);
            if (!Safe(point)) return;
            SetCursorPos(point.X, point.Y);
            Pump(80);
            for (var click = 0; click < clicks; click++)
            {
                if (!Safe(point)) return;
                Mouse(LeftDown);
                Pump(40);
                Mouse(LeftUp);
                Pump(clicks > 1 ? 60 : 200);
            }
        }

        /// <summary>A real left-button drag between two points of an element.</summary>
        public void DragAt(FrameworkElement element, Point from, Point to)
        {
            if (Aborted || PresentationSource.FromVisual(element) is null) return;
            var (start, end) = (ToScreen(element, from), ToScreen(element, to));
            if (!Safe(start) || !Safe(end)) return;
            SetCursorPos(start.X, start.Y);
            Pump(80);
            Mouse(LeftDown);
            Pump(80);
            for (var step = 1; step <= 12; step++)
            {
                if (!Safe()) { Mouse(LeftUp); return; }
                SetCursorPos(start.X + (end.X - start.X) * step / 12, start.Y + (end.Y - start.Y) * step / 12);
                Pump(40);
            }

            Mouse(LeftUp);
            Pump(300);
        }

        /// <summary>
        /// A real left-button drag onto a target that uses <c>DragDrop.DoDragDrop</c>. That call
        /// runs a modal OLE loop on the UI thread until the button is released, so the moves and
        /// the release are sent from a worker thread while the UI thread keeps pumping, as a
        /// person's drag would be. The release is always sent, so the loop always ends.
        /// </summary>
        public void DragThroughModalLoop(FrameworkElement element, Point from, Point to)
        {
            if (Aborted || PresentationSource.FromVisual(element) is null) return;
            var (start, end) = (ToScreen(element, from), ToScreen(element, to));
            if (!Safe(start) || !Safe(end)) return;
            var handle = new WindowInteropHelper(window).Handle;
            SetCursorPos(start.X, start.Y);
            Pump(80);
            Mouse(LeftDown);
            Pump(80);
            var lostForeground = false;
            var worker = new Thread(() =>
            {
                try
                {
                    for (var step = 1; step <= 12; step++)
                    {
                        Thread.Sleep(40);
                        if (GetForegroundWindow() != handle) { lostForeground = true; break; }
                        SetCursorPos(start.X + (end.X - start.X) * step / 12, start.Y + (end.Y - start.Y) * step / 12);
                    }
                    Thread.Sleep(80);
                }
                finally { Mouse(LeftUp); }
            }) { IsBackground = true };
            worker.Start();
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (worker.IsAlive && DateTime.UtcNow < deadline) Pump(20);
            worker.Join();
            Pump(300);
            if (lostForeground) Abort("the foreground window changed during the drag");
        }

        /// <summary>
        /// A real left-button drag that starts at a point of an element and then follows screen
        /// offsets from that start, one small step at a time (the pointer never jumps), calling
        /// <paramref name="afterStep"/> after each move with the button still down.
        /// </summary>
        public void DragPath(FrameworkElement element, Point from, IReadOnlyList<Vector> offsets, Action<int>? afterStep = null)
        {
            if (Aborted || PresentationSource.FromVisual(element) is null) return;
            var start = ToScreen(element, from);
            if (!Safe(start)) return;
            SetCursorPos(start.X, start.Y);
            Pump(120);
            if (!Safe(start)) return;
            Mouse(LeftDown);
            Pump(120);
            for (var step = 0; step < offsets.Count; step++)
            {
                var point = new NativePoint { X = start.X + (int)Math.Round(offsets[step].X), Y = start.Y + (int)Math.Round(offsets[step].Y) };
                if (!Safe(point)) { Mouse(LeftUp); return; }
                SetCursorPos(point.X, point.Y);
                Pump(35);
                afterStep?.Invoke(step);
            }

            Mouse(LeftUp);
            Pump(300);
        }

        private static NativePoint ToScreen(FrameworkElement element, Point at)
        {
            var screen = element.PointToScreen(at);
            return new NativePoint { X = (int)Math.Round(screen.X), Y = (int)Math.Round(screen.Y) };
        }

        /// <summary>
        /// A real horizontal wheel notch (MOUSEEVENTF_HWHEEL → WM_MOUSEHWHEEL, positive = right):
        /// the message a tilt wheel, and a precision touchpad's two-finger horizontal scroll, send.
        /// </summary>
        public void HorizontalWheel(FrameworkElement element, int delta, bool shiftVertical = false)
        {
            if (Aborted || PresentationSource.FromVisual(element) is null) return; // nothing to aim at once a run has stopped
            var centre = element.PointToScreen(new Point(element.ActualWidth / 2, element.ActualHeight / 2));
            var point = new NativePoint { X = (int)Math.Round(centre.X), Y = (int)Math.Round(centre.Y) };
            if (!Safe(point)) return;
            SetCursorPos(point.X, point.Y);
            Pump(80);
            if (!Safe(point)) return;
            if (shiftVertical)
            {
                // Shift + the vertical wheel: the other common sideways gesture.
                Send(KeyInput((ushort)Key.Shift, false),
                    new Input { Type = 0, Mouse = new MouseInput { Flags = WheelFlag, Data = unchecked((uint)-delta) } },
                    KeyInput((ushort)Key.Shift, true));
            }
            else
            {
                Send(new Input { Type = 0, Mouse = new MouseInput { Flags = HorizontalWheelFlag, Data = unchecked((uint)delta) } });
            }

            Pump(400);
        }

        /// <summary>Presses on an element's centre, drags it <paramref name="dx"/> screen pixels sideways, releases.</summary>
        public void DragSideways(FrameworkElement element, int dx)
        {
            if (Aborted || PresentationSource.FromVisual(element) is null) return; // nothing to aim at once a run has stopped
            var centre = element.PointToScreen(new Point(element.ActualWidth / 2, element.ActualHeight / 2));
            var start = new NativePoint { X = (int)Math.Round(centre.X), Y = (int)Math.Round(centre.Y) };
            if (!Safe(start)) return;
            SetCursorPos(start.X, start.Y);
            Pump(80);
            Mouse(LeftDown);
            Pump(80);
            for (var step = 1; step <= 10; step++)
            {
                if (!Safe()) { Mouse(LeftUp); return; }
                SetCursorPos(start.X + dx * step / 10, start.Y);
                Pump(30);
            }

            Mouse(LeftUp);
            Pump(250);
        }

        /// <summary>Like Alt+Tab: another window takes the foreground (false when Windows refuses).</summary>
        public bool SwitchTo(Window other)
        {
            other.Activate();
            SetForegroundWindow(new WindowInteropHelper(other).Handle);
            Pump(300);
            return GetForegroundWindow() == new WindowInteropHelper(other).Handle;
        }

        /// <summary>One, two (a double-click) or a right click at the centre of an element.</summary>
        public void ClickElement(FrameworkElement element, int clicks = 1, bool right = false)
        {
            if (Aborted || PresentationSource.FromVisual(element) is null) return; // nothing to aim at once a run has stopped
            var centre = element.PointToScreen(new Point(element.ActualWidth / 2, element.ActualHeight / 2));
            var point = new NativePoint { X = (int)Math.Round(centre.X), Y = (int)Math.Round(centre.Y) };
            if (!Safe(point)) return;
            SetCursorPos(point.X, point.Y);
            Pump(80);
            for (var click = 0; click < clicks; click++)
            {
                if (!Safe(point)) return;
                Mouse(right ? RightDown : LeftDown);
                Pump(40);
                Mouse(right ? RightUp : LeftUp);
                Pump(clicks > 1 ? 60 : 200);
            }

            Pump(300);
        }

        /// <summary>
        /// Moves the pointer, without a button, in small steps from where it is to an element's
        /// centre: the hover path a hand takes (from a dropdown's box down to its items, say).
        /// </summary>
        public void Glide(FrameworkElement element, int steps = 12)
        {
            if (Aborted || PresentationSource.FromVisual(element) is null) return; // nothing to aim at once a run has stopped
            var centre = element.PointToScreen(new Point(element.ActualWidth / 2, element.ActualHeight / 2));
            var end = new NativePoint { X = (int)Math.Round(centre.X), Y = (int)Math.Round(centre.Y) };
            if (!Safe(end) || !GetCursorPos(out var start)) return;
            for (var step = 1; step <= steps; step++)
            {
                var point = new NativePoint { X = start.X + (end.X - start.X) * step / steps, Y = start.Y + (end.Y - start.Y) * step / steps };
                if (!Safe(point)) return;
                SetCursorPos(point.X, point.Y);
                Pump(40);
            }

            Pump(250);
        }

        /// <summary>Fast typing: all keys in one input batch, before the app handles any.</summary>
        public void TypeFast(string text)
        {
            if (!Safe()) return;
            Send([.. text.SelectMany(character => character == ' '
                ? new[] { KeyInput((ushort)Key.Space, false), KeyInput((ushort)Key.Space, true) }
                : [new Input { Type = 1, Keyboard = new KeyboardInput { Scan = character, Flags = Unicode } },
                    new Input { Type = 1, Keyboard = new KeyboardInput { Scan = character, Flags = Unicode | KeyUp } }])]);
            Pump(600);
        }

        /// <summary>Holds keys down (Ctrl for a Ctrl+Click, say) while <paramref name="action"/> runs.</summary>
        public void WithKeysHeld(Key[] keys, Action action)
        {
            if (!Safe()) return;
            Send([.. keys.Select(key => KeyInput((ushort)key, false))]);
            Pump(80);
            try
            {
                action();
            }
            finally
            {
                Send([.. keys.Reverse().Select(key => KeyInput((ushort)key, true))]);
                Pump(150);
            }
        }

        public void Chord(params Key[] keys)
        {
            if (!Safe()) return;
            Send([.. keys.Select(key => KeyInput((ushort)key, false)), .. keys.Reverse().Select(key => KeyInput((ushort)key, true))]);
            Pump(200);
        }

        public void Pump(int milliseconds)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(milliseconds) };
            timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
            timer.Start();
            Dispatcher.PushFrame(frame);
        }

        private bool Safe(NativePoint? point = null)
        {
            if (Aborted) return false;
            if (GetForegroundWindow() != new WindowInteropHelper(window).Handle) return Abort("the foreground window changed");
            if (point is { } screen)
            {
                GetWindowThreadProcessId(WindowFromPoint(screen), out var process);
                if (process != Environment.ProcessId) return Abort($"the point {screen.X},{screen.Y} belongs to another process");
            }

            return true;
        }

        private bool Abort(string reason)
        {
            Aborted = true;
            Results.Add("ABORTED " + reason);
            output.WriteLine("ABORTED " + reason);
            return false;
        }

        private static NativePoint ScreenPoint(FrameworkElement editor, TextPointer position)
        {
            var rect = position.GetCharacterRect(LogicalDirection.Forward);
            var point = editor.PointToScreen(new Point(rect.X, rect.Y + rect.Height / 2));
            return new NativePoint { X = (int)Math.Round(point.X), Y = (int)Math.Round(point.Y) };
        }

        private static Input KeyInput(ushort key, bool up) => new()
        {
            Type = 1,
            Keyboard = new KeyboardInput
            {
                VirtualKey = key,
                Flags = (up ? KeyUp : 0) | (key is (ushort)Key.End or (ushort)Key.Left or (ushort)Key.Right or (ushort)Key.Up or (ushort)Key.Down or (ushort)Key.Delete ? Extended : 0)
            }
        };

        private static void Mouse(uint flags) => Send(new Input { Type = 0, Mouse = new MouseInput { Flags = flags } });

        private static void Send(params Input[] inputs) => SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());

        private const uint Extended = 0x0001, KeyUp = 0x0002, Unicode = 0x0004, LeftDown = 0x0002, LeftUp = 0x0004, RightDown = 0x0008, RightUp = 0x0010, WheelFlag = 0x0800, HorizontalWheelFlag = 0x01000;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput { public int X, Y; public uint Data, Flags, Time; public IntPtr Extra; }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput { public ushort VirtualKey, Scan; public uint Flags, Time; public IntPtr Extra; }

    [StructLayout(LayoutKind.Explicit)]
    private struct Input
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public MouseInput Mouse;
        [FieldOffset(8)] public KeyboardInput Keyboard;
    }

    [DllImport("user32.dll")] private static extern uint SendInput(uint count, Input[] inputs, int size);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(NativePoint point);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    private sealed class Store(NotesStorageState state) : INotesStore
    {
        public Task<NotesStorageState> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(state);
        public Task SaveAsync(NotesStorageState state, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
