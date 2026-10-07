using System.Globalization;

namespace FloatingTools.App.Notes;

internal enum NoteTextEditKind
{
    Typing,
    Backspace,
    Delete,
    Paste,
    Cut,
    Enter
}

internal readonly record struct NoteTextSelection(int Start, int Length);
internal readonly record struct NoteTextHistoryState(string Text, NoteTextSelection Selection);

/// <summary>
/// Per-editor text history. Completed groups hold only the changed span and
/// selection endpoints; the open group temporarily retains its starting text.
/// All time values are monotonic milliseconds supplied by the caller.
/// </summary>
internal sealed class NoteTextUndoHistory
{
    internal const int PauseMilliseconds = 1000;
    internal const int WordBoundaryLength = 50;
    internal const int MaximumGroups = 200;

    private readonly List<TextDelta> _undo = [];
    private readonly List<TextDelta> _redo = [];
    private OpenGroup? _open;
    private string _text;
    private bool _composing;

    internal NoteTextUndoHistory(string initialText) => _text = initialText;

    internal bool CanUndo => _open is not null || _undo.Count > 0;
    internal bool CanRedo => _redo.Count > 0;
    internal bool HasOpenGroup => _open is not null;
    internal bool IsComposing => _composing;
    internal int UndoGroupCount => _undo.Count + (_open is null ? 0 : 1);
    internal string CurrentText => _text;

    internal void BeginComposition() => _composing = true;

    internal void EndComposition()
    {
        _composing = false;
        if (_open is { Mode: NoteTextEditKind.Typing } group
            && ChangedLength(group.StartText, _text) >= WordBoundaryLength
            && group.LastEditEndsAtBoundary)
            CloseGroup();
    }

    internal void RecordChange(
        string text,
        NoteTextSelection before,
        NoteTextSelection after,
        NoteTextEditKind kind,
        long nowMilliseconds)
    {
        if (text == _text) return;

        var inserted = TextDelta.Create(_text, text, default, default).Inserted;

        if (_open is { } active
            && (nowMilliseconds - active.LastEditMilliseconds >= PauseMilliseconds
                || !CanExtend(active.Mode, kind)))
            CloseGroup();

        // A new edit abandons the redo branch, even if it eventually cancels
        // itself out before this open group is committed.
        _redo.Clear();
        _open ??= new OpenGroup(_text, before, kind, nowMilliseconds);
        _text = text;
        _open.After = after;
        _open.LastEditMilliseconds = nowMilliseconds;
        _open.LastEditEndsAtBoundary = kind == NoteTextEditKind.Typing
            && IsNaturalBoundary(inserted);

        if (kind is NoteTextEditKind.Paste or NoteTextEditKind.Cut or NoteTextEditKind.Enter)
        {
            CloseGroup();
            return;
        }

        if (!_composing && _open.Mode == NoteTextEditKind.Typing
            && ChangedLength(_open.StartText, _text) >= WordBoundaryLength
            && _open.LastEditEndsAtBoundary)
            CloseGroup();
    }

    internal void CloseAfterPause(long nowMilliseconds)
    {
        if (!_composing && _open is { } group
            && nowMilliseconds - group.LastEditMilliseconds >= PauseMilliseconds)
            CloseGroup();
    }

    internal int MillisecondsUntilPause(long nowMilliseconds) => _open is null
        ? 0
        : (int)Math.Clamp(PauseMilliseconds - (nowMilliseconds - _open.LastEditMilliseconds), 1,
            PauseMilliseconds);

    internal void CloseGroup()
    {
        if (_open is not { } group) return;
        _open = null;
        if (group.StartText == _text) return;
        _undo.Add(TextDelta.Create(group.StartText, _text, group.Before, group.After));
        if (_undo.Count > MaximumGroups) _undo.RemoveAt(0);
    }

    internal void UpdateAfterSelection(NoteTextSelection selection)
    {
        if (_open is { } group)
            group.After = selection;
        else if (_undo.Count > 0)
            _undo[^1] = _undo[^1] with { After = selection };
    }

