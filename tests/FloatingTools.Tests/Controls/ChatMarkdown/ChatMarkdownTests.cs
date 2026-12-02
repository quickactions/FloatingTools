using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using CommunityToolkit.Mvvm.Input;
using System.Windows.Input;
using FloatingTools.App.Controls.ChatMarkdown;
using FloatingTools.App.Services.Operations;
using WpfList = System.Windows.Documents.List;

namespace FloatingTools.Tests.Controls.ChatMarkdown;

/// <summary>
/// Quick Chat answers as Markdown: math delimiters models use, safe links (http(s) only, opened
/// only on click), no HTML, no images fetched, code shown as written with its own Copy, Hebrew and
/// English directions, and streaming updates that rebuild only the blocks that changed.
/// </summary>
[Collection(FloatingTools.Tests.WpfResourceCollection.Name)]
public sealed class ChatMarkdownTests
{
    [Theory]
    [InlineData(@"Area is \(\pi r^2\).", "Area is $\\pi r^2$.")]
    [InlineData("Sum:\n\\[\n\\sum_{i=1}^n i\n\\]\nDone", "Sum:\n$$\n\\sum_{i=1}^n i\n$$\nDone")]
    [InlineData(@"Escaped \\( stays", @"Escaped \\( stays")]
    [InlineData(@"Empty \( \) stays", @"Empty \( \) stays")]
    [InlineData(@"Unclosed \( x", @"Unclosed \( x")]
    public void MathDelimiters_BecomeDollarMath(string markdown, string expected)
    {
        Assert.Equal(expected, ChatMarkdownText.NormalizeMathDelimiters(markdown));
    }

    [Fact]
    public void MathDelimiters_InCode_AreLeftExactlyAsWritten()
    {
        const string markdown = "Use `\\(x\\)` here, and \\(y\\) there.\n```latex\n\\(z\\)\n```\nAfter \\(w\\)";

        Assert.Equal(
            "Use `\\(x\\)` here, and $y$ there.\n```latex\n\\(z\\)\n```\nAfter $w$",
            ChatMarkdownText.NormalizeMathDelimiters(markdown));
    }

    [Fact]
    public void MathDelimiters_TextWithoutThem_IsReturnedUnchanged()
    {
        const string markdown = "Plain $x$ text";

        Assert.Same(markdown, ChatMarkdownText.NormalizeMathDelimiters(markdown));
        Assert.Equal(string.Empty, ChatMarkdownText.NormalizeMathDelimiters(null));
    }

    [Fact]
    public void Structure_HeadingsListsQuotesAndTables_BecomeDocumentBlocks() => Run(view =>
    {
        view.Markdown = "# Title\n\nSome **bold** and *italic*.\n\n- one\n- two\n\n> quoted\n\n| A | B |\n|---|---|\n| 1 | 2 |";

        var blocks = view.Document.Blocks.ToList();
        Assert.Equal(5, blocks.Count);
        var heading = Assert.IsType<Paragraph>(blocks[0]);
        Assert.Equal(FontWeights.SemiBold, heading.FontWeight);
        Assert.Contains(Descendants<Bold>(blocks[1]), _ => true);
        Assert.Contains(Descendants<Italic>(blocks[1]), _ => true);
        Assert.Equal(2, Assert.IsType<WpfList>(blocks[2]).ListItems.Count);
        Assert.IsType<Section>(blocks[3]);
        Assert.IsType<Table>(blocks[4]);
    });

    [Fact]
    public void Links_OnlyHttpBecomeHyperlinks_AndHtmlIsText() => Run(view =>
    {
        view.Markdown = "[site](https://example.com) [bad](javascript:alert(1)) [file](file:///C:/x) <b>raw</b>";

        var hyperlinks = Descendants<Hyperlink>(view.Document).ToList();
        var link = Assert.Single(hyperlinks);
        Assert.Equal("https://example.com/", link.ToolTip?.ToString()?.TrimEnd('/') + "/");
        Assert.Null(link.NavigateUri); // opened by the click handler only, never navigated by WPF
        var text = new TextRange(view.Document.ContentStart, view.Document.ContentEnd).Text;
        Assert.Contains("bad", text);
        Assert.Contains("<b>raw</b>", text);
        Assert.DoesNotContain(Descendants<Bold>(view.Document), _ => true);
    });

