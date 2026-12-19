using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Notes.Formatting;
using FloatingTools.App.Services.Operations;
using FloatingTools.App.SharedUi.Controls;
using FloatingTools.App.SharedUi.Direction;
using Markdig;
using Markdig.Extensions.Mathematics;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Block = System.Windows.Documents.Block;
using Inline = System.Windows.Documents.Inline;
using MarkdownTable = Markdig.Extensions.Tables.Table;
using WpfList = System.Windows.Documents.List;
using WpfTable = System.Windows.Documents.Table;
using WpfTableCell = System.Windows.Documents.TableCell;
using WpfTableRow = System.Windows.Documents.TableRow;

namespace FloatingTools.App.Controls.ChatMarkdown;

/// <summary>
/// A Quick Chat answer as formatted text: Markdown (headings, lists, quotes, tables, code with
/// a Copy button, links) with math drawn by the Notes formula renderer. Read only and
/// selectable. Nothing in an answer runs: code is shown, HTML is text, images are not fetched,
/// and a link opens (http/https only) in the browser on click.
/// <para>
/// While an answer streams, only the Markdown blocks whose source changed are rebuilt (usually
/// the last one), so a long answer does not re-render from the start on every update.
/// </para>
/// </summary>
public sealed class ChatMarkdownView : RichTextBox
{
    public const string CodeFontFamily = "Cascadia Mono, Consolas";
    private const int MaximumNesting = 24;

    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePipeTables()
        .UseTaskLists()
        .UseMathematics()
        .UseAutoLinks()
        .UseEmphasisExtras()
        .DisableHtml()
        .Build();

    public static readonly DependencyProperty MarkdownProperty = DependencyProperty.Register(
        nameof(Markdown), typeof(string), typeof(ChatMarkdownView),
        new PropertyMetadata(string.Empty, (d, _) => ((ChatMarkdownView)d).Render()));

    /// <summary>Copies a code block (parameter: its text).</summary>
    public static readonly DependencyProperty CopyCommandProperty = DependencyProperty.Register(
        nameof(CopyCommand), typeof(ICommand), typeof(ChatMarkdownView));

    /// <summary>Context menu: the selection (or the whole answer) into Translation.</summary>
    public static readonly DependencyProperty TranslateCommandProperty = DependencyProperty.Register(
        nameof(TranslateCommand), typeof(ICommand), typeof(ChatMarkdownView));

    /// <summary>Context menu: "Add to Notes" for the selection (or the whole answer) — the note opened last or a new one.</summary>
    public static readonly DependencyProperty NotesDestinationsProperty = DependencyProperty.Register(
        nameof(NotesDestinations), typeof(INotesDestinationProvider), typeof(ChatMarkdownView));

    /// <summary>
    /// False: no menu of its own, so the host's menu shows (the Controller's message menu). Set
    /// here rather than ContextMenu="{x:Null}", which a template cannot apply over the menu the
    /// constructor sets.
    /// </summary>
    public static readonly DependencyProperty ShowsOwnContextMenuProperty = DependencyProperty.Register(
        nameof(ShowsOwnContextMenu), typeof(bool), typeof(ChatMarkdownView),
        new PropertyMetadata(true, (d, e) => ((ChatMarkdownView)d).ContextMenu = (bool)e.NewValue ? new ContextMenu() : null));

    public bool ShowsOwnContextMenu
    {
        get => (bool)GetValue(ShowsOwnContextMenuProperty);
        set => SetValue(ShowsOwnContextMenuProperty, value);
    }

    // The rendered top-level blocks: each Markdown block's kind and source, and what it became.
    private readonly List<(string Key, Block Rendered)> _rendered = [];

