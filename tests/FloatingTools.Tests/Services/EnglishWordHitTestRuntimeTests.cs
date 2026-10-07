using System.Windows;
using System.Windows.Controls;
using FloatingTools.App.Services;

namespace FloatingTools.Tests.Services;

[Collection(WpfResourceCollection.Name)]
public sealed class EnglishWordHitTestRuntimeTests
{
    [Theory]
    [InlineData("apply", 0)]
    [InlineData("apply", 2)]
    [InlineData("apply", 4)]
    [InlineData("(apply),", 3)]
    [InlineData("don't", 3)]
    [InlineData("well-known", 4)]
    [InlineData("שלום", 1)]
    [InlineData("apply123", 2)]
    public void TextBoxPointerResultMatchesExistingSelectionHelper(string text, int index)
        => WpfTestApplication.Run(() =>
        {
            var box = new TextBox { Text = text, Width = 420, Height = 48 };
            using var window = Show(box);
            var leading = box.GetRectFromCharacterIndex(index);
            var trailing = box.GetRectFromCharacterIndex(index, true);
            var point = new Point((leading.Left + trailing.Left) / 2,
                leading.Top + leading.Height / 2);
            var actualIndex = box.GetCharacterIndexFromPoint(point, snapToText: false);
            var expected = EnglishWordSelectionHelper.TryExtract(text, actualIndex, out var range);

            Assert.Equal(expected, EnglishWordHitTest.TryResolve(box, point, out var resolved));
            if (expected) Assert.Equal(range, resolved);
        });

    [Fact]
    public void RightHalfOfFinalGlyphMatchesDoubleClickResolver()
        => WpfTestApplication.Run(() =>
        {
            var box = new TextBox { Text = "apply", Width = 420, Height = 48 };
            using var window = Show(box);
            var leading = box.GetRectFromCharacterIndex(4);
            var trailing = box.GetRectFromCharacterIndex(4, true);
            var point = new Point(leading.Left + (trailing.Left - leading.Left) * 0.75,
                leading.Top + leading.Height / 2);

            Assert.True(EnglishWordHitTest.TryResolve(box, point, out var resolved));
            Assert.Equal(new EnglishWordSelection(0, 5, "apply"), resolved);
        });

    private static WindowScope Show(TextBox box)
    {
        var window = new Window
        {
            Content = box, Width = 460, Height = 90,
            WindowStyle = WindowStyle.None, ShowInTaskbar = false,
            ShowActivated = false, Left = -10_000, Top = -10_000
        };
        window.Show();
        box.UpdateLayout();
        return new WindowScope(window);
    }

    private sealed class WindowScope(Window window) : IDisposable
    {
        public void Dispose() => window.Close();
    }
}