    [Fact]
    public void Images_AreNeverLoaded_OnlyDescribed() => Run(view =>
    {
        view.Markdown = "![a chart](https://example.com/chart.png)";

        Assert.DoesNotContain(Descendants<InlineUIContainer>(view.Document), container => container.Child is Image);
        var text = new TextRange(view.Document.ContentStart, view.Document.ContentEnd).Text;
        Assert.Contains("[Image: a chart]", text);
    });

    [Fact]
    public void Code_IsShownAsWritten_LeftToRight_WithItsOwnCopy() => Run(view =>
    {
        string? copied = null;
        view.CopyCommand = new RelayCommand<string>(text => copied = text);
        view.Markdown = "שלום\n\n```python\nprint(\"hi\")  # $x$ **not bold**\n```";

        var code = Assert.IsType<Section>(view.Document.Blocks.LastBlock);
        Assert.Equal(FlowDirection.LeftToRight, code.FlowDirection);
        var codeText = new TextRange(code.ContentStart, code.ContentEnd).Text;
        Assert.Contains("print(\"hi\")  # $x$ **not bold**", codeText);
        Assert.DoesNotContain(Descendants<Bold>(code), _ => true);
        var header = Assert.IsType<BlockUIContainer>(code.Blocks.FirstBlock);
        var copy = FindVisual<Button>(header.Child).Single();
        Assert.Equal("Copy code", System.Windows.Automation.AutomationProperties.GetName(copy));
        Assert.Contains(FindVisual<TextBlock>(header.Child), label => label.Text == "python");
        copy.Command.Execute(copy.CommandParameter);
        Assert.Equal("print(\"hi\")  # $x$ **not bold**", copied);
    });

    [Fact]
    public void Directions_HebrewEnglishAndHebrewDominantLines() => Run(view =>
    {
        view.Markdown = "שלום עולם\n\nHello world\n\nWindows מאפשר צילום מסך מהיר בעברית";

        var paragraphs = view.Document.Blocks.Cast<Paragraph>().ToList();
        Assert.Equal(FlowDirection.RightToLeft, paragraphs[0].FlowDirection);
        Assert.Equal(FlowDirection.LeftToRight, paragraphs[1].FlowDirection);
        Assert.Equal(FlowDirection.RightToLeft, paragraphs[2].FlowDirection);
    });

    [Fact]
    public void ASingleLineBreak_IsKept() => Run(view =>
    {
        view.Markdown = "first line\nsecond line";

        var paragraph = Assert.IsType<Paragraph>(Assert.Single(view.Document.Blocks));
        Assert.Contains(paragraph.Inlines, inline => inline is LineBreak);
    });

    [Fact]
    public void Math_InlineAndDisplay_AreFormulas() => Run(view =>
    {
        view.Markdown = "Inline \\(a^2\\) here.\n\n$$\\frac{1}{2}$$";

        Assert.Contains(Descendants<InlineUIContainer>(view.Document), _ => true);
        var display = Assert.IsType<BlockUIContainer>(view.Document.Blocks.LastBlock);
        Assert.Equal("Formula: \\frac{1}{2}", System.Windows.Automation.AutomationProperties.GetName(display.Child));
    });

    [Fact]
    public void Streaming_RebuildsOnlyTheChangedAndNewBlocks() => Run(view =>
    {
        view.Markdown = "First paragraph.\n\nSecond paragraph.";
        var first = view.Document.Blocks.FirstBlock;
        Assert.Equal(2, view.BlocksBuilt);

        view.Markdown = "First paragraph.\n\nSecond paragraph, longer.";
        Assert.Equal(3, view.BlocksBuilt);
        Assert.Same(first, view.Document.Blocks.FirstBlock);

        view.Markdown = "First paragraph.\n\nSecond paragraph, longer.\n\n- a list";
        Assert.Equal(4, view.BlocksBuilt); // only the new list block
        Assert.Same(first, view.Document.Blocks.FirstBlock);
        Assert.Equal(3, view.Document.Blocks.Count);

        view.Markdown = string.Empty;
        Assert.Empty(view.Document.Blocks);
    });

    [Fact]
    public void DeepNesting_IsShownNotRefused() => Run(view =>
    {
        view.Markdown = new string('>', 200) + " deep";

        var text = new TextRange(view.Document.ContentStart, view.Document.ContentEnd).Text;
        Assert.Contains("deep", text);
    });