    public ChatMarkdownView()
    {
        IsReadOnly = true;
        IsReadOnlyCaretVisible = false;
        IsDocumentEnabled = true; // links and code Copy buttons are clickable
        AcceptsReturn = false;
        BorderThickness = new Thickness(0);
        Background = Brushes.Transparent;
        Padding = new Thickness(0);
        FocusVisualStyle = null;
        IsTabStop = false;
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 14;
        Document = new FlowDocument { PagePadding = new Thickness(0) };
        SetResourceReference(ForegroundProperty, "FloatingToolsBrushForegroundPrimary");
        SetResourceReference(SelectionBrushProperty, "FloatingToolsBrushSelection");
        ContextMenuOpening += OnContextMenuOpening;
        ContextMenu = new ContextMenu();
        // Ctrl+C and the menu's Copy: formulas copy as their source, not as empty space.
        CommandManager.AddPreviewExecutedHandler(this, OnPreviewCopy);
        DataObject.AddCopyingHandler(this, OnCopying);
    }

    public string Markdown
    {
        get => (string)GetValue(MarkdownProperty);
        set => SetValue(MarkdownProperty, value);
    }

    public ICommand? CopyCommand
    {
        get => (ICommand?)GetValue(CopyCommandProperty);
        set => SetValue(CopyCommandProperty, value);
    }

    public ICommand? TranslateCommand
    {
        get => (ICommand?)GetValue(TranslateCommandProperty);
        set => SetValue(TranslateCommandProperty, value);
    }

    public INotesDestinationProvider? NotesDestinations
    {
        get => (INotesDestinationProvider?)GetValue(NotesDestinationsProperty);
        set => SetValue(NotesDestinationsProperty, value);
    }

    /// <summary>Top-level blocks built since creation (for tests: an update rebuilds only what changed).</summary>
    internal int BlocksBuilt { get; private set; }

    /// <summary>The selected text with formulas as their LaTeX source ($…$, $$…$$), or empty.</summary>
    public string SelectedText => Selection.IsEmpty ? string.Empty : ReadSelection().Text;

    /// <summary>The selection in reading order: prose, and formulas as their source.</summary>
    internal ChatSelection ReadSelection() => ChatSelectionText.Read(Selection.Start, Selection.End);

    /// <summary>
    /// The clipboard content for the selection, or null when it holds no formula: plain text
    /// with every formula as its source, and the Notes format so a paste into a note gives
    /// editable formulas. Prose alone is left to the normal copy.
    /// </summary>
    internal DataObject? CreateSelectionData()
    {
        if (Selection.IsEmpty) return null;
        var selection = ReadSelection();
        if (!selection.HasFormulas || selection.Text.Length == 0) return null;
        var data = NoteRichTextEditor.CreateClipboardData(selection.Spans, plainText: selection.ClipboardText);
        AddTableMarkdown(data);
        return data;
    }

    /// <summary>Selected table cells, for Notes to paste as a table; nothing else changes.</summary>
    private void AddTableMarkdown(IDataObject data)
    {
        if (ChatSelectionMarkdown.WithTables(Selection.Start, Selection.End) is { } markdown)
            data.SetData(NoteRichTextEditor.MarkdownClipboardFormat, markdown);
    }

    private void OnPreviewCopy(object sender, ExecutedRoutedEventArgs e)
    {
        if (e.Command != ApplicationCommands.Copy || CreateSelectionData() is not { } data) return;
        e.Handled = true;
        NoteRichTextEditor.ClipboardRetry(() => Clipboard.SetDataObject(data, true));
    }

    private void OnCopying(object sender, DataObjectCopyingEventArgs e)
    {
        // Copy of prose and tables is WPF's own (other programs keep the rich table); Notes'
        // table source rides along.
        if (!e.IsDragDrop)
        {
            AddTableMarkdown(e.DataObject);
            return;
        }

        // Dragging a selection out carries the same text as Copy.
        if (CreateSelectionData() is not { } data) return;
        e.CancelCommand();
        DragDrop.DoDragDrop(this, data, DragDropEffects.Copy);
    }

