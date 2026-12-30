using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using TypeWhisper.PluginSDK;
using TypeWhisper.PluginSDK.Models;

namespace TypeWhisper.TranscriptionWorkerProbe;

/// <summary>
///     A local engine for worker tests. The language selects a misbehaviour; otherwise the result
///     text reports what the engine saw as <c>key=value</c> pairs separated by semicolons.
/// </summary>
public sealed partial class WorkerProbePlugin : ITranscriptionEnginePlugin
{
    public const string Id = "test.typewhisper.worker-probe";
    private const string SettingKey = "probe-setting";
    private const string FailActivationKey = "probe-fail-activation";

    private const int SigStop = 19;

    private IPluginHostServices? _host;
    private string? _loadedModelId;
    private string? _computeBackend;
    private TranscriptionHardwareRequest? _hardwareRequest;

    public bool EnableStreaming { get; set; }
    public bool SupportsStreaming => EnableStreaming || _host?.GetSetting<string>("probe-streaming") == "enabled";
    public bool EnableHardwareSelection { get; set; }
    public ITranscriptionHardwareSelection? HardwareSelection =>
        EnableHardwareSelection || _host?.GetSetting<string>("probe-hardware") == "enabled"
            ? new ProbeHardware(this)
            : null;

    public string PluginId => Id;
    public string PluginName => "Worker probe";
    public string PluginVersion => "1.0.0";
    public string ProviderId => "worker-probe";
    public string ProviderDisplayName => "Worker probe";
    public bool IsConfigured => true;

    public IReadOnlyList<PluginModelInfo> TranscriptionModels { get; } =
        [new("small", "Small"), new("large", "Large"), new("broken", "Broken")];

    public string? SelectedModelId { get; private set; }
    public bool SupportsTranslation => true;
    public bool SupportsModelDownload => true;

    public IReadOnlyList<TranscriptionAccelerationBackend> SupportedAccelerationBackends { get; } =
        [TranscriptionAccelerationBackend.Cpu, TranscriptionAccelerationBackend.NvidiaCuda];

    public TranscriptionAccelerationPreference AccelerationPreference { get; private set; } =
        TranscriptionAccelerationPreference.Auto;

    public TranscriptionAccelerationStatus AccelerationStatus =>
        new(
            AccelerationPreference == TranscriptionAccelerationPreference.NvidiaCuda
                ? TranscriptionAccelerationBackend.NvidiaCuda
                : TranscriptionAccelerationBackend.Cpu,
            $"Probe {AccelerationPreference} in {Environment.ProcessId}"
        )
        {
            IsModelLoaded = HardwareSelection is null ? null : _loadedModelId is not null,
            ActiveDevice = _loadedModelId is null ? null : _hardwareRequest?.Device,
        };

    public Task ActivateAsync(IPluginHostServices host)
    {
        _host = host;
        switch (host.GetSetting<string>(FailActivationKey))
        {
            case "refuse":
                throw new InvalidOperationException("The probe refused to activate.");
            case "missing":
                throw new FileNotFoundException("The probe runtime is missing.");
        }

        host.Log(PluginLogLevel.Info, $"activated in {Environment.ProcessId}");
        return Task.CompletedTask;
    }

    public Task DeactivateAsync()
    {
        return Task.CompletedTask;
    }

    public void SelectModel(string modelId)
    {
        SelectedModelId = modelId;
    }

    public void SetAccelerationPreference(TranscriptionAccelerationPreference preference)
    {
        AccelerationPreference = preference;
        _computeBackend = null;
    }

    public Task ConfigureComputeBackendAsync(string backend)
    {
        _computeBackend = backend;
        return Task.CompletedTask;
    }

    public bool NeedsAccelerationDownload(string modelId, TranscriptionAccelerationPreference preference)
    {
        return preference == TranscriptionAccelerationPreference.NvidiaCuda;
    }

