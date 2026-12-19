using System.ComponentModel;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Threading;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Formatting;
using FloatingTools.App.Notes.MathInput;
using FloatingTools.App.SharedUi.Direction;
using FloatingTools.App.SharedUi.Text;

namespace FloatingTools.App.Controls.NoteRichText;

/// <summary>
/// The rich text editor for a TextNoteBlock: one RichTextBox showing the block's prose
/// with its inline formulas rendered, editing the prose around them.
///
/// The FlowDocument is only a view. TextNoteBlock.Text + MathInputs + MathEscapes stay
/// the source of truth: the document is built from them (<see cref="InlineMathText.Parse"/>)
/// and every edit is written back through <see cref="InlineMathText.Serialize"/>. All
/// positions it exposes are saved-text offsets (<see cref="INoteTextEditor"/>).
///
/// N5 formatting follows the same rule: the block's formatting (<see cref="TextFormatting"/>,
/// in content units) is the truth and the Runs only show it. Every edit is located in the
/// content (declared by the editor's own operations, otherwise inferred from the content and
/// the caret), the formatting is moved through it by <see cref="TextFormattingEdits"/>, and the
/// paragraphs it touched are then made to show exactly that formatting: what RichTextBox
/// happened to give the typed text never decides.
///
/// Native RichTextBox undo and clipboard cannot keep embedded formulas, so history is
/// the app's grouped text history over the saved form, and Copy/Cut/Paste/drop are its own.
/// </summary>
public sealed partial class NoteRichTextEditor : RichTextBox, INoteTextEditor
{
    /// <summary>
    /// Private clipboard format: JSON of the content (text, inputs, escapes) and, since N5,
    /// its "formatting" (older builds ignore that property and keep text and formulas).
    /// </summary>
    public const string ClipboardFormat = "FloatingTools.Notes.InlineText.v1";

    /// <summary>
    /// The Markdown behind what Quick Chat copied, so a table pastes into a note as a table.
    /// Plain text on the clipboard stays what it always was.
    /// </summary>
    public const string MarkdownClipboardFormat = "FloatingTools.Notes.Markdown.v1";

    private const char HistorySeparator = '\u001F';
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly GroupedTextUndoController _history;
    private TextNoteBlock? _block;
    private NoteRichTextMap? _map;
    private InlineMathContent? _mapContent; // the _content that _map was read against
    private InlineMathContent _content = new(string.Empty, []);
    private TextFormatting _formatting = TextFormatting.Empty;
    private NoteTextFormatting? _storedFormatting; // what the block held when last loaded or written
    private TextUnits? _units;
    private InlineMathContent? _unitsContent; // the content _units describe
    private DeclaredEdit? _declaredEdit;
    private string _lineBreak = "\r\n";
    private int _applying;
    private bool _writing;
    private bool _composing;
    private bool _rebuildAfterComposition;
    private bool _reconcileAfterComposition;
    private bool _listening;
    private bool _holdingPage;
    private int _holdGeneration;