    private void Render()
    {
        var source = ChatMarkdownText.NormalizeMathDelimiters(Markdown);
        MarkdownDocument parsed;
        try
        {
            parsed = Markdig.Markdown.Parse(source, Pipeline);
        }
        catch (ArgumentException)
        {
            // Nested past Markdig's safety limit: shown as plain text rather than refused.
            ReplaceFrom(0, [("plain:" + source, PlainParagraph(source))]);
            return;
        }

        var blocks = new List<(string Key, Block? Rendered, Markdig.Syntax.Block Source)>();
        foreach (var block in parsed)
        {
            if (block is LinkReferenceDefinitionGroup or BlankLineBlock) continue;
            var start = Math.Clamp(block.Span.Start, 0, source.Length);
            var end = Math.Clamp(block.Span.End + 1, start, source.Length);
            blocks.Add((block.GetType().Name + ":" + source[start..end], null, block));
        }

        // The first block that differs, and everything after it, is rebuilt.
        var same = 0;
        while (same < blocks.Count && same < _rendered.Count
               && string.Equals(blocks[same].Key, _rendered[same].Key, StringComparison.Ordinal))
        {
            same++;
        }

        var rebuilt = new List<(string, Block)>();
        for (var index = same; index < blocks.Count; index++)
        {
            rebuilt.Add((blocks[index].Key, BuildTopLevel(blocks[index].Source)));
        }

        ReplaceFrom(same, rebuilt);
    }

    private void ReplaceFrom(int index, IReadOnlyList<(string Key, Block Rendered)> blocks)
    {
        var document = Document.Blocks;
        while (_rendered.Count > index)
        {
            document.Remove(_rendered[^1].Rendered);
            _rendered.RemoveAt(_rendered.Count - 1);
        }

        foreach (var block in blocks)
        {
            document.Add(block.Rendered);
            _rendered.Add(block);
            BlocksBuilt++;
        }
    }

    // ------------------------------------------------------------------ blocks

    private Block BuildTopLevel(Markdig.Syntax.Block block)
    {
        var built = BuildBlock(block, depth: 0);
        if (!HasOwnMargin(built)) built.Margin = TopLevelMargin(built);
        return built;
    }

    private static bool HasOwnMargin(Block block) =>
        block.ReadLocalValue(Block.MarginProperty) != DependencyProperty.UnsetValue;

    private static Thickness TopLevelMargin(Block block) => block switch
    {
        WpfList => new Thickness(0, 2, 0, 6),
        _ => new Thickness(0, 0, 0, 8)
    };

    private Block BuildBlock(Markdig.Syntax.Block block, int depth)
    {
        if (depth > MaximumNesting) return PlainParagraph(FlatText(block));
        switch (block)
        {
            case MathBlock math:
                return DisplayFormula(string.Join(" ", Lines(math)));
            case HeadingBlock heading:
            {
                var paragraph = InlineParagraph(heading.Inline);
                paragraph.FontWeight = FontWeights.SemiBold;
                paragraph.FontSize = heading.Level switch { 1 => 19, 2 => 17, 3 => 15.5, _ => 14.5 };
                paragraph.Margin = new Thickness(0, 4, 0, 4);
                return paragraph;
            }
            case ParagraphBlock paragraph when DisplayFormulas(paragraph) is { } formulas:
            {
                if (formulas.Count == 1) return DisplayFormula(formulas[0]);
                var section = new Section();
                foreach (var formula in formulas) section.Blocks.Add(DisplayFormula(formula));
                return section;
            }
            case ParagraphBlock paragraph:
                return InlineParagraph(paragraph.Inline);
            case QuoteBlock quote:
            {
                var section = new Section
                {
                    BorderThickness = new Thickness(3, 0, 0, 0),
                    Padding = new Thickness(9, 0, 0, 0),
                    Margin = new Thickness(0, 0, 0, 6)
                };
                section.SetResourceReference(Block.BorderBrushProperty, "FloatingToolsBrushBorderDefault");
                section.SetResourceReference(TextElement.ForegroundProperty, "FloatingToolsBrushForegroundSecondary");
                foreach (var child in quote) AddChild(section.Blocks, child, depth);
                return section;
            }
            case ListBlock list:
                return BuildList(list, depth);
            case MarkdownTable table:
                return BuildTable(table, depth);
            case ThematicBreakBlock:
            {
                var rule = new Border { Height = 1, Margin = new Thickness(0, 4, 0, 4) };
                rule.SetResourceReference(Border.BackgroundProperty, "FloatingToolsBrushBorderDefault");
                return new BlockUIContainer(rule);
            }
            case CodeBlock code: // fenced and indented
                return CodeSection(string.Join("\n", Lines(code)), (code as FencedCodeBlock)?.Info);
            case LeafBlock { Inline: { } inline }:
                return InlineParagraph(inline);
            case LeafBlock leaf:
                return PlainParagraph(string.Join("\n", Lines(leaf)));
            case ContainerBlock container:
            {
                var section = new Section();
                foreach (var child in container) AddChild(section.Blocks, child, depth);
                return section;
            }
            default:
                return PlainParagraph(FlatText(block));
        }
    }

