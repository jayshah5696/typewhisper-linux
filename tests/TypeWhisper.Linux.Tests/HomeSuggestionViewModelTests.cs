using System.Collections.Concurrent;
using TypeWhisper.Core.Models;
using TypeWhisper.Core.Services;
using TypeWhisper.Linux.ViewModels;
using TypeWhisper.Tests;
using Xunit;

namespace TypeWhisper.Linux.Tests;

public sealed class HomeSuggestionViewModelTests : IDisposable
{
    private readonly string _dir = TestPaths.CreateTempDirectory("TypeWhisper.HomeSuggestionTests");
    private readonly HistoryService _history;
    private readonly DictionaryService _dictionary;
    private readonly ProfileService _profiles;
    private readonly SettingsService _settings;

    public HomeSuggestionViewModelTests()
    {
        _history = new HistoryService(Path.Join(_dir, "history.json"));
        _dictionary = new DictionaryService(Path.Join(_dir, "dictionary.json"));
        _profiles = new ProfileService(Path.Join(_dir, "profiles.json"));
        _settings = new SettingsService(Path.Join(_dir, "settings.json"));
    }

    public void Dispose() => TestPaths.DeleteDirectory(_dir);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RepeatedCorrection_AnyAnswerRetiresIt(bool accept)
    {
        AddRecord(suggestions: [new("pipe wire", "PipeWire"), new("keep", "Keep")]);
        AddRecord(suggestions: [new("pipe wire", "PipeWire")]);
        var sut = Create();
        Assert.True(sut.IsVisible);
        Assert.Contains("PipeWire", sut.Text, StringComparison.Ordinal);

        (accept ? sut.AcceptCommand : sut.DismissCommand).Execute(null);

        Assert.False(sut.IsVisible);
        Assert.Equal(accept ? 1 : 0, _dictionary.GetCorrections().Count);
        // Other open corrections of the same entries stay.
        Assert.Equal("keep", Assert.Single(_history.Records.SelectMany(record => record.PendingCorrectionSuggestions)).Original);
    }

    [Fact]
    public async Task HistoryNotLoadedYet_IsReadOffTheCallingThread()
    {
        for (var i = 0; i < 20; i++) AddRecord("slack");
        var restarted = new HistoryService(Path.Join(_dir, "history.json"));
        var posted = new BlockingCollection<Action>();

        var sut = new HomeSuggestionViewModel(
            restarted, _dictionary, _profiles, _settings, TimeProvider.System, posted.Add);

        Assert.False(sut.IsVisible);
        (await Task.Run(() => posted.TryTake(out var refresh, TimeSpan.FromSeconds(30)) ? refresh : null))!();
        Assert.True(sut.IsVisible);
    }

    [Fact]
    public void AppWithoutProfile_CreatesAndOpensAProfileForThatApp()
    {
        for (var i = 0; i < 20; i++) AddRecord("slack");
        var sut = Create();
        string? opened = null;
        sut.ProfileCreated += id => opened = id;
        Assert.True(sut.IsVisible);

        sut.AcceptCommand.Execute(null);

        var profile = Assert.Single(_profiles.Profiles);
        Assert.Equal((profile.Id, "Slack"), (opened, profile.Name));
        Assert.Equal(["slack"], profile.ProcessNames);
        Assert.False(sut.IsVisible);
    }

    [Fact]
    public void AppWithoutProfile_DeclineIsRememberedAcrossStarts()
    {
        for (var i = 0; i < 20; i++) AddRecord("slack");
        Create().DismissCommand.Execute(null);

        Assert.Equal(["slack"], new SettingsService(Path.Join(_dir, "settings.json")).Load().DismissedProfileSuggestions);
        Assert.False(Create().IsVisible);
        Assert.Empty(_profiles.Profiles);
    }

    private HomeSuggestionViewModel Create() =>
        new(_history, _dictionary, _profiles, _settings, TimeProvider.System, action => action());

    private void AddRecord(string? app = null, IReadOnlyList<CorrectionSuggestion>? suggestions = null) =>
        _history.AddRecord(new TranscriptionRecord
        {
            Id = Guid.NewGuid().ToString(), Timestamp = DateTime.UtcNow, RawText = "text", FinalText = "text",
            EngineUsed = "e", AppProcessName = app, PendingCorrectionSuggestions = suggestions ?? [],
        });
}
