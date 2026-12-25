using TypeWhisper.Core.Interfaces;
using TypeWhisper.Core.Models;
using TypeWhisper.Linux.Services;

namespace TypeWhisper.Linux.ViewModels;

/// <summary>One entry of a list inside the overlay.</summary>
public sealed record OverlayChoice(string Name, bool IsCurrent, string? ProfileId = null, AudioInputDevice? Device = null);

/// <summary>What the overlay can do for the dictation it shows, beyond stop and cancel.</summary>
internal sealed record OverlayActions
{
    public Func<IReadOnlyList<Profile>> Profiles { get; init; } = static () => [];
    public Func<OverlayPresentationToken, string?, Task>? SwitchProfile { get; init; }

    /// <summary>The microphones, and the one in use.</summary>
    public Func<(IReadOnlyList<AudioInputDevice> All, AudioInputDevice? Current)> Microphones { get; init; } =
        static () => ([], null);

    public Func<OverlayPresentationToken, AudioInputDevice, Task>? SwitchMicrophone { get; init; }
    public Func<OverlayDelivery, Task<bool>>? Undo { get; init; }
    public Func<OverlayDelivery, Task<bool>>? UseOriginal { get; init; }

    /// <summary>Transcribes a failed recording again and copies the text; throws with the reason when it fails.</summary>
    public Func<string, Task>? Retry { get; init; }

    public static OverlayActions For(
        DictationOrchestrator dictation, IProfileService profiles, AudioRecordingService audio, ISettingsService settings) => new()
    {
        Profiles = () => [.. profiles.Profiles.Where(profile => profile.IsEnabled)],
        SwitchProfile = dictation.SwitchProfileAsync,
        Microphones = () =>
        {
            var devices = AudioRecordingService.GetInputDevices();
            var saved = settings.Current;
            return (devices, AudioRecordingService.IsFollowSystemDefault(saved.SelectedMicrophoneDeviceId)
                ? devices.FirstOrDefault(device => device.IsDefault)
                : audio.ResolveConfiguredDevice(saved.SelectedMicrophoneDevice, saved.SelectedMicrophoneDeviceId));
        },
        SwitchMicrophone = dictation.SwitchMicrophoneAsync,
        Undo = dictation.UndoDeliveryAsync,
        UseOriginal = dictation.UseOriginalAsync,
        Retry = recordId => dictation.RetryFromHistoryAsync(recordId),
    };
}
