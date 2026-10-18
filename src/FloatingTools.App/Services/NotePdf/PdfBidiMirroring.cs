namespace FloatingTools.App.Services.NotePdf;

/// <summary>
/// In a right-to-left run WPF draws a paired character such as "(" with the glyph of its
/// counterpart ")" (Unicode's Bidi_Mirroring_Glyph), while the run's text keeps the character
/// that was written. A PDF maps a glyph to one character, so writing WPF's glyph would make the
/// text read ")". Such a glyph is therefore written as the character's own glyph, flipped
/// horizontally about its advance box: the same picture, and the right text.
/// </summary>
internal static class PdfBidiMirroring
{
    private static readonly Dictionary<char, char> Pairs = BuildPairs(
        "()", "[]", "{}", "<>", "«»", "‹›", "⁅⁆", "⁽⁾", "₍₎",
        "∈∋", "∉∌", "∊∍", "≤≥", "≦≧", "≪≫",
        "⊂⊃", "⊄⊅", "⊆⊇", "≺≻", "≼≽",
        "〈〉", "⟦⟧", "⟨⟩", "⟪⟫", "⦃⦄", "⦅⦆",
        "〈〉", "《》", "「」", "『』", "【】", "〔〕",
        "（）", "［］", "｛｝");

    public static bool TryGetMirror(char character, out char mirror) => Pairs.TryGetValue(character, out mirror);

    private static Dictionary<char, char> BuildPairs(params string[] pairs)
    {
        var map = new Dictionary<char, char>();
        foreach (var pair in pairs)
        {
            map[pair[0]] = pair[1];
            map[pair[1]] = pair[0];
        }

        return map;
    }
}
