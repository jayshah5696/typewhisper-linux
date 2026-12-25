using TypeWhisper.Linux.Services;
using Xunit;

namespace TypeWhisper.Linux.Tests;

public sealed class MotionPreferenceTests
{
    [Theory]
    [InlineData("true\n", true)]
    [InlineData("false\n", false)]
    [InlineData("", true)] // no gsettings, or no such key
    public async Task Gnome_FollowsEnableAnimations(string output, bool expected)
    {
        var runner = new FakeProcessRunner { Default = new ProcessRunResult(true, false, 0, output, "") };

        Assert.Equal(expected, await new MotionPreference(runner).ReadGnomeAsync());
    }

    [Theory]
    [InlineData("[KDE]\nAnimationDurationFactor=0\n", false)]
    [InlineData("[KDE]\nAnimationDurationFactor=0.5\n", true)]
    [InlineData("[KDE]\nSingleClick=false\n", true)]
    public void Kde_FollowsAnimationSpeed(string content, bool expected)
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, content);
            Assert.Equal(expected, MotionPreference.ReadKde(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Kde_AllowsMotionWithoutAFile() => Assert.True(MotionPreference.ReadKde("/nonexistent/kdeglobals"));
}
