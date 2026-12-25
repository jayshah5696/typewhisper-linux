using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Styling;
using Xunit;

namespace TypeWhisper.UiTests;

/// <summary>
///     A missing DynamicResource paints nothing and fails no build. This resolves every key the views
///     use against the running theme, Fluent's keys included.
/// </summary>
[Collection("ui")]
public sealed partial class ThemeResourceTests(UiSession ui)
{
    [Fact]
    public async Task EveryDynamicResource_ResolvesInBothThemes()
    {
        var source = Path.GetFullPath(Path.Join(UiEnvironment.LocalizationDir, "..", ".."));
        var files = Directory.EnumerateFiles(source, "*.axaml", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .Select(path => (Name: Path.GetFileName(path), Text: File.ReadAllText(path)))
            .ToList();
        Assert.NotEmpty(files);

        var missing = await ui.Session.Dispatch(() => files
            .SelectMany(file => ResourceReference().Matches(file.Text).Select(match => (file.Name, Key: match.Groups[1].Value)))
            .Distinct()
            .Where(reference => new[] { ThemeVariant.Dark, ThemeVariant.Light }
                .Any(variant => !Application.Current!.TryGetResource(reference.Key, variant, out _)))
            .Select(reference => $"{reference.Name}: {reference.Key}")
            .ToList(), CancellationToken.None);

        Assert.Empty(missing);
    }

    [GeneratedRegex(@"DynamicResource\s+(\w+)")]
    private static partial Regex ResourceReference();
}
