namespace TypeWhisper.Linux.Services;

/// <summary>
///     Immutable snapshot of the overlay's visual state. Producers publish through
///     <see cref="OverlayCoordinator"/>, which arbitrates and feeds the overlay window
///     and desktop notifications. Business logic stays in the producers; only
///     UI-relevant fields belong here.
/// </summary>
public sealed record DictationOverlayState
{
    public static DictationOverlayState Hidden { get; } = new();

    public bool IsOverlayVisible { get; init; }
    public bool ShowFeedback { get; init; }
    public bool FeedbackIsError { get; init; }
    public bool DeliverySucceeded { get; init; }
    public bool IsRecording { get; init; }
    public string StatusText { get; init; } = "Ready";

    /// <summary>
    ///     Pipeline phase behind <see cref="StatusText"/>, so <c>typewhisper status</c>
    ///     never has to parse the localized display text.
    /// </summary>
    public DictationOverlayPhase Phase { get; init; }

    /// <summary>Set while a recording's microphone is gone; <see cref="StatusText" /> shows the same text.</summary>
    public string? MicrophoneWarning { get; init; }

    public string? PartialText { get; init; }

    /// <summary>
    ///     Accumulated LLM response text, streamed token-by-token during a
    ///     prompt-action step. Null when no LLM step is running.
    /// </summary>
    public string? LlmResponseText { get; init; }

    public string? FeedbackText { get; init; }
    public string? RecoveryText { get; init; }
    public string? ActionResultUrl { get; init; }
    public string? NotificationIconName { get; init; }
    public int? FeedbackDurationMilliseconds { get; init; }
    /// <summary>Id of the history entry that can be tried again after a failure.</summary>
    public string? RetryRecordId { get; init; }

    public OverlayDelivery? Delivery { get; init; }

    /// <summary>Value of <see cref="ActiveLanguage" /> while the engine detects the language.</summary>
    public const string AutomaticLanguage = "auto";

    public string? ActiveProfileId { get; init; }
    public string? ActiveProfileName { get; init; }

    /// <summary>Spoken language codes for display, or null while the profile is not known yet.</summary>
    public string? ActiveLanguage { get; init; }

    public string? ActiveAppName { get; init; }
    public DateTime? SessionStartedAtUtc { get; init; }
}

public enum DictationOverlayPhase
{
    Idle,
    Transcribing,
    Injecting,
}
