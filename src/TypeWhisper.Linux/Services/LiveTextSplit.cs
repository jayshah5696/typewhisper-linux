namespace TypeWhisper.Linux.Services;

/// <summary>
///     Splits a live transcript into the words two updates in a row agree on and the rest, which
///     the engine may still change.
/// </summary>
internal static class LiveTextSplit
{
    /// <summary>Length of the leading part of <paramref name="current" /> that is unchanged, cut at a word end.</summary>
    public static int SettledLength(string? previous, string? current)
    {
        if (string.IsNullOrEmpty(previous) || string.IsNullOrEmpty(current))
        {
            return 0;
        }

        var common = previous.AsSpan().CommonPrefixLength(current);
        // Scripts without spaces settle character by character; a half-heard word never does.
        while (common > 0 && !IsBoundary(previous, common, current))
        {
            common--;
        }

        return common;
    }

    /// <summary>Words, or characters for a text written without spaces.</summary>
    public static int CountWords(string text)
    {
        var words = 0;
        var inWord = false;
        foreach (var character in text)
        {
            if (IsUnspaced(character))
            {
                words++;
                inWord = false;
            }
            else if (char.IsWhiteSpace(character))
            {
                inWord = false;
            }
            else if (!inWord && char.IsLetterOrDigit(character))
            {
                words++;
                inWord = true;
            }
        }

        return words;
    }

    private static bool IsBoundary(string previous, int index, string current)
    {
        return EndsWord(previous, index) && EndsWord(current, index);
    }

    private static bool EndsWord(string text, int index)
    {
        return index == text.Length
               || !IsWordCharacter(text[index])
               || !IsWordCharacter(text[index - 1])
               || IsUnspaced(text[index]);
    }

    private static bool IsWordCharacter(char character) =>
        char.IsLetterOrDigit(character) || char.IsSurrogate(character) || character == '\'';

    // Kana and the common Han blocks.
    private static bool IsUnspaced(char character) =>
        character is (>= '\u3040' and <= '\u30ff') or (>= '\u3400' and <= '\u9fff');
}
