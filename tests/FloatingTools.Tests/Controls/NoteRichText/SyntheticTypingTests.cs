using System.Runtime.InteropServices;
using System.Windows.Input;

namespace FloatingTools.Tests.Controls.NoteRichText;

/// <summary>
/// The two ways the machine used to change what a typing test typed: a held Ctrl or Alt
/// swallowed the spaces, and a keystroke a second late split the typing undo step.
/// </summary>
public sealed class SyntheticTypingTests
{
    [DllImport("user32.dll")] private static extern bool GetKeyboardState(byte[] state);
    [DllImport("user32.dll")] private static extern bool SetKeyboardState(byte[] state);

    [Theory]
    [InlineData(0x11)] // Ctrl
    [InlineData(0x12)] // Alt
    public void AModifierHeldWhileTheTestRuns_LosesNoSpace(int virtualKey) => WpfTestApplication.Run(() =>
    {
        using var host = new RichEditorHost("");
        var original = new byte[256];
        Assert.True(GetKeyboardState(original));
        try
        {
            var held = (byte[])original.Clone();
            held[virtualKey] = 0x80; // this thread's view of the keyboard only
            Assert.True(SetKeyboardState(held));

            host.Type("im writing ");

            Assert.Equal("im writing ", host.Block.Text);
        }
        finally
        {
            SetKeyboardState(original);
        }
    });

    [Fact]
    public void ASlowKeystroke_DoesNotSplitTheTypedUndoStep() => WpfTestApplication.Run(() =>
    {
        using var host = new RichEditorHost("");
        host.Type("אנ");
        Thread.Sleep(1100);
        host.Type("י");

        host.Execute(ApplicationCommands.Undo);

        Assert.Equal("", host.Block.Text);
    });
}
