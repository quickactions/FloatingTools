using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.SharedUi.Direction;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;
using FloatingTools.Tests.SharedUi.Direction;

namespace FloatingTools.Tests.Views;

/// <summary>
/// The Quick Chat composer previews the direction the first paragraph of the sent
/// message will use, so pressing Send never flips the text.
/// </summary>
[Collection(FloatingTools.Tests.WpfResourceCollection.Name)]
public sealed class QuickChatComposerDirectionRuntimeTests
{
    private const string Approved = "Windows מאפשר צילום מסך מהיר";

    public static TheoryData<string, FlowDirection> Table => new()
    {
        { Approved, FlowDirection.RightToLeft },
        { "Hello world", FlowDirection.LeftToRight },
        { "שלום עולם", FlowDirection.RightToLeft },
        { "Windows שלום", FlowDirection.LeftToRight },
        { "שלום Windows", FlowDirection.RightToLeft },
        { "This has one שלום word", FlowDirection.LeftToRight },
        { "12345", FlowDirection.LeftToRight },
        { "...", FlowDirection.LeftToRight },
        { "", FlowDirection.LeftToRight },
        { "https://example.com", FlowDirection.LeftToRight },
        { "dan@example.com", FlowDirection.LeftToRight },
        { "12 שלום עולם", FlowDirection.RightToLeft },
        { "\nשלום עולם", FlowDirection.RightToLeft },
        { "12345\nHello\nשלום שלום שלום", FlowDirection.LeftToRight },
        { "12345\nWindows מאפשר צילום", FlowDirection.RightToLeft },
        { "Hello\r\nשלום", FlowDirection.LeftToRight },
    };

    [Theory]
    [MemberData(nameof(Table))]
    public void ComposerDirection_EqualsTheSentFirstParagraphDirection(
        string text, FlowDirection expected)
    {
        var sent = new QuickChatMessageViewModel(Message(text));
        var firstSent = sent.Paragraphs.FirstOrDefault(
            paragraph => paragraph.Text.Any(char.IsLetter));

        Assert.Equal(expected, ContentDirection.Resolve(
            text, FlowDirection.LeftToRight, ContentDirectionRule.MixedFirstParagraph));
        // Text with no letter renders with the neutral LTR fallback when sent.
        Assert.Equal(expected, firstSent?.FlowDirection ?? FlowDirection.LeftToRight);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ApprovedExample_ComposerAndSentMessageBothSitOnTheRight(bool topDocked)
        => WpfTestApplication.Run(() =>
        {
            using var fixture = Fixture.Create(topDocked, Approved);
            var composer = fixture.Composer;

            composer.Text = Approved;

            Assert.Equal(FlowDirection.RightToLeft, composer.FlowDirection);
            Assert.Equal(InkSide.Right, TextInkProbe.Side(fixture.View, composer));
            var message = fixture.All<TextBox>().Single(
                box => box.IsReadOnly && box.IsVisible && box.Text == Approved);
            Assert.Equal(composer.FlowDirection, message.FlowDirection);
            Assert.Equal(InkSide.Right, TextInkProbe.Side(fixture.View, message));
        });

    [Theory]
    [InlineData("Hello world", FlowDirection.LeftToRight, InkSide.Left, false)]
    [InlineData("שלום עולם", FlowDirection.RightToLeft, InkSide.Right, false)]
    [InlineData("https://example.com", FlowDirection.LeftToRight, InkSide.Left, true)]
    [InlineData("Hello world", FlowDirection.LeftToRight, InkSide.Left, true)]
    [InlineData("שלום עולם", FlowDirection.RightToLeft, InkSide.Right, true)]
    [InlineData("12345", FlowDirection.LeftToRight, InkSide.Left, true)]
    public void ComposerSideMatchesTheTextInBothDocks(
        string text, FlowDirection direction, InkSide side, bool topDocked)
        => WpfTestApplication.Run(() =>
        {
            using var fixture = Fixture.Create(topDocked);

            fixture.Composer.Text = text;

            Assert.Equal(direction, fixture.Composer.FlowDirection);
            Assert.Equal(side, TextInkProbe.Side(fixture.View, fixture.Composer));
        });

    [Fact]
    public void TypingTheApprovedExampleCharacterByCharacter_FlipsOnceAndNeverBack()
        => WpfTestApplication.Run(() =>
        {
            using var fixture = Fixture.Create(topDocked: false);
            var composer = fixture.Composer;
            var seen = new List<FlowDirection>();

            foreach (var character in Approved)
            {
                composer.Text += character;
                composer.CaretIndex = composer.Text.Length;
                seen.Add(composer.FlowDirection);
            }

            var flips = seen.Zip(seen.Skip(1), (a, b) => a != b).Count(changed => changed);
            Assert.Equal(1, flips);
            Assert.Equal(FlowDirection.LeftToRight, seen[0]);
            Assert.Equal(FlowDirection.RightToLeft, seen[^1]);
        });

    [Fact]
    public void DirectionFlips_KeepTheDraftCaretSelectionAndTheSameControl()
        => WpfTestApplication.Run(() =>
        {
            using var fixture = Fixture.Create(topDocked: false);
            var composer = fixture.Composer;
            composer.Text = "Windows מאפשר";
            fixture.Layout();
            var contentHost = composer.Template.FindName("PART_ContentHost", composer);
            Assert.Equal(FlowDirection.LeftToRight, composer.FlowDirection);

            // One more Hebrew word tips the line to RTL; the draft and control stay.
            composer.Text = "Windows מאפשר צילום";
            composer.Select(2, 3);
            Assert.Equal(FlowDirection.RightToLeft, composer.FlowDirection);
            Assert.Equal(2, composer.SelectionStart);
            Assert.Equal(3, composer.SelectionLength);
            Assert.Equal("Windows מאפשר צילום", fixture.ViewModel.DraftText);

            // Typing at the end moves the caret with the text; no direction change.
            composer.Select(composer.Text.Length, 0);
            composer.SelectedText = " מסך";
            Assert.Equal(FlowDirection.RightToLeft, composer.FlowDirection);
            Assert.Equal("Windows מאפשר צילום מסך", composer.Text);
            Assert.Equal(composer.Text, fixture.ViewModel.DraftText);

            // Removing the words flips back; the selection is preserved by the flip.
            composer.Text = "Windows מאפשר";
            composer.Select(1, 4);
            Assert.Equal(FlowDirection.LeftToRight, composer.FlowDirection);
            Assert.Equal(1, composer.SelectionStart);
            Assert.Equal(4, composer.SelectionLength);
            fixture.Layout();
            Assert.Same(contentHost, composer.Template.FindName("PART_ContentHost", composer));
        });

    private static QuickChatMessage Message(string text) => new()
    {
        Id = Guid.NewGuid(),
        Role = QuickChatMessageRole.User,
        Text = text,
        Status = QuickChatMessageStatus.Completed,
        CreatedAt = DateTimeOffset.UtcNow
    };

    private sealed class Fixture : IDisposable
    {
        private readonly Window _window;

        private Fixture(Window window, QuickChatToolView view, QuickChatViewModel viewModel)
        {
            _window = window;
            View = view;
            ViewModel = viewModel;
        }

        public QuickChatToolView View { get; }

        public QuickChatViewModel ViewModel { get; }

        public TextBox Composer => (TextBox)View.FindName("ComposerTextBox");

        public static Fixture Create(bool topDocked, params string[] sent)
        {
            var viewModel = new QuickChatViewModel(
                new Session(sent.Select(Message).ToArray()), new ImageStore());
            viewModel.InitializeAsync().GetAwaiter().GetResult();
            var view = new QuickChatToolView { DataContext = viewModel };
            view.SetTopDocked(topDocked);
            var window = new Window
            {
                Content = view,
                Width = topDocked ? 720 : 320,
                Height = 520,
                Left = -10_000,
                Top = -10_000,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStyle = WindowStyle.None
            };
            window.Show();
            var fixture = new Fixture(window, view, viewModel);
            fixture.Layout();
            return fixture;
        }

        public void Layout()
        {
            Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });
            _window.UpdateLayout();
        }

