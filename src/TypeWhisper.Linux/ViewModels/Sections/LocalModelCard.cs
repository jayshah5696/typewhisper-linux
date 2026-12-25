using CommunityToolkit.Mvvm.ComponentModel;
using TypeWhisper.Core.Models;
using TypeWhisper.Linux.Services.Localization;
using TypeWhisper.Linux.Services.Plugins.TranscriptionWorkers;
using TypeWhisper.PluginSDK.Models;

namespace TypeWhisper.Linux.ViewModels.Sections;

/// <summary>One downloadable local model in Dictation settings, with its state and actions.</summary>
public sealed partial class LocalModelCard(
    string modelId,
    string displayName,
    string engineName,
    string? sizeDescription,
    bool isRecommended,
    PluginModelInfo? metadata = null) : ObservableObject
{
    [ObservableProperty]
    private bool _isListed;

    [ObservableProperty]
    private string _badgeText = "";

    [ObservableProperty]
    private string _stateText = "";

    /// <summary>The state needs words: work in progress, a failure, or a model that cannot be used.</summary>
    [ObservableProperty]
    private bool _showState;

    [ObservableProperty]
    private bool _isActive;

    [ObservableProperty]
    private bool _isFailed;

    [ObservableProperty]
    private bool _showProgress;

    [ObservableProperty]
    private bool _isProgressIndeterminate;

    [ObservableProperty]
    private double _progress;

    [ObservableProperty]
    private string _percentText = "";

    [ObservableProperty]
    private bool _showDownload;

    [ObservableProperty]
    private bool _canDownload;

    [ObservableProperty]
    private bool _showUse;

    [ObservableProperty]
    private bool _canUse;

    [ObservableProperty]
    private string _useText = "";

    [ObservableProperty]
    private bool _showRemove;

    [ObservableProperty]
    private bool _canRemove;

    [ObservableProperty]
    private bool _showCancel;

    [ObservableProperty]
    private bool _showLink;

    [ObservableProperty]
    private bool _canLink;

    [ObservableProperty]
    private bool _isLinking;

    internal string? LinkError { get; set; }
    internal bool LinkCanceled { get; set; }
    internal bool LinkCompleted { get; set; }
    public string LinkStatusText => IsLinking ? Loc.Instance.GetString("Dictation.ModelLinking", DisplayName)
        : LinkError is not null ? Loc.Instance.GetString("Dictation.ModelLinkFailed", LinkError)
        : LinkCanceled ? Loc.Instance["Dictation.ModelLinkCanceled"]
        : LinkCompleted && HasLink ? Loc.Instance.GetString("Dictation.ModelLinked", DisplayName) : "";
    internal void RefreshLinkStatus() => OnPropertyChanged(nameof(LinkStatusText));
    partial void OnIsLinkingChanged(bool value) => RefreshLinkStatus();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLink), nameof(RemoveText), nameof(LinkedSourceText), nameof(LinkStatusText))]
    private string? _linkedPath;

    public bool HasLink => LinkedPath is not null;
    public string RemoveText => Loc.Instance[HasLink ? "Dictation.ModelUnlink" : "Dictation.ModelCardRemove"];
    public string LinkedSourceText => HasLink ? Loc.Instance.GetString("Dictation.ModelLinkedSource", LinkedPath!) : "";

    [ObservableProperty]
    private bool _canTest;

    [ObservableProperty]
    private bool _isTesting;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTestTranscript))]
    private string _testTranscript = "";

    internal RawModelTestResult? TestResult { get; set; }
    internal string? TestError { get; set; }
    internal bool TestCanceled { get; set; }
    internal bool TestTimedOut { get; set; }
    public bool HasTestTranscript => TestTranscript.Length > 0;
    public string TestStatusText => IsTesting ? Loc.Instance["Dictation.ModelTestRunning"]
        : TestTimedOut ? Loc.Instance.GetString("Dictation.ModelTestFailed", Loc.Instance["Dictation.ModelTestTimeout"])
        : TestError is not null ? Loc.Instance.GetString("Dictation.ModelTestFailed", TestError)
        : TestCanceled ? Loc.Instance["Dictation.ModelTestCanceled"]
        : TestResult is { } result ? Loc.Instance.GetString("Dictation.ModelTestCompleted",
            result.Acceleration.IsModelLoaded == true
                ? $"{result.Acceleration.ActiveBackend} · {result.Acceleration.ActiveDevice?.DisplayName ?? result.Acceleration.DisplayText}"
                : Loc.Instance["Dictation.ModelTestBackendUnknown"])
            + (result.Acceleration.FallbackReason is { } reason ? $"\n{reason}" : "")
        : "";
    internal void RefreshTestStatus() => OnPropertyChanged(nameof(TestStatusText));
    partial void OnIsTestingChanged(bool value) => RefreshTestStatus();

    public string ModelId { get; } = modelId;
    public string DisplayName { get; } = displayName;
    public bool IsRecommended { get; } = isRecommended;

    internal PluginModelInfo Metadata { get; } = metadata ?? new PluginModelInfo(modelId, displayName);
    public string EngineName { get; } = engineName;

    public string DetailText => string.IsNullOrWhiteSpace(sizeDescription)
        ? EngineName
        : $"{Loc.Instance["Dictation.ModelDownloadSize"]}: {sizeDescription} · {EngineName}";

    /// <summary>Only what the model is known to do; a missing or unknown ability says nothing.</summary>
    public string CapabilityText => string.Join(" · ", new[]
    {
        LanguageCount > 1 ? Loc.Instance.GetString("Dictation.ModelLanguageCount", LanguageCount) : null,
        Metadata.SupportsStreaming == true ? Loc.Instance["Dictation.ModelStreaming"] : null,
        Metadata.SupportsLanguageDetection == true ? Loc.Instance["Dictation.ModelLanguageDetection"] : null,
        Metadata.SupportsTranslation == true ? Loc.Instance["Dictation.ModelTranslation"] : null,
    }.OfType<string>());

    private int LanguageCount => Metadata.Languages?.Count ?? Metadata.LanguageCount;

    // The catalog measures every model with the same recordings, so these two compare across cards.
    // Other published results stay in the details, because their conditions differ.
    private const string AccuracyDataset = "FLEURS test";
    private const string SpeedDataset = "30-second dictation reference";
    private const double SlowestSpeedSeconds = 15;

    private PluginModelBenchmark? AccuracyResult
    {
        get
        {
            var results = Metadata.ReferenceBenchmarks?.Where(result => result.Dataset == AccuracyDataset).ToList();
            return results?.FirstOrDefault(result => result.Language == Loc.Instance.CurrentLanguage)
                   ?? results?.FirstOrDefault(result => result.Language == "en");
        }
    }

    // The slowest published run, which is the one without a graphics card.
    private double? SpeedSeconds => Metadata.ReferenceBenchmarks?
        .Where(result => result.Dataset == SpeedDataset).Max(result => (double?)result.Value);

    public bool HasAccuracy => AccuracyResult is not null;
    public double Accuracy => Math.Clamp(100 - (AccuracyResult?.Value ?? 100), 0, 100);
    public string AccuracyText => AccuracyResult is { } result
        ? Loc.Instance.GetString("Dictation.ModelAccuracy", DictationSectionViewModel.GetLanguageDisplayName(result.Language) ?? result.Language)
        : "";
    public string AccuracyValueText => $"{Accuracy:0}%";

    public bool HasSpeed => SpeedSeconds is not null;
    public double Speed => Math.Clamp(100 * (1 - (SpeedSeconds ?? SlowestSpeedSeconds) / SlowestSpeedSeconds), 2, 100);
    public string SpeedValueText => Loc.Instance.GetString("Dictation.ModelSpeedValue", $"{SpeedSeconds:0.0}");
    public bool HasComparison => HasAccuracy || HasSpeed;

    /// <summary>The one model to get when the user has no preference.</summary>
    [ObservableProperty]
    private bool _isBestForUser;

    public bool HasLanguages => Metadata.Languages is { Count: > 0 };
    public string LanguagesText => HasLanguages
        ? Loc.Instance.GetString("Dictation.ModelLanguages", string.Join(", ",
            Metadata.Languages!.Select(code => DictationSectionViewModel.GetLanguageDisplayName(code) ?? code)))
        : "";

    public bool HasLicense => !string.IsNullOrWhiteSpace(Metadata.License);
    public string LicenseText => Loc.Instance.GetString("Dictation.ModelLicense",
        Metadata.License ?? "");
    public string? LicenseUrl => Metadata.LicenseUrl;
    public bool HasReferenceBenchmarks => Metadata.ReferenceBenchmarks is { Count: > 0 };
    public string ReferenceBenchmarkText => string.Join("\n\n", (Metadata.ReferenceBenchmarks ?? []).Select(result =>
        $"{result.Dataset} · {result.Language} · {result.Metric}: {result.Value.ToString("G", System.Globalization.CultureInfo.CurrentCulture)}\n{result.Conditions}\n{result.SourceUrl}"));

    internal void RefreshLocalizedMetadata()
    {
        OnPropertyChanged(nameof(DetailText));
        OnPropertyChanged(nameof(CapabilityText));
        OnPropertyChanged(nameof(LanguagesText));
        OnPropertyChanged(nameof(Accuracy));
        OnPropertyChanged(nameof(AccuracyText));
        OnPropertyChanged(nameof(AccuracyValueText));
        OnPropertyChanged(nameof(SpeedValueText));
        OnPropertyChanged(nameof(LicenseText));
        OnPropertyChanged(nameof(ReferenceBenchmarkText));
        RefreshTestStatus();
        RefreshLinkStatus();
        OnPropertyChanged(nameof(RemoveText));
        OnPropertyChanged(nameof(LinkedSourceText));
    }

    // Cached so progress ticks do not stat every model's files.
    internal bool Downloaded { get; set; }
    internal ModelStatusType? LastStatusType { get; set; }
    internal bool WasBusy { get; set; }
}
