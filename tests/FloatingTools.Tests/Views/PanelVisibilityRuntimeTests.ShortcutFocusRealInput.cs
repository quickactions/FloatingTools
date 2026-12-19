using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;
using FloatingTools.App.Models;
using FloatingTools.App.Services.Shortcuts;
using FloatingTools.Tests.Controls.NoteRichText;
using RealKey = FloatingTools.Tests.Controls.NoteRichText.NoteRichTextRealInputTests.Key;

namespace FloatingTools.Tests.Views;

/// <summary>
/// What routed events cannot show: where Windows puts the foreground and the keyboard after a
/// real Escape, and after a real global hotkey pressed while another program is in front.
/// Opt-in: FLOATINGTOOLS_REAL_INPUT=1; results also go to FLOATINGTOOLS_REAL_INPUT_LOG.
/// </summary>
public sealed partial class PanelVisibilityRuntimeTests
{
    [Fact]
    public void ShortcutFocus_RealEscapeAndRealGlobalHotkey()
    {
        if (Environment.GetEnvironmentVariable("FLOATINGTOOLS_REAL_INPUT") != "1") return;

        WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Controller, null);
            Wire(harness);
            var registry = new ShortcutRegistry();
            // Keys no program is likely to hold; only this test registers them.
            var keys = new ShortcutGesture(Key.F11, ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift);
            Assert.True(registry.TrySet(ShortcutIds.OpenController, keys).Succeeded);
            harness.Coordinator.Shortcuts = registry;
            harness.Coordinator.RefreshGlobalHotkeys();
            DrainDispatcher();

            var panelRun = new NoteRichTextRealInputTests.Run(harness.Panel, new CapturedOutput());
            var toolbarRun = new NoteRichTextRealInputTests.Run(harness.Toolbar, new CapturedOutput());
            var results = new List<string>();
            void Check(string label, bool passed, object? actual) =>
                results.Add($"{(passed ? "PASS" : "FAIL")} {label} ({actual})");
            bool InFront(System.Windows.Window window) => ForegroundWindow() == new WindowInteropHelper(window).Handle;
            void Pump() => Wait(100);
            void Wait(int milliseconds)
            {
                var until = DateTime.UtcNow.AddMilliseconds(milliseconds);
                while (DateTime.UtcNow < until) { DrainDispatcher(); Thread.Sleep(15); }
            }

