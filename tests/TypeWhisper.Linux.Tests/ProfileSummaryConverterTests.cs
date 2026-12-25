using System.Globalization;
using TypeWhisper.Core.Models;
using TypeWhisper.Linux.Converters;
using TypeWhisper.Linux.Services.Localization;
using Xunit;

namespace TypeWhisper.Linux.Tests;

public sealed class ProfileSummaryConverterTests
{
    [Fact]
    public void Convert_WithProfile_ReturnsFormattedSummary()
    {
        var profile = new Profile
        {
            Id = "p1",
            Name = "Auto Format",
            ProcessNames = ["code", "cursor"],
            UrlPatterns = ["github.com"],
        };

        var result = ProfileSummaryConverter.Instance.Convert(
            profile,
            typeof(string),
            null,
            CultureInfo.InvariantCulture
        );

        Assert.Equal("App rules: 2, website rules: 1", result);
    }

    [Fact]
    public void Convert_WithZeroRules_ReturnsZeroCounts()
    {
        var profile = new Profile
        {
            Id = "p2",
            Name = "Empty Profile",
            ProcessNames = [],
            UrlPatterns = [],
        };

        var result = ProfileSummaryConverter.Instance.Convert(
            profile,
            typeof(string),
            null,
            CultureInfo.InvariantCulture
        );

        Assert.Equal("App rules: 0, website rules: 0", result);
    }

    [Fact]
    public void Convert_MultiValue_ReturnsFormattedSummary()
    {
        var profile = new Profile
        {
            Id = "p1",
            Name = "Auto Format",
            ProcessNames = ["code", "cursor"],
            UrlPatterns = ["github.com"],
        };

        var result = ProfileSummaryConverter.Instance.Convert(
            [profile, "en"],
            typeof(string),
            null,
            CultureInfo.InvariantCulture
        );

        Assert.Equal("App rules: 2, website rules: 1", result);
    }

    [Theory]
    [InlineData("en", "App rules: 0, website rules: 0")]
    [InlineData("de", "App-Regeln: 0, Website-Regeln: 0")]
    [InlineData("es", "Reglas de app: 0, de sitio: 0")]
    [InlineData("ru", "Правил приложений: 0, сайтов: 0")]
    public void Convert_AcrossAllLanguages_UsesLocalizedSummary(string lang, string expected)
    {
        var originalLang = Loc.Instance.CurrentLanguage;
        try
        {
            Loc.Instance.CurrentLanguage = lang;
            var profile = new Profile
            {
                Id = "test",
                Name = "Test",
                ProcessNames = [],
                UrlPatterns = [],
            };

            var result = ProfileSummaryConverter.Instance.Convert(
                profile,
                typeof(string),
                null,
                CultureInfo.InvariantCulture
            );

            Assert.Equal(expected, result);
        }
        finally
        {
            Loc.Instance.CurrentLanguage = originalLang;
        }
    }

    [Fact]
    public void Convert_NonProfile_ReturnsEmptyString()
    {
        var result = ProfileSummaryConverter.Instance.Convert(
            "not a profile",
            typeof(string),
            null,
            CultureInfo.InvariantCulture
        );

        Assert.Equal(string.Empty, result);
    }
}