    internal bool TryUndo(out NoteTextHistoryState state)
    {
        CloseGroup();
        if (_undo.Count == 0)
        {
            state = default;
            return false;
        }

        var delta = _undo[^1];
        if (!delta.TryReverse(_text, out var text))
        {
            Reset(_text);
            state = default;
            return false;
        }

        _undo.RemoveAt(_undo.Count - 1);
        _redo.Add(delta);
        _text = text;
        state = new(text, delta.Before);
        return true;
    }

    internal bool TryRedo(out NoteTextHistoryState state)
    {
        CloseGroup();
        if (_redo.Count == 0)
        {
            state = default;
            return false;
        }

        var delta = _redo[^1];
        if (!delta.TryForward(_text, out var text))
        {
            Reset(_text);
            state = default;
            return false;
        }

        _redo.RemoveAt(_redo.Count - 1);
        _undo.Add(delta);
        _text = text;
        state = new(text, delta.After);
        return true;
    }

    internal void Reset(string externalText)
    {
        _text = externalText;
        _open = null;
        _undo.Clear();
        _redo.Clear();
        _composing = false;
    }

    private static bool CanExtend(NoteTextEditKind open, NoteTextEditKind next) =>
        open switch
        {
            NoteTextEditKind.Typing => next is NoteTextEditKind.Typing or NoteTextEditKind.Backspace,
            NoteTextEditKind.Backspace => next == NoteTextEditKind.Backspace,
            NoteTextEditKind.Delete => next == NoteTextEditKind.Delete,
            _ => false
        };

    private static int ChangedLength(string before, string after) =>
        TextDelta.Create(before, after, default, default).Inserted.Length;

    private static bool IsNaturalBoundary(string text)
    {
        if (text.Length == 0) return false;
        var final = text[^1];
        if (char.IsWhiteSpace(final)) return true;
        return char.GetUnicodeCategory(final) is
            UnicodeCategory.ConnectorPunctuation or UnicodeCategory.DashPunctuation or
            UnicodeCategory.OpenPunctuation or UnicodeCategory.ClosePunctuation or
            UnicodeCategory.InitialQuotePunctuation or UnicodeCategory.FinalQuotePunctuation or
            UnicodeCategory.OtherPunctuation;
    }

    private sealed class OpenGroup(
        string startText, NoteTextSelection before, NoteTextEditKind mode, long lastEditMilliseconds)
    {
        internal string StartText { get; } = startText;
        internal NoteTextSelection Before { get; } = before;
        internal NoteTextSelection After { get; set; } = before;
        internal NoteTextEditKind Mode { get; } = mode;
        internal long LastEditMilliseconds { get; set; } = lastEditMilliseconds;
        internal bool LastEditEndsAtBoundary { get; set; }
    }

    private sealed record TextDelta(
        int PrefixLength, int BeforeLength, int AfterLength,
        string Removed, string Inserted,
        NoteTextSelection Before, NoteTextSelection After)
    {
        internal static TextDelta Create(string before, string after,
            NoteTextSelection beforeSelection, NoteTextSelection afterSelection)
        {
            var prefix = 0;
            while (prefix < before.Length && prefix < after.Length
                   && before[prefix] == after[prefix]) prefix++;
            var suffix = 0;
            while (suffix < before.Length - prefix && suffix < after.Length - prefix
                   && before[^(suffix + 1)] == after[^(suffix + 1)]) suffix++;
            return new(prefix, before.Length, after.Length,
                before.Substring(prefix, before.Length - prefix - suffix),
                after.Substring(prefix, after.Length - prefix - suffix),
                beforeSelection, afterSelection);
        }

        internal bool TryReverse(string current, out string previous) =>
            TryApply(current, AfterLength, Inserted, Removed, out previous);

        internal bool TryForward(string current, out string next) =>
            TryApply(current, BeforeLength, Removed, Inserted, out next);

        private bool TryApply(string current, int expectedLength, string oldSpan,
            string replacement, out string result)
        {
            result = current;
            if (current.Length != expectedLength || PrefixLength + oldSpan.Length > current.Length
                || !current.AsSpan(PrefixLength, oldSpan.Length).SequenceEqual(oldSpan))
                return false;
            result = string.Concat(current.AsSpan(0, PrefixLength), replacement,
                current.AsSpan(PrefixLength + oldSpan.Length));
            return true;
        }
    }
}
