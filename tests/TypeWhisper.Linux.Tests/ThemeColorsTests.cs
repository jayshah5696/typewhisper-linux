using System.Text.RegularExpressions;
using System.Xml.Linq;
using Avalonia.Media;
using TypeWhisper.Core.Models;
using TypeWhisper.Linux.Services;
using Xunit;

namespace TypeWhisper.Linux.Tests;

/// <summary>
///     Guards the Light/Dark palette in Resources/ThemeColors.axaml: both variants define the same
///     keys, and every key a view references exists, since a missing DynamicResource renders
///     nothing instead of failing the build.
/// </summary>
public sealed partial class ThemeColorsTests
{
    private static readonly XNamespace s_xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void LightAndDark_DefineTheSameKeys()
    {
        var variants = LoadVariants();

        Assert.NotEmpty(variants["Dark"]);
        Assert.Equal(variants["Dark"].Order(StringComparer.Ordinal), variants["Light"].Order(StringComparer.Ordinal));
    }

    [Fact]
    public void EveryReferencedThemeKey_IsDefined()
    {
        // Keys Fluent owns are resolved against the real theme in ThemeResourceTests (UI tests).
        var defined = LoadVariants()["Dark"];
        var root = Path.Join(FindRepositoryRoot(), "src", "TypeWhisper.Linux");
        var sizes = File.ReadAllText(Path.Join(root, "Resources", "Typography.axaml"));

        var missing = ViewFiles(root)
            .SelectMany(path => ThemeKeyReference().Matches(File.ReadAllText(path))
                .Select(match => (File: Path.GetFileName(path), Key: match.Groups[1].Value)))
            .Where(reference => !defined.Contains(reference.Key)
                                && !sizes.Contains($"x:Key=\"{reference.Key}\"", StringComparison.Ordinal))
            .Select(reference => $"{reference.File}: {reference.Key}")
            .Distinct()
            .ToList();

        Assert.Empty(missing);
    }

    /// <summary>WCAG AA for the text and surface pairs the views combine.</summary>
    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void TextColors_MeetAaContrastOnTheirSurfaces(string variant)
    {
        var colors = LoadColors(variant);
        string[] surfaces = ["TwWindowBackgroundBrush", "TwSurfaceBrush", "TwSurfaceAltBrush", "TwSurfaceRaisedBrush", "TwSurfaceSunkenBrush"];
        string[] texts =
        [
            "TwTextStrongBrush", "TwTextPrimaryBrush", "TwTextBodyBrush", "TwTextMutedBrush", "TwTextSecondaryBrush",
            "TwTextTertiaryBrush", "TwAccentTextBrush", "TwWarningTextBrush", "TwErrorTextBrush", "TwSuccessTextBrush",
        ];
        var pairs = surfaces.SelectMany(surface => texts.Select(text => (Text: text, Surface: surface)))
            .Append(("TwOnAccentBrush", "TwAccentBrush"))
            .Append(("TwAccentSubtleTextBrush", "TwAccentSubtleBrush"))
            .Append(("TwTextStrongBrush", "TwNavSelectedBrush"));

        var failures = pairs
            .Select(pair => (pair, Ratio: AccentColor.Contrast(colors[pair.Item1], colors[pair.Item2])))
            .Where(result => result.Ratio < 4.5)
            .Select(result => $"{result.pair.Item1} on {result.pair.Item2}: {result.Ratio:0.00}")
            .ToList();

        Assert.Empty(failures);
    }

    /// <summary>
    ///     Text sizes and corner radii come from the shared scale, which is also what the text size
    ///     setting changes. Icon glyphs keep literal sizes; the overlay windows have fixed sizes.
    /// </summary>
    [Fact]
    public void Views_UseTheSharedTypeAndRadiusScale()
    {
        var root = Path.Join(FindRepositoryRoot(), "src", "TypeWhisper.Linux");
        string[] fixedSize = ["DictationOverlayWindow.axaml", "LiveTextWindow.axaml", "LearnedCorrectionToastWindow.axaml"];
        double[] radii = [0, 2, 6, 10, 999];

        var violations = ViewFiles(root)
            .Where(path => !fixedSize.Contains(Path.GetFileName(path)))
            .SelectMany(path => XDocument.Load(path).Descendants().SelectMany(element => ScaleViolations(element, radii))
                .Select(violation => $"{Path.GetFileName(path)}: {violation}"))
            .Distinct()
            .ToList();

        Assert.Empty(violations);
    }

    private static IEnumerable<string> ScaleViolations(XElement element, double[] radii)
    {
        var isIcon = element.Name.LocalName is "SymbolIcon" or "PathIcon";
        var isSetter = element.Name.LocalName == "Setter";
        var fontSize = isSetter && element.Attribute("Property")?.Value == "FontSize"
            ? element.Attribute("Value")?.Value
            : element.Attribute("FontSize")?.Value;
        if (!isIcon && double.TryParse(fontSize, System.Globalization.CultureInfo.InvariantCulture, out _))
        {
            yield return $"literal FontSize {fontSize}";
        }

        var radius = isSetter && element.Attribute("Property")?.Value == "CornerRadius"
            ? element.Attribute("Value")?.Value
            : element.Attribute("CornerRadius")?.Value;
        if (double.TryParse(radius, System.Globalization.CultureInfo.InvariantCulture, out var value) && !radii.Contains(value))
        {
            yield return $"CornerRadius {radius}";
        }
    }

    private static IEnumerable<string> ViewFiles(string root) =>
        Directory.EnumerateFiles(root, "*.axaml", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                           && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));

    private static Dictionary<string, Color> LoadColors(string variant)
    {
        var path = Path.Join(FindRepositoryRoot(), "src", "TypeWhisper.Linux", "Resources", "ThemeColors.axaml");
        return XDocument.Load(path)
            .Descendants()
            .Single(element => element.Name.LocalName == "ResourceDictionary" && element.Attribute(s_xaml + "Key")?.Value == variant)
            .Elements()
            .ToDictionary(
                element => element.Attribute(s_xaml + "Key")!.Value,
                element => Color.Parse(element.Attribute("Color")!.Value),
                StringComparer.Ordinal);
    }

    [Theory]
    [InlineData(InterfaceTheme.System, "Default")]
    [InlineData(InterfaceTheme.Light, "Light")]
    [InlineData(InterfaceTheme.Dark, "Dark")]
    [InlineData((InterfaceTheme)42, "Dark")]
    public void ToThemeVariant_MapsSavedTheme(InterfaceTheme theme, string expected)
    {
        Assert.Equal(expected, InterfaceThemeService.ToThemeVariant(theme).Key.ToString());
    }

    private static Dictionary<string, HashSet<string>> LoadVariants()
    {
        var path = Path.Join(FindRepositoryRoot(), "src", "TypeWhisper.Linux", "Resources", "ThemeColors.axaml");
        return XDocument.Load(path)
            .Descendants()
            .Where(element => element.Name.LocalName == "ResourceDictionary" && element.Attribute(s_xaml + "Key") is not null)
            .ToDictionary(
                element => element.Attribute(s_xaml + "Key")!.Value,
                element => element.Elements()
                    .Select(child => child.Attribute(s_xaml + "Key")?.Value)
                    .OfType<string>()
                    .ToHashSet(StringComparer.Ordinal));
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Join(directory.FullName, "TypeWhisper.slnx")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not find the repository root from the test output directory.");
    }

    [GeneratedRegex(@"DynamicResource\s+(Tw\w+)")]
    private static partial Regex ThemeKeyReference();
}
