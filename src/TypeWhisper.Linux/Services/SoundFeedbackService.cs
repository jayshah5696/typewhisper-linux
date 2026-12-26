using System.Diagnostics;

namespace TypeWhisper.Linux.Services;

/// <summary>
///     Plays bundled dictation cue WAVs (start/stop/success/error) via
///     <c>pw-play</c>, <c>paplay</c>, or <c>aplay</c>. Shells out instead of
///     using libcanberra so cues play regardless of the desktop sound theme and
///     GNOME's "System Sounds" toggle (libcanberra respected that toggle).
/// </summary>
public sealed class SoundFeedbackService
{
    internal static readonly TimeSpan s_startCueTimeout = TimeSpan.FromSeconds(2);

    /// <summary>
    ///     Added after the start cue when its output may still be sounding. start.wav ends in
    ///     100 ms of silence, which covers a built-in or USB output; with this wait the cue is
    ///     also kept out of recordings made next to a Bluetooth or HDMI speaker.
    /// </summary>
    internal static readonly TimeSpan s_lateOutputWait = TimeSpan.FromMilliseconds(170);

    private static readonly string s_soundsDir =
        Path.Join(AppContext.BaseDirectory, "Resources", "Sounds");

    // ReSharper disable once ReplaceWithFieldKeyword -- PlayerPath would then have a setter meaning "the override" and a getter meaning "override or live resolve"; the two names keep those apart.
    private readonly string? _overriddenPlayerPath;
    private readonly IProcessRunner _processRunner;
    private readonly string _soundsDir;
    private readonly Func<TimeSpan, Task> _delay;

    // ReSharper disable once UnusedMember.Global -- resolved by DI (AddSingleton<SoundFeedbackService>).
    public SoundFeedbackService(IProcessRunner processRunner)
        : this(processRunner, null, s_soundsDir)
    {
    }

    internal SoundFeedbackService(
        IProcessRunner processRunner,
        string? playerOverride,
        string soundsDir,
        Func<TimeSpan, Task>? delay = null
    )
    {
        _processRunner = processRunner;
        _overriddenPlayerPath = playerOverride;
        _soundsDir = soundsDir;
        _delay = delay ?? Task.Delay;
    }

    /// <summary>
    ///     Resolved per cue rather than cached at construction: the capability snapshot already
    ///     re-runs <see cref="PcmPlayerResolver" /> on refresh, so a singleton that cached its
    ///     player would leave cues silent until a restart.
    /// </summary>
    internal string? PlayerPath =>
        _overriddenPlayerPath ?? PcmPlayerResolver.Resolve()?.AbsolutePath;

    /// <summary>
    ///     Plays the startup cue to completion before capture opens. The process
    ///     runner kills and reaps a player that exceeds the finite cue budget.
    ///     Missing players/files and playback failures remain optional no-ops.
    ///     The output is looked up while the cue plays, so the lookup never adds time.
    /// </summary>
    internal async Task PlayRecordingStartedAsync(CancellationToken ct = default)
    {
        var playback = PlayAsync("start.wav", s_startCueTimeout, ct);
        var outputIsPrompt = IsDefaultOutputPromptAsync(ct);
        if (!await playback.ConfigureAwait(false))
        {
            return;
        }

        // An unfinished lookup (a hung pactl) counts as a late output instead of being awaited.
        if (outputIsPrompt is not { IsCompletedSuccessfully: true, Result: true })
        {
            await _delay(s_lateOutputWait).ConfigureAwait(false);
        }
    }

    public void PlayRecordingStopped()
    {
        Observe(PlayAsync("stop.wav", s_startCueTimeout));
    }

    public void PlaySuccess()
    {
        Observe(PlayAsync("success.wav", s_startCueTimeout));
    }

    public void PlayError()
    {
        Observe(PlayAsync("error.wav", s_startCueTimeout));
    }

    // True only for an output known to sound right away: a built-in or USB card. Bluetooth,
    // HDMI, network, and processing sinks, and a lookup that fails, all count as late.
    private async Task<bool> IsDefaultOutputPromptAsync(CancellationToken ct)
    {
        try
        {
            var result = await _processRunner
                .RunAsync("pactl", ["get-default-sink"], timeout: s_startCueTimeout, ct: ct)
                .ConfigureAwait(false);
            return result.Succeeded
                && result.StandardOutput.StartsWith("alsa_output.", StringComparison.Ordinal)
                && !result.StandardOutput.Contains("hdmi", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[SoundFeedback] Default output lookup failed: {ex.Message}");
            return false;
        }
    }

    // Returns whether the cue was played to its end.
    private async Task<bool> PlayAsync(string fileName, TimeSpan timeout, CancellationToken ct = default)
    {
        // One read: the property resolves live, so re-reading could pick a different player.
        var player = PlayerPath;
        if (player is null)
        {
            return false;
        }

        var path = Path.Join(_soundsDir, fileName);
        if (!File.Exists(path))
        {
            return false;
        }

        try
        {
            var result = await _processRunner
                .RunAsync(player, [path], timeout: timeout, ct: ct)
                .ConfigureAwait(false);
            return result.Succeeded;
        }
        catch (Exception ex)
        {
            // Optional platform feedback only. IProcessRunner has already killed
            // and reaped the process tree before cancellation is surfaced.
            Trace.WriteLine($"[SoundFeedback] {fileName} playback failed: {ex.Message}");
            return false;
        }
    }

    private static void Observe(Task task)
    {
        _ = task.ContinueWith(
            completed => Trace.WriteLine($"[SoundFeedback] Playback task failed: {completed.Exception}"),
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default
        );
    }

}
