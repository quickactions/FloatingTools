using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace FloatingTools.Tests.Views;

[Collection(WpfResourceCollection.Name)]
public sealed class WpfTestApplicationFocusIsolationTests
{
    [Fact]
    public void SeparateWpfTestInvocations_DoNotInheritKeyboardFocus()
    {
        Window? window = null;
        TextBox? input = null;
        try
        {
            WpfTestApplication.Run(() =>
            {
                input = new TextBox();
                window = new Window
                {
                    Content = input, Width = 160, Height = 60,
                    Left = -5000, Top = -5000, ShowInTaskbar = false,
                    WindowStyle = WindowStyle.None
                };
                window.Show();
                Assert.True(input.Focus());
                Assert.Same(input, Keyboard.FocusedElement);
            });

            WpfTestApplication.Run(() =>
                Assert.NotSame(input, Keyboard.FocusedElement));
        }
        finally
        {
            WpfTestApplication.Run(() => window?.Close());
        }
    }
}
