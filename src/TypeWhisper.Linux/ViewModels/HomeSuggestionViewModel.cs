using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TypeWhisper.Core.Interfaces;
using TypeWhisper.Core.Models;
using TypeWhisper.Core.Services;
using TypeWhisper.Linux.Services.Localization;

namespace TypeWhisper.Linux.ViewModels;

/// <summary>
///     The one suggestion Home shows at a time, found in the local history by
///     <see cref="UsageSuggestions" />. An answer, either way, retires that suggestion.
/// </summary>
public sealed partial class HomeSuggestionViewModel : ObservableObject
{
    private readonly IHistoryService _history;
    private readonly IDictionaryService _dictionary;
    private readonly IProfileService _profiles;
    private readonly ISettingsService _settings;
    private readonly TimeProvider _time;
    private RepeatedCorrection? _correction;
    private AppWithoutProfile? _app;

    public HomeSuggestionViewModel(
        IHistoryService history, IDictionaryService dictionary, IProfileService profiles, ISettingsService settings)
        : this(history, dictionary, profiles, settings, TimeProvider.System, action => Dispatcher.UIThread.Post(action))
    {
    }

    internal HomeSuggestionViewModel(
        IHistoryService history, IDictionaryService dictionary, IProfileService profiles, ISettingsService settings,
        TimeProvider time, Action<Action> postToUi)
    {
        _history = history;
        _dictionary = dictionary;
        _profiles = profiles;
        _settings = settings;
        _time = time;
        history.RecordsChanged += () => postToUi(Refresh);
        dictionary.EntriesChanged += () => postToUi(Refresh);
        profiles.ProfilesChanged += () => postToUi(Refresh);
        Loc.Instance.LanguageChanged += (_, _) => postToUi(Refresh);
        // Home is built at startup on the UI thread, which must not parse the history file.
        var historyLoad = history.EnsureLoadedAsync();
        if (historyLoad.IsCompleted)
            Refresh();
        else
            _ = RefreshAfterLoadAsync();

        async Task RefreshAfterLoadAsync()
        {
            await historyLoad.ConfigureAwait(false);
            postToUi(Refresh);
        }
    }

    /// <summary>A profile was created from a suggestion; the argument is its id.</summary>
    public event Action<string>? ProfileCreated;

    public bool IsVisible => _correction is not null || _app is not null;

    public string Text => _correction is { } correction
        ? Loc.Instance.GetString("Suggestion.Correction", correction.Original, correction.Replacement, correction.Count)
        : _app is { } app
            ? Loc.Instance.GetString("Suggestion.Profile", app.ProcessName, app.Count)
            : "";

    public string AcceptLabel =>
        Loc.Instance[_correction is not null ? "Suggestion.AcceptCorrection" : "Suggestion.AcceptProfile"];

    internal void Refresh()
    {
        var records = _history.Records;
        _correction = UsageSuggestions.FindCorrection(records, _dictionary.Entries);
        _app = _correction is not null
            ? null
            : UsageSuggestions.FindAppWithoutProfile(records, _profiles.Profiles,
                _settings.Current.DismissedProfileSuggestions, _time.GetUtcNow().UtcDateTime);
        OnPropertyChanged(nameof(IsVisible));
        OnPropertyChanged(nameof(Text));
        OnPropertyChanged(nameof(AcceptLabel));
    }

    [RelayCommand]
    private void Accept()
    {
        if (_correction is { } correction)
        {
            _dictionary.LearnCorrection(correction.Original, correction.Replacement);
            ForgetCorrection(correction);
        }
        else if (_app is { } app)
        {
            var profile = new Profile
            {
                Id = Guid.NewGuid().ToString(),
                Name = char.ToUpperInvariant(app.ProcessName[0]) + app.ProcessName[1..],
                IsEnabled = true,
                ProcessNames = [app.ProcessName],
                UrlPatterns = [],
            };
            _profiles.AddProfile(profile);
            ProfileCreated?.Invoke(profile.Id);
        }

        Refresh();
    }

    [RelayCommand]
    private void Dismiss()
    {
        if (_correction is { } correction)
        {
            ForgetCorrection(correction);
        }
        else if (_app is { } app)
        {
            _settings.Update(settings => settings with
            {
                DismissedProfileSuggestions = [.. settings.DismissedProfileSuggestions, app.ProcessName],
            });
        }

        Refresh();
    }

    private void ForgetCorrection(RepeatedCorrection correction)
    {
        foreach (var record in _history.Records)
        {
            var left = record.PendingCorrectionSuggestions.Where(suggestion =>
                !suggestion.Original.Trim().Equals(correction.Original, StringComparison.OrdinalIgnoreCase)
                || !suggestion.Replacement.Trim().Equals(correction.Replacement, StringComparison.Ordinal)).ToList();
            if (left.Count != record.PendingCorrectionSuggestions.Count)
            {
                _history.SetPendingCorrectionSuggestions(record.Id, left);
            }
        }
    }
}
