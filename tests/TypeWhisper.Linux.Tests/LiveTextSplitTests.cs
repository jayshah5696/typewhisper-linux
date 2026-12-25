using TypeWhisper.Linux.Services;
using Xunit;

namespace TypeWhisper.Linux.Tests;

public sealed class LiveTextSplitTests
{
    [Theory]
    [InlineData(null, "Hello", "")]
    [InlineData("Hello", null, "")]
    [InlineData("Hello wor", "Hello world", "Hello ")]
    [InlineData("Hello world", "Hello world again", "Hello world")]
    [InlineData("I can meet", "I can't meet", "I ")]
    [InlineData("Send it", "Spend it", "")]
    [InlineData("Same text", "Same text", "Same text")]
    [InlineData("今日は天", "今日は天気", "今日は天")]
    public void SettledText_IsWhatTwoUpdatesAgreeOn_UpToAWordEnd(string? previous, string? current, string expected)
    {
        Assert.Equal(expected, current?[..LiveTextSplit.SettledLength(previous, current)] ?? "");
    }

    [Theory]
    [InlineData("", 0)]
    [InlineData("  ", 0)]
    [InlineData("Hello, world!", 2)]
    [InlineData("I can't - really", 3)]
    [InlineData("今日は", 3)]
    public void CountWords_CountsWordsOrUnspacedCharacters(string text, int expected)
    {
        Assert.Equal(expected, LiveTextSplit.CountWords(text));
    }
}
