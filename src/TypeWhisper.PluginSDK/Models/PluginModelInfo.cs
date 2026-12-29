// Public plugin-SDK surface. The per-item `disable once` directives below mark members
// ReSharper/Qodana cannot see used from this project (they are consumed by external plugins/
// the host). Per-item, not file-level, so a genuinely-unused member added later still surfaces.
namespace TypeWhisper.PluginSDK.Models;

/// <summary>
///     Describes a model available from a plugin provider.
/// </summary>
/// <param name="Id">Model identifier (e.g. "gpt-4o", "whisper-1").</param>
/// <param name="DisplayName">Human-readable name for the UI.</param>
// ReSharper disable once UnusedType.Global
public sealed record PluginModelInfo(string Id, string DisplayName)
{
    /// <summary>Human-readable size description (e.g. "~670 MB").</summary>
    // ReSharper disable once UnusedMember.Global
    // ReSharper disable once UnusedAutoPropertyAccessor.Global
    // ReSharper disable once AutoPropertyCanBeMadeGetOnly.Global
    public string? SizeDescription { get; init; }

    // Public SDK API: renaming to the rule's suggested "Mb" would break binary compat for
    // external plugins compiled against this name, so the pascal-case suggestion is not
    // applied here. 
    /// <summary>Estimated download size in megabytes.</summary>
    // ReSharper disable once InconsistentNaming
    // ReSharper disable once UnusedMember.Global
    // ReSharper disable once UnusedAutoPropertyAccessor.Global
    // ReSharper disable once AutoPropertyCanBeMadeGetOnly.Global
    public long EstimatedSizeMB { get; init; }

    /// <summary>Whether this model is recommended for new users.</summary>
    // ReSharper disable once UnusedMember.Global
    // ReSharper disable once UnusedAutoPropertyAccessor.Global
    // ReSharper disable once AutoPropertyCanBeMadeGetOnly.Global
    public bool IsRecommended { get; init; }

    /// <summary>Number of languages supported by this model.</summary>
    // ReSharper disable once UnusedMember.Global
    // ReSharper disable once UnusedAutoPropertyAccessor.Global
    // ReSharper disable once AutoPropertyCanBeMadeGetOnly.Global
    public int LanguageCount { get; init; }

    /// <summary>
    ///     Whether this model can translate audio to English, or null when the engine does not
    ///     declare it per model. A host rejects a translate task for a model that declares
    ///     <c>false</c> before loading it; undeclared models keep the engine-level
    ///     <see cref="ITranscriptionEngineRole.SupportsTranslation" /> behavior.
    /// </summary>
    // ReSharper disable once UnusedMember.Global
    // ReSharper disable once UnusedAutoPropertyAccessor.Global
    // ReSharper disable once AutoPropertyCanBeMadeGetOnly.Global
    public bool? SupportsTranslation { get; init; }

    /// <summary>ISO language codes; null means undeclared, not universal language support.</summary>
    public IReadOnlyList<string>? Languages { get; init; }

    /// <summary>Per-model live streaming support; null preserves the engine-level legacy behavior.</summary>
    public bool? SupportsStreaming { get; init; }

    /// <summary>Per-model automatic language detection; null means unknown.</summary>
    public bool? SupportsLanguageDetection { get; init; }

    /// <summary>
    ///     Backends this model can run on, which can be fewer than the engine's; null means undeclared. This is a
    ///     capability, not proof that a graphics card is in use.
    /// </summary>
    public IReadOnlyList<TranscriptionAccelerationBackend>? SupportedAccelerationBackends { get; init; }

    /// <summary>Original publisher license identifier or description, when reviewed.</summary>
    public string? License { get; init; }

    /// <summary>Original publisher's model terms, when known.</summary>
    public string? LicenseUrl { get; init; }

    /// <summary>Reason a listed model cannot currently be downloaded or loaded; null means no known restriction.</summary>
    public string? UnavailableReason { get; init; }

    /// <summary>Upstream measurements with provenance; null means undeclared.</summary>
    public IReadOnlyList<PluginModelBenchmark>? ReferenceBenchmarks { get; init; }

    /// <summary>
    ///     Identifiers this model had before, such as a model the provider retired in favour of this
    ///     one. A profile, file-transcription override or HTTP API request that names one of them uses
    ///     this model, and the profile editor shows and saves this model's <see cref="Id" />. The plugin
    ///     must still accept these identifiers in <see cref="ITranscriptionEngineRole.SelectModel" />.
    /// </summary>
    // ReSharper disable once UnusedAutoPropertyAccessor.Global
    // ReSharper disable once AutoPropertyCanBeMadeGetOnly.Global
    public IReadOnlyList<string> FormerIds { get; init; } = [];
}
