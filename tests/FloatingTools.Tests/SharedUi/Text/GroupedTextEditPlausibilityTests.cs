using FloatingTools.App.SharedUi.Text;

namespace FloatingTools.Tests.SharedUi.Text;

public sealed class GroupedTextEditPlausibilityTests
{
    [Theory]
    [InlineData("abc", "abcd", 3, 0, (int)GroupedTextEditKind.Typing, true)]
    [InlineData("abc", "aXc", 1, 1, (int)GroupedTextEditKind.Typing, true)]
    [InlineData("abc", "ab", 3, 0, (int)GroupedTextEditKind.Backspace, true)]
    [InlineData("abc", "ac", 1, 0, (int)GroupedTextEditKind.Delete, true)]
    [InlineData("abc", "a pastedbc", 1, 0, (int)GroupedTextEditKind.Paste, true)]
    [InlineData("abc", "ac", 1, 1, (int)GroupedTextEditKind.Cut, true)]
    [InlineData("abc", "a\nbc", 1, 0, (int)GroupedTextEditKind.Enter, true)]
    [InlineData("abc", "", 3, 0, (int)GroupedTextEditKind.Typing, false)]
    [InlineData("abc", "replacement", 3, 0, (int)GroupedTextEditKind.Paste, false)]
    [InlineData("abc", "ab", 3, 0, (int)GroupedTextEditKind.Typing, false)]
    [InlineData("abc", "abc!", 3, 0, (int)GroupedTextEditKind.Delete, false)]
    [InlineData("abc", "adbc", 1, 0, (int)GroupedTextEditKind.Enter, false)]
    public void ChangeMustMatchPendingEditShape(string before, string after, int start,
        int length, int kind, bool expected) =>
        Assert.Equal(expected, GroupedTextEditPlausibility.Matches(before, after,
            new(start, length), (GroupedTextEditKind)kind));
}
