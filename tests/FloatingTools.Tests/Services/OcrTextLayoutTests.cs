using FloatingTools.App.Services;

namespace FloatingTools.Tests.Services;

public sealed class OcrTextLayoutTests
{
    private static OcrRawLine Box(string text, double left, double top, double width = 300, double height = 20, double confidence = 0.99) =>
        new(text, confidence, new OcrBounds(left, top, width, height));

    [Fact]
    public void Compose_OrdersRowsTopToBottomAndBoxesLeftToRight()
    {
        var (text, lines) = OcrTextLayout.Compose(
        [
            Box("second line", 10, 40),
            Box("right", 200, 10, width: 60),
            Box("first", 10, 11, width: 60)
        ]);

        Assert.Equal("first right second line", text);
        Assert.Equal(["first", "right", "second line"], lines.Select(line => line.Text));
    }

    [Fact]
    public void Compose_JoinsWrappedProseAndKeepsParagraphGaps()
    {
        var (text, _) = OcrTextLayout.Compose(
        [
            Box("The first paragraph wraps", 10, 10),
            Box("onto a second line.", 10, 32),
            Box("A new paragraph starts", 10, 80),
            Box("after a gap.", 10, 102)
        ]);

        Assert.Equal("The first paragraph wraps onto a second line.\n\nA new paragraph starts after a gap.", text);
    }

    [Fact]
    public void Compose_ReadsSideBySideColumnsColumnByColumn()
    {
        var (text, _) = OcrTextLayout.Compose(
        [
            Box("Left one", 10, 10, width: 200), Box("Right one", 400, 10, width: 200),
            Box("left two", 10, 32, width: 200), Box("right two", 400, 32, width: 200),
            Box("left three.", 10, 54, width: 200), Box("right three.", 400, 54, width: 200)
        ]);

        Assert.Equal("Left one left two left three.\n\nRight one right two right three.", text);
    }

    [Fact]
    public void Compose_AFullWidthHeadingIsNotMistakenForColumns()
    {
        var (text, _) = OcrTextLayout.Compose(
        [
            Box("A heading across the whole width", 10, 10, width: 590),
            Box("Name", 10, 40, width: 60), Box("Value", 400, 40, width: 60),
            Box("Alpha", 10, 62, width: 60), Box("1", 400, 62, width: 20),
            Box("Beta", 10, 84, width: 60), Box("2", 400, 84, width: 20)
        ]);

        Assert.StartsWith("A heading across the whole width", text, StringComparison.Ordinal);
        Assert.Contains("Name Value", text, StringComparison.Ordinal);
        Assert.Contains("Alpha 1", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Compose_KeepsCodeLinesAndTheirIndentation()
    {
        // 10 px per character: "    return" starts four characters to the right.
        var (text, _) = OcrTextLayout.Compose(
        [
            Box("def area(r):", 10, 10, width: 120),
            Box("return 3.14 * r ** 2", 50, 32, width: 200),
            Box("print(area(2))", 10, 54, width: 140)
        ]);

        Assert.Equal("def area(r):\n    return 3.14 * r ** 2\nprint(area(2))", text);
    }

    [Fact]
    public void Compose_CleansEveryLineAndDropsLinesThatWereOnlyNoise()
    {
        var (text, lines) = OcrTextLayout.Compose(
        [
            Box("■ ● ◆", 10, 10),
            Box("¢ Debug: 1,688 passed", 10, 32),
            Box("😀", 10, 54)
        ]);

        Assert.Equal("Debug: 1,688 passed", text);
        Assert.Single(lines);
    }

    [Fact]
    public void Compose_NoLinesIsEmpty()
    {
        var (text, lines) = OcrTextLayout.Compose([]);

        Assert.Empty(text);
        Assert.Empty(lines);
    }
}
