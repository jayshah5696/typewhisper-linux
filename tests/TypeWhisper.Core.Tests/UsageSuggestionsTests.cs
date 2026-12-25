using TypeWhisper.Core.Models;
using TypeWhisper.Core.Services;

namespace TypeWhisper.Core.Tests;

public class UsageSuggestionsTests
{
    private static readonly DateTime s_now = new(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void FindCorrection_CountsEntriesAndSkipsWhatTheDictionaryCovers()
    {
        TranscriptionRecord[] records =
        [
            Record(suggestions: [new("pipe wire", "PipeWire"), new("pipe wire", "PipeWire")]),
            Record(suggestions: [new("Pipe wire", "PipeWire")]),
            Record(suggestions: [new("once", "Once")]),
        ];

        var found = UsageSuggestions.FindCorrection(records, []);
        Assert.Equal(new RepeatedCorrection("pipe wire", "PipeWire", 2), found);

        var entry = new DictionaryEntry
        {
            Id = "1", EntryType = DictionaryEntryType.Correction, Original = "PIPE WIRE", Replacement = "Pipewire",
        };
        Assert.Null(UsageSuggestions.FindCorrection(records, [entry]));
    }

    [Fact]
    public void FindAppWithoutProfile_NeedsRecentUseAndRespectsProfilesAndDismissals()
    {
        var often = Enumerable.Range(0, UsageSuggestions.MinDictations).Select(_ => Record("slack")).ToArray();

        Assert.Equal(new AppWithoutProfile("slack", UsageSuggestions.MinDictations),
            UsageSuggestions.FindAppWithoutProfile(often, [], [], s_now));
        Assert.Null(UsageSuggestions.FindAppWithoutProfile(often[1..], [], [], s_now));
        Assert.Null(UsageSuggestions.FindAppWithoutProfile(often, [], ["Slack"], s_now));
        Assert.Null(UsageSuggestions.FindAppWithoutProfile(often,
            [new Profile { Id = "1", Name = "Chat", ProcessNames = ["Slack"] }], [], s_now));
        Assert.Null(UsageSuggestions.FindAppWithoutProfile(often, [], [], s_now + TimeSpan.FromDays(31)));
    }

    private static TranscriptionRecord Record(string? app = null, IReadOnlyList<CorrectionSuggestion>? suggestions = null) => new()
    {
        Id = Guid.NewGuid().ToString(), Timestamp = s_now, RawText = "text", FinalText = "text",
        EngineUsed = "e", AppProcessName = app, PendingCorrectionSuggestions = suggestions ?? [],
    };
}
