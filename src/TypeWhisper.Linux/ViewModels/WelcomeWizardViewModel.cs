using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using TypeWhisper.Core.Interfaces;
using TypeWhisper.Core.Models;
using TypeWhisper.Linux.Services;
using TypeWhisper.Linux.Services.Localization;
using TypeWhisper.Linux.Services.Plugins;
using TypeWhisper.Linux.ViewModels.Sections;
using TypeWhisper.Linux.Services.Setup;
using TypeWhisper.PluginSDK;
using TypeWhisper.PluginSDK.Models;

namespace TypeWhisper.Linux.ViewModels;

/// <summary>
///     First-run guide. Steps:
///     1. First dictation: one model is already chosen; the user downloads it and speaks a phrase.
///     2. The shortcut.
///     3. System checks: a machine-driven list of <see cref="ISetupTask" />s (clipboard, automatic
///     paste, global shortcut, …) with one "Fix everything" button. Required tasks gate Finish.
///     4. Done: writing focus, then sets HasCompletedOnboarding.
/// </summary>
// MVVM Toolkit [ObservableProperty] generates the On<Property>Changed(value) partial hooks; the
// value parameter is part of the generated signature and cannot be dropped even when ignored here.
// ReSharper disable UnusedParameterInPartialMethod
public partial class WelcomeWizardViewModel : ObservableObject
{
    internal const int DictationStep = 0;
    internal const int ShortcutStep = 1;
    internal const int SetupStep = 2;
    internal const int DoneStep = 3;
    private const string PasteSmokeExpectedText = "typewhisper paste test";
    private readonly AudioRecordingService _audio;
    private readonly IReadOnlyList<AudioInputDevice>? _availableMics;
    private readonly SystemCommandAvailabilityService _commands;
    private readonly IDictionaryService _dictionary;
    private readonly HotkeyService _hotkey;
    private readonly CancellationTokenSource _lifetimeCts;
    private readonly CancellationToken _lifetimeToken;
    private readonly ModelManagerService _models;
    private readonly PropertyChangedEventHandler _modelStateChangedHandler;
    private readonly PluginManager _pluginManager;
    private readonly EventHandler _pluginStateChangedHandler;
    private readonly ISettingsService _settings;
    private readonly IReadOnlyList<ISetupTask> _setupTasks;
    private readonly TextInsertionService _textInsertion;
    private readonly Func<IReadOnlyList<string>, CancellationToken, Task<SetupActionOutcome>>? _installPackages;
    private int _cleanedUp;
    private AudioRecordingService.AudioCaptureSession? _firstDictationCaptureSession;

    [ObservableProperty]
    private string _cudaBenchmarkStatus = Loc.Instance["Wizard.CudaBenchmarkIdle"];

    [ObservableProperty]
    private string _firstDictationStatus = "";

    [ObservableProperty]
    private string _firstDictationText = "";

    [ObservableProperty]
    private string _hotkeyStatus = "";

    [ObservableProperty]
    private string _hotkeyText = "";

    [ObservableProperty]
    private bool _isCudaBenchmarkRunning;

    [ObservableProperty]
    private bool _isFirstDictationRecording;

    [ObservableProperty]
    private bool _isMicTestRunning;

    [ObservableProperty]
    private bool _isModelDownloading;

    [ObservableProperty]
    private double _micLevel;

    [ObservableProperty]
    private string _micTestStatus = Loc.Instance["Wizard.MicTestIdle"];

    [ObservableProperty]
    private double _modelDownloadProgress;

    [ObservableProperty]
    private string _modelStatus = "";

    [ObservableProperty]
    private string _pasteSmokeText = "";

    [ObservableProperty]
    private bool _pasteTestPassed;

    [ObservableProperty]
    private string _pasteTestStatus = Loc.Instance["Wizard.PasteTestIdle"];

    [ObservableProperty]
    private string _selectedIndustryPresetId = "general";

    [ObservableProperty]
    private AudioInputDevice? _selectedMic;

    [ObservableProperty]
    private WizardModelRow? _selectedModel;

    [ObservableProperty]
    private string _setupSummary = "";

    [ObservableProperty]
    private bool _showReloginNotice;

    [ObservableProperty]
    private int _stepIndex;

    public WelcomeWizardViewModel(
        ModelManagerService models,
        PluginManager pluginManager,
        HotkeyService hotkey,
        AudioRecordingService audio,
        SystemCommandAvailabilityService commands,
        TextInsertionService textInsertion,
        IEnumerable<ISetupTask> setupTasks,
        IDictionaryService dictionary,
        ISettingsService settings,
        PackageInstaller packages
    )
        : this(
            models,
            pluginManager,
            hotkey,
            audio,
            commands,
            textInsertion,
            setupTasks,
            dictionary,
            settings,
            availableMics: null,
            installPackages: async (names, ct) =>
            {
                var outcome = await packages.InstallAsync(names, ct).ConfigureAwait(false);
                commands.RefreshSnapshot();
                return outcome;
            }
        )
    {
    }

    internal WelcomeWizardViewModel(
        ModelManagerService models,
        PluginManager pluginManager,
        HotkeyService hotkey,
        AudioRecordingService audio,
        SystemCommandAvailabilityService commands,
        TextInsertionService textInsertion,
        IEnumerable<ISetupTask> setupTasks,
        IDictionaryService dictionary,
        ISettingsService settings,
        IReadOnlyList<AudioInputDevice>? availableMics,
        Func<IReadOnlyList<string>, CancellationToken, Task<SetupActionOutcome>>? installPackages = null
    )
    {
        _lifetimeCts = new CancellationTokenSource();
        _lifetimeToken = _lifetimeCts.Token;
        _models = models;
        _pluginManager = pluginManager;
        _hotkey = hotkey;
        _audio = audio;
        _availableMics = availableMics;
        _commands = commands;
        _textInsertion = textInsertion;
        _setupTasks = setupTasks.Where(t => t.AppliesToThisMachine()).ToArray();
        _dictionary = dictionary;
        _settings = settings;
        _installPackages = installPackages;

        _pluginStateChangedHandler = (_, _) =>
            Dispatcher.UIThread.Post(() =>
            {
                if (!IsAbandoned)
                {
                    RefreshPluginState();
                }
            });
        _modelStateChangedHandler = (_, _) =>
            Dispatcher.UIThread.Post(() =>
            {
                if (!IsAbandoned)
                {
                    OnModelStatusChanged();
                }
            });
        _pluginManager.PluginStateChanged += _pluginStateChangedHandler;
        _models.PropertyChanged += _modelStateChangedHandler;
        _audio.LevelChanged += OnAudioLevelChanged;
        _audio.InputDevicesRecovered += OnInputDevicesRecovered;

        LoadIndustryPresets();
        LoadModels();
        LoadExtensions();
        LoadMics();
        RefreshStepDots();

        HotkeyText = _hotkey.CurrentHotkeyString;
        Loc.Instance.LanguageChanged += OnLanguageChanged;
    }