    private void AddChild(BlockCollection blocks, Markdig.Syntax.Block child, int depth)
    {
        if (child is BlankLineBlock or LinkReferenceDefinitionGroup) return;
        var built = BuildBlock(child, depth + 1);
        if (!HasOwnMargin(built)) built.Margin = new Thickness(0, 0, 0, 4);
        blocks.Add(built);
    }

    private Block BuildList(ListBlock list, int depth)
    {
        var result = new WpfList
        {
            MarkerStyle = list.IsOrdered
                ? TextMarkerStyle.Decimal
                : (depth % 3) switch { 0 => TextMarkerStyle.Disc, 1 => TextMarkerStyle.Circle, _ => TextMarkerStyle.Square },
            Padding = new Thickness(20, 0, 0, 0),
            Margin = new Thickness(0, 0, 0, 4)
        };
        if (list.IsOrdered && int.TryParse(list.OrderedStart, NumberStyles.Integer, CultureInfo.InvariantCulture, out var start) && start > 0)
        {
            result.StartIndex = start;
        }

        var direction = MixedTextDirectionResolver.ResolveLine(FlatText(list));
        result.FlowDirection = direction.ToFlowDirection();
        foreach (var item in list.OfType<ListItemBlock>())
        {
            var listItem = new ListItem();
            foreach (var child in item) AddChild(listItem.Blocks, child, depth);
            if (listItem.Blocks.LastBlock is { } last) last.Margin = new Thickness(0, 0, 0, 2);
            result.ListItems.Add(listItem);
        }

        return result;
    }

    private Block BuildTable(MarkdownTable table, int depth)
    {
        var result = new WpfTable { CellSpacing = 0, Margin = new Thickness(0, 0, 0, 8) };
        result.SetResourceReference(WpfTable.BorderBrushProperty, "FloatingToolsBrushBorderDefault");
        result.BorderThickness = new Thickness(1, 1, 0, 0);
        var columns = table.OfType<Markdig.Extensions.Tables.TableRow>().Select(row => row.Count).DefaultIfEmpty(0).Max();
        for (var column = 0; column < columns; column++) result.Columns.Add(new TableColumn());
        var group = new TableRowGroup();
        foreach (var row in table.OfType<Markdig.Extensions.Tables.TableRow>())
        {
            var wpfRow = new WpfTableRow();
            if (row.IsHeader) wpfRow.FontWeight = FontWeights.SemiBold;
            foreach (var cell in row.OfType<Markdig.Extensions.Tables.TableCell>())
            {
                var wpfCell = new WpfTableCell
                {
                    Padding = new Thickness(6, 3, 6, 3),
                    BorderThickness = new Thickness(0, 0, 1, 1)
                };
                wpfCell.SetResourceReference(WpfTableCell.BorderBrushProperty, "FloatingToolsBrushBorderDefault");
                foreach (var child in cell) AddChild(wpfCell.Blocks, child, depth);
                if (wpfCell.Blocks.Count == 0) wpfCell.Blocks.Add(new Paragraph());
                foreach (var cellBlock in wpfCell.Blocks) cellBlock.Margin = new Thickness(0);
                wpfRow.Cells.Add(wpfCell);
            }

            group.Rows.Add(wpfRow);
        }

        result.RowGroups.Add(group);
        result.FlowDirection = MixedTextDirectionResolver.ResolveLine(FlatText(table)).ToFlowDirection();
        return result;
    }

