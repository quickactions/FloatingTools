using System.ComponentModel;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Threading;
using FloatingTools.App.Models;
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
/// Native RichTextBox undo and clipboard cannot keep embedded formulas, so history is
/// the app's grouped text history over the saved form, and Copy/Cut/Paste/drop are its own.
/// </summary>
public sealed partial class NoteRichTextEditor : RichTextBox, INoteTextEditor
{
    /// <summary>Private clipboard format: an <see cref="InlineMathContent"/> as JSON.</summary>
    public const string ClipboardFormat = "FloatingTools.Notes.InlineText.v1";

    private const char HistorySeparator = '\u001F';
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly GroupedTextUndoController _history;
    private TextNoteBlock? _block;
    private NoteRichTextMap? _map;
    private InlineMathContent? _mapContent; // the _content that _map was read against
    private InlineMathContent _content = new(string.Empty, []);
    private string _lineBreak = "\r\n";
    private int _applying;
    private bool _writing;
    private bool _composing;
    private bool _rebuildAfterComposition;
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
        // Notes text is plain prose: no character or paragraph formatting.
        foreach (var command in new ICommand[]
                 {
                     EditingCommands.ToggleBold, EditingCommands.ToggleItalic, EditingCommands.ToggleUnderline,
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
        SelectionChanged += (_, _) => UpdateFormulaHighlight();
        DataContextChanged += (_, e) => Attach(e.NewValue as TextNoteBlock);
        InitializeFormulaEditing();
        // A hidden editor stops listening; shown again, it reloads only if the block changed.
        Unloaded += (_, _) =>
        {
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
        if (block is null)
        {
            Load([]);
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
        // Formulas are drawn at a scale of the font size: redraw them in place.
        if (e.Property == FontSizeProperty)
            foreach (var formula in FormulaElements) formula.Rescale(FontSize);
    }

    private void OnBlockPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_writing || e.PropertyName != nameof(TextNoteBlock.Text) || _block is not { } block) return;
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
        && (block.MathInputs ?? []).SequenceEqual(_content.Inputs);

    private void EndComposition()
    {
        _composing = false;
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
        Load(InlineMathText.Parse(block.Text, block.MathInputs, block.MathEscapes));
        // Keep the stored text exactly as it is until the user edits it.
        _content = new InlineMathContent(block.Text, block.MathInputs?.ToList() ?? [], block.MathEscapes);
        // The caret stays at its saved offset, focused or not, so it never lands at the end.
        if (keepSelection) Select(start, length);
    }

    private void Load(IReadOnlyList<InlineMathSpan> spans)
    {
        // A rebuild (undo, an outside write) replaces every formula: an open Inspector's draft
        // has nothing left to apply to, and the saved formula is unchanged.
        if (EditingFormula is not null) FormulaInspector.Cancel(refocus: false);
        _pendingBoundaries.Clear();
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

            BeginChange();
            try
            {
                NoteRichTextDocumentBuilder.Load(Document, spans, formula => CreateFormula(formula, reusable));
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
            element.Rescale(FontSize);
        }
        else
        {
            element = new InlineFormulaElement(formula.Latex, formula.Input, FontSize);
        }

        return new InlineUIContainer(element) { BaselineAlignment = BaselineAlignment.Baseline };
    }

    protected override void OnTextChanged(TextChangedEventArgs e)
    {
        _map = null;
        if (_applying == 0)
        {
            WriteBack();
            DetectTypedBoundaries(e);
        }

        base.OnTextChanged(e); // the grouped history records after the saved form is current
    }

    /// <summary>The document changed by editing: write its saved form to the block.</summary>
    private void WriteBack()
    {
        _content = _mapContent = Map.Content;
        UpdateDirection();
        if (_block is not { } block || IsCurrent(block)) return;
        _writing = true;
        try
        {
            block.MathInputs = _content.Inputs.Count > 0 ? _content.Inputs.ToList() : null;
            block.MathEscapes = _content.Escapes;
            block.Text = _content.Text;
        }
        finally
        {
            _writing = false;
        }
    }

    /// <summary>Notes' block-level direction policy, decided by the prose only.</summary>
    private void UpdateDirection()
    {
        var resolution = TextDirectionResolver.Resolve(Map.Prose);
        var rightToLeft = resolution.Direction == TextDirection.RightToLeft;
        SetCurrentValue(FlowDirectionProperty, rightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight);
        // Notes' alignment is physical (TextBox: Right is the right edge). A FlowDocument's is
        // relative to its flow direction (Left is the side lines start on), so convert it.
        var physicalRight = resolution.Alignment == TextDirectionAlignment.Right;
        Document.TextAlignment = physicalRight == rightToLeft ? TextAlignment.Left : TextAlignment.Right;
        ClearLocalDirections();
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
                foreach (var element in stamped)
                {
                    element.ClearValue(FrameworkElement.FlowDirectionProperty);
                    if (element is Paragraph paragraph) paragraph.ClearValue(Block.TextAlignmentProperty);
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
        element.ReadLocalValue(FrameworkElement.FlowDirectionProperty) != DependencyProperty.UnsetValue
        || element is Paragraph && element.ReadLocalValue(Block.TextAlignmentProperty) != DependencyProperty.UnsetValue;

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

        if (HandleFormulaKey(e)) e.Handled = true;
    }

    // ------------------------------------------------------------------ clipboard

    /// <summary>The selection as saved spans.</summary>
    internal List<InlineMathSpan> SelectionSpans() => Map.Slice(SelectionStart, SelectionStart + SelectionLength);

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

    internal DataObject CreateDataObject(IReadOnlyList<InlineMathSpan> spans)
    {
        var data = new DataObject();
        data.SetText(PortableText(spans), TextDataFormat.UnicodeText);
        data.SetData(ClipboardFormat, JsonSerializer.Serialize(InlineMathText.Serialize(spans), JsonOptions));
        return data;
    }

    internal static List<InlineMathSpan>? ReadDataObject(IDataObject data)
    {
        if (data.GetDataPresent(ClipboardFormat) && data.GetData(ClipboardFormat) is string json)
        {
            try
            {
                if (JsonSerializer.Deserialize<InlineMathContent>(json, JsonOptions) is { } content)
                    return InlineMathText.Parse(content.Text, content.Inputs, content.Escapes).ToList();
            }
            catch (JsonException)
            {
                // A damaged private format falls back to the plain text.
            }
        }

        // Plain text from anywhere: read literally, so prices, "\$" and paths stay text.
        return data.GetDataPresent(DataFormats.UnicodeText) && data.GetData(DataFormats.UnicodeText) is string text
            ? InlineMathText.Parse(text).ToList()
            : null;
    }

    public void CopySelection()
    {
        if (Selection.IsEmpty) return;
        var data = CreateDataObject(SelectionSpans());
        ClipboardRetry(() => Clipboard.SetDataObject(data, true));
    }

    public void CutSelection()
    {
        if (Selection.IsEmpty || IsReadOnly) return;
        CopySelection();
        Selection.Text = string.Empty;
    }

    public void PasteClipboard()
    {
        if (IsReadOnly) return;
        IDataObject? data = null;
        ClipboardRetry(() => data = Clipboard.GetDataObject());
        if (data is not null && ReadDataObject(data) is { } spans) InsertSpans(spans);
    }

    private void OnCopying(object sender, DataObjectCopyingEventArgs e)
    {
        // A drag out of the editor carries the same formats as Copy.
        if (!e.IsDragDrop || Selection.IsEmpty) return;
        e.CancelCommand();
        DragDrop.DoDragDrop(this, CreateDataObject(SelectionSpans()), DragDropEffects.Copy);
    }

    private void OnPasting(object sender, DataObjectPastingEventArgs e)
    {
        // Drops (and any other paste route) never insert native rich content.
        e.CancelCommand();
        if (!IsReadOnly && ReadDataObject(e.DataObject) is { } spans) InsertSpans(spans);
    }

    /// <summary>Replaces the selection with saved spans: one change, caret after them.</summary>
    internal void InsertSpans(IReadOnlyList<InlineMathSpan> spans)
    {
        BeginChange();
        try
        {
            if (!Selection.IsEmpty) Selection.Text = string.Empty;
            var position = CaretPosition.GetInsertionPosition(LogicalDirection.Forward);
            foreach (var span in spans)
            {
                if (span is InlineFormulaSpan formula)
                {
                    var inserted = new InlineUIContainer(new InlineFormulaElement(formula.Latex, formula.Input, FontSize),
                        position.GetInsertionPosition(LogicalDirection.Forward)) { BaselineAlignment = BaselineAlignment.Baseline };
                    position = inserted.ElementEnd;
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

    private static void ClipboardRetry(Action action)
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

    private static string EncodeHistory(InlineMathContent content) =>
        content.Text + HistorySeparator + (content.Escapes ? "1" : "0") + HistorySeparator
        + (content.Inputs.Count == 0 ? string.Empty : JsonSerializer.Serialize(content.Inputs, JsonOptions));

    private static InlineMathContent DecodeHistory(string state)
    {
        var inputsAt = state.LastIndexOf(HistorySeparator);
        var escapesAt = state.LastIndexOf(HistorySeparator, inputsAt - 1);
        var inputsJson = state[(inputsAt + 1)..];
        var inputs = inputsJson.Length == 0 ? [] : JsonSerializer.Deserialize<List<InlineMathInput>>(inputsJson, JsonOptions) ?? [];
        return new InlineMathContent(state[..escapesAt], inputs, state[(escapesAt + 1)..inputsAt] == "1");
    }

    /// <summary>The saved form (text, escapes, inputs) is the history text; selections are saved offsets.</summary>
    private sealed class HistoryTarget(NoteRichTextEditor editor) : IGroupedTextTarget
    {
        public TextBoxBase Editor => editor;
        public string HistoryText => EncodeHistory(editor._content);
        public GroupedTextSelection Selection => new(editor.SelectionStart, editor.SelectionLength);
        public bool OwnsAllChanges => true;

        public void Apply(GroupedTextHistoryState state)
        {
            var content = DecodeHistory(state.Text);
            editor.Load(InlineMathText.Parse(content.Text, content.Inputs, content.Escapes));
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

    private void WriteBackContent()
    {
        if (_block is not { } block || IsCurrent(block)) return;
        _writing = true;
        try
        {
            block.MathInputs = _content.Inputs.Count > 0 ? _content.Inputs.ToList() : null;
            block.MathEscapes = _content.Escapes;
            block.Text = _content.Text;
        }
        finally
        {
            _writing = false;
        }
    }
}
