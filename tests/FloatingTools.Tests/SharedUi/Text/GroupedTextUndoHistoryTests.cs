using FloatingTools.App.SharedUi.Text;

namespace FloatingTools.Tests.SharedUi.Text;

public sealed class GroupedTextUndoHistoryTests
{
    [Theory]
    [InlineData("I want to go to the store today")]
    [InlineData("אני רוצה ללכת היום לקניות")]
    [InlineData("שלום WPF 123 and hello")]
    public void ContinuousShortTyping_IsOneUndoRedoGroup(string text)
    {
        var history = Type(text);

        Assert.Equal(1, history.UndoGroupCount);
        Assert.True(history.TryUndo(out var undone));
        Assert.Equal("", undone.Text);
        Assert.True(history.TryRedo(out var redone));
        Assert.Equal(text, redone.Text);
    }

    [Fact]
    public void ThousandMillisecondPause_ClosesGroupWithoutSleeping()
    {
        var history = new GroupedTextUndoHistory("");
        history.RecordChange("first", new(0, 0), new(5, 0), GroupedTextEditKind.Typing, 0);
        history.CloseAfterPause(999);
        Assert.True(history.HasOpenGroup);
        history.CloseAfterPause(1000);
        Assert.False(history.HasOpenGroup);
        history.RecordChange("first second", new(5, 0), new(12, 0),
            GroupedTextEditKind.Typing, 1100);

        Assert.True(history.TryUndo(out var second));
        Assert.Equal("first", second.Text);
        Assert.True(history.TryUndo(out var first));
        Assert.Empty(first.Text);
    }

    [Fact]
    public void FiftyCharacters_WaitsForTheNextWhitespaceOrPunctuation()
    {
        var history = Type(new string('a', 55));
        Assert.True(history.HasOpenGroup);
        Assert.Equal(1, history.UndoGroupCount);

        history.RecordChange(new string('a', 55) + ",", new(55, 0), new(56, 0),
            GroupedTextEditKind.Typing, 560);

        Assert.False(history.HasOpenGroup);
        Assert.Equal(1, history.UndoGroupCount);
    }

    [Fact]
    public void LongContinuousParagraph_UsesSeveralWordBoundedGroups()
    {
        var text = string.Concat(Enumerable.Repeat("example word and more text ", 9));
        var history = Type(text);
        history.CloseGroup();

        Assert.InRange(history.UndoGroupCount, 3, 7);
        var steps = 0;
        while (history.TryUndo(out _)) steps++;
        Assert.InRange(steps, 3, 7);
        while (history.TryRedo(out _)) { }
        Assert.Equal(text, history.CurrentText);
    }

    [Fact]
    public void UndoThenNewTyping_ClearsOldRedoBranch()
    {
        var history = new GroupedTextUndoHistory("");
        history.RecordChange("A", new(0, 0), new(1, 0), GroupedTextEditKind.Typing, 0);
        history.CloseGroup();
        history.RecordChange("AB", new(1, 0), new(2, 0), GroupedTextEditKind.Typing, 10);
        Assert.True(history.TryUndo(out var state));
        Assert.Equal("A", state.Text);
        history.RecordChange("AC", new(1, 0), new(2, 0), GroupedTextEditKind.Typing, 20);

        Assert.False(history.CanRedo);
        Assert.False(history.TryRedo(out _));
    }

    [Fact]
    public void HistoryDepth_IsBoundedAtTwoHundredGroups()
    {
        var history = new GroupedTextUndoHistory("");
        for (var i = 0; i < 205; i++)
        {
            var before = history.CurrentText;
            history.RecordChange(before + "x", new(before.Length, 0), new(before.Length + 1, 0),
                GroupedTextEditKind.Typing, i * 1100L);
            history.CloseGroup();
        }

        Assert.Equal(GroupedTextUndoHistory.MaximumGroups, history.UndoGroupCount);
        var undone = 0;
        while (history.TryUndo(out _)) undone++;
        Assert.Equal(200, undone);
        Assert.Equal(new string('x', 5), history.CurrentText);
    }