    public NoteRichTextEditor()
    {
        IsDocumentEnabled = false;
        AcceptsReturn = true;
        AcceptsTab = true;
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        Document = new FlowDocument { PagePadding = new Thickness(0) };
        SpellCheck.SetIsEnabled(this, false);
        _history = new GroupedTextUndoController(new HistoryTarget(this));

        CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy, (_, e) => { CopySelection(); e.Handled = true; },
            (_, e) => { e.CanExecute = !Selection.IsEmpty; e.Handled = true; }));
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Cut, (_, e) => { CutSelection(); e.Handled = true; },
            (_, e) => { e.CanExecute = !Selection.IsEmpty && !IsReadOnly; e.Handled = true; }));
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Paste, (_, e) => { PasteClipboard(); e.Handled = true; },
            (_, e) => { e.CanExecute = !IsReadOnly && Clipboard.ContainsText(); e.Handled = true; }));
        // RichTextBox's own formatting commands never touch the document: Notes formatting goes
        // through the block's formatting model. Ctrl+B and Ctrl+I run its operations (see
        // InitializeFormattingToolbar); the other formatting shortcuts do nothing.
        foreach (var command in new ICommand[]
                 {
                     EditingCommands.ToggleUnderline,
                     EditingCommands.ToggleSubscript, EditingCommands.ToggleSuperscript, EditingCommands.IncreaseFontSize,
                     EditingCommands.DecreaseFontSize, EditingCommands.AlignLeft, EditingCommands.AlignCenter,
                     EditingCommands.AlignRight, EditingCommands.AlignJustify, EditingCommands.ToggleBullets,
                     EditingCommands.ToggleNumbering, EditingCommands.IncreaseIndentation, EditingCommands.DecreaseIndentation,
                 })
        {
            CommandBindings.Add(new CommandBinding(command, (_, e) => e.Handled = true, (_, e) => { e.CanExecute = false; e.Handled = true; }));
        }

        DataObject.AddPastingHandler(this, OnPasting);
        DataObject.AddCopyingHandler(this, OnCopying);
        TextCompositionManager.AddPreviewTextInputStartHandler(this, (_, _) => _composing = true);
        TextCompositionManager.AddPreviewTextInputUpdateHandler(this, (_, _) => _composing = true);
        // RichTextBox marks TextInput handled: listen to handled events too.
        AddHandler(TextCompositionManager.TextInputEvent, new TextCompositionEventHandler((_, _) => EndComposition()), true);
        PreviewTextInput += (_, e) => NoteTypedText(e);
        PreviewKeyDown += OnEditorPreviewKeyDown;
        AddHandler(RequestBringIntoViewEvent, new RequestBringIntoViewEventHandler(OnEditorRequestBringIntoView));
        SelectionChanged += (_, _) =>
        {
            UpdateFormulaHighlight();
            ForgetPendingStyleIfMoved();
        };
        DataContextChanged += (_, e) => Attach(e.NewValue as TextNoteBlock);
        InitializeFormulaEditing();
        InitializeFormattingToolbar();
        // A hidden editor stops listening; shown again, it reloads only if the block changed.
        Unloaded += (_, _) =>
        {
            ClearSearchMatches(); // a find in note shows matches only on editors on screen
            _history.CloseGroup();
            if (_block is not null) _block.PropertyChanged -= OnBlockPropertyChanged;
            _listening = false;
        };
        Loaded += (_, _) =>
        {
            if (_block is null || _listening) return;
            _block.PropertyChanged += OnBlockPropertyChanged;
            _listening = true;
            if (!IsCurrent(_block))
            {
                LoadFromBlock(keepSelection: false);
                _history.Reset();
            }
        };
    }

    private void OnEditorRequestBringIntoView(object sender, RequestBringIntoViewEventArgs e)
    {
        // While the Formula Inspector edits one of this editor's formulas, nothing in the
        // editor moves the Notes page: the keyboard is in the Inspector, and a request from
        // inside the RichTextBox then resolves to its origin (a whole-block jump).
        if (EditingFormula is not null)
        {
            e.Handled = true;
            return;
        }

        // The caret asks to be shown; only a focused editor's caret may move the Notes page,
        // and never during a rebuild. Explicit BringIntoView calls on the editor still pass.
        if (!ReferenceEquals(e.TargetObject, this) && (_holdingPage || !IsKeyboardFocusWithin)) e.Handled = true;
    }

    /// <summary>The grouped history (tests and the Notes view's shortcut routing).</summary>
    internal GroupedTextUndoController History => _history;

    internal bool IsComposing => _composing;

    // Offsets are those of _content: the stored text while the document still means it.
    private NoteRichTextMap Map
    {
        get
        {
            if (_map is not null && ReferenceEquals(_mapContent, _content)) return _map;
            _mapContent = _content;
            _map = NoteRichTextMap.Read(Document, _lineBreak, _content);
            return _map;
        }
    }

    /// <summary>The formatting units of the current content (built when first needed).</summary>
    internal TextUnits Units => UnitsOf(_content);

    private TextUnits UnitsOf(InlineMathContent content)
    {
        if (_units is not null && ReferenceEquals(_unitsContent, content)) return _units;
        _units = ReferenceEquals(content, _mapContent) && _map is not null
            ? _map.Units.Units
            : TextUnits.From(InlineMathText.Parse(content.Text, content.Inputs, content.Escapes));
        _unitsContent = content;
        return _units;
    }

    // ------------------------------------------------------------------ INoteTextEditor

    public string Text => _content.Text;
    public IReadOnlyList<InlineMathInput> MathInputs => _content.Inputs;
    public bool MathEscapes => _content.Escapes;

    public int CaretIndex
    {
        get => Map.OffsetOf(CaretPosition);
        set => CaretPosition = Map.PointerAt(Math.Clamp(value, 0, Text.Length), Document);
    }

    public int SelectionStart => Map.OffsetOf(Selection.Start);

    public int SelectionLength => Map.OffsetOf(Selection.End) - Map.OffsetOf(Selection.Start);

    public void Select(int start, int length)
    {
        var from = Math.Clamp(start, 0, Text.Length);
        var to = Math.Clamp(start + length, from, Text.Length);
        Selection.Select(Map.PointerAt(from, Document), Map.PointerAt(to, Document));
    }

    public int GetCharacterIndexFromPoint(Point point, bool snapToText) =>
        GetPositionFromPoint(point, snapToText) is { } position ? Map.OffsetOf(position) : -1;

    // As TextBox: the leading or trailing edge of the character (or formula) at charIndex,
    // so both edges are on that character's line.
    public Rect GetRectFromCharacterIndex(int charIndex, bool trailingEdge)
    {
        var index = Math.Clamp(charIndex, 0, Text.Length);
        var position = Map.PointerAt(index, Document);
        if (!trailingEdge) return position.GetCharacterRect(LogicalDirection.Forward);
        if (index == Text.Length) return position.GetCharacterRect(LogicalDirection.Backward);
        var next = position.GetNextInsertionPosition(LogicalDirection.Forward);
        return next is not null && next.Paragraph == position.Paragraph
            ? next.GetCharacterRect(LogicalDirection.Backward)
            : position.GetCharacterRect(LogicalDirection.Forward);
    }

    public int GetLineStartIndex(int charIndex)
    {
        var position = Map.PointerAt(Math.Clamp(charIndex, 0, Text.Length), Document);
        return Map.OffsetOf(position.GetLineStartPosition(0) ?? position);
    }

    public void CloseHistoryGroup() => _history.CloseGroup();

    public void ResetHistory() => _history.Reset();

    /// <summary>The saved spans of the whole block (for tests and diagnostics).</summary>
    internal IReadOnlyList<InlineMathSpan> Spans => Map.Spans;

    internal IEnumerable<InlineFormulaElement> FormulaElements =>
        Document.Blocks.OfType<Paragraph>().SelectMany(paragraph => paragraph.Inlines.OfType<InlineUIContainer>())
            .Select(container => container.Child).OfType<InlineFormulaElement>();

    // ------------------------------------------------------------------ the block

    private void Attach(TextNoteBlock? block)
    {
        if (ReferenceEquals(block, _block)) return;
        if (_block is not null && _listening) _block.PropertyChanged -= OnBlockPropertyChanged;
        _listening = false;
        _block = block;
        _pendingStyle = null;
        if (block is null)
        {
            _storedFormatting = null;
            Load([], TextFormatting.Empty);
            _history.Reset();
            return;
        }

        block.PropertyChanged += OnBlockPropertyChanged;
        _listening = true;
        LoadFromBlock(keepSelection: false);
        _history.Reset();
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        // Formulas that follow the font size (no FormulaBaseFontSize) are redrawn in place.
        if (e.Property == FontSizeProperty && double.IsNaN(FormulaBaseFontSize)) RescaleFormulas();
        // Explicit fonts fall back to the editor's own family.
        if (e.Property == FontFamilyProperty && _formatting.Marks.Count > 0) RenderAllFormatting(holdPage: true);
        // A note that became read-only has nothing to format.
        if (e.Property == IsReadOnlyProperty && _toolbarReady) NotifyFormattingToolbar();
    }

    private void OnBlockPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_writing || e.PropertyName is not (nameof(TextNoteBlock.Text) or nameof(TextNoteBlock.Formatting))
            || _block is not { } block) return;
        if (IsCurrent(block)) return;
        if (_composing)
        {
            // Never rebuild under an IME composition: the composed text would be lost.
            _rebuildAfterComposition = true;
            return;
        }

        // Written by someone else (structural undo, a join, migration): show it.
        LoadFromBlock(keepSelection: true);
        _history.Reset();
    }

    private bool IsCurrent(TextNoteBlock block) =>
        block.Text == _content.Text && block.MathEscapes == _content.Escapes
        && (block.MathInputs ?? []).SequenceEqual(_content.Inputs)
        && ReferenceEquals(block.Formatting, _storedFormatting);

    private void EndComposition()
    {
        _composing = false;
        if (_reconcileAfterComposition)
        {
            _reconcileAfterComposition = false;
            if (!_rebuildAfterComposition) RenderAllFormatting(holdPage: false);
        }

        if (!_rebuildAfterComposition || _block is not { } block) return;
        _rebuildAfterComposition = false;
        if (!IsCurrent(block))
        {
            LoadFromBlock(keepSelection: true);
            _history.Reset();
        }
    }

    private void LoadFromBlock(bool keepSelection)
    {
        var block = _block!;
        var (start, length) = keepSelection ? (SelectionStart, SelectionLength) : (0, 0);
        _lineBreak = NoteRichTextDocumentBuilder.LineBreakFor(block.Text);
        var spans = InlineMathText.Parse(block.Text, block.MathInputs, block.MathEscapes);
        // Formatting written for other text (stale) or by a newer build (opaque) is not shown.
        var formatting = block.Formatting is { } stored && stored.Describes(block.Text, block.MathEscapes)
            ? stored.ToFormatting(TextUnits.From(spans))
            : TextFormatting.Empty;
        _storedFormatting = block.Formatting;
        _pendingStyle = null;
        Load(spans, formatting);
        // Keep the stored text exactly as it is until the user edits it.
        _content = new InlineMathContent(block.Text, block.MathInputs?.ToList() ?? [], block.MathEscapes);
        // The caret stays at its saved offset, focused or not, so it never lands at the end.
        if (keepSelection) Select(start, length);
    }

    private void Load(IReadOnlyList<InlineMathSpan> spans, TextFormatting formatting)
    {
        // A rebuild (undo, an outside write) replaces every formula: an open Inspector's draft
        // has nothing left to apply to, and the saved formula is unchanged.
        if (EditingFormula is not null) FormulaInspector.Cancel(refocus: false);
        _pendingBoundaries.Clear();
        _declaredEdit = null;
        HoldPageUntilLayout();
        _applying++;
        try
        {
            // A reload (structural undo, an outside write) reuses this editor's formula
            // elements, so no formula is drawn twice; the render cache cannot promise that
            // for a note with more formulas than it holds.
            var reusable = new Dictionary<(string Latex, InlineMathInput? Input), Queue<InlineFormulaElement>>();
            foreach (var element in FormulaElements)
            {
                var key = (element.Latex, element.Input);
                if (!reusable.TryGetValue(key, out var queue)) reusable[key] = queue = new Queue<InlineFormulaElement>();
                queue.Enqueue(element);
            }

            _formatting = formatting;
            BeginChange();
            try
            {
                NoteRichTextDocumentBuilder.Load(Document, spans, formula => CreateFormula(formula, reusable), formatting, CreateStyledRun);
            }
            finally
            {
                EndChange();
            }

            _map = null;
            _content = _mapContent = Map.Content;
            UpdateDirection();
        }
        finally
        {
            _applying--;
        }
    }

    // A rebuild (an outside write, undo, redo) never scrolls the Notes page: the caret moves
    // it bring into view are swallowed until layout and the caret update (Background) have run.
    private void HoldPageUntilLayout()
    {
        var generation = ++_holdGeneration;
        _holdingPage = true;
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () =>
        {
            if (generation == _holdGeneration) _holdingPage = false;
        });
    }

    private InlineUIContainer CreateFormula(InlineFormulaSpan formula,
        Dictionary<(string Latex, InlineMathInput? Input), Queue<InlineFormulaElement>> reusable)
    {
        InlineFormulaElement element;
        if (reusable.TryGetValue((formula.Latex, formula.Input), out var queue) && queue.Count > 0)
        {
            element = queue.Dequeue();
            if (element.Parent is InlineUIContainer previous) previous.Child = null;
            element.IsHighlighted = false;
            element.Rescale(FormulaFontSize);
        }
        else
        {
            element = new InlineFormulaElement(formula.Latex, formula.Input, FormulaFontSize);
        }

        return NoteContentPresentation.WrapFormula(element);
    }

    protected override void OnTextChanged(TextChangedEventArgs e)
    {
        _map = null;
        _documentChanges++;
        if (_applying == 0)
        {
            WriteBack();
            DetectTypedBoundaries(e);
        }

        base.OnTextChanged(e); // the grouped history records after the saved form is current
    }

    /// <summary>
    /// The document changed by editing: move the formatting through the edit, show it, and
    /// write the saved form to the block.
    /// </summary>
    private void WriteBack()
    {
        var beforeContent = _content;
        var beforeFormatting = _formatting;
        var declared = _declaredEdit;
        _declaredEdit = null;
        _content = _mapContent = Map.Content;
        var hasFormatting = !beforeFormatting.IsEmpty || declared?.Inserted is { IsEmpty: false } || _pendingStyle is not null;
        (int Start, int End)? touched = null;
        if (hasFormatting)
        {
            var before = UnitsOf(beforeContent);
            var after = UnitsOf(_content);
            var edit = declared is { } known && known.Edit.Fits(before, after)
                ? known.Edit
                : TextEdit.Infer(before, after, Map.UnitOf(CaretPosition));
            var pending = _pendingStyle is { } style && edit.Removed == 0 && edit.Start == style.Position ? style.Style : (CharacterStyle?)null;
            if (!edit.IsEmpty) _pendingStyle = null;
            _formatting = TextFormattingEdits.ApplyEdit(beforeFormatting, before, after, edit, declared?.Inserted, pending);
            touched = (edit.Start, edit.Start + edit.Inserted);
        }

        UpdateDirection();
        if (touched is { } range && (!beforeFormatting.IsEmpty || !_formatting.IsEmpty))
        {
            // Never restyle under an IME composition: the composed text would be lost.
            if (_composing) _reconcileAfterComposition = true;
            else RenderFormatting(range.Start, range.End, holdPage: false);
        }

        WriteBackContent();
    }

    /// <summary>Notes' block-level direction policy, decided by the prose only.</summary>
    private void UpdateDirection()
    {
        var resolution = TextDirectionResolver.Resolve(Map.Prose);
        var rightToLeft = resolution.Direction == TextDirection.RightToLeft;
        SetCurrentValue(FlowDirectionProperty, NoteContentPresentation.FlowDirectionOf(resolution));
        Document.TextAlignment = NoteContentPresentation.BlockAlignment(resolution);
        ClearLocalDirections();
        ApplyParagraphAlignment(rightToLeft);
    }

    // One direction per block. RichTextBox stamps typed Runs (and Ctrl+Shift stamps paragraphs)
    // with a FlowDirection of their own; the block's policy above is the only one.
    private void ClearLocalDirections()
    {
        List<TextElement>? stamped = null;
        foreach (var paragraph in Document.Blocks.OfType<Paragraph>())
        {
            if (HasLocalDirection(paragraph)) (stamped ??= []).Add(paragraph);
            Collect(paragraph.Inlines);
        }

        if (stamped is null) return;
        _applying++;
        try
        {
            BeginChange();
            try
            {
                foreach (var element in stamped) element.ClearValue(FrameworkElement.FlowDirectionProperty);
            }
            finally
            {
                EndChange();
            }
        }
        finally
        {
            _applying--;
        }

        void Collect(InlineCollection inlines)
        {
            foreach (var inline in inlines)
            {
                if (inline is not InlineUIContainer && HasLocalDirection(inline)) (stamped ??= []).Add(inline);
                if (inline is Span span) Collect(span.Inlines);
            }
        }
    }

    private static bool HasLocalDirection(TextElement element) =>
        element.ReadLocalValue(FrameworkElement.FlowDirectionProperty) != DependencyProperty.UnsetValue;

    /// <summary>
    /// Each paragraph's alignment (physical Left/Center/Right) as the FlowDocument's
    /// direction-relative value: its own, else the Notes default (N7); Auto clears it so the
    /// paragraph follows the block's policy. Anything else (a Ctrl+Shift direction shortcut's
    /// stamp) is removed.
    /// </summary>
    private void ApplyParagraphAlignment(bool rightToLeft)
    {
        List<(Paragraph Paragraph, TextAlignment? Alignment)>? changes = null;
        var index = 0;
        var fallback = DefaultParagraphAlignment;
        foreach (var paragraph in Document.Blocks.OfType<Paragraph>())
        {
            var desired = NoteContentPresentation.ParagraphAlignment(_formatting.AlignmentOf(index++), fallback, rightToLeft);
            var current = paragraph.ReadLocalValue(Block.TextAlignmentProperty);
            var matches = desired is { } value ? current is TextAlignment set && set == value : current == DependencyProperty.UnsetValue;
            if (!matches) (changes ??= []).Add((paragraph, desired));
        }

        if (changes is null) return;
        _applying++;
        try
        {
            BeginChange();
            try
            {
                foreach (var (paragraph, alignment) in changes)
                {
                    if (alignment is { } value) paragraph.TextAlignment = value;
                    else paragraph.ClearValue(Block.TextAlignmentProperty);
                }
            }
            finally
            {
                EndChange();
            }
        }
        finally
        {
            _applying--;
        }
    }

    private void UpdateFormulaHighlight()
    {
        var empty = Selection.IsEmpty;
        foreach (var paragraph in Document.Blocks.OfType<Paragraph>())
        foreach (var container in paragraph.Inlines.OfType<InlineUIContainer>())
        {
            if (container.Child is not InlineFormulaElement formula) continue;
            formula.IsHighlighted = !empty && container.ElementStart.CompareTo(Selection.Start) >= 0
                && container.ElementEnd.CompareTo(Selection.End) <= 0;
        }
    }

    // ------------------------------------------------------------------ keys

    private void OnEditorPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // A saved line is a paragraph: Shift+Enter is a new line too (never a LineBreak element).
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Shift && !IsReadOnly)
        {
            EditingCommands.EnterParagraphBreak.Execute(null, this);
            e.Handled = true;
            return;
        }

        if (HandleFormulaKey(e) || HandleToolbarKey(e)) e.Handled = true;
    }

    // ------------------------------------------------------------------ clipboard

    /// <summary>The selection as saved spans.</summary>
    internal List<InlineMathSpan> SelectionSpans() => Map.Slice(SelectionStart, SelectionStart + SelectionLength);

    /// <summary>The selection's formatting, rebased to the selection.</summary>
    internal TextFormatting SelectionFormatting()
    {
        var (start, end) = SelectionUnits();
        return TextFormattingEdits.Slice(_formatting, Units, start, end);
    }

    /// <summary>The selection in formatting units.</summary>
    internal (int Start, int End) SelectionUnits() => (Map.UnitOf(Selection.Start), Map.UnitOf(Selection.End));

    /// <summary>Plain text for other applications: prose with formulas as $latex$.</summary>
    internal static string PortableText(IReadOnlyList<InlineMathSpan> spans)
    {
        var saved = InlineMathText.Serialize(spans);
        if (!saved.Escapes) return saved.Text;
        // Literal prose that only reads back with escapes: give other apps the prose as typed.
        return string.Concat(spans.Select((span, index) => span is InlineTextSpan text
            ? text.Text
            : InlineMathText.WriteFormula(spans, index)));
    }

    /// <summary>The private format's JSON: the content, and its formatting when it has any.</summary>
    private sealed record ClipboardContent(
        string Text,
        IReadOnlyList<InlineMathInput> Inputs,
        bool Escapes = false,
        NoteTextFormatting? Formatting = null);

    internal DataObject CreateDataObject(IReadOnlyList<InlineMathSpan> spans, TextFormatting? formatting = null) =>
        CreateClipboardData(spans, formatting);

    /// <summary>
    /// What Notes puts on the clipboard for <paramref name="spans"/>: plain text for other
    /// applications (<paramref name="plainText"/> when given, else prose with $formulas$) and
    /// the private format that pastes back into a note as the same text and formulas. Other
    /// read-only views (Quick Chat answers) use it so their formulas paste into Notes as formulas.
    /// </summary>
    internal static DataObject CreateClipboardData(IReadOnlyList<InlineMathSpan> spans, TextFormatting? formatting = null, string? plainText = null)
    {
        var data = new DataObject();
        data.SetText(plainText ?? PortableText(spans), TextDataFormat.UnicodeText);
        var content = InlineMathText.Serialize(spans);
        var clip = new ClipboardContent(content.Text, content.Inputs, content.Escapes,
            formatting is { IsEmpty: false } ? NoteTextFormatting.From(formatting, content.Text, content.Escapes) : null);
        data.SetData(ClipboardFormat, JsonSerializer.Serialize(clip, JsonOptions));
        return data;
    }

    /// <summary>Spans to insert, and their own formatting when they came from Notes (null for plain text).</summary>
    internal static (List<InlineMathSpan> Spans, TextFormatting? Formatting)? ReadClipboard(IDataObject data)
    {
        if (data.GetDataPresent(ClipboardFormat) && data.GetData(ClipboardFormat) is string json)
        {
            try
            {
                if (JsonSerializer.Deserialize<ClipboardContent>(json, JsonOptions) is { Text: not null } content)
                {
                    var spans = InlineMathText.Parse(content.Text, content.Inputs ?? [], content.Escapes).ToList();
                    // Copied in Notes: the text keeps its own formatting (none when it had none).
                    var formatting = content.Formatting is { } stored && stored.Describes(content.Text, content.Escapes)
                        ? stored.ToFormatting(TextUnits.From(spans))
                        : TextFormatting.Empty;
                    return (spans, formatting);
                }
            }
            catch (JsonException)
            {
                // A damaged private format falls back to the plain text.
            }
        }

        // Plain text from anywhere: read literally, so prices, "\$" and paths stay text.
        return data.GetDataPresent(DataFormats.UnicodeText) && data.GetData(DataFormats.UnicodeText) is string text
            ? (InlineMathText.Parse(text).ToList(), null)
            : null;
    }

    internal static List<InlineMathSpan>? ReadDataObject(IDataObject data) => ReadClipboard(data)?.Spans;

    public void CopySelection()
    {
        if (Selection.IsEmpty) return;
        var data = CreateDataObject(SelectionSpans(), SelectionFormatting());
        ClipboardRetry(() => Clipboard.SetDataObject(data, true));
    }

    public void CutSelection()
    {
        if (Selection.IsEmpty || IsReadOnly) return;
        CopySelection();
        var (start, end) = SelectionUnits();
        _declaredEdit = new DeclaredEdit(new TextEdit(start, end - start, 0), null);
        Selection.Text = string.Empty;
    }

    public void PasteClipboard()
    {
        if (IsReadOnly) return;
        IDataObject? data = null;
        ClipboardRetry(() => data = Clipboard.GetDataObject());
        if (data is not null && ReadClipboard(data) is { } clip) InsertSpans(clip.Spans, clip.Formatting);
    }

    private void OnCopying(object sender, DataObjectCopyingEventArgs e)
    {
        // A drag out of the editor carries the same formats as Copy.
        if (!e.IsDragDrop || Selection.IsEmpty) return;
        e.CancelCommand();
        DragDrop.DoDragDrop(this, CreateDataObject(SelectionSpans(), SelectionFormatting()), DragDropEffects.Copy);
    }

    private void OnPasting(object sender, DataObjectPastingEventArgs e)
    {
        // Drops (and any other paste route) never insert native rich content.
        e.CancelCommand();
        if (!IsReadOnly && ReadClipboard(e.DataObject) is { } clip) InsertSpans(clip.Spans, clip.Formatting);
    }

    /// <summary>
    /// Replaces the selection with saved spans: one change, caret after them. Spans copied in
    /// Notes bring their own <paramref name="formatting"/>; plain text (null) is formatted like
    /// typing at the caret.
    /// </summary>
    internal void InsertSpans(IReadOnlyList<InlineMathSpan> spans, TextFormatting? formatting = null)
    {
        var (start, end) = SelectionUnits();
        _declaredEdit = new DeclaredEdit(new TextEdit(start, end - start, TextUnits.From(spans).Length), formatting);
        BeginChange();
        try
        {
            if (!Selection.IsEmpty) Selection.Text = string.Empty;
            var position = CaretPosition.GetInsertionPosition(LogicalDirection.Forward);
            foreach (var span in spans)
            {
                if (span is InlineFormulaSpan formula)
                {
                    var inserted = new InlineUIContainer(new InlineFormulaElement(formula.Latex, formula.Input, FormulaFontSize),
                        position.GetInsertionPosition(LogicalDirection.Forward)) { BaselineAlignment = BaselineAlignment.Baseline };                    position = inserted.ElementEnd;
                    continue;
                }

                position = InsertText(position, ((InlineTextSpan)span).Text);
            }

            CaretPosition = position;
        }
        finally
        {
            EndChange();
        }
    }

    private TextPointer InsertText(TextPointer position, string text)
    {
        var start = 0;
        for (var index = 0; index <= text.Length; index++)
        {
            var atBreak = index < text.Length && text[index] is '\n' or '\r';
            if (!atBreak && index < text.Length) continue;
            if (index > start)
            {
                var range = new TextRange(position, position) { Text = text[start..index] };
                position = range.End;
            }

            if (!atBreak) break;
            var breakLength = text[index] == '\r' && index + 1 < text.Length && text[index + 1] == '\n' ? 2 : 1;
            var paragraph = position.Paragraph;
            var after = paragraph?.Tag;
            position = position.InsertParagraphBreak();
            if (paragraph is not null)
            {
                paragraph.Tag = text.Substring(index, breakLength);
                if (position.Paragraph is { } next) next.Tag = after;
            }

            index += breakLength - 1;
            start = index + 1;
        }

        return position;
    }

    internal static void ClipboardRetry(Action action)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (System.Runtime.InteropServices.COMException) when (attempt < 5)
            {
                Thread.Sleep(20);
            }
        }
    }

    // ------------------------------------------------------------------ history

    // The saved form and its formatting: text, escapes, inputs and formatting, separated by
    // U+001F (JSON never holds a raw control character, so the last three separators are ours).
    private static string EncodeHistory(InlineMathContent content, TextFormatting formatting) =>
        content.Text + HistorySeparator + (content.Escapes ? "1" : "0") + HistorySeparator
        + (content.Inputs.Count == 0 ? string.Empty : JsonSerializer.Serialize(content.Inputs, JsonOptions))
        + HistorySeparator
        + (formatting.IsEmpty
            ? string.Empty
            : JsonSerializer.Serialize(new NoteTextFormatting
            {
                Marks = formatting.Marks, Paragraphs = formatting.Paragraphs, Extra = formatting.RootExtra
            }, JsonOptions));

    private static (InlineMathContent Content, NoteTextFormatting? Formatting) DecodeHistory(string state)
    {
        var formattingAt = state.LastIndexOf(HistorySeparator);
        var inputsAt = state.LastIndexOf(HistorySeparator, formattingAt - 1);
        var escapesAt = state.LastIndexOf(HistorySeparator, inputsAt - 1);
        var inputsJson = state[(inputsAt + 1)..formattingAt];
        var formattingJson = state[(formattingAt + 1)..];
        var inputs = inputsJson.Length == 0 ? [] : JsonSerializer.Deserialize<List<InlineMathInput>>(inputsJson, JsonOptions) ?? [];
        var formatting = formattingJson.Length == 0 ? null : JsonSerializer.Deserialize<NoteTextFormatting>(formattingJson, JsonOptions);
        return (new InlineMathContent(state[..escapesAt], inputs, state[(escapesAt + 1)..inputsAt] == "1"), formatting);
    }

    /// <summary>The saved form (text, escapes, inputs, formatting) is the history text; selections are saved offsets.</summary>
    private sealed class HistoryTarget(NoteRichTextEditor editor) : IGroupedTextTarget
    {
        public TextBoxBase Editor => editor;
        public string HistoryText => EncodeHistory(editor._content, editor._formatting);
        public GroupedTextSelection Selection => new(editor.SelectionStart, editor.SelectionLength);
        public bool OwnsAllChanges => true;

        public void Apply(GroupedTextHistoryState state)
        {
            var (content, stored) = DecodeHistory(state.Text);
            var spans = InlineMathText.Parse(content.Text, content.Inputs, content.Escapes);
            editor._pendingStyle = null;
            editor.Load(spans, stored?.ToFormatting(TextUnits.From(spans)) ?? TextFormatting.Empty);
            editor._content = content;
            editor.WriteBackContent();
            editor.Select(state.Selection.Start, state.Selection.Length);
            // Like TextBox undo: the restored text is brought into view once the rebuild is laid out.
            editor.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                var caret = editor.CaretPosition.GetCharacterRect(LogicalDirection.Forward);
                if (!caret.IsEmpty) editor.BringIntoView(caret);
            });
        }
    }

    /// <summary>
    /// Writes the saved form and the formatting to the block: formatting (with the math
    /// metadata) first, Text last, so the block never sees formatting for other text.
    /// </summary>
    private void WriteBackContent()
    {
        if (_block is not { } block) return;
        var formatting = TextBlockFormatting.ToStore(block, _formatting, _content);
        var formattingChanged = !EquivalentStored(block.Formatting, formatting);
        if (!formattingChanged && IsContentCurrent(block)) return;
        _writing = true;
        try
        {
            if (formattingChanged) block.Formatting = formatting;
            block.MathInputs = _content.Inputs.Count > 0 ? _content.Inputs.ToList() : null;
            block.MathEscapes = _content.Escapes;
            block.Text = _content.Text;
        }
        finally
        {
            _writing = false;
        }

        _storedFormatting = block.Formatting;
    }

    private bool IsContentCurrent(TextNoteBlock block) =>
        block.Text == _content.Text && block.MathEscapes == _content.Escapes
        && (block.MathInputs ?? []).SequenceEqual(_content.Inputs);

    // The same saved formatting (the same object, or the same hash, marks and paragraphs).
    private static bool EquivalentStored(NoteTextFormatting? first, NoteTextFormatting? second)
    {
        if (ReferenceEquals(first, second)) return true;
        if (first is null || second is null || first.IsOpaque || second.IsOpaque) return false;
        return first.TextHash == second.TextHash && first.Marks.SequenceEqual(second.Marks)
            && first.Paragraphs.SequenceEqual(second.Paragraphs) && ReferenceEquals(first.Extra, second.Extra);
    }

    /// <summary>An edit the editor makes itself, located exactly (and the inserted text's own formatting).</summary>
    private sealed record DeclaredEdit(TextEdit Edit, TextFormatting? Inserted);
}