    /// <summary>Code as it was written (left to right, monospace) with its language and a Copy button.</summary>
    private Block CodeSection(string code, string? language)
    {
        var section = new Section
        {
            Padding = new Thickness(8, 4, 8, 6),
            Margin = new Thickness(0, 0, 0, 8),
            FlowDirection = FlowDirection.LeftToRight
        };
        section.SetResourceReference(TextElement.BackgroundProperty, "FloatingToolsBrushSurfaceControl");

        var header = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 2) };
        var copy = new Button
        {
            Content = "Copy",
            FontSize = 11,
            Padding = new Thickness(6, 1, 6, 1),
            Cursor = Cursors.Hand,
            ToolTip = "Copy code",
            CommandParameter = code
        };
        copy.SetResourceReference(StyleProperty, "FloatingToolsSharedActionButtonStyle");
        copy.SetBinding(System.Windows.Controls.Primitives.ButtonBase.CommandProperty,
            new System.Windows.Data.Binding(nameof(CopyCommand)) { Source = this });
        System.Windows.Automation.AutomationProperties.SetName(copy, "Copy code");
        DockPanel.SetDock(copy, Dock.Right);
        header.Children.Add(copy);
        var label = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(language) ? "code" : language.Trim(),
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, "FloatingToolsBrushForegroundMuted");
        header.Children.Add(label);
        section.Blocks.Add(new BlockUIContainer(header) { Margin = new Thickness(0) });

        var text = new Paragraph(new Run(code))
        {
            FontFamily = new FontFamily(CodeFontFamily),
            FontSize = 12.5,
            Margin = new Thickness(0),
            TextAlignment = TextAlignment.Left
        };
        section.Blocks.Add(text);
        return section;
    }

    private static Block DisplayFormula(string latex)
    {
        var view = new FormulaView { Source = latex.Trim(), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 2) };
        view.SetResourceReference(FormulaView.ForegroundProperty, "FloatingToolsBrushForegroundPrimary");
        // A formula WpfMath cannot draw is shown as its source, never lost.
        var fallback = new TextBlock
        {
            Text = "$$" + latex.Trim() + "$$",
            FontFamily = new FontFamily(CodeFontFamily),
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
            FlowDirection = FlowDirection.LeftToRight
        };
        fallback.SetBinding(VisibilityProperty, new System.Windows.Data.Binding(nameof(FormulaView.HasRenderError))
        {
            Source = view,
            Converter = new BooleanToVisibilityConverter()
        });
        var host = new ChatFormulaHost(latex.Trim(), view) { FlowDirection = FlowDirection.LeftToRight };
        host.Children.Add(view);
        host.Children.Add(fallback);
        System.Windows.Automation.AutomationProperties.SetName(host, "Formula: " + latex.Trim());
        return new BlockUIContainer(host);
    }

    private static Paragraph PlainParagraph(string text)
    {
        var paragraph = new Paragraph(new Run(text));
        ApplyDirection(paragraph, text);
        return paragraph;
    }

    private Paragraph InlineParagraph(ContainerInline? inline)
    {
        var paragraph = new Paragraph();
        if (inline is not null) AddInlines(paragraph.Inlines, inline, depth: 0);
        ApplyDirection(paragraph, inline is null ? string.Empty : FlatText(inline));
        return paragraph;
    }

    /// <summary>Hebrew and English: each paragraph reads by the chat rule (first strong letter, or mostly Hebrew).</summary>
    private static void ApplyDirection(Paragraph paragraph, string text)
    {
        var direction = MixedTextDirectionResolver.ResolveLine(text);
        paragraph.FlowDirection = direction.ToFlowDirection();
        paragraph.TextAlignment = direction.ToPhysicalTextAlignment();
    }

    // ------------------------------------------------------------------ inlines

    private void AddInlines(InlineCollection target, ContainerInline container, int depth)
    {
        if (depth > MaximumNesting)
        {
            target.Add(new Run(FlatText(container)));
            return;
        }

        for (var inline = container.FirstChild; inline is not null; inline = inline.NextSibling)
        {
            switch (inline)
            {
                case LiteralInline literal:
                    target.Add(new Run(literal.Content.ToString()));
                    break;
                case EmphasisInline { DelimiterChar: '~' } strike:
                {
                    var span = new Span { TextDecorations = TextDecorations.Strikethrough };
                    AddInlines(span.Inlines, strike, depth + 1);
                    target.Add(span);
                    break;
                }
                case EmphasisInline emphasis:
                {
                    Span span = emphasis.DelimiterCount >= 2 ? new Bold() : new Italic();
                    AddInlines(span.Inlines, emphasis, depth + 1);
                    target.Add(span);
                    break;
                }
                case MathInline math:
                    target.Add(InlineFormula(math.Content.ToString()));
                    break;
                case CodeInline code:
                {
                    var run = new Run(code.Content) { FontFamily = new FontFamily(CodeFontFamily), FontSize = FontSize * 0.9 };
                    run.SetResourceReference(TextElement.BackgroundProperty, "FloatingToolsBrushSurfaceControl");
                    target.Add(run);
                    break;
                }
                case LinkInline { IsImage: true } image:
                {
                    // Images in answers are never downloaded: the description (and link) only.
                    var alt = FlatText(image).Trim();
                    var label = alt.Length > 0 ? $"[Image: {alt}]" : "[Image]";
                    target.Add(NoteLinkPolicy.Normalize(image.Url) is { } url ? Link(url, [new Run(label)]) : new Run(label));
                    break;
                }
                case LinkInline link:
                {
                    if (NoteLinkPolicy.Normalize(link.Url) is { } url)
                    {
                        var hyperlink = Link(url, []);
                        AddInlines(hyperlink.Inlines, link, depth + 1);
                        if (hyperlink.Inlines.Count == 0) hyperlink.Inlines.Add(new Run(url));
                        target.Add(hyperlink);
                    }
                    else
                    {
                        // Not an http(s) link (javascript:, file:, a relative path): plain text.
                        AddInlines(target, link, depth + 1);
                    }

                    break;
                }
                case AutolinkInline autolink:
                    target.Add(!autolink.IsEmail && NoteLinkPolicy.Normalize(autolink.Url) is { } target2
                        ? Link(target2, [new Run(autolink.Url)])
                        : new Run(autolink.Url));
                    break;
                case LineBreakInline:
                    // A single line break in an answer is kept as one (lines of verse, addresses,
                    // a line per language); Markdown would join the lines.
                    target.Add(new LineBreak());
                    break;
                case HtmlEntityInline entity:
                    target.Add(new Run(entity.Transcoded.ToString()));
                    break;
                case TaskList task:
                    target.Add(new Run(task.Checked ? "☑ " : "☐ "));
                    break;
                case ContainerInline other:
                    AddInlines(target, other, depth + 1);
                    break;
                default:
                    target.Add(new Run(inline.ToString() ?? string.Empty));
                    break;
            }
        }
    }

    private Inline InlineFormula(string latex)
    {
        var trimmed = latex.Replace("\r\n", " ", StringComparison.Ordinal).Replace('\n', ' ').Trim();
        if (trimmed.Length == 0) return new Run("$$");
        var element = new InlineFormulaElement(trimmed, null, FontSize);
        return new InlineUIContainer(element) { BaselineAlignment = BaselineAlignment.Baseline };
    }

    private static Hyperlink Link(string url, IEnumerable<Inline> content)
    {
        var hyperlink = new Hyperlink { ToolTip = url, Cursor = Cursors.Hand };
        foreach (var inline in content) hyperlink.Inlines.Add(inline);
        hyperlink.SetResourceReference(TextElement.ForegroundProperty, "FloatingToolsBrushAccent");
        // Opened by the browser only on the user's click; never followed automatically.
        hyperlink.Click += (_, _) => NoteLinks.TryOpen(url);
        return hyperlink;
    }

    // A paragraph that is only display math ($$…$$ with white space between): its formulas.
    private static List<string>? DisplayFormulas(ParagraphBlock paragraph)
    {
        var formulas = new List<string>();
        for (var inline = paragraph.Inline?.FirstChild; inline is not null; inline = inline.NextSibling)
        {
            switch (inline)
            {
                case MathInline { DelimiterCount: >= 2 } math when !string.IsNullOrWhiteSpace(math.Content.ToString()):
                    formulas.Add(math.Content.ToString().Replace("\r\n", " ", StringComparison.Ordinal).Replace('\n', ' '));
                    break;
                case LiteralInline literal when string.IsNullOrWhiteSpace(literal.Content.ToString()):
                case LineBreakInline:
                    break;
                default:
                    return null;
            }
        }

        return formulas.Count > 0 ? formulas : null;
    }

    // ------------------------------------------------------------------ text helpers

    private static IEnumerable<string> Lines(LeafBlock leaf)
    {
        var lines = leaf.Lines;
        for (var index = 0; index < lines.Count; index++) yield return lines.Lines[index].ToString();
    }

    private static string FlatText(Markdig.Syntax.Block block) => block switch
    {
        LeafBlock { Inline: { } inline } => FlatText(inline),
        LeafBlock leaf => string.Join(" ", Lines(leaf)),
        ContainerBlock container => string.Join(" ", container.Select(FlatText)),
        _ => string.Empty
    };

    private static string FlatText(ContainerInline container)
    {
        var builder = new System.Text.StringBuilder();
        Append(container, 0);
        return builder.ToString();

        void Append(ContainerInline parent, int depth)
        {
            if (depth > MaximumNesting) return;
            for (var inline = parent.FirstChild; inline is not null; inline = inline.NextSibling)
            {
                switch (inline)
                {
                    case LiteralInline literal: builder.Append(literal.Content.ToString()); break;
                    case CodeInline code: builder.Append(code.Content); break;
                    case AutolinkInline autolink: builder.Append(autolink.Url); break;
                    case HtmlEntityInline entity: builder.Append(entity.Transcoded.ToString()); break;
                    case LineBreakInline: builder.Append(' '); break;
                    case MathInline: builder.Append(' '); break; // math is neutral for direction
                    case ContainerInline child: Append(child, depth + 1); break;
                }
            }
        }
    }

    // ------------------------------------------------------------------ context menu

    // Without a menu of its own (ShowsOwnContextMenu false) the host's menu shows.
    private void OnContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (ContextMenu is not null) BuildContextMenu();
    }

    /// <summary>The menu for the current selection: offers, never runs, a handoff.</summary>
    internal void BuildContextMenu()
    {
        var menu = ContextMenu!;
        menu.Items.Clear();
        var selection = SelectedText;
        menu.Items.Add(new MenuItem { Header = "Copy", Command = ApplicationCommands.Copy, CommandTarget = this, IsEnabled = selection.Length > 0 });
        AddMenuCommand(menu, selection.Length > 0 ? "Translate selection" : "Translate answer", TranslateCommand, selection.Length > 0 ? selection : Markdown);
        if (NotesDestinations is { } destinations)
        {
            // The two destinations (last opened note, new note), looked up as the menu opens.
            // A selected table goes to Notes as a table, not as tab-separated text. Empty cells
            // have no text but are still a selection, never the whole answer.
            var cells = ChatSelectionMarkdown.WithTables(Selection.Start, Selection.End);
            var content = cells ?? (selection.Length > 0 ? selection : Markdown);
            var notes = new MenuItem { Header = cells is not null || selection.Length > 0 ? "Add selection to Notes" : "Add answer to Notes" };
            NotesDestinationMenu.Fill(notes, destinations.For(content));
            menu.Items.Add(notes);
        }
    }

    private static void AddMenuCommand(ContextMenu menu, string header, ICommand? command, string parameter)
    {
        if (command is null) return;
        menu.Items.Add(new MenuItem { Header = header, Command = command, CommandParameter = parameter });
    }
}
