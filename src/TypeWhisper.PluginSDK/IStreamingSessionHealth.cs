namespace TypeWhisper.PluginSDK;

/// <summary>Optional health snapshot for sessions that can fault after finalization returns.</summary>
public interface IStreamingSessionHealth
{
    /// <summary>The first captured session fault, or null if none. Must be safe to read across threads.</summary>
    Exception? Fault { get; }

    /// <summary>
    ///     True once the provider's end-of-transcript signal arrived and every transcript before it was
    ///     raised, so <see cref="IStreamingSession.TranscriptReceived" /> cannot fire again. The host then
    ///     delivers the text at once instead of waiting for late segments. Leave it false when the
    ///     provider has no such signal. Must be safe to read across threads.
    /// </summary>
    bool IsTranscriptComplete => false;
}