        public IEnumerable<T> All<T>()
            where T : DependencyObject => Descendants<T>(View);

        private static IEnumerable<T> Descendants<T>(DependencyObject root)
            where T : DependencyObject
        {
            for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
            {
                var child = VisualTreeHelper.GetChild(root, index);
                if (child is T match)
                {
                    yield return match;
                }

                foreach (var nested in Descendants<T>(child))
                {
                    yield return nested;
                }
            }
        }

        public void Dispose() => _window.Close();
    }

    private sealed class Session(params QuickChatMessage[] messages) : IActiveQuickChatConversation
    {
        public event EventHandler<QuickChatConversationChangedEventArgs>? Changed
        {
            add { }
            remove { }
        }

        public QuickChatConversationState CurrentState { get; } = new() { Messages = [.. messages] };

        public IReadOnlyList<QuickChatMessage> Messages => CurrentState.Messages;

        public string? AdditionalInstructions => null;

        public bool IsGenerating => false;

        public bool IsInitialized { get; private set; }

        public Task InitializeAsync(CancellationToken cancellationToken = default)
        {
            IsInitialized = true;
            return Task.CompletedTask;
        }

        public Task SendAsync(string? text, IReadOnlyList<QuickChatAttachment>? attachments = null,
            CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task RetryAsync(Guid assistantMessageId,
            CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task SetAdditionalInstructionsAsync(string? additionalInstructions,
            CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task DeleteUnsentAttachmentAsync(string assetFileName,
            CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task NewChatAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task PrepareForExitAsync(CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class ImageStore : IQuickChatImageStore
    {
        public Task<ManagedQuickChatImage> ImportFileAsync(string sourcePath,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<ManagedQuickChatImage> ImportBytesAsync(ReadOnlyMemory<byte> imageBytes,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public string GetAbsolutePath(string assetFileName) => assetFileName;

        public IReadOnlyList<string> GetManagedAssetFileNames() => [];

        public Task DeleteAsync(string assetFileName,
            CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