    [Fact]
    public void TheContextMenu_OffersTranslateAndAddToNotes_ForTheAnswer_WithoutRunningThem() => Run(view =>
    {
        var translated = new List<string>();
        var notes = new RecordingDestinations(new NoteHandoffTarget(Guid.NewGuid(), "Shopping_list"));
        view.TranslateCommand = new RelayCommand<string>(text => translated.Add(text!));
        view.NotesDestinations = notes;
        view.Markdown = "An answer";

        view.BuildContextMenu();
        var items = view.ContextMenu!.Items.Cast<MenuItem>().ToList();

        Assert.Equal(["Copy", "Translate answer", "Add answer to Notes"], items.Select(item => (string)item.Header));
        Assert.False(items[0].IsEnabled); // nothing selected
        Assert.Equal("An answer", items[1].CommandParameter);
        var destinations = items[2].Items.Cast<MenuItem>().ToList();
        Assert.Equal(["Add to “Shopping__list”", "New note"], destinations.Select(item => (string)item.Header)); // "_" is not an access key
        Assert.All(destinations, item => Assert.True(item.IsEnabled));
        Assert.Equal(["An answer"], notes.Texts);
        Assert.Empty(notes.Added);           // nothing runs until a destination is chosen
        Assert.Empty(translated);

        destinations[0].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal([notes.Last!.Id], notes.Added);
        destinations[1].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal([notes.Last.Id, (Guid?)null], notes.Added);
    });

    [Fact]
    public void WithoutASavedNote_TheLastNoteChoiceIsDisabled() => Run(view =>
    {
        view.NotesDestinations = new RecordingDestinations(null);
        view.Markdown = "An answer";

        view.BuildContextMenu();
        var destinations = view.ContextMenu!.Items.Cast<MenuItem>().Last().Items.Cast<MenuItem>().ToList();

        Assert.Equal("Last opened note", destinations[0].Header);
        Assert.False(destinations[0].IsEnabled);
        Assert.True(destinations[1].IsEnabled);
    });

    // ------------------------------------------------------------------ formulas as models write them

    [Theory]
    [InlineData("\\[\n\\int \\frac{1}{x}\\,dx = \\ln|x| + C,\\ x \\neq 0\n\\]")]
    [InlineData("$$\\int \\frac{dx}{x\\ln x} = \\ln\\left|\\ln x\\right| + C, \\qquad x>0,\\ x\\neq 1$$")]
    [InlineData("$$\n\\int \\frac{1}{x}\\, dx = \\ln\\lvert x\\rvert + C \\quad (x \\neq 0)\n$$")]
    [InlineData("\\[ \\log_a x = \\frac{\\ln x}{\\ln a},\\quad a>0,\\; a\\neq 1 \\]")]
    public void DisplayFormulas_WithSpacingAndConditions_AreDrawn(string markdown) => Run(view =>
    {
        view.Markdown = "Before.\n\n" + markdown + "\n\nAfter.";
        view.UpdateLayout();

        var host = Assert.Single(Descendants<BlockUIContainer>(view.Document).Select(container => container.Child).OfType<ChatFormulaHost>());
        Assert.True(host.IsRendered, host.Latex);
        Assert.False(host.View.HasRenderError);
    });

    [Fact]
    public void AFormulaThatCannotBeDrawn_IsShownAsItsSource() => Run(view =>
    {
        view.Markdown = "$$\\mathbb{R}^n$$";
        view.UpdateLayout();

        var host = Assert.IsType<ChatFormulaHost>(Assert.IsType<BlockUIContainer>(view.Document.Blocks.FirstBlock).Child);
        Assert.False(host.IsRendered);
        var fallback = host.Children.OfType<TextBlock>().Single();
        Assert.Equal(Visibility.Visible, fallback.Visibility);
        Assert.Equal("$$\\mathbb{R}^n$$", fallback.Text);
    });

    // ------------------------------------------------------------------ copying

