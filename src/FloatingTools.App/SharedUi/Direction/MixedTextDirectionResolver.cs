namespace FloatingTools.App.SharedUi.Direction;

/// <summary>
/// The direction rule for chat-style text, where a line that opens with a Latin word
/// may still be mostly Hebrew ("Windows מאפשר צילום מסך מהיר").
/// </summary>
/// <remarks>
/// A line is right-to-left when its first strong letter is Hebrew, or when it opens
/// with English but has strictly more Hebrew words than English words. The rule is
/// monotonic while typing: words are only ever added at the end, so a line can change
/// from left-to-right to right-to-left once, and not back, as Hebrew words accumulate.
/// </remarks>
public static class MixedTextDirectionResolver
{
    public static TextDirectionResolution ResolveLine(string? line)
    {
        var firstStrong = TextDirectionResolver.Resolve(line);
        if (firstStrong.Direction != TextDirection.LeftToRight)
        {
            return firstStrong;
        }

        var leftToRightWords = 0;
        var rightToLeftWords = 0;
        foreach (var word in line!.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            switch (TextDirectionResolver.Resolve(word).Direction)
            {
                case TextDirection.LeftToRight:
                    leftToRightWords++;
                    break;
                case TextDirection.RightToLeft:
                    rightToLeftWords++;
                    break;
            }
        }

        return rightToLeftWords > leftToRightWords
            ? new TextDirectionResolution(TextDirection.RightToLeft, TextDirectionAlignment.Right)
            : firstStrong;
    }

    /// <summary>
    /// The direction of the first non-neutral line: what the first sent paragraph will
    /// use. Lines with no strong letter (blank, digits, punctuation) are skipped.
    /// </summary>
    public static TextDirectionResolution ResolveFirstParagraph(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return TextDirectionResolver.Resolve(null);
        }

        foreach (var line in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var resolution = ResolveLine(line);
            if (resolution.Direction != TextDirection.Neutral)
            {
                return resolution;
            }
        }

        return TextDirectionResolver.Resolve(null);
    }
}
