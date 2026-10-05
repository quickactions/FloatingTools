using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FloatingTools.App.SharedUi.Direction;

namespace FloatingTools.Tests.SharedUi.Direction;

/// <summary>
/// The opt-in content direction for editable text. Physical sides are measured by
/// rendering through the parent, which is where WPF applies an RTL mirror.
/// </summary>
[Collection(FloatingTools.Tests.WpfResourceCollection.Name)]
public sealed class ContentDirectionTests
{
    private const string Hebrew = "פגישה עם דן";
    private const string English = "Meeting with Dan";

    [Theory]
    [InlineData(Hebrew, FlowDirection.LeftToRight, FlowDirection.RightToLeft)]
    [InlineData(English, FlowDirection.RightToLeft, FlowDirection.LeftToRight)]
    [InlineData("12 שלום", FlowDirection.LeftToRight, FlowDirection.RightToLeft)]
    [InlineData("Windows מאפשר", FlowDirection.RightToLeft, FlowDirection.LeftToRight)]
    [InlineData("", FlowDirection.RightToLeft, FlowDirection.RightToLeft)]
    [InlineData("", FlowDirection.LeftToRight, FlowDirection.LeftToRight)]
    [InlineData("   ", FlowDirection.RightToLeft, FlowDirection.RightToLeft)]
    [InlineData("12345", FlowDirection.RightToLeft, FlowDirection.LeftToRight)]
    [InlineData("...", FlowDirection.RightToLeft, FlowDirection.LeftToRight)]
    [InlineData("https://example.com/page?id=42", FlowDirection.RightToLeft, FlowDirection.LeftToRight)]
    [InlineData("dan@example.com", FlowDirection.RightToLeft, FlowDirection.LeftToRight)]
    public void Resolve_FollowsContentAndUsesTheEmptyDirectionOnlyWhenEmpty(
        string text, FlowDirection emptyDirection, FlowDirection expected) =>
        Assert.Equal(expected, ContentDirection.Resolve(text, emptyDirection));

    [Theory]
    [InlineData(Hebrew, FlowDirection.LeftToRight, InkSide.Right)]
    [InlineData(Hebrew, FlowDirection.RightToLeft, InkSide.Right)]
    [InlineData(English, FlowDirection.LeftToRight, InkSide.Left)]
    [InlineData(English, FlowDirection.RightToLeft, InkSide.Left)]
    [InlineData("12345", FlowDirection.RightToLeft, InkSide.Left)]
    public void Text_SitsOnItsOwnPhysicalSideWhateverTheContainerDirection(
        string text, FlowDirection containerDirection, InkSide expected)
        => WpfTestApplication.Run(() =>
        {
            using var host = Host.Create(containerDirection);
            host.TextBox.Text = text;

            Assert.Equal(expected, TextInkProbe.Side(host.Root, host.TextBox));
        });

    [Theory]
    [InlineData(Hebrew, FlowDirection.LeftToRight, FlowDirection.RightToLeft, InkSide.Right)]
    [InlineData(English, FlowDirection.RightToLeft, FlowDirection.LeftToRight, InkSide.Left)]
    public void TextSetBeforeTheFieldEntersTheTree_KeepsItsDirection(
        string text, FlowDirection containerDirection, FlowDirection expected, InkSide side)
        => WpfTestApplication.Run(() =>
        {
            var textBox = Host.CreateTextBox();
            textBox.Text = text;
            using var host = Host.Create(containerDirection, textBox);

            Assert.Equal(expected, textBox.FlowDirection);
            Assert.Equal(side, TextInkProbe.Side(host.Root, textBox));
        });

    [Theory]
    [InlineData(Hebrew, FlowDirection.RightToLeft, FlowDirection.LeftToRight, InkSide.Right)]
    [InlineData(English, FlowDirection.LeftToRight, FlowDirection.RightToLeft, InkSide.Left)]
    public void ContainerDirectionChange_DoesNotReplaceTheContentDirection(
        string text, FlowDirection initial, FlowDirection changed, InkSide side)
        => WpfTestApplication.Run(() =>
        {
            using var host = Host.Create(initial);
            host.TextBox.Text = text;
            var expected = host.TextBox.FlowDirection;

            host.Root.FlowDirection = changed;

            Assert.Equal(expected, host.TextBox.FlowDirection);
            Assert.Equal(side, TextInkProbe.Side(host.Root, host.TextBox));
        });