    public ObservableCollection<WizardModelRow> AvailableModels { get; } = [];
    public ObservableCollection<PluginRow> ExtensionPlugins { get; } = [];
    public ObservableCollection<SetupTaskRow> SetupItems { get; } = [];
    public ObservableCollection<WelcomeStepDot> StepDots { get; } = [];
    public ObservableCollection<AudioInputDevice> Mics { get; } = [];
    public ObservableCollection<IndustryPreset> IndustryPresets { get; } = [];

    private static int StepCount => DoneStep + 1;
    public bool IsFirstStep => StepIndex == 0;
    public bool IsLastStep => StepIndex == StepCount - 1;
    public string NextLabel => IsLastStep ? Loc.Instance["Common.Finish"] : Loc.Instance["Common.Next"];
    public string StepText => Loc.Instance.GetString("Wizard.StepText", StepIndex + 1, StepCount);

    // All required, machine-applicable tasks must be satisfied before Finish is allowed.
    public bool AllRequiredReady =>
        SetupItems.Where(r => r.IsRequired).All(r => r.IsSatisfied);

    // Final step is blocked until all required tasks are ready; Skip bypasses this.
    public bool CanAdvance => !IsLastStep || AllRequiredReady;
    public string MicTestButtonText =>
        IsMicTestRunning ? Loc.Instance["Wizard.StopMicTest"] : Loc.Instance["Wizard.StartMicTest"];

