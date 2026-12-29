using System.Diagnostics;
using TypeWhisper.PluginSDK.Models;

namespace TypeWhisper.Linux.Services.Plugins.TranscriptionWorkers;

internal sealed partial class IsolatedTranscriptionEngine
{
    /// <summary>
    /// Runs raw inference without persisting a temporary selection. Neither load nor selection is mirrored to the
    /// metadata plugin. Worker settings writes are memory-only. A matching loaded model is tested
    /// in its existing worker because its files have an exclusive lifetime lease. Another model
    /// needs extra memory; insufficient memory is a test failure, not a reason to evict the live model.
    /// The caller holds ModelManagerService's model lease lock throughout this operation.
    /// </summary>
    internal async Task<RawModelTestResult> TestModelAsync(
        string modelId,
        byte[] audio,
        string language,
        TranscriptionAccelerationPreference preference,
        TranscriptionHardwareRequest? hardware,
        CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var request = new TranscriptionWorkerMessage
        {
            Command = TranscriptionWorkerCommands.Transcribe,
            ModelId = modelId,
            Language = language,
            Translate = false,
            Prompt = null,
        };
        if (_worker is { IsAlive: true } && _state?.LoadedModelId == modelId)
        {
            var configured = _hardwareRequest;
            if (AccelerationPreference != preference
                || configured?.RequestedPreference != hardware?.RequestedPreference
                || configured?.Device.Backend != hardware?.Device.Backend
                || configured?.Device.StableId != hardware?.Device.StableId)
                throw new InvalidOperationException("Reload or unload this model before testing different hardware.");
            return await RunTimedTestAsync(request, audio, ct).ConfigureAwait(false);
        }
        await using var test = new IsolatedTranscriptionEngine(_inner, _start, _log,
            time: _time, settings: _settings, executionPreference: preference)
        {
            _hardwareRequest = hardware,
        };
        // RunAsync names the test model directly. Calling LoadModelAsync or SelectModel here
        // would mirror its selection into the host and could persist provider settings.
        return await test.RunTimedTestAsync(request, audio, ct).ConfigureAwait(false);
    }

    /// <summary>
    ///     Runs the clip twice and times the second run. The first one can load the model and build GPU shaders,
    ///     which a dictation with a loaded model does not wait for.
    /// </summary>
    private async Task<RawModelTestResult> RunTimedTestAsync(
        TranscriptionWorkerMessage request,
        byte[] audio,
        CancellationToken ct)
    {
        await RunAsync(request, audio, ct).ConfigureAwait(false);
        var started = Stopwatch.GetTimestamp();
        var response = await RunAsync(request, audio, ct).ConfigureAwait(false);
        return new RawModelTestResult(
            TranscriptionWorkerProtocol.FromResult(response.Result
                ?? throw new InvalidDataException("The model test returned no transcription.")),
            AccelerationStatus,
            Stopwatch.GetElapsedTime(started));
    }
}

/// <param name="Elapsed">Time for the clip with the model already loaded.</param>
public sealed record RawModelTestResult(
    PluginTranscriptionResult Transcription,
    TranscriptionAccelerationStatus Acceleration,
    TimeSpan Elapsed)
{
    /// <summary>Length of the bundled public clip. Most of it is silence, so it is not a length of speech.</summary>
    public static TimeSpan AudioDuration { get; } = TimeSpan.FromSeconds(7.5);
}