    public async Task DownloadAccelerationFilesAsync(
        string modelId,
        TranscriptionAccelerationPreference preference,
        IProgress<double>? progress,
        CancellationToken ct
    )
    {
        _host?.Log(PluginLogLevel.Info, $"downloading for {modelId} with {preference} in {Environment.ProcessId}");
        progress?.Report(0.5);
        switch (modelId)
        {
            case "broken":
                throw new IOException("The probe download failed.");
            case "stuck":
                // Like a hung driver check: cancellation is ignored and the heartbeat runs.
                Thread.Sleep(Timeout.Infinite);
                break;
            case "steady":
                for (var step = 0; step < 12; step++)
                {
                    await Task.Delay(250, ct);
                    progress?.Report(0.5 + step / 100.0);
                }

                break;
            case "large":
                await Task.Delay(Timeout.Infinite, ct);
                break;
        }
    }

    public void SetAccelerationDownloadFailure(string? reason)
    {
        _host?.Log(PluginLogLevel.Info, $"download failure: {reason ?? "none"}");
    }

    public Task LoadModelAsync(string modelId, CancellationToken ct)
    {
        if (modelId == "broken")
        {
            throw new FileNotFoundException("The probe model is missing.");
        }

        if (_host?.GetSetting<string>("probe-gpu-load-error") == "enabled"
            && AccelerationPreference != TranscriptionAccelerationPreference.Cpu)
        {
            throw new InvalidOperationException("The probe GPU ran out of memory.");
        }

        _loadedModelId = modelId;
        _host?.Log(PluginLogLevel.Info, $"loaded {modelId} in {Environment.ProcessId}");
        return Task.CompletedTask;
    }

    public async Task<PluginTranscriptionResult> TranscribeAsync(
        byte[] wavAudio,
        string? language,
        bool translate,
        string? prompt,
        CancellationToken ct
    )
    {
        if (HardwareSelection is not null && _host is not null)
        {
            await File.AppendAllTextAsync(Path.Join(_host.PluginDataDirectory, "hardware-attempts"),
                $"{Environment.ProcessId};{AccelerationPreference};{wavAudio.Length}{Environment.NewLine}", ct);
        }

        switch (language)
        {
            case "crash":
                // A real fault inside native code, which the runtime cannot turn into an exception.
                _ = memset(8, 0, 1);
                break;
            case "crash-once":
                // Faults in the first worker only; the marker outlives it.
                var marker = Path.Join(_host!.PluginDataDirectory, "crashed-once");
                if (!File.Exists(marker))
                {
                    Directory.CreateDirectory(_host.PluginDataDirectory);
                    await File.WriteAllTextAsync(marker, "", ct);
                    _ = memset(8, 0, 1);
                }

                break;
            case "crash-on-gpu":
                // Like a graphics driver fault: the CPU path works.
                if (AccelerationPreference != TranscriptionAccelerationPreference.Cpu)
                {
                    _ = memset(8, 0, 1);
                }

                break;
            case "fail-on-gpu":
                if (AccelerationPreference != TranscriptionAccelerationPreference.Cpu)
                {
                    throw new InvalidOperationException("The probe GPU failed during decoding.");
                }

                break;
            case "freeze":
                // Stops every thread, the heartbeat included.
                _ = kill(Environment.ProcessId, SigStop);
                break;
            case "hang":
                // Blocks like a stuck native call: the request ignores cancellation, the heartbeat runs.
                Thread.Sleep(Timeout.Infinite);
                break;
            case "slow":
                await Task.Delay(Timeout.Infinite, ct);
                break;
            case "fail":
                throw new NotSupportedException("The probe refused this audio.");
            case "spawn":
                Spawn();
                break;
            case "spawn-and-hang":
                Spawn();
                Thread.Sleep(Timeout.Infinite);
                break;
            case "collect-then-load":
                // A dependency first used after a GC, as a real engine loads its libraries lazily.
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                var dependency = AssemblyLoadContext.GetLoadContext(typeof(WorkerProbePlugin).Assembly)!
                    .LoadFromAssemblyName(new AssemblyName(prompt!));
                _host?.Log(PluginLogLevel.Info, $"loaded {dependency.GetName().Name}");
                break;
        }

        var setting = _host?.GetSetting<string>(SettingKey);
        // Settings written in the worker must never reach the host's settings file.
        _host?.SetSetting(SettingKey, "written-by-worker");
        return new PluginTranscriptionResult(
            string.Join(
                ';',
                $"pid={Environment.ProcessId}",
                $"model={_loadedModelId}",
                $"assets={Uri.EscapeDataString(_host!.PluginAssetDirectory)}",
                $"selected={SelectedModelId}",
                $"length={wavAudio.Length.ToString(CultureInfo.InvariantCulture)}",
                $"language={language}",
                $"translate={translate}",
                $"prompt={prompt}",
                $"preference={AccelerationPreference}",
                $"setting={setting}",
                $"backend={_computeBackend}",
                $"requested={_hardwareRequest?.RequestedPreference}",
                $"device={_hardwareRequest?.Device.StableId}",
                $"purpose={TranscriptionRequestContext.Purpose}"
            ),
            language,
            1.5,
            0.25f
        )
        {
            Segments = [new PluginTranscriptionSegment("probe", 0, 1) { NoSpeechProbability = 0.25f }],
            TokenTimings = [new VocabularyTokenTiming("probe", 0.25, 0.5)],
        };
    }