    [Fact]
    public void EmptyField_UsesTheEmptyDirectionUntilTextArrivesAndAfterItIsCleared()
        => WpfTestApplication.Run(() =>
        {
            using var host = Host.Create(FlowDirection.LeftToRight);
            var textBox = host.TextBox;
            ContentDirection.SetEmptyFlowDirection(textBox, FlowDirection.RightToLeft);
            Assert.Equal(FlowDirection.RightToLeft, textBox.FlowDirection);

            textBox.Text = English;
            Assert.Equal(FlowDirection.LeftToRight, textBox.FlowDirection);

            // A change of the empty direction does not touch a field that has text.
            ContentDirection.SetEmptyFlowDirection(textBox, FlowDirection.LeftToRight);
            ContentDirection.SetEmptyFlowDirection(textBox, FlowDirection.RightToLeft);
            Assert.Equal(FlowDirection.LeftToRight, textBox.FlowDirection);

            textBox.Clear();
            Assert.Equal(FlowDirection.RightToLeft, textBox.FlowDirection);
            ContentDirection.SetEmptyFlowDirection(textBox, FlowDirection.LeftToRight);
            Assert.Equal(FlowDirection.LeftToRight, textBox.FlowDirection);
        });

    [Fact]
    public void DirectionChangesKeepCaretSelectionAndTheSameTextHost()
        => WpfTestApplication.Run(() =>
        {
            using var host = Host.Create(FlowDirection.LeftToRight);
            var textBox = host.TextBox;
            textBox.Text = "Hello";
            host.Root.UpdateLayout();
            var contentHost = textBox.Template.FindName("PART_ContentHost", textBox);

            // Typing Hebrew at the start makes the first strong letter Hebrew.
            textBox.Select(0, 0);
            textBox.SelectedText = "שלום ";
            Assert.Equal(FlowDirection.RightToLeft, textBox.FlowDirection);
            Assert.Equal("שלום Hello", textBox.Text);
            Assert.Equal(0, textBox.SelectionStart);
            Assert.Equal(5, textBox.SelectionLength);

            textBox.Select(7, 2);
            host.Root.FlowDirection = FlowDirection.RightToLeft;
            Assert.Equal(7, textBox.SelectionStart);
            Assert.Equal(2, textBox.SelectionLength);

            // Deleting the Hebrew prefix flips back; the caret stays where the edit was.
            textBox.Select(0, 5);
            textBox.SelectedText = string.Empty;
            Assert.Equal(FlowDirection.LeftToRight, textBox.FlowDirection);
            Assert.Equal("Hello", textBox.Text);
            Assert.Equal(0, textBox.CaretIndex);
            host.Root.UpdateLayout();
            Assert.Same(contentHost, textBox.Template.FindName("PART_ContentHost", textBox));
        });

    [Fact]
    public void Disabling_StopsFollowingTheText()
        => WpfTestApplication.Run(() =>
        {
            using var host = Host.Create(FlowDirection.LeftToRight);
            var textBox = host.TextBox;
            textBox.Text = Hebrew;
            Assert.Equal(FlowDirection.RightToLeft, textBox.FlowDirection);

            ContentDirection.SetIsEnabled(textBox, false);
            textBox.Text = English;

            Assert.Equal(FlowDirection.RightToLeft, textBox.FlowDirection);
        });

    private sealed class Host : IDisposable
    {
        private readonly Window _window;

        private Host(Window window, Grid root, TextBox textBox)
        {
            _window = window;
            Root = root;
            TextBox = textBox;
        }

        public Grid Root { get; }

        public TextBox TextBox { get; }

        public static TextBox CreateTextBox()
        {
            var textBox = new TextBox
            {
                Width = 300,
                Height = 34,
                FontSize = 16,
                FontFamily = new FontFamily("Segoe UI"),
                BorderThickness = new Thickness(0),
                Background = Brushes.Black,
                Foreground = Brushes.White,
                CaretBrush = Brushes.Black
            };
            ContentDirection.SetIsEnabled(textBox, true);
            return textBox;
        }

        public static Host Create(FlowDirection containerDirection, TextBox? textBox = null)
        {
            textBox ??= CreateTextBox();
            var root = new Grid
            {
                Width = 320,
                Height = 50,
                Background = Brushes.Black,
                FlowDirection = containerDirection
            };
            root.Children.Add(textBox);
            var window = new Window
            {
                Content = root,
                SizeToContent = SizeToContent.WidthAndHeight,
                Left = -10_000,
                Top = -10_000,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStyle = WindowStyle.None
            };
            window.Show();
            return new Host(window, root, textBox);
        }

        public void Dispose() => _window.Close();
    }
}
