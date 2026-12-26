using System.Collections.Specialized;
using Moq;
using TypeWhisper.Core.Interfaces;
using TypeWhisper.Core.Models;
using TypeWhisper.Core.Services;
using TypeWhisper.Linux.Services;
using TypeWhisper.Linux.Services.Localization;
using TypeWhisper.Linux.Services.Plugins;
using TypeWhisper.Linux.Services.Vocabulary;
using TypeWhisper.Linux.ViewModels.Sections;
using TypeWhisper.PluginSDK;
using TypeWhisper.Tests;
using Xunit;

namespace TypeWhisper.Linux.Tests;

public sealed class DictionarySectionViewModelTests : IDisposable
{
    private readonly string _tempDir;
    private readonly PluginManager _plugins = TestPluginManagerFactory.Create();
    private readonly List<ModelManagerService> _models = [];

    public DictionarySectionViewModelTests()
    {
        _tempDir = Path.Join(
            Path.GetTempPath(),
            "TypeWhisper.Dictionary.Tests_" + Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        foreach (var models in _models)
            models.Dispose();
        _plugins.Dispose();
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, true);
            }
        }
        catch
        {
            // Best-effort cleanup for temp test directories.
        }
    }

    [Fact]
    public void AddEntry_InvalidRegex_SetsErrorAndDoesNotAdd()
    {
        var dictionary = CreateDictionaryService();
        var sut = CreateViewModel(dictionary);
        sut.NewOriginal = "[unclosed";
        sut.NewReplacement = "x";
        sut.NewIsRegex = true;
        var notifications = new List<string?>();
        sut.PropertyChanged += (_, e) => notifications.Add(e.PropertyName);

        sut.AddEntryCommand.Execute(null);

        Assert.Empty(dictionary.Entries);
        Assert.True(sut.HasRegexValidationError);
        Assert.NotEmpty(sut.RegexValidationError);
        Assert.Contains(nameof(sut.HasRegexValidationError), notifications);
    }

    [Fact]
    public void AddEntry_ValidRegex_PersistsIsRegex()
    {
        var dictionary = CreateDictionaryService();
        var sut = CreateViewModel(dictionary);
        sut.NewOriginal = "colou?r";
        sut.NewReplacement = "color";
        sut.NewIsRegex = true;

        sut.AddEntryCommand.Execute(null);

        Assert.True(Assert.Single(CreateDictionaryService().Entries).IsRegex);
        Assert.False(sut.NewIsRegex);
        Assert.False(sut.HasRegexValidationError);
    }

    [Fact]
    public void NewOriginalChange_ClearsRegexError()
    {
        var sut = CreateViewModel(CreateDictionaryService());
        sut.NewOriginal = "[unclosed";
        sut.NewIsRegex = true;
        sut.AddEntryCommand.Execute(null);
        Assert.True(sut.HasRegexValidationError);

        sut.NewOriginal = "colou?r";

        Assert.Empty(sut.RegexValidationError);
        Assert.False(sut.HasRegexValidationError);
    }

    [Fact]
    public void SwitchingToTerm_ClearsNewIsRegex()
    {
        var dictionary = CreateDictionaryService();
        var sut = CreateViewModel(dictionary);
        sut.NewOriginal = "[unclosed";
        sut.NewIsRegex = true;
        sut.AddEntryCommand.Execute(null);
        Assert.True(sut.HasRegexValidationError);

        sut.NewEntryType = DictionaryEntryType.Term;

        Assert.False(sut.NewIsRegex);
        Assert.Empty(sut.RegexValidationError);
        Assert.False(sut.HasRegexValidationError);
        sut.AddEntryCommand.Execute(null);
        Assert.False(Assert.Single(dictionary.Entries).IsRegex);
    }

    [Fact]
    public void AddEntry_PersistsPriority()
    {
        var dictionary = CreateDictionaryService();
        var sut = CreateViewModel(dictionary);

        sut.NewOriginal = "type whisper";
        sut.NewReplacement = "TypeWhisper";
        sut.NewPriority = 4;
        sut.AddEntryCommand.Execute(null);

        var entry = Assert.Single(dictionary.Entries);
        Assert.Equal(4, entry.Priority);
        Assert.Equal(0, sut.NewPriority);
    }

    [Fact]
    public void AddEntry_Correction_EnablesEscapeExpansion()
    {
        var dictionary = CreateDictionaryService();
        var sut = CreateViewModel(dictionary);
        sut.NewEntryType = DictionaryEntryType.Correction;
        sut.NewOriginal = "new paragraph";
        sut.NewReplacement = @"\n";

        sut.AddEntryCommand.Execute(null);

        Assert.True(Assert.Single(dictionary.Entries).ExpandEscapes);
    }

    [Fact]
    public void AddEntry_Term_DoesNotEnableEscapeExpansion()
    {
        var dictionary = CreateDictionaryService();
        var sut = CreateViewModel(dictionary);
        sut.NewEntryType = DictionaryEntryType.Term;
        sut.NewOriginal = "TypeWhisper";

        sut.AddEntryCommand.Execute(null);

        Assert.False(Assert.Single(dictionary.Entries).ExpandEscapes);
    }

    [Fact]
    public void EntryControls_UpdateStarredAndPriority()
    {
        var dictionary = CreateDictionaryService();
        var entry = new DictionaryEntry
        {
            Id = "entry-1",
            EntryType = DictionaryEntryType.Correction,
            Original = "wispr",
            Replacement = "Wispr",
            Priority = 1,
        };
        dictionary.AddEntry(entry);
        var sut = CreateViewModel(dictionary);

        sut.ToggleStarredCommand.Execute(entry);
        var updated = dictionary.Entries.Single();
        Assert.True(updated.IsStarred);

        sut.IncreasePriorityCommand.Execute(updated);
        updated = dictionary.Entries.Single();
        Assert.Equal(2, updated.Priority);

        sut.DecreasePriorityCommand.Execute(updated);
        updated = dictionary.Entries.Single();
        Assert.Equal(1, updated.Priority);
    }

    [Fact]
    public void Refresh_SortsStarredAndHighPriorityFirst()
    {
        var dictionary = CreateDictionaryService();
        dictionary.AddEntries([
            new DictionaryEntry
            {
                Id = "low",
                EntryType = DictionaryEntryType.Term,
                Original = "alpha",
            },
            new DictionaryEntry
            {
                Id = "priority",
                EntryType = DictionaryEntryType.Term,
                Original = "beta",
                Priority = 5,
            },
            new DictionaryEntry
            {
                Id = "starred",
                EntryType = DictionaryEntryType.Term,
                Original = "gamma",
                IsStarred = true,
            },
        ]);

        var sut = CreateViewModel(dictionary);

        Assert.Equal(
            ["gamma", "beta", "alpha"],
            sut.FilteredEntries.Select(entry => entry.Original)
        );
    }

    [Fact]
    public void ReconcileEnabledPacksFromSettings_PicksUpExternallySavedEnabledPackId()
    {
        var dictionary = CreateDictionaryService();
        var settings = new SettingsService(Path.Join(_tempDir, "settings.json"));
        var sut = CreateViewModel(dictionary, settings);
        var realEstatePack = sut.Packs.Single(p => p.Pack.Id == "real-estate");
        Assert.False(realEstatePack.IsEnabled);
        Assert.Empty(dictionary.Entries);

        settings.Save(settings.Current with { EnabledPackIds = ["real-estate"] });
        sut.ReconcileEnabledPacksFromSettings();

        Assert.True(realEstatePack.IsEnabled);
        Assert.NotEmpty(dictionary.Entries);
        Assert.All(dictionary.Entries, e => Assert.StartsWith("pack:real-estate:", e.Id));
    }

    [Fact]
    public void ReconcileEnabledPacksFromSettings_IsNoOpWhenAlreadyInSync()
    {
        var dictionary = CreateDictionaryService();
        var settings = new SettingsService(Path.Join(_tempDir, "settings.json"));
        settings.Save(settings.Current with { EnabledPackIds = ["real-estate"] });
        var sut = CreateViewModel(dictionary, settings);
        var realEstatePack = sut.Packs.Single(p => p.Pack.Id == "real-estate");
        Assert.True(realEstatePack.IsEnabled);

        sut.ReconcileEnabledPacksFromSettings();

        Assert.True(realEstatePack.IsEnabled);
    }

    [Fact]
    public void ReconcileEnabledPacksFromSettings_DeactivatesPackTermsWhenRemovedFromSettings()
    {
        var dictionary = CreateDictionaryService();
        var settings = new SettingsService(Path.Join(_tempDir, "settings.json"));
        var sut = CreateViewModel(dictionary, settings);
        settings.Save(settings.Current with { EnabledPackIds = ["real-estate"] });
        sut.ReconcileEnabledPacksFromSettings();
        var realEstatePack = sut.Packs.Single(p => p.Pack.Id == "real-estate");
        Assert.True(realEstatePack.IsEnabled);
        Assert.NotEmpty(dictionary.Entries);

        settings.Save(settings.Current with { EnabledPackIds = [] });
        sut.ReconcileEnabledPacksFromSettings();

        Assert.False(realEstatePack.IsEnabled);
        Assert.Empty(dictionary.Entries);
    }

    [Fact]
    public void AddEntry_Regex_KeepsSurroundingWhitespace()
    {
        var dictionary = CreateDictionaryService();
        var sut = CreateViewModel(dictionary);

        sut.NewOriginal = "foo ";
        sut.NewReplacement = "bar";
        sut.NewIsRegex = true;
        sut.AddEntryCommand.Execute(null);

        var entry = Assert.Single(dictionary.Entries);
        Assert.True(entry.IsRegex);
        Assert.Equal("foo ", entry.Original);
    }

    [Fact]
    public void CycleCtcSimilarity_CyclesPresetsAndIgnoresCorrections()
    {
        var dictionary = CreateDictionaryService();
        dictionary.AddEntry(
            new DictionaryEntry
            {
                Id = "term",
                Original = "term",
                EntryType = DictionaryEntryType.Term,
            }
        );
        var sut = CreateViewModel(dictionary);
        foreach (var expected in new float?[] { .5f, .65f, .8f, null })
        {
            sut.CycleCtcSimilarityCommand.Execute(dictionary.Entries[0]);
            Assert.Equal(expected, dictionary.Entries[0].CtcMinSimilarity);
        }
        dictionary.AddEntry(
            new DictionaryEntry
            {
                Id = "correction",
                Original = "typo",
                Replacement = "fixed",
                EntryType = DictionaryEntryType.Correction,
            }
        );
        var correction = dictionary.Entries[1];
        sut.CycleCtcSimilarityCommand.Execute(correction);
        Assert.Equal(correction, dictionary.Entries[1]);
    }

    [Theory]
    [InlineData(.4f, .5f)]
    [InlineData(.6f, .65f)]
    [InlineData(.7f, .8f)]
    [InlineData(.95f, null)]
    public void CycleCtcSimilarity_CustomAdvancesToNextPreset(float current, float? expected)
    {
        var dictionary = CreateDictionaryService();
        dictionary.AddEntry(
            new DictionaryEntry
            {
                Id = "term",
                Original = "term",
                EntryType = DictionaryEntryType.Term,
                CtcMinSimilarity = current,
            }
        );
        CreateViewModel(dictionary).CycleCtcSimilarityCommand.Execute(dictionary.Entries[0]);
        Assert.Equal(expected, dictionary.Entries[0].CtcMinSimilarity);
    }

    [Theory]
    [InlineData(null, "Dictionary.CtcSimilarityAuto")]
    [InlineData(.5f, "Dictionary.CtcSimilarityStrong")]
    [InlineData(.65f, "Dictionary.CtcSimilarityBalanced")]
    [InlineData(.8f, "Dictionary.CtcSimilarityPrecise")]
    public void DescribeCtcSimilarity_UsesLocalizedPreset(float? value, string key) =>
        Assert.Equal(Loc.Instance[key], DictionarySectionViewModel.DescribeCtcSimilarity(value));

    [Fact]
    public void DescribeCtcSimilarity_FormatsCustomPercentage() =>
        Assert.Equal(
            Loc.Instance.GetString("Dictionary.CtcSimilarityCustom", "73"),
            DictionarySectionViewModel.DescribeCtcSimilarity(.734f)
        );

    [Fact]
    public void AcousticToggle_PersistsOnlyChanges()
    {
        var settings = new SettingsService(Path.Join(_tempDir, "settings.json"));
        var sut = CreateViewModel(CreateDictionaryService(), settings);
        var initial = settings.Current.AcousticVocabularyBoostingEnabled;
        Assert.Equal(initial, sut.AcousticVocabularyBoostingEnabled);
        var writes = 0;
        settings.SettingsChanged += _ => writes++;
        sut.AcousticVocabularyBoostingEnabled = !initial;
        Assert.Equal(!initial, settings.Current.AcousticVocabularyBoostingEnabled);
        sut.AcousticVocabularyBoostingEnabled = !initial;
        Assert.Equal(1, writes);
        // The underlying setting may change before the UI reconciles it.
        settings.Update(current => current with { AcousticVocabularyBoostingEnabled = initial });
        sut.AcousticVocabularyBoostingEnabled = initial;
        Assert.Equal(2, writes);
    }

    [Fact]
    public void AcousticStatus_ReportsPluginEngineTermsAndReady()
    {
        var dictionary = CreateDictionaryService();
        var sut = CreateViewModel(dictionary);
        Assert.Equal(
            Loc.Instance["Dictionary.AcousticBoostingStatusNoPlugin"],
            sut.AcousticBoostingStatusText
        );
        PluginManagerTestAccess.SetVocabularyRescorers(
            _plugins,
            [new FakeVocabularyRescorerPlugin()]
        );
        Assert.Equal(
            Loc.Instance.GetString(
                "Dictionary.AcousticBoostingStatusEngine",
                Loc.Instance["Dictation.NoModelLoaded"]
            ),
            sut.AcousticBoostingStatusText
        );
        var engine = new Mock<ITranscriptionEngineRole>();
        engine.SetupGet(e => e.PluginId).Returns("sherpa");
        engine.SetupGet(e => e.ProviderId).Returns("sherpa-onnx");
        engine.SetupGet(e => e.SelectedModelId).Returns("parakeet-tdt-0.6b");
        PluginManagerTestAccess.SetTranscriptionEngines(_plugins, [engine.Object]);
        typeof(ModelManagerService)
            .GetProperty(nameof(ModelManagerService.ActiveModelId))!
            .SetValue(
                _models.Single(),
                ModelManagerService.GetPluginModelId("sherpa", "parakeet-tdt-0.6b")
            );
        Assert.Equal(
            Loc.Instance["Dictionary.AcousticBoostingStatusNoTerms"],
            sut.AcousticBoostingStatusText
        );
        dictionary.AddEntry(
            new DictionaryEntry
            {
                Id = "term",
                Original = "term",
                EntryType = DictionaryEntryType.Term,
            }
        );
        Assert.Equal(
            Loc.Instance["Dictionary.AcousticBoostingStatusActive"],
            sut.AcousticBoostingStatusText
        );
        sut.AcousticVocabularyBoostingEnabled = false;
        Assert.Equal(Loc.Instance["Common.Disabled"], sut.AcousticBoostingStatusText);
    }

    [Theory]
    [InlineData(DictionaryEntryType.Term, "TypeWhisper", null, "TypeWhisper")]
    [InlineData(DictionaryEntryType.Correction, "type whisper", "TypeWhisper", "TypeWhisper")]
    public void SuggestAliasesFor_OpensWithTheCorrectSpelling(
        DictionaryEntryType type,
        string original,
        string? replacement,
        string expectedTerm
    )
    {
        var sut = CreateViewModel(CreateDictionaryService());

        sut.SuggestAliasesForCommand.Execute(
            new DictionaryEntry
            {
                Id = "entry",
                EntryType = type,
                Original = original,
                Replacement = replacement,
            }
        );

        Assert.True(sut.AliasSuggestions.IsOpen);
        Assert.Equal(expectedTerm, sut.AliasSuggestions.Term);
    }

    [Theory]
    [InlineData("\\n", true, false, false)]
    [InlineData("\\n", false, false, true)]
    [InlineData("TypeWhisper", true, false, true)]
    [InlineData("TypeWhisper", false, true, false)]
    public void SuggestAliasesFor_SkipsCommandAndRegexCorrections(
        string replacement,
        bool expandEscapes,
        bool isRegex,
        bool opens
    )
    {
        var sut = CreateViewModel(CreateDictionaryService());

        sut.SuggestAliasesForCommand.Execute(
            new DictionaryEntry
            {
                Id = "entry",
                EntryType = DictionaryEntryType.Correction,
                Original = "new paragraph",
                Replacement = replacement,
                ExpandEscapes = expandEscapes,
                IsRegex = isRegex,
            }
        );

        Assert.Equal(opens, sut.AliasSuggestions.IsOpen);
    }

    [Fact]
    public void EmptyState_WhenSearchFiltersAllEntries_ReportsFilteredEmptyAndClearsSearch()
    {
        var dictionary = CreateDictionaryService();
        dictionary.AddEntry(new DictionaryEntry
        {
            Id = "entry-1",
            Original = "Kubernetes",
            EntryType = DictionaryEntryType.Term,
        });
        var sut = CreateViewModel(dictionary);

        Assert.Equal(1, sut.TotalEntriesCount);
        Assert.False(sut.ShowEmptyState);
        Assert.False(sut.IsSearchFilteredEmpty);

        sut.SearchText = "nomatchforthisterm";

        Assert.True(sut.ShowEmptyState);
        Assert.True(sut.IsSearchFilteredEmpty);
        Assert.Equal(Loc.Instance["Dictionary.FilteredEmptyTitle"], sut.EmptyStateTitle);
        Assert.Equal(Loc.Instance["Dictionary.FilteredEmptySubtitle"], sut.EmptyStateSubtitle);

        sut.ClearSearchCommand.Execute(null);

        Assert.Equal("", sut.SearchText);
        Assert.False(sut.ShowEmptyState);
        Assert.True(sut.ShowEntriesList);
    }

    [Fact]
    public void EmptyState_WhenStoreEmptyAndSearchActive_AvoidsFilteredEmptyDeadEnd()
    {
        var dictionary = CreateDictionaryService();
        var sut = CreateViewModel(dictionary);

        Assert.Equal(0, sut.TotalEntriesCount);
        sut.SearchText = "query on empty dictionary";

        Assert.True(sut.ShowEmptyState);
        Assert.False(sut.IsSearchFilteredEmpty);
        Assert.Equal(Loc.Instance["Dictionary.EmptyTitleAll"], sut.EmptyStateTitle);
    }

    [Fact]
    public void EmptyState_WhenTabHasNoEntriesAndSearchActive_AvoidsFilteredEmptyDeadEnd()
    {
        var dictionary = CreateDictionaryService();
        dictionary.AddEntry(new DictionaryEntry
        {
            Id = "term-1",
            Original = "Kubernetes",
            EntryType = DictionaryEntryType.Term,
        });
        var sut = CreateViewModel(dictionary);

        // Switch to Corrections tab (index 2) where 0 entries exist
        sut.SetTabCommand.Execute("2");
        Assert.Equal(2, sut.SelectedTab);
        Assert.Empty(sut.FilteredEntries);

        sut.SearchText = "some search";
        Assert.True(sut.ShowEmptyState);
        Assert.False(sut.IsSearchFilteredEmpty);
        Assert.Equal(Loc.Instance["Dictionary.EmptyTitleCorrections"], sut.EmptyStateTitle);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void FilteredEntries_MatchAFullRebuildAfterAnyChange(int seed)
    {
        var random = new Random(seed);
        var dictionary = CreateDictionaryService();
        dictionary.AddEntries(Enumerable.Range(0, 30).Select(_ => RandomEntry(random)));
        var sut = CreateViewModel(dictionary);

        for (var step = 0; step < 300; step++)
        {
            for (var change = random.Next(4); change > 0; change--)
            {
                var entries = dictionary.Entries;
                var picked = entries.Count == 0 ? null : entries[random.Next(entries.Count)];
                switch (random.Next(5))
                {
                    case 0:
                        dictionary.AddEntry(RandomEntry(random));
                        break;
                    case 1 when picked is not null:
                        dictionary.DeleteEntry(picked.Id);
                        break;
                    case 2 when picked is not null:
                        dictionary.UpdateEntry(picked with { Priority = random.Next(3), IsStarred = random.Next(4) == 0 });
                        break;
                    case 3 when picked is not null:
                        dictionary.UpdateEntry(RandomEntry(random) with { Id = picked.Id });
                        break;
                    case 4 when picked is not null:
                        dictionary.UpdateEntry(picked with { UsageCount = picked.UsageCount + 1 });
                        break;
                }
            }

            sut.SelectedTab = random.Next(6) switch { 0 => 1, 1 => 2, 2 => 3, _ => 0 };
            // Every search text differs from the last one, so each step refreshes the list; spaces do not filter.
            sut.SearchText = random.Next(3) == 0 ? $"{random.Next(10)}{new string(' ', step)}" : new string(' ', step + 1);

            var search = sut.SearchText.Trim();
            var expected = dictionary.Entries
                .Where(entry => sut.SelectedTab switch
                {
                    1 => entry.EntryType == DictionaryEntryType.Term,
                    2 => entry.EntryType == DictionaryEntryType.Correction,
                    3 => false,
                    _ => true,
                })
                .Where(entry => entry.Original.Contains(search, StringComparison.OrdinalIgnoreCase)
                    || (entry.Replacement?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false))
                .OrderByDescending(entry => entry.IsStarred)
                .ThenByDescending(entry => entry.Priority)
                .ThenBy(entry => entry.Original, StringComparer.OrdinalIgnoreCase);
            Assert.Equal(expected, sut.FilteredEntries);
        }
    }

    // Few distinct words, so that entries often sort as equals.
    private static DictionaryEntry RandomEntry(Random random) => new()
    {
        Id = Guid.NewGuid().ToString(),
        EntryType = random.Next(2) == 0 ? DictionaryEntryType.Term : DictionaryEntryType.Correction,
        Original = $"word {random.Next(20)}",
        Replacement = random.Next(2) == 0 ? null : $"fixed {random.Next(20)}",
        Priority = random.Next(3),
    };

    [Fact]
    public void FilteredEntries_KeepTheOtherRows_WhenAFewEntriesChange()
    {
        var dictionary = CreateDictionaryService();
        dictionary.AddEntries(Enumerable.Range(0, 300).Select(i => new DictionaryEntry
        {
            Id = $"id-{i}", EntryType = DictionaryEntryType.Term, Original = $"word {i:000}",
        }));
        var sut = CreateViewModel(dictionary);
        var changes = new List<NotifyCollectionChangedAction>();
        sut.FilteredEntries.CollectionChanged += (_, e) => changes.Add(e.Action);

        // An edit, a move up, a move back down, a learned entry above the others, and a deletion.
        dictionary.UpdateEntry(dictionary.Entries[250] with { UsageCount = 7 });
        dictionary.UpdateEntry(dictionary.Entries[200] with { Priority = 5 });
        sut.SearchText = " ";
        dictionary.UpdateEntry(dictionary.Entries[200] with { Priority = 0 });
        dictionary.AddEntry(new DictionaryEntry { Id = "learned", EntryType = DictionaryEntryType.Correction, Original = "a word" });
        dictionary.DeleteEntry("id-100");
        sut.SearchText = "";

        Assert.Equal(300, sut.FilteredEntries.Count);
        Assert.DoesNotContain(NotifyCollectionChangedAction.Reset, changes);
        Assert.InRange(changes.Count, 1, 10);
    }

    private DictionaryService CreateDictionaryService()
    {
        return new DictionaryService(Path.Join(_tempDir, "dictionary.json"));
    }

    private DictionarySectionViewModel CreateViewModel(
        DictionaryService dictionary,
        ISettingsService? settings = null
    )
    {
        settings ??= new SettingsService(Path.Join(_tempDir, "settings.json"));
        var models = new ModelManagerService(_plugins, settings);
        _models.Add(models);
        return new DictionarySectionViewModel(
            dictionary,
            settings,
            models,
            new VocabularyRescoringService(_plugins, settings, dictionary, models),
            new DictionaryAliasSuggestionService(_plugins)
        );
    }
}