    [Fact]
    public void CopyingASelection_GivesFormulasAsTheirSource_InReadingOrder() => Run(view =>
    {
        view.Markdown = "Area is \\(\\pi r^2\\) here.\n\n\\[\n\\int \\frac{1}{x}\\,dx = \\ln|x| + C,\\ x \\neq 0\n\\]\n\n- one $a$\n- two\n\nשטח המעגל הוא $\\pi r^2$ בדיוק.";
        view.UpdateLayout();
        view.SelectAll();

        var selection = view.ReadSelection();

        Assert.True(selection.HasFormulas);
        Assert.Equal(
            "Area is $\\pi r^2$ here.\n$$\\int \\frac{1}{x}\\,dx = \\ln|x| + C,\\ x \\neq 0$$\n- one $a$\n- two\nשטח המעגל הוא $\\pi r^2$ בדיוק.",
            selection.Text);
        Assert.Equal(view.SelectedText, selection.Text);
        Assert.Equal(
            ["\\pi r^2", "\\int \\frac{1}{x}\\,dx = \\ln|x| + C,\\ x \\neq 0", "a", "\\pi r^2"],
            selection.Spans.OfType<FloatingTools.App.Notes.MathInput.InlineFormulaSpan>().Select(span => span.Latex));
    });

    [Fact]
    public void TheClipboardData_HasPlainTextForOtherApps_AndFormulasForNotes() => Run(view =>
    {
        view.Markdown = "First $x^2$.\n\n$$\\frac{a}{b}$$\n\n$$\\mathbb{R}$$";
        view.UpdateLayout();
        view.SelectAll();

        var data = view.CreateSelectionData();

        Assert.NotNull(data);
        Assert.Equal("First $x^2$.\r\n$$\\frac{a}{b}$$\r\n$$\\mathbb{R}$$", data.GetData(DataFormats.UnicodeText));
        var (spans, _) = FloatingTools.App.Controls.NoteRichText.NoteRichTextEditor.ReadClipboard(data)!.Value;
        Assert.Equal(["x^2", "\\frac{a}{b}"], spans.OfType<FloatingTools.App.Notes.MathInput.InlineFormulaSpan>().Select(span => span.Latex));
        // A formula Notes cannot draw either arrives as its source text, not as a broken formula.
        Assert.EndsWith("$$\\mathbb{R}$$", Assert.IsType<FloatingTools.App.Notes.MathInput.InlineTextSpan>(spans[^1]).Text);
    });

    [Fact]
    public void ProseOnly_IsLeftToTheNormalCopy() => Run(view =>
    {
        view.Markdown = "Just **words**.";
        view.SelectAll();

        Assert.Null(view.CreateSelectionData());
        Assert.Equal("Just words.", view.SelectedText);
    });

    [Fact]
    public void CtrlC_OnAFormulaSelection_PutsItsSourceOnTheClipboard() => Run(view =>
    {
        view.Markdown = "Before\n\n$$x \\neq 0$$\n\nAfter $y$";
        view.UpdateLayout();
        view.SelectAll();

        ApplicationCommands.Copy.Execute(null, view);

        Assert.Equal("Before\r\n$$x \\neq 0$$\r\nAfter $y$",
            FloatingTools.Tests.Controls.NoteRichText.NoteRichTextEditorTests.Retry(Clipboard.GetText));
    });

    private sealed class RecordingDestinations(NoteHandoffTarget? last) : INotesDestinationProvider
    {
        public NoteHandoffTarget? Last { get; } = last;
        public List<string> Texts { get; } = [];
        public List<Guid?> Added { get; } = [];

        public INotesDestinationSource For(string text)
        {
            Texts.Add(text);
            return new Source(this);
        }

        private sealed class Source(RecordingDestinations owner) : INotesDestinationSource
        {
            public NoteHandoffTarget? LastOpenedNote => owner.Last;

            public Task AddToNotesAsync(Guid? appendTo)
            {
                owner.Added.Add(appendTo);
                return Task.CompletedTask;
            }
        }
    }

    private static void Run(Action<ChatMarkdownView> test) => WpfTestApplication.Run(() =>
    {
        var view = new ChatMarkdownView { Width = 320 };
        var window = new Window
        {
            Content = view,
            Width = 360,
            Height = 600,
            Left = -10_000,
            Top = -10_000,
            ShowInTaskbar = false,
            ShowActivated = false,
            WindowStyle = WindowStyle.None
        };
        try
        {
            window.Show();
            test(view);
        }
        finally
        {
            window.Close();
        }
    });

    private static IEnumerable<T> Descendants<T>(object root) where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren((DependencyObject)root).OfType<DependencyObject>())
        {
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    private static IEnumerable<T> FindVisual<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is T match) yield return match;
            foreach (var nested in FindVisual<T>(child)) yield return nested;
        }
    }

}
