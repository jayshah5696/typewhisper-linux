using Avalonia.Media;
using TypeWhisper.Linux.Services;
using Xunit;

namespace TypeWhisper.Linux.Tests;

public sealed class AccentColorTests
{
    [Theory]
    [InlineData("#1593F5")] // too light for white text as delivered
    [InlineData("#FFE066")]
    [InlineData("#FFFFFF")]
    [InlineData("#000000")]
    [InlineData("#3584E4")] // GNOME blue
    public void Fill_AlwaysCarriesReadableWhiteText(string desktopAccent)
    {
        var fill = AccentColor.ToFill(Color.Parse(desktopAccent));

        Assert.True(AccentColor.Contrast(Colors.White, fill) >= 4.5, $"{desktopAccent} -> {fill}");
    }

    [Fact]
    public void Fill_KeepsAnAccentThatIsAlreadyReadable()
    {
        var accent = Color.Parse("#0F72C8");

        Assert.Equal(accent, AccentColor.ToFill(accent));
    }

    [Theory]
    [InlineData("#1593F5", "#141D26")]
    [InlineData("#000000", "#141D26")]
    [InlineData("#FFE066", "#FFFFFF")]
    [InlineData("#C01C28", "#1A2430")]
    public void Text_IsReadableOnTheSurface(string desktopAccent, string surface)
    {
        var background = Color.Parse(surface);

        var text = AccentColor.ToText(Color.Parse(desktopAccent), background);

        Assert.True(AccentColor.Contrast(text, background) >= 4.5, $"{desktopAccent} on {surface} -> {text}");
    }
}