    // The model that this guide loaded, so the next press of the button can record.
    private string? _readyModelId;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChooseModel))]
    private bool _isPreparingModel;

    /// <summary>The app picked the model, not the user now or in an earlier setup.</summary>
    public bool IsSuggestedModel => SelectedModel is not null && _userSelectedModelId is null
        && string.IsNullOrEmpty(_settings.Current.SelectedModelId);

    public bool IsModelReady => SelectedModel is { } model && model.ModelId == _readyModelId;
    public bool CanChooseModel => !IsPreparingModel && !IsFirstDictationRecording;

    public string TryButtonText => IsModelReady || IsFirstDictationRecording
        ? FirstDictationButtonText
        : Loc.Instance[SelectedModel is { IsDownloaded: false } ? "Wizard.DownloadAndTry" : "Wizard.PrepareAndTry"];

    /// <summary>Each step has one highlighted button: in step one, that is the trial until it worked.</summary>
    public bool TryIsPrimary => FirstDictationText.Length == 0;
    public bool NextIsPrimary => StepIndex != DictationStep || !TryIsPrimary;

    public string FirstDictationButtonText =>
        IsFirstDictationRecording
            ? Loc.Instance["Wizard.StopAndTranscribe"]
            : Loc.Instance["Wizard.RecordPhrase"];

    // Gate on GPU presence, not on CUDA being fully usable — the check diagnoses GPU
    // acceleration even when CUDA libs are missing (RunCudaBenchmarkAsync reports that case).
    // Only machines with no NVIDIA GPU have nothing to check.
    public bool CanRunCudaBenchmark => _commands.GetSnapshot().HasCudaGpu;
    public bool CudaBenchmarkButtonEnabled => CanRunCudaBenchmark && !IsCudaBenchmarkRunning;

    public string ModelDownloadPercentText => $"{ModelDownloadProgress * 100:0}%";

    public async Task<bool> RunPasteSmokeTestAsync()
    {
        if (IsAbandoned)
        {
            return false;
        }

        PasteTestPassed = false;
        PasteSmokeText = "";
        PasteTestStatus = Loc.Instance["Wizard.PasteTestRunning"];

        InsertionResult result;
        try
        {
            result = await _textInsertion.InsertTextAsync(
                PasteSmokeExpectedText,
                strategy: TextInsertionStrategy.ClipboardPaste
            );
        }
        catch (Exception ex)
        {
            if (IsAbandoned)
            {
                return false;
            }

            PasteSmokeText = ex.Message;
            PasteTestPassed = false;
            PasteTestStatus = Loc.Instance.GetString("Wizard.PasteTestFailed", ex.Message);
            return false;
        }

        if (IsAbandoned)
        {
            return false;
        }

        // Remaining values (Pasted, Typed, NoText, …) are handled by the check below.
        switch (result)
        {
            case InsertionResult.MissingClipboardTool:
                PasteTestStatus = Loc.Instance["Wizard.PasteTestMissingClipboard"];
                return false;
            case InsertionResult.MissingPasteTool:
                PasteTestStatus = Loc.Instance.GetString(
                    "Wizard.PasteTestMissingPaste",
                    _commands.GetSnapshot().PasteToolInstallHint
                );
                return false;
            case InsertionResult.CopiedToClipboard:
                PasteTestStatus = Loc.Instance["Wizard.PasteTestCopiedOnly"];
                return false;
            case InsertionResult.NoText:
            case InsertionResult.Pasted:
            case InsertionResult.Typed:
            case InsertionResult.Failed:
            case InsertionResult.ActionHandled:
            case InsertionResult.ActionUnavailable:
            case InsertionResult.ActionFailed:
                break;
        }

        if (result is not InsertionResult.Pasted)
        {
            PasteTestStatus = Loc.Instance.GetString("Wizard.PasteTestUnexpected", result);
            return false;
        }

        PasteTestStatus = Loc.Instance["Wizard.PasteTestSent"];
        return true;
    }

    public void CompletePasteSmokeTest(string? actualText)
    {
        if (IsAbandoned)
        {
            return;
        }

        PasteSmokeText = actualText ?? "";
        PasteTestPassed = PasteSmokeText.Contains(
            PasteSmokeExpectedText,
            StringComparison.OrdinalIgnoreCase
        );
        PasteTestStatus = PasteTestPassed
            ? Loc.Instance["Wizard.PasteTestPassed"]
            : Loc.Instance["Wizard.PasteTestNotFound"];
    }

    // Guards against Avalonia firing Closed more than once on certain backends.
    public void Cleanup()
    {
        if (Interlocked.Exchange(ref _cleanedUp, 1) != 0)
        {
            return;
        }

        Loc.Instance.LanguageChanged -= OnLanguageChanged;
        _pluginManager.PluginStateChanged -= _pluginStateChangedHandler;
        _models.PropertyChanged -= _modelStateChangedHandler;
        _audio.LevelChanged -= OnAudioLevelChanged;
        _audio.InputDevicesRecovered -= OnInputDevicesRecovered;
        try
        {
            _lifetimeCts.Cancel();
        }
        catch (AggregateException)
        {
            // A cancellation callback must not block the rest of close cleanup.
        }
        finally
        {
            _lifetimeCts.Dispose();
        }

        StopListening();
    }

    // Lets go of the microphone and drops what it heard, when the guide closes or moves on.
    private void StopListening()
    {
        if (IsMicTestRunning)
        {
            _audio.StopPreview();
        }

        var firstDictationCaptureSession = _firstDictationCaptureSession;
        _firstDictationCaptureSession = null;
        if (firstDictationCaptureSession is not null)
        {
            FireAndLog(
                // ReSharper disable once MethodSupportsCancellation -- teardown path; the CTS is already cancelled and disposed, so forwarding it would just fault the stop.
                () => _audio.StopRecordingAsync(firstDictationCaptureSession),
                "welcome wizard stop recording"
            );
        }

        IsMicTestRunning = false;
        IsFirstDictationRecording = false;
        MicLevel = 0;
    }

    public event EventHandler? RequestClose;

    private void LoadIndustryPresets()
    {
        IndustryPresets.Clear();
        foreach (var preset in IndustryPreset.All)
        {
            IndustryPresets.Add(
                preset with
                {
                    Name = Loc.Instance.GetStringOrDefault($"Wizard.Industry.{preset.Id}.Name", preset.Name),
                    Description = Loc.Instance.GetStringOrDefault(
                        $"Wizard.Industry.{preset.Id}.Description",
                        preset.Description
                    ),
                }
            );
        }

        var saved = _settings.Current.SelectedIndustryPresetId;
        SelectedIndustryPresetId = IndustryPresets.Any(p =>
            string.Equals(p.Id, saved, StringComparison.OrdinalIgnoreCase)
        )
            ? saved
            : "general";
    }

    // Only a model the user picked survives a catalog refresh; an automatic pick is recomputed so
    // Parakeet Ultra still wins when its plugin finishes loading after the first pick.
    private string? _userSelectedModelId;
    private bool _isSettingModelAutomatically;

    private void LoadModels()
    {
        var previousSelectedId = _models.ResolveCurrentModelId(
            _userSelectedModelId ?? _settings.Current.SelectedModelId);

        AvailableModels.Clear();
        var localModelIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var engine in _pluginManager.TranscriptionEngines)
        {
            foreach (var model in engine.TranscriptionModels)
            {
                var modelId = ModelManagerService.GetPluginModelId(engine.GetTranscriptionSelectionId(), model.Id);
                var downloaded = engine.SupportsModelDownload
                    ? engine.IsModelDownloaded(model.Id)
                    : engine.IsConfigured;
                AvailableModels.Add(
                    new WizardModelRow(
                        modelId,
                        $"{engine.ProviderDisplayName} · {model.DisplayName}",
                        model.SizeDescription ?? "",
                        downloaded,
                        model.IsRecommended
                    )
                    {
                        ModelName = model.DisplayName,
                        Detail = DescribeModel(engine, model),
                    }
                );
                if (engine.SupportsModelDownload)
                    localModelIds.Add(modelId);
            }
        }

        SetModelAutomatically(ChooseDefaultModel(AvailableModels, localModelIds, previousSelectedId, Loc.Instance.CurrentLanguage));
    }

    // What a new user can judge: where it runs, how big it is, how many languages it knows.
    private static string DescribeModel(ITranscriptionEngineRole engine, PluginModelInfo model)
    {
        var languages = model.LanguageCount > 0 ? model.LanguageCount : model.Languages?.Count ?? 0;
        string?[] facts =
        [
            engine.SupportsModelDownload
                ? Loc.Instance["Wizard.RunsLocally"]
                : Loc.Instance.GetString("Wizard.RunsOnline", engine.ProviderDisplayName),
            model.SizeDescription,
            languages > 1 ? Loc.Instance.GetString("Wizard.LanguageCount", languages) : null,
        ];
        return string.Join(" · ", facts.Where(fact => !string.IsNullOrWhiteSpace(fact)));
    }

    private void SetModelAutomatically(WizardModelRow? model)
    {
        _isSettingModelAutomatically = true;
        try
        {
            SelectedModel = model;
        }
        finally
        {
            _isSettingModelAutomatically = false;
        }
    }

    internal const string DefaultLocalModelId = "plugin:com.typewhisper.sherpa-onnx:parakeet-ultra-0.6b";

    // Parakeet Ultra's 25 European languages; it cannot transcribe the others (ja, zh).
    private static readonly HashSet<string> s_defaultLocalModelLanguages = new(StringComparer.OrdinalIgnoreCase)
    {
        "bg", "cs", "da", "de", "el", "en", "es", "et", "fi", "fr", "hr", "hu", "it",
        "lt", "lv", "mt", "nl", "pl", "pt", "ro", "ru", "sk", "sl", "sv", "uk",
    };

    internal static bool DefaultModelFits(string language) => s_defaultLocalModelLanguages.Contains(language);

    // Explicit, because engines arrive in undefined plugin-folder order and cloud plugins mark recommended models too.
    internal static WizardModelRow? ChooseDefaultModel(
        IReadOnlyList<WizardModelRow> models,
        IReadOnlySet<string> localModelIds,
        string? previousSelectedId,
        string interfaceLanguage
    )
    {
        var ultraFits = DefaultModelFits(interfaceLanguage);
        return models.FirstOrDefault(m => m.ModelId == previousSelectedId)
            ?? (ultraFits ? models.FirstOrDefault(m => m.ModelId == DefaultLocalModelId) : null)
            ?? models.FirstOrDefault(m => m.IsRecommended && localModelIds.Contains(m.ModelId) && Fits(m))
            ?? models.FirstOrDefault(m => m.IsRecommended && Fits(m))
            ?? models.FirstOrDefault(Fits)
            ?? (models.Count > 0 ? models[0] : null);

        bool Fits(WizardModelRow model) => ultraFits || model.ModelId != DefaultLocalModelId;
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (!IsAbandoned)
            LoadExtensions();
    }

    private void LoadExtensions()
    {
        ExtensionPlugins.Clear();
        foreach (var p in _pluginManager.AllPlugins)
        {
            var (name, description) = PluginLocalization.GetManifestText(p);
            ExtensionPlugins.Add(
                new PluginRow(
                    null,
                    p.Manifest.Id,
                    name,
                    p.Manifest.Version,
                    description,
                    p.Metadata,
                    false,
                    _pluginManager.IsEnabled(p.Manifest.Id)
                )
            );
        }
    }

    [RelayCommand]
    private async Task TogglePluginEnabledAsync(PluginRow row)
    {
        if (IsAbandoned || row.IsToggling)
            return;

        row.IsToggling = true;
        try
        {
            if (row.IsEnabled)
                await _pluginManager.DisablePluginAsync(row.Id);
            else
                await _pluginManager.EnablePluginAsync(row.Id);
        }
        finally
        {
            row.IsEnabled = _pluginManager.IsEnabled(row.Id);
            row.IsToggling = false;
        }
    }

    private void LoadMics()
    {
        Mics.Clear();
        foreach (var d in _availableMics ?? _audio.ListInputDevices())
        {
            Mics.Add(d);
        }

        SelectedMic = _audio.ResolveConfiguredDevice(
            _settings.Current.SelectedMicrophoneDevice,
            _settings.Current.SelectedMicrophoneDeviceId
        );

        if (_audio.IsSoundServiceNotResponding)
        {
            MicTestStatus = Loc.Instance[SoundServiceNotRespondingException.MessageKey];
        }
    }

    private void OnInputDevicesRecovered() =>
        Dispatcher.UIThread.Post(() =>
        {
            if (IsAbandoned)
            {
                return;
            }

            // Recovering can have renumbered the devices; keep the choice by its stable id.
            var chosenId = SelectedMic?.PersistentId;
            LoadMics();
            SelectedMic = Mics.FirstOrDefault(mic => mic.PersistentId == chosenId) ?? SelectedMic;
            if (!IsMicTestRunning && !_audio.IsSoundServiceNotResponding)
            {
                MicTestStatus = Loc.Instance["Wizard.MicTestIdle"];
            }
        });

    internal void RefreshPluginState()
    {
        if (IsAbandoned)
        {
            return;
        }

        LoadModels();
    }

    // Posted on every ModelManagerService status change (including download-progress ticks).
    // Update the progress bar first: RefreshModelState does heavier per-model file probing
    // that can throw mid-download, and a throw there must not swallow the progress update.
    // While downloading, skip RefreshModelState — whisper.cpp ticks are unthrottled and
    // running the heavy probe on each one would saturate the UI thread.
    private void OnModelStatusChanged()
    {
        if (IsAbandoned)
        {
            return;
        }

        UpdateDownloadProgress();

        if (!IsModelDownloading)
        {
            RefreshModelState();
        }
    }

    private void RefreshModelState()
    {
        for (var i = 0; i < AvailableModels.Count; i++)
        {
            var existing = AvailableModels[i];
            var (pluginId, rawModelId) = ModelManagerService.ParsePluginModelId(existing.ModelId);
            var engine = _pluginManager.TranscriptionEngines.FirstOrDefault(e =>
                e.GetTranscriptionSelectionId() == pluginId
            );
            if (engine is null)
            {
                continue;
            }

            var downloaded = engine.SupportsModelDownload
                ? engine.IsModelDownloaded(rawModelId)
                : engine.IsConfigured;
            if (downloaded == existing.IsDownloaded)
            {
                continue;
            }

            AvailableModels[i] = existing with { IsDownloaded = downloaded };
            if (SelectedModel?.ModelId == existing.ModelId)
            {
                SetModelAutomatically(AvailableModels[i]);
            }
        }
    }

    private void UpdateDownloadProgress()
    {
        if (SelectedModel is not { } model)
        {
            IsModelDownloading = false;
            return;
        }

        var status = _models.GetStatus(model.ModelId);
        IsModelDownloading = status.Type == ModelStatusType.Downloading;
        if (IsModelDownloading)
        {
            ModelDownloadProgress = Math.Clamp(status.Progress, 0, 1);
        }
    }

    partial void OnModelDownloadProgressChanged(double value)
    {
        OnPropertyChanged(nameof(ModelDownloadPercentText));
    }

    partial void OnSelectedModelChanged(WizardModelRow? value)
    {
        if (!_isSettingModelAutomatically && value is not null)
            _userSelectedModelId = value.ModelId;
        UpdateDownloadProgress();
        NotifyModelReady();
    }

    partial void OnStepIndexChanged(int value)
    {
        if (IsAbandoned)
        {
            return;
        }

        OnPropertyChanged(nameof(IsFirstStep));
        OnPropertyChanged(nameof(IsLastStep));
        OnPropertyChanged(nameof(NextLabel));
        OnPropertyChanged(nameof(StepText));
        OnPropertyChanged(nameof(CanAdvance));
        OnPropertyChanged(nameof(NextIsPrimary));
        RefreshStepDots();

        if (value != DictationStep)
        {
            if (IsFirstDictationRecording)
            {
                FirstDictationStatus = "";
            }

            StopListening();
        }

        // The user may have fixed things between steps, so the Finish gate must be current.
        if (value is SetupStep or DoneStep)
        {
            _ = RefreshSetupAsync();
        }
    }

    partial void OnIsMicTestRunningChanged(bool value)
    {
        OnPropertyChanged(nameof(MicTestButtonText));
    }

    partial void OnFirstDictationTextChanged(string value)
    {
        OnPropertyChanged(nameof(TryIsPrimary));
        OnPropertyChanged(nameof(NextIsPrimary));
    }

    partial void OnIsFirstDictationRecordingChanged(bool value)
    {
        OnPropertyChanged(nameof(TryButtonText));
        OnPropertyChanged(nameof(CanChooseModel));
        OnPropertyChanged(nameof(FirstDictationButtonText));
    }

    partial void OnIsCudaBenchmarkRunningChanged(bool value)
    {
        OnPropertyChanged(nameof(CudaBenchmarkButtonEnabled));
    }

    public HotkeyService Hotkeys => _hotkey;

    partial void OnHotkeyTextChanged(string value)
    {
        HotkeyStatus = "";
    }

    [RelayCommand]
    private void Back()
    {
        if (IsAbandoned)
        {
            return;
        }

        if (StepIndex > 0)
        {
            StepIndex--;
        }
    }

    [RelayCommand]
    private async Task NextAsync()
    {
        if (IsAbandoned)
        {
            return;
        }

        if (StepIndex == DictationStep)
        {
            if (!IsModelReady && !await PrepareModelAsync())
            {
                return;
            }

            if (SelectedMic is { } mic)
            {
                _audio.SelectedDeviceIndex = mic.Index;
                _settings.Update(current =>
                    current with
                    {
                        SelectedMicrophoneDevice = mic.Index,
                        SelectedMicrophoneDeviceId = mic.PersistentId,
                    }
                );
            }
        }

        if (StepIndex == ShortcutStep)
        {
            if (!_hotkey.TrySetHotkeyFromString(HotkeyText))
            {
                HotkeyStatus = HotkeyService.IsReservedSystemHotkey(HotkeyText)
                    ? Loc.Instance["Shortcuts.HotkeyReservedBySystem"]
                    : Loc.Instance.GetString(
                        HotkeyService.IsParsableHotkey(HotkeyText)
                            ? "Shortcuts.HotkeyCollides"
                            : "Wizard.HotkeyParseFailed",
                        HotkeyText
                    );
                return;
            }

            _settings.Update(current => current with { ToggleHotkey = _hotkey.CurrentHotkeyString });
            HotkeyText = _hotkey.CurrentHotkeyString;
            HotkeyStatus = Loc.Instance.GetString("Wizard.HotkeySet", _hotkey.CurrentHotkeyString);
        }

        if (IsLastStep)
        {
            // Button is disabled in this state too, but guard here so a stray
            // invocation can't bypass it. Skip is the explicit escape hatch.
            if (!AllRequiredReady)
            {
                return;
            }

            FinishOnboardingWithIndustryPreset();
            RequestClose?.Invoke(this, EventArgs.Empty);
            return;
        }

        StepIndex++;
    }

    /// <summary>Downloads and loads the chosen model. False means it is not ready and the reason is shown.</summary>
    private async Task<bool> PrepareModelAsync()
    {
        if (SelectedModel is not { } row)
        {
            ModelStatus = Loc.Instance["Wizard.NoModelsAvailable"];
            return false;
        }

        // Starting the download commits the pick, so a catalog refresh during the load keeps it shown.
        _userSelectedModelId = row.ModelId;
        var needsDownload = !_models.IsDownloaded(row.ModelId);
        ModelStatus = Loc.Instance.GetString(needsDownload ? "Wizard.Downloading" : "Wizard.Loading", row.ModelName);

        // Show the bar at 0% at once; the status-change handler then drives it.
        if (needsDownload)
        {
            ModelDownloadProgress = 0;
            IsModelDownloading = true;
        }

        IsPreparingModel = true;
        try
        {
            await _models.DownloadAndLoadModelAsync(row.ModelId, _lifetimeToken);
            if (IsAbandoned)
            {
                return false;
            }

            _settings.Update(current => current with { SelectedModelId = row.ModelId });
            _readyModelId = row.ModelId;
            ModelStatus = Loc.Instance.GetString("Wizard.ModelReady", row.ModelName);
            IsModelDownloading = false;
            RefreshModelState();
            return true;
        }
        catch (OperationCanceledException) when (_lifetimeToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex)
        {
            if (!IsAbandoned)
            {
                IsModelDownloading = false;
                ModelStatus = Loc.Instance.GetString("Wizard.ModelFailed", ex.Message);
            }

            return false;
        }
        finally
        {
            if (!IsAbandoned)
            {
                IsPreparingModel = false;
                NotifyModelReady();
            }
        }
    }

    /// <summary>The one button of step one: get the model, then record, then stop and show the text.</summary>
    [RelayCommand]
    private async Task TryDictationAsync()
    {
        if (IsAbandoned)
        {
            return;
        }

        if (IsModelReady || IsFirstDictationRecording)
        {
            await ToggleFirstDictationAsync();
        }
        else
        {
            await PrepareModelAsync();
        }
    }

    private void NotifyModelReady()
    {
        OnPropertyChanged(nameof(IsSuggestedModel));
        OnPropertyChanged(nameof(IsModelReady));
        OnPropertyChanged(nameof(TryButtonText));
        OnPropertyChanged(nameof(CanChooseModel));
    }

    [RelayCommand]
    private void Skip()
    {
        if (IsAbandoned)
        {
            return;
        }

        FinishOnboardingWithIndustryPreset();
        RequestClose?.Invoke(this, EventArgs.Empty);
    }

    private void FinishOnboardingWithIndustryPreset()
    {
        var presetId = SelectedIndustryPresetId;
        _dictionary.ApplyIndustryPreset(presetId);
        _settings.Update(current =>
            current with
            {
                HasCompletedOnboarding = true,
                SelectedIndustryPresetId = presetId,
                EnabledPackIds = IndustryPreset.MergeIntoEnabledPackIds(
                    current.EnabledPackIds,
                    presetId
                ),
            }
        );
    }

    /// <summary>
    ///     Re-evaluates all applicable setup tasks and updates <see cref="SetupItems" />.
    ///     Runs off the UI thread (tasks may spawn gdbus/gsettings); rows mid-action are skipped.
    /// </summary>
    private async Task RefreshSetupAsync()
    {
        if (IsAbandoned)
        {
            return;
        }

        if (SetupItems.Count == 0)
        {
            foreach (var task in _setupTasks)
            {
                SetupItems.Add(new SetupTaskRow(task));
            }
        }

        foreach (var row in SetupItems)
        {
            if (row.IsBusy)
            {
                continue;
            }

            SetupTaskState state;
            try
            {
                state = await Task.Run(
                        () => row.Source.EvaluateAsync(_lifetimeToken),
                        _lifetimeToken
                    )
                    .ConfigureAwait(true);
            }
            catch (OperationCanceledException) when (_lifetimeToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                if (IsAbandoned)
                {
                    return;
                }

                state = new SetupTaskState(
                    SetupTaskStatusKind.Failed,
                    Loc.Instance.GetString("Wizard.SetupCheckFailed", ex.Message)
                );
            }

            if (IsAbandoned)
            {
                return;
            }

            row.Apply(state);
        }

        if (IsAbandoned)
        {
            return;
        }

        RefreshSetupGating();
    }

    private void RefreshSetupGating()
    {
        // Show a re-login notice when the hotkey task added the user to the input group
        // (group membership only activates after re-login).
        var hotkeyRow = SetupItems.FirstOrDefault(r => r.Id == "global-hotkey");
        ShowReloginNotice =
            hotkeyRow is not null
            && hotkeyRow.Summary == Loc.Instance["Setup.GlobalHotkeyAddedRelogin"];

        var outstanding = SetupItems.Where(r => r is { IsRequired: true, IsSatisfied: false }).ToList();
        SetupSummary = SetupItems.All(r => r.IsSatisfied)
            ? Loc.Instance["Wizard.SetupAllSet"]
            : outstanding.Count == 0
                ? Loc.Instance["Wizard.SetupRequiredReady"]
                : Loc.Instance.GetString(
                    "Wizard.SetupOutstanding",
                    string.Join(", ", outstanding.Select(r => r.Title))
                );

        OnPropertyChanged(nameof(CanFixAll));
        OnPropertyChanged(nameof(AllRequiredReady));
        OnPropertyChanged(nameof(CanAdvance));
        OnPropertyChanged(nameof(CanRunCudaBenchmark));
        OnPropertyChanged(nameof(CudaBenchmarkButtonEnabled));
    }

    private IEnumerable<SetupTaskRow> FixableRows =>
        SetupItems.Where(row => row is { IsSatisfied: false, CanRunAction: true }).OrderByDescending(row => row.IsRequired);

    public bool CanFixAll => FixableRows.Any();

    /// <summary>
    ///     Fixes every open item: first all missing packages with one password prompt, then what each
    ///     item still needs. A closed password prompt ends the run, so the user is not asked again.
    /// </summary>
    [RelayCommand]
    private async Task FixAllSetupAsync()
    {
        if (IsAbandoned)
        {
            return;
        }

        var missing = FixableRows
            .Select(row => (Row: row, Package: row.Source.MissingPackage))
            .Where(item => item.Package is not null)
            .ToList();
        if (missing.Count > 0 && _installPackages is not null)
        {
            string[] packages = [.. missing.Select(item => item.Package!).Distinct(StringComparer.Ordinal)];
            var installed = await RunOnRowsAsync(
                [.. missing.Select(item => item.Row)],
                ct => _installPackages(packages, ct)
            );
            if (installed is not { Success: true })
            {
                return;
            }
        }

        foreach (var row in FixableRows.ToList())
        {
            // An earlier fix can satisfy a later item.
            if (row.IsSatisfied)
            {
                continue;
            }

            if (await RunOnRowsAsync([row], row.Source.RunActionAsync) is null or { Cancelled: true })
            {
                return;
            }
        }
    }

    [RelayCommand]
    private async Task RunSetupActionAsync(SetupTaskRow? row)
    {
        if (IsAbandoned || row is null || row.IsBusy)
        {
            return;
        }

        await RunOnRowsAsync([row], row.Source.RunActionAsync);
    }

    /// <summary>Runs one fix, shows its outcome on the rows it belongs to, and checks everything again.</summary>
    /// <returns>The outcome, or null when the guide closed meanwhile.</returns>
    private async Task<SetupActionOutcome?> RunOnRowsAsync(
        IReadOnlyList<SetupTaskRow> rows,
        Func<CancellationToken, Task<SetupActionOutcome>> action
    )
    {
        foreach (var row in rows)
        {
            row.BeginAction();
        }

        RefreshSetupGating();

        SetupActionOutcome outcome;
        try
        {
            outcome = await Task.Run(() => action(_lifetimeToken), _lifetimeToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (_lifetimeToken.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex)
        {
            if (IsAbandoned)
            {
                return null;
            }

            outcome = new SetupActionOutcome(
                false,
                Loc.Instance.GetString("Wizard.SetupActionFailed", ex.Message)
            );
        }

        if (IsAbandoned)
        {
            return null;
        }

        foreach (var row in rows)
        {
            row.EndAction(outcome);
        }

        // One fix can satisfy several items, for example a shared package.
        await RefreshSetupAsync().ConfigureAwait(true);
        return outcome;
    }

    [RelayCommand]
    private async Task RecheckSetupAsync()
    {
        if (IsAbandoned)
        {
            return;
        }

        await RefreshSetupAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    private void ToggleMicTest()
    {
        if (IsAbandoned)
        {
            return;
        }

        if (IsMicTestRunning)
        {
            _audio.StopPreview();
            IsMicTestRunning = false;
            MicLevel = 0;
            MicTestStatus = Loc.Instance["Wizard.MicTestStopped"];
            return;
        }

        if (SelectedMic is not null)
        {
            _audio.SelectedDeviceIndex = SelectedMic.Index;
        }

        if (_audio.StartPreview())
        {
            IsMicTestRunning = true;
            MicTestStatus = Loc.Instance["Wizard.MicTestListening"];
        }
        else
        {
            IsMicTestRunning = false;
            MicLevel = 0;
            MicTestStatus = Loc.Instance["Wizard.MicTestStartFailed"];
        }
    }

    [RelayCommand]
    private async Task ToggleFirstDictationAsync()
    {
        if (IsAbandoned)
        {
            return;
        }

        if (!IsFirstDictationRecording)
        {
            if (IsMicTestRunning)
            {
                ToggleMicTest();
            }

            FirstDictationText = "";
            FirstDictationStatus = Loc.Instance["Wizard.FirstDictationRecording"];
            if (SelectedMic is not null)
            {
                _audio.SelectedDeviceIndex = SelectedMic.Index;
            }

            _firstDictationCaptureSession = null;
            try
            {
                _firstDictationCaptureSession = _audio.TryStartRecording(
                    _settings.Current.WhisperModeEnabled
                );
            }
            catch (SoundServiceNotRespondingException)
            {
                // Reported below; the reason would stay on screen after the service has answered.
            }
            catch (Exception ex)
            {
                FirstDictationStatus = Loc.Instance.GetString(
                    "Wizard.FirstDictationStartFailed",
                    ex.Message
                );
                IsFirstDictationRecording = false;
                return;
            }

            if (_firstDictationCaptureSession is null)
            {
                FirstDictationStatus = Loc.Instance["Wizard.FirstDictationStartFailedGeneric"];
                IsFirstDictationRecording = false;
                return;
            }

            IsFirstDictationRecording = true;
            return;
        }

        IsFirstDictationRecording = false;
        FirstDictationStatus = Loc.Instance["Wizard.FirstDictationStopping"];
        var captureSession = _firstDictationCaptureSession;
        _firstDictationCaptureSession = null;
        byte[] wav;
        try
        {
            wav = captureSession is null
                ? []
                // ReSharper disable once MethodSupportsCancellation -- must run to completion to return the captured audio; intentionally non-cancellable.
                : await _audio.StopRecordingAsync(captureSession);
        }
        catch (Exception ex)
        {
            if (IsAbandoned)
            {
                return;
            }

            FirstDictationStatus = Loc.Instance.GetString("Wizard.RecordingFailed", ex.Message);
            return;
        }

        if (IsAbandoned)
        {
            return;
        }

        if (wav.Length == 0)
        {
            FirstDictationStatus = Loc.Instance["Wizard.NoAudioCaptured"];
            return;
        }

        try
        {
            ModelManagerService.TranscriptionLease lease;
            try
            {
                lease = await _models.AcquireTranscriptionAsync(
                    SelectedModel?.ModelId,
                    cancellationToken: _lifetimeToken
                );
            }
            catch (OperationCanceledException) when (_lifetimeToken.IsCancellationRequested)
            {
                return;
            }
            catch (InvalidOperationException)
            {
                if (IsAbandoned)
                {
                    return;
                }

                FirstDictationStatus = Loc.Instance["Wizard.ModelLoadFailed"];
                return;
            }

            string transcript;
            await using (lease)
            {
                if (IsAbandoned)
                {
                    return;
                }

                var plugin = lease.Plugin;
                FirstDictationStatus = Loc.Instance.GetString(
                    "Wizard.Transcribing",
                    plugin.ProviderDisplayName
                );
                using var dictation = TranscriptionRequestContext.Begin(TranscriptionPurpose.Dictation);
                var result = await plugin.TranscribeAsync(
                    wav,
                    LanguageSelection.Automatic,
                    false,
                    null,
                    _lifetimeToken
                );
                if (IsAbandoned)
                {
                    return;
                }

                // ReSharper disable once ConditionalAccessQualifierIsNonNullableAccordingToAPIContract -- Text comes from an external ITranscriptionEnginePlugin; its non-null annotation may not hold, keep the defensive ?.
                transcript = result.Text?.Trim() ?? "";
            }

            if (IsAbandoned)
            {
                return;
            }

            FirstDictationText = transcript;
            FirstDictationStatus = string.IsNullOrWhiteSpace(FirstDictationText)
                ? Loc.Instance["Wizard.NoTextReturned"]
                : Loc.Instance["Wizard.FirstDictationPassed"];
        }
        catch (OperationCanceledException) when (_lifetimeToken.IsCancellationRequested)
        {
            // Cancellation during teardown is expected; swallow it.
        }
        catch (Exception ex)
        {
            if (IsAbandoned)
            {
                return;
            }

            FirstDictationStatus = Loc.Instance.GetString(
                "Wizard.TranscriptionFailed",
                LanguageSelectionUiMessage.From(ex)
            );
        }
    }

    [RelayCommand]
    private async Task RunCudaBenchmarkAsync()
    {
        if (IsAbandoned || IsCudaBenchmarkRunning)
        {
            return;
        }

        if (!CanRunCudaBenchmark)
        {
            CudaBenchmarkStatus = _commands.GetSnapshot().CudaStatus;
            return;
        }

        IsCudaBenchmarkRunning = true;
        CudaBenchmarkStatus = Loc.Instance["Wizard.CudaChecking"];
        try
        {
            var result = await _commands.RunCudaBenchmarkAsync(_lifetimeToken);
            if (IsAbandoned)
            {
                return;
            }

            CudaBenchmarkStatus = result.Message;
        }
        catch (OperationCanceledException) when (_lifetimeToken.IsCancellationRequested)
        {
            // Cancellation during teardown is expected; swallow it.
        }
        finally
        {
            if (!IsAbandoned)
            {
                IsCudaBenchmarkRunning = false;
            }
        }
    }

    private void OnAudioLevelChanged(object? sender, float level)
    {
        if (IsAbandoned || (!IsMicTestRunning && !IsFirstDictationRecording))
        {
            return;
        }

        // Raw RMS is typically well below 0.1 for normal speech; ×8 maps it to 0–1 for the meter.
        MicLevel = Math.Clamp(level * 8, 0, 1);
        if (IsMicTestRunning && MicLevel > 0.05)
        {
            MicTestStatus = Loc.Instance["Wizard.MicInputDetected"];
        }
    }

    private static void FireAndLog(Func<Task> start, string label)
    {
        Task task;
        try
        {
            task = start();
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[WelcomeWizard] {label} threw synchronously: {ex.Message}");
            return;
        }

        task.ContinueWith(
            t =>
                Trace.WriteLine(
                    $"[WelcomeWizard] {label} faulted: {t.Exception?.GetBaseException().Message}"
                ),
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default
        );
    }

    private bool IsAbandoned =>
        Volatile.Read(ref _cleanedUp) != 0 || _lifetimeToken.IsCancellationRequested;

    private void RefreshStepDots()
    {
        while (StepDots.Count < StepCount)
        {
            StepDots.Add(new WelcomeStepDot(StepDots.Count));
        }

        while (StepDots.Count > StepCount)
        {
            StepDots.RemoveAt(StepDots.Count - 1);
        }

        foreach (var dot in StepDots)
        {
            dot.IsActive = dot.Index == StepIndex;
        }
    }
}

public sealed partial class WelcomeStepDot(int index) : ObservableObject
{
    [ObservableProperty]
    private bool _isActive;

    public int Index { get; } = index;
}

public sealed record WizardModelRow(
    string ModelId,
    string DisplayName,
    string SizeDescription,
    bool IsDownloaded,
    bool IsRecommended
)
{
    public string ModelName { get; init; } = DisplayName;
    public string Detail { get; init; } = SizeDescription;

    // A collapsed ComboBox announces its selected item through ToString().
    public override string ToString() => DisplayName;
}

/// <summary>
///     View-model wrapper around one <see cref="ISetupTask" /> for the setup checklist.
///     <see cref="ActionMessage" /> is kept separately from the evaluated state so it survives
///     the re-evaluation that runs after each action.
/// </summary>
public sealed partial class SetupTaskRow : ObservableObject
{
    [ObservableProperty]
    private string? _actionLabel;

    [ObservableProperty]
    private string? _actionMessage;

    [ObservableProperty]
    private string? _copyCommand;

    [ObservableProperty]
    private string? _detail;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private SetupTaskStatusKind _kind = SetupTaskStatusKind.Working;

    [ObservableProperty]
    private string _summary = Loc.Instance["Wizard.SetupChecking"];

    public SetupTaskRow(ISetupTask source)
    {
        Source = source;
        Title = source.Title;
        IsRequired = source.Severity == SetupTaskSeverity.Required;
    }

    public ISetupTask Source { get; }
    public string Id => Source.Id;
    public string Title { get; }
    public bool IsRequired { get; }
    public string RequirementLabel =>
        IsRequired ? Loc.Instance["Wizard.Required"] : Loc.Instance["Wizard.Recommended"];

    public bool IsSatisfied => Kind == SetupTaskStatusKind.Satisfied;
    public bool HasDetail => !string.IsNullOrWhiteSpace(Detail);
    public bool HasCopyCommand => !string.IsNullOrWhiteSpace(CopyCommand);
    public bool HasActionMessage => !string.IsNullOrWhiteSpace(ActionMessage);
    public bool CanRunAction => !IsBusy && !string.IsNullOrWhiteSpace(ActionLabel);

    public string StatusTone => Kind switch
    {
        SetupTaskStatusKind.Satisfied => "ok",
        SetupTaskStatusKind.Failed => "error",
        SetupTaskStatusKind.Working => "busy",
        SetupTaskStatusKind.NeedsAction or _ => "missing",
    };

    public string StatusGlyph => Kind switch
    {
        SetupTaskStatusKind.Satisfied => "✓",
        SetupTaskStatusKind.Failed => "!",
        SetupTaskStatusKind.Working => "…",
        SetupTaskStatusKind.NeedsAction or _ => "•",
    };

    public void Apply(SetupTaskState state)
    {
        Kind = state.Kind;
        Summary = state.Summary;
        Detail = state.Detail;
        ActionLabel = state.ActionLabel;
        CopyCommand = state.CopyCommand;
        NotifyDerived();
    }

    public void BeginAction()
    {
        IsBusy = true;
        Kind = SetupTaskStatusKind.Working;
        ActionMessage = Loc.Instance["Wizard.SetupWorking"];
        NotifyDerived();
    }

    public void EndAction(SetupActionOutcome outcome)
    {
        IsBusy = false;
        ActionMessage = string.IsNullOrWhiteSpace(outcome.Detail)
            ? outcome.Message
            : $"{outcome.Message} {outcome.Detail}";
        NotifyDerived();
    }

    private void NotifyDerived()
    {
        OnPropertyChanged(nameof(IsSatisfied));
        OnPropertyChanged(nameof(HasDetail));
        OnPropertyChanged(nameof(HasCopyCommand));
        OnPropertyChanged(nameof(HasActionMessage));
        OnPropertyChanged(nameof(CanRunAction));
        OnPropertyChanged(nameof(StatusTone));
        OnPropertyChanged(nameof(StatusGlyph));
    }
}