            Process? other = null;
            try
            {
                Assert.True(panelRun.EnsureForeground(), "the panel could not take the foreground");
                var composer = ControllerComposer(harness);
                composer.Focus();
                Pump();

                panelRun.Chord(RealKey.Escape);
                Wait(600);
                Check("1. Esc closes the panel", harness.ViewModel.PanelState == PanelState.Closed, harness.ViewModel.PanelState);
                Check("2. Windows leaves the toolbar in front", InFront(harness.Toolbar), ForegroundWindow());
                Check("3. the toolbar has the keyboard", harness.Toolbar.IsKeyboardFocusWithin, Keyboard.FocusedElement);
                toolbarRun.Chord(RealKey.Escape);
                Wait(600);
                Check("4. a second Esc reopens it", harness.ViewModel.PanelState == PanelState.ActiveTool && harness.Panel.IsVisible,
                    harness.ViewModel.PanelState);
                Check("5. the panel is in front again", InFront(harness.Panel), ForegroundWindow());

                composer.Focus();
                Pump();
                panelRun.Chord(RealKey.Escape);
                Wait(600);

                other = Process.Start(new ProcessStartInfo("powershell.exe")
                {
                    ArgumentList =
                    {
                        "-NoProfile", "-Command",
                        "Add-Type -AssemblyName System.Windows.Forms; $f = New-Object Windows.Forms.Form; " +
                        "$f.Text = 'FloatingTools test target'; $f.TopMost = $true; [void]$f.ShowDialog()"
                    },
                    UseShellExecute = false,
                    CreateNoWindow = true
                })!;
                var until = DateTime.UtcNow.AddSeconds(15);
                while (DateTime.UtcNow < until && FindTargetWindow(other.Id) == IntPtr.Zero) Wait(100);
                var target = FindTargetWindow(other.Id);
                Assert.True(target != IntPtr.Zero, "the other program's window did not open");
                SetForeground(target);
                Wait(600);
                Check("6. another program is in front", ForegroundWindow() == target, ForegroundWindow());
                Check("7. the toolbar's offer ended with its keyboard", !harness.Toolbar.IsEscapeReopenArmed,
                    harness.Toolbar.IsEscapeReopenArmed);

                if (ForegroundWindow() == target)
                {
                    SendChord(0x11, 0x12, 0x10, 0x7A); // Ctrl, Alt, Shift, F11
                    Wait(1200);
                }

                Check("8. the hotkey opens the Controller", harness.Panel.IsVisible
                    && harness.ViewModel is { PanelState: PanelState.ActiveTool, ActiveTool: ToolId.Controller },
                    harness.ViewModel.PanelState);
                Check("9. the panel takes the foreground from the other program", InFront(harness.Panel), ForegroundWindow());
                Check("10. the composer has the keyboard", ReferenceEquals(Keyboard.FocusedElement, composer), Keyboard.FocusedElement);
                if (InFront(harness.Panel))
                {
                    panelRun.Type("ok");
                    Wait(300);
                }

                Check("11. typing lands in the composer", composer.Text == "ok", composer.Text);

                harness.ToggleApplicationVisibility();
                Wait(600);
                Check("12. the app is hidden", harness.Coordinator.IsApplicationHidden && !harness.Panel.IsVisible,
                    harness.Panel.IsVisible);
                SetForeground(target);
                Wait(600);
                if (ForegroundWindow() == target)
                {
                    SendChord(0x11, 0x12, 0x10, 0x7A);
                    Wait(2000);
                }

                Check("13. the hotkey restores the app", !harness.Coordinator.IsApplicationHidden && harness.Panel.IsVisible,
                    harness.Panel.IsVisible);
                Check("14. and the panel takes the foreground", InFront(harness.Panel), ForegroundWindow());
                Check("15. with the composer focused", ReferenceEquals(Keyboard.FocusedElement, composer), Keyboard.FocusedElement);
            }
            finally
            {
                if (other is { HasExited: false }) other.Kill();
                other?.Dispose();
                results.AddRange(panelRun.Results.Concat(toolbarRun.Results));
                if (Environment.GetEnvironmentVariable("FLOATINGTOOLS_REAL_INPUT_LOG") is { Length: > 0 } log)
                    System.IO.File.WriteAllLines(log, results);
            }

            Assert.False(panelRun.Aborted || toolbarRun.Aborted, "real input was aborted: " + string.Join(" | ", results));
            Assert.DoesNotContain(results, result => !result.StartsWith("PASS", StringComparison.Ordinal));
        });
    }

    private static IntPtr FindTargetWindow(int processId)
    {
        using var process = Process.GetProcessById(processId);
        return process.MainWindowHandle;
    }

    private static void SendChord(params ushort[] keys)
    {
        var inputs = keys.Select(key => new HotkeyInput { Type = 1, Key = key })
            .Concat(keys.Reverse().Select(key => new HotkeyInput { Type = 1, Key = key, Flags = 0x0002 }))
            .ToArray();
        Assert.Equal((uint)inputs.Length, SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<HotkeyInput>()));
    }

    // The keyboard half of INPUT, padded to the size of its mouse half.
    [StructLayout(LayoutKind.Sequential)]
    private struct HotkeyInput
    {
        public uint Type;
        public uint Alignment; // the union starts at offset 8 on x64
        public ushort Key;
        public ushort Scan;
        public uint Flags;
        public uint Time;
        public IntPtr Extra;
        public ulong Padding;
    }

    [DllImport("user32.dll")] private static extern uint SendInput(uint count, HotkeyInput[] inputs, int size);
    [DllImport("user32.dll", EntryPoint = "GetForegroundWindow")] private static extern IntPtr ForegroundWindow();
    [DllImport("user32.dll", EntryPoint = "SetForegroundWindow")] private static extern bool SetForeground(IntPtr window);
}
