using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FloatingTools.App.Notes;
using FloatingTools.App.Notes.Formatting;
using FloatingTools.App.Notes.MathInput;
using FloatingTools.App.SharedUi.Text;

namespace FloatingTools.App.Controls.NoteRichText;

/// <summary>
/// F2-C: inline formula authoring in the rich text editor.
///
/// Typing: a typed Space after a word asks the F2-A interpreter (InterpretWord) about it;
/// only a High-confidence reading converts, as one undo step, keeping the space and any
/// prose prefix or punctuation. A typed closing '$' or '\)' turns an explicit $latex$ or
/// \(latex\) into a formula when it renders. RichTextBox applies typed text after its key
/// events (and Space only through KeyDown), so key events count pending boundaries and the
/// document changes locate them; the word is then found through saved-text offsets, so
/// how typing split the text into Runs never matters. Nothing converts during an IME
/// composition.
///
/// Editing a formula: a double-click (or F2/Enter on a selected formula, or "Edit formula")
/// opens the Formula Inspector next to it (see <see cref="NoteRichText.FormulaInspector"/>).
/// The formula stays rendered and the document is untouched until a commit, which is one
/// undo step. A draft that is not understood is never turned into text: "Convert to text"
/// is the explicit way.
/// </summary>
public sealed partial class NoteRichTextEditor
{
    private static readonly DependencyProperty FormulaInspectorHostProperty =
        DependencyProperty.RegisterAttached("FormulaInspectorHost", typeof(UIElement),
            typeof(NoteRichTextEditor), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.Inherits));

    /// <summary>
    /// Where the editors below <paramref name="root"/> show their one Formula Inspector (the
    /// Notes page viewport). A standalone editor hosts its own.
    /// </summary>
    internal static void SetFormulaInspectorHost(DependencyObject root, UIElement host) =>
        root.SetValue(FormulaInspectorHostProperty, host);

    private TextPointer? _formulaDragAnchor;
    private Point _formulaPressPoint;
    private long _formulaPressVersion;
    private readonly Dictionary<char, int> _pendingBoundaries = [];
    private InlineFormulaElement? _pressedFormula;
    private ContextMenu? _formulaMenu;
    private readonly List<object> _formulaMenuItems = [];

    private IMathInputInterpreter? _interpreter;

    /// <summary>Counts document changes, so a remembered conversion knows nothing happened since.</summary>
    private long _documentChanges;

    /// <summary>The last typed conversion while nothing else has changed: Backspace right after it restores the typing.</summary>
    private (InlineUIContainer Formula, long Changes, int Start, string Word)? _revertibleConversion;

    /// <summary>A conversion Backspace undid: the same word at the same place is not converted again.</summary>
    private (int Start, string Word)? _declinedConversion;

    /// <summary>
    /// The F2-A interpreter with the user's aliases (<see cref="MathAliasFile"/>); tests may
    /// replace it. The editor has no math grammar.
    /// </summary>
    internal IMathInputInterpreter Interpreter
    {
        get => _interpreter ?? MathAliasFile.Interpreter;
        set => _interpreter = value;
    }

    private UIElement InspectorHost => GetValue(FormulaInspectorHostProperty) as UIElement ?? this;

    /// <summary>The Formula Inspector these editors share (one per Notes view).</summary>
    internal FormulaInspector FormulaInspector => FormulaInspector.For(InspectorHost);

    /// <summary>The formula of this editor the Inspector is editing, if any.</summary>
    internal InlineFormulaElement? EditingFormula =>
        FormulaInspector.Existing(InspectorHost) is { } inspector && ReferenceEquals(inspector.Editor, this) ? inspector.Formula : null;

    private void InitializeFormulaEditing()
    {
        ContextMenuOpening += OnFormulaContextMenuOpening;
        ContextMenuClosing += (_, _) => RemoveFormulaMenuItems();
        // A formula whose editor leaves the tree has nothing to apply a draft to.
        Unloaded += (_, _) => FormulaInspector.Existing(InspectorHost)?.Abandon(this);
    }

    // ------------------------------------------------------------------ typed boundaries

    private void NoteTypedBoundary(char boundary, bool committedText = false)
    {
        // A typed character arrives as a (finished) text composition; a Space key during an IME
        // composition belongs to the IME, never to conversion.
        if ((_composing && !committedText) || IsReadOnly) return;
        _pendingBoundaries[boundary] = _pendingBoundaries.GetValueOrDefault(boundary) + 1;
    }

    /// <summary>Finds the boundaries typing just inserted and schedules their conversions.</summary>
    private void DetectTypedBoundaries(TextChangedEventArgs e)
    {
        if (_pendingBoundaries.Count == 0) return;
        if (_composing) return;
        var found = new List<(TextPointer After, char Boundary)>();
        foreach (var change in e.Changes.Where(change => change.AddedLength > 0).OrderBy(change => change.Offset))
        {
            if (Document.ContentStart.GetPositionAtOffset(change.Offset) is not { } start) continue;
            var end = start.GetPositionAtOffset(change.AddedLength) ?? Document.ContentEnd;
            for (var position = start; position is not null && position.CompareTo(end) < 0;
                 position = position.GetNextContextPosition(LogicalDirection.Forward))
            {
                if (position.GetPointerContext(LogicalDirection.Forward) != TextPointerContext.Text) continue;
                var text = position.GetTextInRun(LogicalDirection.Forward);
                var limit = Math.Min(text.Length, position.GetOffsetToPosition(end));
                for (var index = 0; index < limit; index++)
                {
                    if (!_pendingBoundaries.ContainsKey(text[index])) continue;
                    // A live position just after the character: text typed later moves past it.
                    found.Add((position.GetPositionAtOffset(index + 1, LogicalDirection.Backward)!, text[index]));
                }
            }
        }

        // The typed boundaries are the last ones of each kind that the changes added.
        var typed = new List<(TextPointer After, char Boundary)>();
        foreach (var boundary in _pendingBoundaries.Keys.ToList())
        {
            var ofKind = found.Where(item => item.Boundary == boundary).TakeLast(_pendingBoundaries[boundary]).ToList();
            typed.AddRange(ofKind);
            if ((_pendingBoundaries[boundary] -= ofKind.Count) <= 0) _pendingBoundaries.Remove(boundary);
        }

        foreach (var (after, boundary) in typed.OrderBy(item => item.After, Comparer<TextPointer>.Create((a, b) => a.CompareTo(b))))
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () => TryConvertTypedBoundary(after, boundary));
    }

    /// <summary>Converts what the boundary character just after <paramref name="after"/> completes.</summary>
    internal bool TryConvertTypedBoundary(TextPointer after, char boundary)
    {
        if (_composing || IsReadOnly || after.Paragraph is null) return false;
        var layout = Map.Layout;
        var savedAfter = Map.OffsetOf(after);
        // The text span and character index of the boundary itself.
        for (var span = 0; span < layout.Spans.Count; span++)
        {
            if (layout.Spans[span] is not InlineTextSpan prose) continue;
            var offsets = layout.Offsets[span];
            for (var index = 0; index < prose.Text.Length; index++)
            {
                if (offsets[index + 1] != savedAfter || prose.Text[index] != boundary) continue;
                return Convert(prose.Text, offsets, index, boundary);
            }
        }

        return false;
    }

    private bool Convert(string prose, int[] offsets, int boundaryIndex, char boundary)
    {
        var lineStart = boundaryIndex;
        while (lineStart > 0 && prose[lineStart - 1] is not ('\n' or '\r')) lineStart--;

        if (boundary == ' ')
        {
            var wordStart = boundaryIndex;
            while (wordStart > lineStart && !char.IsWhiteSpace(prose[wordStart - 1])) wordStart--;
            if (wordStart == boundaryIndex) return false;
            var word = prose[wordStart..boundaryIndex];
            // The interpreter decides; only High converts while typing. A Medium or Low
            // reading, prose, a code or a path stays exactly as typed.
            if (Interpreter is not ShorthandMathInterpreter shorthand
                || shorthand.InterpretWord(word) is not { Interpretation.Confidence: MathConfidence.High } math)
                return false;
            var start = wordStart + math.Start;
            var input = math.Interpretation.OriginalInput;
            if (_declinedConversion == (offsets[start], input)) return false;
            var formula = Replace(offsets[start], offsets[start + math.Length], InlineFormulaSpan.From(math.Interpretation));
            _revertibleConversion = (formula, _documentChanges, offsets[start], input);
            return true;
        }

        if (boundary == '$')
        {
            // The nearest unescaped opening '$' on this line: "$latex$" exactly as saved text reads it.
            for (var open = boundaryIndex - 1; open >= lineStart; open--)
            {
                if (prose[open] != '$') continue;
                if (open > lineStart && prose[open - 1] is '\\' or '$') return false;
                return TryExplicit(prose, offsets, open, boundaryIndex + 1, prose[(open + 1)..boundaryIndex]);
            }

            return false;
        }

        if (boundary == ')' && boundaryIndex > lineStart && prose[boundaryIndex - 1] == '\\')
        {
            for (var open = boundaryIndex - 2; open > lineStart - 1; open--)
            {
                if (prose[open] != '\\' || open + 1 >= boundaryIndex - 1 || prose[open + 1] != '(') continue;
                if (open > lineStart && prose[open - 1] == '\\') return false;
                return TryExplicit(prose, offsets, open, boundaryIndex + 1, prose[(open + 2)..(boundaryIndex - 1)]);
            }
        }

        return false;
    }

    // Explicit LaTeX converts when it reads back as one formula and renders; a price ("$20 and $"),
    // spaces inside the delimiters or broken LaTeX stay prose.
    private bool TryExplicit(string prose, int[] offsets, int start, int end, string latex)
    {
        if (latex.Length == 0 || char.IsWhiteSpace(latex[0]) || char.IsWhiteSpace(latex[^1])) return false;
        if (InlineMathText.Parse(prose[start..end]) is not [InlineFormulaSpan { } formula] || formula.Latex != latex) return false;
        if (!InlineFormulaRendering.Render(latex, FormulaFontSize * InlineFormulaElement.ScaleRatio).IsRendered) return false;
        Replace(offsets[start], offsets[end], new InlineFormulaSpan(latex));
        return true;
    }

    /// <summary>
    /// Backspace right after a typed conversion (the caret just after its space, nothing
    /// changed since) undoes it, as Ctrl+Z does: the typed word is back, and is not
    /// converted again when its space is retyped.
    /// </summary>
    private bool TryRevertTypedConversion()
    {
        if (_revertibleConversion is not { } conversion) return false;
        _revertibleConversion = null;
        if (conversion.Changes != _documentChanges || !Selection.IsEmpty || conversion.Formula.Parent is null) return false;
        if (conversion.Formula.ElementEnd.CompareTo(CaretPosition) >= 0
            || new TextRange(conversion.Formula.ElementEnd, CaretPosition).Text != " ") return false;
        if (!_history.Undo()) return false;
        _declinedConversion = (conversion.Start, conversion.Word);
        return true;
    }

    /// <summary>Replaces saved range [start, end) with a formula as one undo step; the caret stays put.</summary>
    private InlineUIContainer Replace(int start, int end, InlineFormulaSpan formula)
    {
        var from = Map.PointerAt(start, Document);
        var to = Map.PointerAt(end, Document);
        // A caret right after the replaced text (a typed closing '$') goes after the formula;
        // one further on (after the typed space, or text typed since) stays where it is.
        var caretAtEnd = CaretIndex == end;
        var caret = CaretPosition.GetPositionAtOffset(0, LogicalDirection.Forward);
        var (startUnit, endUnit) = (Map.Units.ToUnit(start), Map.Units.ToUnit(end));
        InlineUIContainer? inserted = null;
        ApplyFormulaStep(() =>
        {
            new TextRange(from, to).Text = string.Empty;
            inserted = NewFormula(formula, from.GetInsertionPosition(LogicalDirection.Forward));
        }, new TextEdit(startUnit, endUnit - startUnit, 1));
        if (caretAtEnd) CaretPosition = inserted!.ElementEnd;
        else if (caret is not null) CaretPosition = caret;
        return inserted!;
    }

    private InlineUIContainer NewFormula(InlineFormulaSpan formula, TextPointer position) =>
        new(new InlineFormulaElement(formula.Latex, formula.Input, FormulaFontSize), position) { BaselineAlignment = BaselineAlignment.Baseline };

    /// <summary>
    /// One self-contained undo step: the typing before it stays its own step. <paramref name="edit"/>
    /// is where the change lands in formatting units (the formula is one unit), so formatting
    /// follows it exactly: a formula takes the formatting of the text it replaced, and back.
    /// </summary>
    private void ApplyFormulaStep(Action change, TextEdit? edit = null)
    {
        _history.CloseGroup();
        _history.PrepareEdit(GroupedTextEditKind.Paste);
        if (edit is { } declared) _declaredEdit = new DeclaredEdit(declared, null);
        BeginChange();
        try
        {
            change();
        }
        finally
        {
            EndChange();
        }

        _history.CloseGroup();
    }

    // ------------------------------------------------------------------ finding formulas

    internal InlineFormulaElement? FormulaAt(Point point)
    {
        foreach (var formula in FormulaElements)
        {
            if (!formula.IsVisible || formula.ActualWidth <= 0) continue;
            var bounds = formula.TransformToAncestor(this).TransformBounds(new Rect(formula.RenderSize));
            if (bounds.Contains(point)) return formula;
        }

        return null;
    }

    /// <summary>The formula the selection is exactly, if any.</summary>
    internal InlineFormulaElement? SelectedFormula()
    {
        if (Selection.IsEmpty) return null;
        var (start, end) = (SelectionStart, SelectionStart + SelectionLength);
        return FormulaElements.FirstOrDefault(formula => formula.Parent is InlineUIContainer container
            && Map.OffsetOf(container.ElementStart) == start && Map.OffsetOf(container.ElementEnd) == end);
    }

    private InlineFormulaElement? FormulaTouchingCaret()
    {
        if (!Selection.IsEmpty) return null;
        var caret = CaretIndex;
        var formulas = FormulaElements.Where(formula => formula.Parent is InlineUIContainer).ToList();
        return formulas.FirstOrDefault(formula => Map.OffsetOf(((InlineUIContainer)formula.Parent).ElementEnd) == caret)
            ?? formulas.FirstOrDefault(formula => Map.OffsetOf(((InlineUIContainer)formula.Parent).ElementStart) == caret);
    }


    // ------------------------------------------------------------------ mouse

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (TryOpenLinkAt(e.GetPosition(this), e.ClickCount, Keyboard.Modifiers)
            || HandleFormulaPress(e.GetPosition(this), e.ClickCount, Keyboard.Modifiers)
            || HandleLineEdgePress(e.GetPosition(this), e.ClickCount, Keyboard.Modifiers))
        {
            e.Handled = true;
            return;
        }
        base.OnPreviewMouseLeftButtonDown(e);
    }

    internal bool HandleFormulaPress(Point point, int clickCount, ModifierKeys modifiers)
    {
        var formula = FormulaAt(point);
        if (clickCount == 1)
        {
            _pressedFormula = formula;
            _formulaPressVersion = FormulaInspector.Version;
            if (formula is { Parent: InlineUIContainer container } && modifiers == ModifierKeys.None)
            {
                // A single click puts the caret at the nearer edge of the formula instead of
                // selecting it as an object (which would leave a grey block behind).
                var bounds = formula.TransformToAncestor(this).TransformBounds(new Rect(formula.RenderSize));
                var nearStart = point.X < bounds.Left + bounds.Width / 2;
                if (FlowDirection == FlowDirection.RightToLeft) nearStart = !nearStart;
                Focus();
                CaretPosition = nearStart ? container.ElementStart : container.ElementEnd;
                _formulaDragAnchor = CaretPosition;
                _formulaPressPoint = point;
                CaptureMouse();
                return true;
            }
        }
        else if (clickCount == 2 && _pressedFormula is { Parent: InlineUIContainer } pressed
                 && (ReferenceEquals(formula, pressed) || FormulaInspector.Version != _formulaPressVersion))
        {
            // A double-click on a formula opens the formula under the first press (a commit of
            // another formula in between may have moved it). Handled here so neither
            // RichTextBox (word selection) nor Notes (line selection) acts on the second press.
            EndFormulaDrag();
            _pressedFormula = null;
            OpenFormulaInspector(pressed);
            return true;
        }
        return false;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_formulaDragAnchor is not null && e.LeftButton == MouseButtonState.Pressed)
        {
            ExtendFormulaDrag(e.GetPosition(this));
            e.Handled = true;
            return;
        }
        base.OnMouseMove(e);
    }

    /// <summary>A drag that starts on a formula selects from its edge, like a drag in prose.</summary>
    internal void ExtendFormulaDrag(Point point)
    {
        if (_formulaDragAnchor is not { } anchor
            || Math.Abs(point.X - _formulaPressPoint.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(point.Y - _formulaPressPoint.Y) < SystemParameters.MinimumVerticalDragDistance
            || DragPositionAt(point) is not { } pointer) return;
        Selection.Select(anchor, Map.PointerAt(Map.OffsetOf(pointer), Document));
    }

    protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_formulaDragAnchor is not null) { EndFormulaDrag(); e.Handled = true; }
        base.OnPreviewMouseLeftButtonUp(e);
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        _formulaDragAnchor = null;
        base.OnLostMouseCapture(e);
    }

    internal void EndFormulaDrag()
    {
        _formulaDragAnchor = null;
        if (IsMouseCaptured) ReleaseMouseCapture();
    }

    // ------------------------------------------------------------------ keys

    /// <summary>F2-C keys of the editor itself.</summary>
    private bool HandleFormulaKey(KeyEventArgs e)
    {
        var modifiers = Keyboard.Modifiers;
        if (e.Key == Key.Space && (modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) == 0)
        {
            NoteTypedBoundary(' ');
            return false;
        }

        if (modifiers != ModifierKeys.None || IsReadOnly) return false;
        if (e.Key == Key.Back && TryRevertTypedConversion()) return true;
        // Esc in the text also dismisses this editor's Inspector when a stray press left it open.
        if (e.Key == Key.Escape && EditingFormula is not null)
        {
            FormulaInspector.Cancel(refocus: true);
            return true;
        }

        var target = e.Key switch
        {
            Key.F2 => SelectedFormula() ?? FormulaTouchingCaret(),
            Key.Enter => SelectedFormula(),
            _ => null,
        };
        if (target is null) return false;
        OpenFormulaInspector(target);
        return true;
    }

    private void NoteTypedText(TextCompositionEventArgs e)
    {
        if (e.Text is "$" or ")") NoteTypedBoundary(e.Text[0], committedText: true);
    }

    // ------------------------------------------------------------------ the Formula Inspector

    /// <summary>Opens the Inspector on <paramref name="formula"/>: the document itself is untouched.</summary>
    internal void OpenFormulaInspector(InlineFormulaElement formula)
    {
        if (IsReadOnly || formula.Parent is not InlineUIContainer container) return;
        _history.CloseGroup();
        FormulaInspector.Open(this, formula);
        // Editing is not a selection: the caret waits just after the formula, nothing is grey.
        // Moved only now that the Inspector is open, so it cannot ask the page to scroll.
        if (ReferenceEquals(EditingFormula, formula)) Selection.Select(container.ElementEnd, container.ElementEnd);
    }

    /// <summary>What applying <paramref name="draft"/> would do; changes nothing.</summary>
    internal InlineFormulaCommit EvaluateFormulaSource(InlineFormulaElement formula, string draft) =>
        InlineFormulaSourceEdit.Commit(formula.Span, draft, Interpreter,
            latex => InlineFormulaRendering.Render(latex, FormulaFontSize * InlineFormulaElement.ScaleRatio).IsRendered);

    /// <summary>Applies an Inspector commit as one undo step (nothing for an unchanged draft).</summary>
    internal void ApplyFormulaSource(InlineFormulaElement formula, InlineFormulaCommit commit, bool refocus)
    {
        if (formula.Parent is not InlineUIContainer { Parent: Paragraph paragraph } container) return;
        var start = container.ElementStart;
        var caret = container.ElementEnd;
        var unit = Map.UnitOf(start);
        switch (commit)
        {
            case InlineFormulaCommit.Updated { Formula: var updated }:
            {
                InlineUIContainer? replacement = null;
                ApplyFormulaStep(() =>
                {
                    paragraph.Inlines.Remove(container);
                    replacement = NewFormula(updated, start.GetInsertionPosition(LogicalDirection.Forward));
                }, new TextEdit(unit, 1, 1));
                caret = replacement!.ElementEnd;
                break;
            }
            case InlineFormulaCommit.Removed:
                ApplyFormulaStep(() => paragraph.Inlines.Remove(container), new TextEdit(unit, 1, 0));
                caret = start;
                break;
        }

        if (!refocus) return;
        TakeKeyboardBackFromInspector();
        CaretPosition = caret;
    }

    /// <summary>After Esc: the keyboard is back in the text, just after the formula.</summary>
    internal void ReturnFromFormula(InlineFormulaElement formula)
    {
        TakeKeyboardBackFromInspector();
        if (formula.Parent is InlineUIContainer container) CaretPosition = container.ElementEnd;
    }

    /// <summary>
    /// The caret returns where it was: the page stays exactly where the user left it (the
    /// caret's own scroll margin would otherwise nudge a formula near the edge).
    /// </summary>
    internal void TakeKeyboardBackFromInspector()
    {
        HoldPageUntilLayout();
        Focus();
    }

    // ------------------------------------------------------------------ convert to text, copy

    /// <summary>
    /// The explicit way back to prose: the formula's source as plain text, one undo step, the
    /// caret after it. From the Inspector, <paramref name="text"/> is its draft (as shown,
    /// understood or not). Nothing of the formula stays attached to the text.
    /// </summary>
    internal void ConvertToText(InlineFormulaElement formula, string? text = null)
    {
        if (ReferenceEquals(EditingFormula, formula)) FormulaInspector.Cancel(refocus: false);
        if (formula.Parent is not InlineUIContainer container || container.Parent is not Paragraph paragraph) return;
        var source = text ?? formula.Span.EditableSource;
        var start = container.ElementStart.GetPositionAtOffset(0, LogicalDirection.Backward)!;
        var unit = Map.UnitOf(container.ElementStart);
        TextPointer? end = null;
        ApplyFormulaStep(() =>
        {
            paragraph.Inlines.Remove(container);
            var range = new TextRange(start, start) { Text = source };
            end = range.End;
        }, new TextEdit(unit, 1, source.Length));
        Focus();
        if (end is not null) CaretPosition = end;
    }

    internal static void CopyFormulaSource(InlineFormulaElement formula)
    {
        var source = formula.Span.EditableSource;
        ClipboardRetry(() => Clipboard.SetText(source));
    }

    // ------------------------------------------------------------------ context menu

    private void OnFormulaContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        RemoveFormulaMenuItems();
        if (ContextMenu is not { } menu) return;
        // A right-click on a formula, or the keyboard menu key on a selected one.
        var formula = e.CursorLeft >= 0 ? FormulaAt(new Point(e.CursorLeft, e.CursorTop)) : SelectedFormula();
        if (formula is not null) AddFormulaMenuItems(menu, formula);
    }

    /// <summary>The formula actions, above the block actions, while the menu is open.</summary>
    internal void AddFormulaMenuItems(ContextMenu menu, InlineFormulaElement formula)
    {
        if (formula.IsActive) return;
        var style = TryFindResource("NotesActionMenuItemStyle") as Style;
        MenuItem Item(string header, Action action)
        {
            var item = new MenuItem { Header = header, Tag = "FormulaAction" };
            if (style is not null) item.Style = style;
            item.Click += (_, _) => action();
            return item;
        }

        _formulaMenu = menu;
        _formulaMenuItems.Add(Item("Edit formula", () => Dispatcher.BeginInvoke(DispatcherPriority.Input, () => OpenFormulaInspector(formula))));
        _formulaMenuItems.Add(Item("Convert to text", () => ConvertToText(formula)));
        _formulaMenuItems.Add(Item("Copy formula source", () => CopyFormulaSource(formula)));
        _formulaMenuItems.Add(new Separator { Tag = "FormulaAction" });
        for (var index = 0; index < _formulaMenuItems.Count; index++) menu.Items.Insert(index, _formulaMenuItems[index]);
    }

    private void RemoveFormulaMenuItems()
    {
        if (_formulaMenu is { } menu)
            foreach (var item in _formulaMenuItems) menu.Items.Remove(item);
        _formulaMenuItems.Clear();
        _formulaMenu = null;
    }
}