    [Fact]
    public void BackspaceCorrection_JoinsTypingButIndependentBackspaceGroups()
    {
        var history = Type("helo");
        history.RecordChange("hel", new(4, 0), new(3, 0), GroupedTextEditKind.Backspace, 50);
        history.RecordChange("hello", new(3, 0), new(5, 0), GroupedTextEditKind.Typing, 60);
        Assert.Equal(1, history.UndoGroupCount);
        Assert.True(history.TryUndo(out var corrected));
        Assert.Empty(corrected.Text);

        history.Reset("hello");
        history.RecordChange("hell", new(5, 0), new(4, 0), GroupedTextEditKind.Backspace, 2000);
        history.RecordChange("hel", new(4, 0), new(3, 0), GroupedTextEditKind.Backspace, 2010);
        Assert.True(history.TryUndo(out var removed));
        Assert.Equal("hello", removed.Text);
    }

    [Fact]
    public void ForwardDeleteRun_AndSelectionReplacement_AreNaturalGroups()
    {
        var history = new GroupedTextUndoHistory("abcde");
        history.RecordChange("bcde", new(0, 0), new(0, 0), GroupedTextEditKind.Delete, 0);
        history.RecordChange("cde", new(0, 0), new(0, 0), GroupedTextEditKind.Delete, 10);
        Assert.True(history.TryUndo(out var deleted));
        Assert.Equal("abcde", deleted.Text);

        history.Reset("abcde");
        history.RecordChange("aXe", new(1, 3), new(2, 0), GroupedTextEditKind.Typing, 0);
        history.RecordChange("aXYe", new(2, 0), new(3, 0), GroupedTextEditKind.Typing, 10);
        Assert.True(history.TryUndo(out var replaced));
        Assert.Equal("abcde", replaced.Text);
        Assert.Equal(new GroupedTextSelection(1, 3), replaced.Selection);
    }

    [Fact]
    public void PasteCutAndEnter_AreSeparateAtomicSteps()
    {
        var history = Type("ab");
        history.RecordChange("ab pasted", new(2, 0), new(9, 0), GroupedTextEditKind.Paste, 30);
        history.RecordChange("ab ", new(3, 6), new(3, 0), GroupedTextEditKind.Cut, 40);
        history.RecordChange("ab \n", new(3, 0), new(4, 0), GroupedTextEditKind.Enter, 50);

        Assert.Equal(4, history.UndoGroupCount);
        Assert.True(history.TryUndo(out var afterEnter));
        Assert.Equal("ab ", afterEnter.Text);
        Assert.True(history.TryUndo(out var afterCut));
        Assert.Equal("ab pasted", afterCut.Text);
        Assert.True(history.TryUndo(out var afterPaste));
        Assert.Equal("ab", afterPaste.Text);
    }

    [Fact]
    public void Composition_DefersPauseAndLengthBoundaryUntilCommit()
    {
        var history = new GroupedTextUndoHistory("");
        history.BeginComposition();
        history.RecordChange(new string('א', 52) + " ", new(0, 0), new(53, 0),
            GroupedTextEditKind.Typing, 0);
        history.CloseAfterPause(1500);
        Assert.True(history.HasOpenGroup);

        history.EndComposition();
        Assert.False(history.HasOpenGroup);
        Assert.True(history.TryUndo(out var state));
        Assert.Empty(state.Text);
    }

    [Fact]
    public void ExternalChange_DiscardsBothBranches()
    {
        var history = Type("hello");
        Assert.True(history.TryUndo(out _));
        history.Reset("external normalized text");

        Assert.False(history.CanUndo);
        Assert.False(history.CanRedo);
    }

    private static GroupedTextUndoHistory Type(string text)
    {
        var history = new GroupedTextUndoHistory("");
        for (var i = 0; i < text.Length; i++)
            history.RecordChange(text[..(i + 1)], new(i, 0), new(i + 1, 0),
                GroupedTextEditKind.Typing, i * 10L);
        return history;
    }
}