    public Task<IStreamingSession> StartStreamingAsync(string? language, CancellationToken ct) =>
        Task.FromResult<IStreamingSession>(new ProbeStream(this, _host?.GetSetting<string>("probe-stream-behavior") ?? language));

    private sealed class ProbeStream(WorkerProbePlugin engine, string? language) : IStreamingSession
    {
        private int _feeds;
        public event Action<StreamingTranscriptEvent>? TranscriptReceived;
        public async Task SendAudioAsync(ReadOnlyMemory<byte> pcm16Audio, CancellationToken ct)
        {
            engine._host?.Log(PluginLogLevel.Info, "stream feed entered");
            if (language == "hang") Thread.Sleep(Timeout.InfiniteTimeSpan);
            if (language == "slow") await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            if (language == "fail-on-gpu" && engine.AccelerationPreference != TranscriptionAccelerationPreference.Cpu)
                throw new InvalidOperationException("GPU failed after receiving stream audio.");
            TranscriptReceived?.Invoke(new(++_feeds == 1 ? "very bad" : "very very good", false));
        }
        public Task FinalizeAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            TranscriptReceived?.Invoke(new("very very good", true) { DetectedLanguage = "en" });
            return Task.CompletedTask;
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class ProbeHardware(WorkerProbePlugin engine) : ITranscriptionHardwareSelection
    {
        public async Task<IReadOnlyList<TranscriptionDevice>> DiscoverDevicesAsync(string modelId, CancellationToken ct)
        {
            engine._host?.Log(PluginLogLevel.Info, $"discovery in {Environment.ProcessId}");
            if (modelId == "slow-discovery")
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            }

            return
            [
                new(TranscriptionAccelerationBackend.Cpu, "cpu", "CPU", TranscriptionDeviceKind.Cpu),
                new(TranscriptionAccelerationBackend.NvidiaCuda, "pci:0000:01:00.0",
                    $"GPU in {Environment.ProcessId}", TranscriptionDeviceKind.DiscreteGpu),
            ];
        }

        public void ConfigureHardware(TranscriptionHardwareRequest request)
        {
            if (engine._loadedModelId is not null)
            {
                throw new InvalidOperationException("Hardware must be configured before loading.");
            }

            engine._hardwareRequest = request;
        }
    }

    private void Spawn()
    {
        using var child = Process.Start(new ProcessStartInfo("sleep", "300") { UseShellExecute = false });
        _host?.Log(PluginLogLevel.Info, $"spawned {child!.Id}");
    }

    public Task<PluginTranscriptionResult> TranscribeWithLanguageHintsAsync(
        byte[] wavAudio,
        IReadOnlyList<string> languageHints,
        bool translate,
        string? prompt,
        CancellationToken ct
    )
    {
        return TranscribeAsync(wavAudio, "hints:" + string.Join(',', languageHints), translate, prompt, ct);
    }

    public void Dispose()
    {
    }

    // ReSharper disable once InconsistentNaming -- native libc function name.
    [LibraryImport("libc")]
    private static partial int kill(int pid, int signal);

    // ReSharper disable once InconsistentNaming -- native libc function name.
    [LibraryImport("libc")]
    private static partial nint memset(nint destination, int value, nuint count);
}
