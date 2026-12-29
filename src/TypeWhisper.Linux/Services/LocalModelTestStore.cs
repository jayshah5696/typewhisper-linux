using System.Diagnostics;
using System.Text.Json;
using TypeWhisper.Core.Services;
using TypeWhisper.PluginSDK.Models;

namespace TypeWhisper.Linux.Services;

/// <summary>How fast one model transcribed the public test clip on this computer, and on which device.</summary>
public sealed record LocalModelTestMeasurement(
    double AudioSeconds,
    double Seconds,
    TranscriptionAccelerationBackend Backend,
    string? Device);

/// <summary>
///     Keeps the last measured speed of each tested model. It has its own file because a model test must not
///     change settings, and a settings backup must not carry these numbers to another computer.
/// </summary>
public sealed class LocalModelTestStore
{
    private readonly string _path;
    private readonly Dictionary<string, LocalModelTestMeasurement> _results;

    public LocalModelTestStore(string path)
    {
        _path = path;
        _results = Load(path);
    }

    public LocalModelTestMeasurement? Get(string modelId) => _results.GetValueOrDefault(modelId);

    public void Save(string modelId, LocalModelTestMeasurement measurement)
    {
        _results[modelId] = measurement;
        try
        {
            AtomicFileWrite.WriteAllText(_path, JsonSerializer.Serialize(_results));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The card still shows the result; only the next start will not.
            Trace.WriteLine($"[LocalModelTestStore] Could not save the model test result: {ex}");
        }
    }

    // The numbers can be measured again, so a damaged file starts an empty store.
    private static Dictionary<string, LocalModelTestMeasurement> Load(string path)
    {
        try
        {
            return File.Exists(path)
                ? JsonSerializer.Deserialize<Dictionary<string, LocalModelTestMeasurement>>(File.ReadAllText(path)) ?? []
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Trace.WriteLine($"[LocalModelTestStore] Could not read the model test results: {ex}");
            return [];
        }
    }
}
