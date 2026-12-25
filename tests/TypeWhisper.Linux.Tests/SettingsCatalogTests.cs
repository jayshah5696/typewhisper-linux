using System.Text.RegularExpressions;
using System.Xml.Linq;
using TypeWhisper.Linux.Services;
using TypeWhisper.Linux.ViewModels.Sections;
using Xunit;

namespace TypeWhisper.Linux.Tests;

/// <summary>Search can only show a setting that the catalog lists, so the two are compared here.</summary>
public sealed partial class SettingsCatalogTests
{
    private static readonly string[] s_inputs =
        ["ToggleSwitch", "ComboBox", "SearchableComboBox", "Slider", "NumericUpDown", "TextBox", "ShortcutBox", "CheckBox", "Expander"];

    // Fields that filter a list or fill in a new entry; they hold no saved setting.
    private static readonly string[] s_notSettings =
    [
        "Dictation.ModelSearch", "Dictation.ModelFilterLive", "Dictation.ProcessNamePlaceholder",
        "Dictation.InsertionStrategy", "Advanced.DiagnosticLogRetention",
    ];

    [Theory]
    [InlineData(typeof(DictationSectionViewModel), "DictationSection")]
    [InlineData(typeof(ShortcutsSectionViewModel), "ShortcutsSection")]
    [InlineData(typeof(GeneralSectionViewModel), "GeneralSection")]
    [InlineData(typeof(AppearanceSectionViewModel), "AppearanceSection")]
    [InlineData(typeof(AdvancedSectionViewModel), "AdvancedSection")]
    public void Catalog_ListsEverySettingOnThePage(Type section, string view)
    {
        var path = Path.Join(FindRepositoryRoot(), "src", "TypeWhisper.Linux", "Views", "Sections", view + ".axaml");
        var onPage = XDocument.Load(path).Descendants()
            .Where(element => s_inputs.Contains(element.Name.LocalName))
            .Select(element => element.Attribute("AutomationProperties.Name")?.Value ?? element.Attribute("Content")?.Value)
            .Select(name => LocalizedName().Match(name ?? "").Groups[1].Value)
            .Where(key => key.Length > 0)
            .Except(s_notSettings)
            .Order(StringComparer.Ordinal);

        var listed = SettingsCatalog.All.Where(entry => entry.Section == section).Select(entry => entry.LabelKey);

        Assert.Equal(onPage, listed.Order(StringComparer.Ordinal));
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Join(directory.FullName, "TypeWhisper.slnx")))
        {
            directory = directory.Parent ?? throw new DirectoryNotFoundException("Repository root not found.");
        }

        return directory.FullName;
    }

    [GeneratedRegex(@"^\{loc:Str ([\w.]+)\}$")]
    private static partial Regex LocalizedName();
}
