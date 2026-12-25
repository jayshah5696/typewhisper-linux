using TypeWhisper.Linux.Services.Insertion;
using Xunit;

namespace TypeWhisper.Linux.Tests;

public sealed class KeyboardLayoutKeysTests
{
    // X key codes: 52 is the key that types Z on a US keyboard, 25 is US W, 29 is US Y.
    [Theory]
    [InlineData(new[] { 52 }, 44)]
    [InlineData(new[] { 25 }, 17)]
    [InlineData(new[] { 52, 52 }, 44)]
    // A Cyrillic layout has no Latin Z, so the Latin one beside it decides.
    [InlineData(new[] { 0, 52 }, 44)]
    // US beside German: the active one is unknown, so there is no safe answer.
    [InlineData(new[] { 52, 29 }, null)]
    [InlineData(new[] { 0 }, null)]
    public void FindOnlyKey_AnswersOnlyWhenEveryLayoutAgrees(int[] keyPerLayout, int? expected)
    {
        var key = KeyboardLayoutKeys.FindOnlyKey('z', 8, 255, (code, layout) =>
            layout < keyPerLayout.Length && keyPerLayout[layout] == code ? 'z' : 0u);

        Assert.Equal(expected, key);
    }
}
