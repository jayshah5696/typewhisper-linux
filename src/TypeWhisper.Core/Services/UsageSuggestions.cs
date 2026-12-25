using TypeWhisper.Core.Models;

namespace TypeWhisper.Core.Services;

/// <summary>A correction the user made by hand in more than one entry.</summary>
public sealed record RepeatedCorrection(string Original, string Replacement, int Count);

/// <summary>An app the user dictates into often that no profile names.</summary>
public sealed record AppWithoutProfile(string ProcessName, int Count);

/// <summary>
///     Finds habits in the local history that a dictionary entry or a profile could take over.
///     Reads only what is already stored; nothing leaves the computer.
/// </summary>
public static class UsageSuggestions
{
    internal const int MinCorrections = 2;
    internal const int MinDictations = 20;
    internal static readonly TimeSpan AppWindow = TimeSpan.FromDays(30);

    /// <summary>The most repeated correction still waiting for an answer that the dictionary does not cover.</summary>
    public static RepeatedCorrection? FindCorrection(
        IEnumerable<TranscriptionRecord> records, IEnumerable<DictionaryEntry> dictionary)
    {
        var known = dictionary
            .Where(entry => entry.EntryType == DictionaryEntryType.Correction)
            .Select(entry => entry.Original.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return records
            .SelectMany(record => record.PendingCorrectionSuggestions
                .Select(suggestion => (Original: suggestion.Original.Trim(), Replacement: suggestion.Replacement.Trim()))
                .Distinct())
            .Where(pair => pair.Original.Length > 0 && pair.Replacement.Length > 0 && !known.Contains(pair.Original))
            .GroupBy(pair => (Original: pair.Original.ToUpperInvariant(), pair.Replacement))
            .Where(group => group.Count() >= MinCorrections)
            .OrderByDescending(group => group.Count())
            .Select(group => new RepeatedCorrection(group.First().Original, group.Key.Replacement, group.Count()))
            .FirstOrDefault();
    }

    /// <summary>The app with the most dictations in the last 30 days that no profile names.</summary>
    public static AppWithoutProfile? FindAppWithoutProfile(
        IEnumerable<TranscriptionRecord> records, IEnumerable<Profile> profiles,
        IEnumerable<string> dismissedApps, DateTime utcNow)
    {
        var skipped = profiles.SelectMany(profile => profile.ProcessNames)
            .Concat(dismissedApps)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return records
            .Where(record => record.Status == TranscriptionRecordStatus.Succeeded
                && !record.IsSpokenCommand
                && record.Timestamp >= utcNow - AppWindow
                && !string.IsNullOrWhiteSpace(record.AppProcessName)
                && !skipped.Contains(record.AppProcessName))
            .GroupBy(record => record.AppProcessName!, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() >= MinDictations)
            .OrderByDescending(group => group.Count())
            .Select(group => new AppWithoutProfile(group.Key, group.Count()))
            .FirstOrDefault();
    }
}
