using TypeWhisper.Core.Models;
using TypeWhisper.Core.Services;
using TypeWhisper.Linux.Services.Localization;

namespace TypeWhisper.Linux.Services;

/// <summary>What the overlay's buttons do beyond stop and cancel.</summary>
public sealed partial class DictationOrchestrator
{
    // The user chose the profile in the overlay, so no app or website match may replace it.
    // Guarded by _recordingSessionLock.
    private bool _recordingProfileChosen;

    /// <summary>Uses another profile, or none, for the recording that <paramref name="owner" /> presents.</summary>
    public Task SwitchProfileAsync(OverlayPresentationToken owner, string? profileId)
    {
        var profile = profileId is null
            ? null
            : _profiles.Profiles.FirstOrDefault(candidate => candidate.Id == profileId && candidate.IsEnabled);
        if (profileId is not null && profile is null)
        {
            return Task.CompletedTask;
        }

        int sessionId;
        string? appProcess;
        string? appTitle;
        ActiveWindowSnapshot? window;
        lock (_overlayStateLock)
        {
            if (!ReferenceEquals(_overlayToken, owner) || !IsRecording)
            {
                return Task.CompletedTask;
            }

            lock (_recordingSessionLock)
            {
                _recordingProfile = profile;
                _recordingProfileChosen = true;
                // Live audio follows the choice: it stops when the new profile uses another model.
                _liveTarget?.WebsiteMatched(profile);
                sessionId = _recordingSession;
                appProcess = _recordingAppProcess;
                appTitle = _recordingAppTitle;
                window = _recordingTargetWindow;
            }
        }

        if (_audioCaptureSession is { } captureSession)
        {
            _audio.TrySetWhisperMode(
                captureSession,
                profile?.WhisperModeOverride ?? _settings.Current.WhisperModeEnabled
            );
        }

        SetOverlayState(owner, state => WithProfile(state, profile));

        // The new profile may use reference text that the start of the recording did not capture.
        // A source it does not use is dropped when the recording stops.
        var websiteUnknown = IsUnidentifiedWindow(window)
            || ActiveWindowService.IsSupportedBrowserWindow(window)
            || _activeWindow.GetBrowserExtensionReport(window) is not null;
        var needs = EvaluateReferenceCaptureNeeds(profile, websiteUnknown);
        return needs.Screen || needs.Clipboard
            ? CaptureReferenceContextAsync(
                sessionId, needs.Screen, needs.Clipboard, appProcess, appTitle,
                window?.ProcessId, window?.ProcessIdUnresolved == true)
            : Task.CompletedTask;
    }

    /// <summary>Discards the recording and starts again with another microphone, which stays selected.</summary>
    public async Task SwitchMicrophoneAsync(OverlayPresentationToken owner, AudioInputDevice device)
    {
        ArgumentNullException.ThrowIfNull(device);
        await CancelOverlayAsync(owner).ConfigureAwait(false);
        if (IsRecording)
        {
            return;
        }

        device = _audio.ResolveConfiguredDevice(device.Index, device.PersistentId) ?? device;
        _audio.FollowSystemDefault = false;
        _audio.SelectedDeviceIndex = device.Index;
        _settings.Update(current => current with
        {
            SelectedMicrophoneDevice = device.Index, SelectedMicrophoneDeviceId = device.PersistentId,
        });
        await StartAsync().ConfigureAwait(false);
    }

    /// <summary>Takes the delivered text back out of the app it went into.</summary>
    public async Task<bool> UndoDeliveryAsync(OverlayDelivery delivery)
    {
        ArgumentNullException.ThrowIfNull(delivery);
        if (delivery is not { CanUndo: true, Context: { } context }
            || IsRecording
            || !await IsDeliveryTargetStillFocusedAsync(context).ConfigureAwait(false))
        {
            return false;
        }

        // Text that disappears again is not a correction to learn from.
        _targetAppLearning.ForgetInsertion();
        return await _textInsertion.UndoPasteAsync(context.WindowId).ConfigureAwait(false);
    }

    /// <summary>Swaps the delivered text for the words as they were heard.</summary>
    public async Task<bool> UseOriginalAsync(OverlayDelivery delivery)
    {
        ArgumentNullException.ThrowIfNull(delivery);
        if (delivery is not { OriginalText: { } original, Context: { } context }
            || !await UndoDeliveryAsync(delivery).ConfigureAwait(false))
        {
            return false;
        }

        var result = await _textInsertion.InsertTextAsync(new TextInsertionRequest(
            DictationInsertionTextFormatter.TextForInsertion(original), true, context.WindowId, context.AppProcess, context.AppTitle,
            LockedFocusTarget: context.LockedFocusField)).ConfigureAwait(false);
        return result is InsertionResult.Pasted or InsertionResult.Typed;
    }

    private DictationOverlayState WithProfile(DictationOverlayState state, Profile? profile)
    {
        var hints = LanguageSelectionResolver.ResolveHints(profile, _settings.Current);
        return state with
        {
            ActiveProfileId = profile?.Id,
            ActiveProfileName = profile?.Name,
            ActiveLanguage = hints.Count == 0
                ? DictationOverlayState.AutomaticLanguage
                : string.Join(" / ", hints.Select(hint => hint.Split('-')[0].ToUpperInvariant()).Distinct()),
        };
    }

    /// <summary>Adds a notice as its own sentence; results such as "2 words inserted" end without a full stop.</summary>
    private static string AddNotice(string message, string notice) =>
        message is [.., var last] && !char.IsPunctuation(last) ? $"{message}. {notice}" : $"{message} {notice}";

    private static string DescribeInsertedWords(string text)
    {
        var words = LiveTextSplit.CountWords(text);
        return words == 1
            ? Loc.Instance["Overlay.InsertedOneWord"]
            : Loc.Instance.GetString("Overlay.InsertedWords", words);
    }

    // Undo takes back one paste. Typed text undoes in pieces that differ by app, a terminal has no
    // undo (Ctrl+Z suspends the program), and Enter may already have sent the message.
    internal static OverlayDelivery? CreateDelivery(
        RecordingContext context, InsertionResult insertion, string text, string rawText, bool enterPressed)
    {
        if (insertion is not (InsertionResult.Pasted or InsertionResult.Typed) || string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var original = rawText.Trim();
        return new OverlayDelivery(
            text,
            original.Length == 0 || original == text.Trim() ? null : original,
            insertion is InsertionResult.Pasted
            && !enterPressed
            && !TextInsertionService.IsTerminalApp(context.AppProcess))
        {
            Context = context,
        };
    }
}
