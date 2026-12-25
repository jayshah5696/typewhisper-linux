using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.Layout;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FluentIcons.Common;
using TypeWhisper.Core.Interfaces;
using TypeWhisper.Core.Models;
using TypeWhisper.Core.Services;
using TypeWhisper.Linux.Services;
using TypeWhisper.Linux.Services.Localization;

namespace TypeWhisper.Linux.ViewModels;

// MVVM Toolkit [ObservableProperty] generates the On<Property>Changed(value) partial hooks; the
// value parameter is part of the generated signature and cannot be dropped even when ignored here.
// ReSharper disable UnusedParameterInPartialMethod
public partial class DictationOverlayViewModel : ObservableObject
{
    // Enough levels to fill the widest waveform.
    private const int LevelCount = 64;

    // Speech is far above this level, a muted or wrong microphone below it.
    private const float SilentLevel = 0.002f;
    private static readonly TimeSpan s_noSoundDelay = TimeSpan.FromSeconds(3);

    private readonly OverlayActions _actions;
    private readonly DispatcherTimer _feedbackTimer;
    private readonly Func<string?, bool> _openUrl;
    private readonly OverlayCoordinator? _overlayCoordinator;
    private readonly Action<Action> _postToUiThread;
    private readonly DispatcherTimer _recordingTimer;
    private readonly ISettingsService _settings;
    private bool _heardSound;
    private bool _feedbackActionRunning;

    private bool _applyingCoordinatorPresentation;
    private long _lastCoordinatorRevision;
    private readonly Func<Task>? _startDictation;
    private readonly Func<Task>? _stopDictation;
    private readonly Func<Task>? _cancelDictation;
    private bool _startingControl;
    private bool _dictationOwnsPresentation;
    private bool _deliverySucceeded;
    private OverlayPresentationToken? _presentedToken;
    private readonly HashSet<OverlayPresentationToken> _stoppingControls = [];
    private readonly HashSet<OverlayPresentationToken> _cancelingControls = [];
    private readonly Func<OverlayPresentationToken, Task>? _stopPresentedWork;
    private readonly Func<OverlayPresentationToken, Task>? _cancelPresentedWork;
    private readonly Func<string, Task<bool>>? _copyRecoveryText;
    private string? _recoveryText;
    private string? _retryRecordId;
    private OverlayDelivery? _delivery;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCompactLauncher))]
    [NotifyPropertyChangedFor(nameof(ShowLauncherActions))]
    [NotifyPropertyChangedFor(nameof(LauncherButtonHeight))]
    [NotifyPropertyChangedFor(nameof(LauncherButtonWidth))]
    [NotifyPropertyChangedFor(nameof(LauncherSpacing))]
    [NotifyPropertyChangedFor(nameof(LauncherActionLabel))]
    private bool _isLauncherExpanded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDockPreviewVisible))]
    [NotifyPropertyChangedFor(nameof(DockTargetText))]
    private OverlayPosition? _dockTargetEdge;

    public bool IsDockPreviewVisible => DockTargetEdge is not null;
    public string DockTargetText => DockTargetEdge is { } edge
        ? Loc.Instance.GetString("Overlay.DockTarget", Loc.Instance["Appearance.Position" + edge]) : "";
    public double QuietWidth => IsSideDock ? 18 : 36;
    public double QuietHeight => IsSideDock ? 36 : 18;

    [ObservableProperty]
    private string? _activeAppName;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProfileLabel))]
    [NotifyPropertyChangedFor(nameof(ChangeProfileLabel))]
    private string? _activeProfileName;

    private string? _activeProfileId;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LanguageLabel))]
    [NotifyPropertyChangedFor(nameof(ContextOpacity))]
    private string? _activeLanguage;

    /// <summary>Recent sound levels, oldest first.</summary>
    [ObservableProperty]
    private IReadOnlyList<float> _levels = [];

    [ObservableProperty]
    private string _settledText = "";

    [ObservableProperty]
    private string _tentativeText = "";

    [ObservableProperty]
    private bool _showNoSound;

    [ObservableProperty]
    private string _noSoundText = "";

    [ObservableProperty]
    private IReadOnlyList<OverlayChoice> _profileChoices = [];

    [ObservableProperty]
    private IReadOnlyList<OverlayChoice> _microphoneChoices = [];

    [ObservableProperty]
    private float _audioLevel;

    [ObservableProperty]
    private bool _feedbackIsError;

    [ObservableProperty]
    private int? _feedbackDurationMilliseconds;

    [ObservableProperty]
    private string? _feedbackText;

    [ObservableProperty]
    private string? _actionResultUrl;

    [ObservableProperty]
    private bool _isOverlayVisible;

    [ObservableProperty]
    private bool _isRecording;

    [ObservableProperty]
    private string? _llmResponseText;

    [ObservableProperty]
    private string? _partialText;

    [ObservableProperty]
    private double _recordingSeconds;

    private DateTime? _sessionStartedAtUtc;

    [ObservableProperty]
    private bool _showFeedback;

    [ObservableProperty]
    private string _statusText = Loc.Instance["Overlay.Ready"];

    public DictationOverlayViewModel(
        AudioRecordingService audio,
        ISettingsService settings,
        IDetectionFailureTracker failureTracker,
        UrlLauncher urlLauncher,
        OverlayCoordinator overlayCoordinator,
        DictationOrchestrator dictation,
        TextInsertionService insertion,
        IProfileService profiles
    )
        : this(
            settings,
            static action => Dispatcher.UIThread.Post(action),
            openUrl: urlLauncher.Open,
            overlayCoordinator: overlayCoordinator,
            failureTracker: failureTracker,
            startDictation: async () => { await dictation.StartAsync(); },
            stopDictation: dictation.StopAsync,
            cancelDictation: dictation.CancelAsync,
            stopPresentedWork: dictation.StopOverlayAsync,
            cancelPresentedWork: dictation.CancelOverlayAsync,
            copyRecoveryText: async text => await insertion.InsertTextAsync(new TextInsertionRequest(text, AutoPaste: false))
                == InsertionResult.CopiedToClipboard,
            actions: OverlayActions.For(dictation, profiles, audio, settings)
        )
    {
        SubscribeToAudioLevels(audio);
    }

    // Test seam: production posts non-audio service events to Avalonia's UI thread; tests can
    // run that path synchronously and optionally exercise the shared direct audio subscription.
    internal DictationOverlayViewModel(
        ISettingsService settings,
        Action<Action> postToUiThread,
        AudioRecordingService? audio = null,
        Func<string?, bool>? openUrl = null,
        OverlayCoordinator? overlayCoordinator = null,
        IDetectionFailureTracker? failureTracker = null,
        Func<Task>? startDictation = null,
        Func<Task>? stopDictation = null,
        Func<Task>? cancelDictation = null,
        Func<OverlayPresentationToken, Task>? stopPresentedWork = null,
        Func<OverlayPresentationToken, Task>? cancelPresentedWork = null,
        Func<string, Task<bool>>? copyRecoveryText = null,
        OverlayActions? actions = null
    )
    {
        _actions = actions ?? new OverlayActions();
        _settings = settings;
        _startDictation = startDictation;
        _stopDictation = stopDictation;
        _cancelDictation = cancelDictation;
        _stopPresentedWork = stopPresentedWork;
        _cancelPresentedWork = cancelPresentedWork;
        _copyRecoveryText = copyRecoveryText;
        _postToUiThread = postToUiThread;
        _openUrl = openUrl ?? (_ => false);
        _overlayCoordinator = overlayCoordinator;
        if (audio is not null)
        {
            SubscribeToAudioLevels(audio);
        }

        if (failureTracker is not null)
        {
            failureTracker.OnFailure += (_, e) =>
            {
                if (!e.ShouldShowPersistentBanner)
                {
                    // The detailed English reason is already in the error log; the toast is
                    // UI-facing and must be localized.
                    ShowSystemErrorFeedback(Loc.Instance["Overlay.WindowDetectionFailed"]);
                }
            };
        }

        _recordingTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _recordingTimer.Tick += (_, _) => RecordingTimerTick();

        // Interval is set per arm so live setting changes take effect on the
        // next event. RestartFeedbackTimer re-arms even when ShowFeedback is
        // already true — plain re-assignment is skipped by value equality.
        _feedbackTimer = new DispatcherTimer();
        _feedbackTimer.Tick += (_, _) =>
        {
            _feedbackTimer.Stop();
            ShowFeedback = false;
            FeedbackText = null;
            ActionResultUrl = null;
            FeedbackDurationMilliseconds = null;
            OnPropertyChanged(nameof(HasVisibleContent));
        };

        if (overlayCoordinator is not null)
        {
            overlayCoordinator.PresentationChanged += OnCoordinatorPresentationChanged;
        }

        _settings.SettingsChanged += _ => _postToUiThread(RefreshPanel);
        Loc.Instance.LanguageChanged += (_, _) => _postToUiThread(() =>
        {
            OnPropertyChanged(nameof(LauncherActionLabel));
            OnPropertyChanged(nameof(DockTargetText));
            OnPropertyChanged(nameof(ProfileLabel));
            OnPropertyChanged(nameof(ChangeProfileLabel));
            OnPropertyChanged(nameof(LanguageLabel));
        });
    }

    private void SubscribeToAudioLevels(AudioRecordingService audio)
    {
        audio.LevelChanged += (_, level) =>
        {
            if (IsRecording)
            {
                PushLevel(level);
            }
        };
    }

    public bool HasVisibleContent => IsOverlayVisible || ShowFeedback || ShowLauncher;

    public bool ShowLauncher => _settings.Current.ShowFloatingControl && !IsOverlayVisible && !ShowFeedback;
    public bool ShowCompactLauncher => ShowLauncher && !IsLauncherExpanded;
    public bool ShowLauncherActions => ShowLauncher && IsLauncherExpanded;
    public bool IsCompact => _settings.Current.OverlaySize == OverlaySize.Compact;

    /// <summary>The panel for work in progress, whichever workflow it belongs to.</summary>
    public bool ShowWorkflow => IsOverlayVisible && !ShowFeedback;
    public bool ShowProgress => ShowWorkflow && !IsRecording;

    // Stop and cancel act on dictation, so another workflow in the panel does not get them.
    public bool ShowRecordingControls => _dictationOwnsPresentation && ShowWorkflow && IsRecording;
    public bool ShowProcessingControls => _dictationOwnsPresentation && ShowProgress;
    public bool ShowCancel => ShowRecordingControls || ShowProcessingControls;

    /// <summary>A narrow dock on a side edge has no room for words.</summary>
    public bool IsNarrow => IsCompact && IsSideDock;
    public bool ShowProgressText => ShowProgress && !IsNarrow;
    public Orientation PanelOrientation => IsNarrow ? Orientation.Vertical : Orientation.Horizontal;
    public Dock ControlsDock => IsNarrow ? Dock.Bottom : Dock.Right;
    public HorizontalAlignment RecordingAlignment => IsCompact ? HorizontalAlignment.Center : HorizontalAlignment.Left;
    public double PanelWidth => IsCompact ? double.NaN : 340;
    public double WaveformWidth => IsCompact ? 23 : 200;

    /// <summary>What to do next, until there are words to show.</summary>
    public bool ShowRecordingHint => ShowWorkflow && IsRecording && !ShowInlinePartialText
        && (!IsCompact || !_dictationOwnsPresentation);

    public bool ShowContext => ShowCancel && !IsCompact;

    // The row keeps its place while the app and its profile are still being looked up.
    public double ContextOpacity => ActiveLanguage is null ? 0 : 1;
    public bool HasProfiles => ShowContext && _actions.SwitchProfile is not null && _actions.Profiles().Count > 0;
    public string ProfileLabel => ActiveProfileName ?? Loc.Instance["Overlay.NoProfile"];
    public string ChangeProfileLabel => Loc.Instance.GetString("Overlay.ChangeProfile", ProfileLabel);
    public string LanguageLabel => ActiveLanguage == DictationOverlayState.AutomaticLanguage
        ? Loc.Instance["Overlay.AutoLanguage"] : ActiveLanguage ?? "";

    public bool ShowSuccessConfirmation => IsCompact && ShowFeedback && _deliverySucceeded
        && !FeedbackIsError && !HasActionResultUrl;
    public bool ShowDetailedFeedback => ShowFeedback && !ShowSuccessConfirmation;
    public bool IsSideDock => _settings.Current.OverlayPosition is OverlayPosition.Left or OverlayPosition.Right;
    public double QuietMarkWidth => IsSideDock ? 3 : 18;
    public double QuietMarkHeight => IsSideDock ? 18 : 3;
    public double LauncherButtonWidth => IsLauncherExpanded ? 32 : IsSideDock ? 10 : 28;
    public double LauncherSpacing => IsLauncherExpanded ? 4 : 0;
    public Orientation ControlOrientation => IsSideDock ? Orientation.Vertical : Orientation.Horizontal;
    /// <summary>Text the user may want on the clipboard: what failed to arrive, or what was inserted.</summary>
    private string? CopyableText => string.IsNullOrWhiteSpace(_recoveryText) ? _delivery?.Text : _recoveryText;
    public bool HasRecoveryText => ShowDetailedFeedback && !string.IsNullOrWhiteSpace(CopyableText);
    public bool HasUndo => ShowDetailedFeedback && _delivery is { CanUndo: true } && _actions.Undo is not null;
    public bool HasUseOriginal => ShowDetailedFeedback && _delivery is { CanUseOriginal: true } && _actions.UseOriginal is not null;
    public bool HasRetry => ShowDetailedFeedback && _retryRecordId is not null && _actions.Retry is not null;

    public bool HasFeedbackActions => HasRecoveryText || HasUndo || HasUseOriginal || HasRetry || HasActionResultUrl;

    private bool CanCopyRecovery() => HasRecoveryText && !_feedbackActionRunning && _copyRecoveryText is not null;
    private bool CanUndoDelivery() => HasUndo && !_feedbackActionRunning;
    private bool CanUseOriginalText() => HasUseOriginal && !_feedbackActionRunning;
    private bool CanRetryRecording() => HasRetry && !_feedbackActionRunning;

    [RelayCommand(CanExecute = nameof(CanCopyRecovery))]
    private Task CopyRecovery()
    {
        var text = CopyableText;
        return text is null || !CanCopyRecovery()
            ? Task.CompletedTask
            : RunFeedbackActionAsync(() => _copyRecoveryText!(text),
                "Overlay.RecoveryCopied", "Overlay.RecoveryCopyFailed", keepText: null, textOnFailure: text);
    }

    [RelayCommand(CanExecute = nameof(CanUndoDelivery))]
    private Task UndoDelivery() => _delivery is { } delivery && CanUndoDelivery()
        ? RunFeedbackActionAsync(() => _actions.Undo!(delivery),
            "Overlay.Undone", "Overlay.UndoFailed", keepText: delivery.Text, textOnFailure: delivery.Text)
        : Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(CanUseOriginalText))]
    private Task UseOriginalText() => _delivery is { } delivery && CanUseOriginalText()
        ? RunFeedbackActionAsync(() => _actions.UseOriginal!(delivery),
            "Overlay.OriginalInserted", "Overlay.UndoFailed", keepText: null, textOnFailure: delivery.OriginalText)
        : Task.CompletedTask;

    // Replaces the feedback that offered the action with its outcome, unless something newer is up.
    private async Task RunFeedbackActionAsync(
        Func<Task<bool>> action, string doneKey, string failedKey, string? keepText, string? textOnFailure)
    {
        var revision = _lastCoordinatorRevision;
        _feedbackActionRunning = true;
        RefreshLauncherState();
        try
        {
            bool success;
            try
            {
                success = await action();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.WriteLine($"[FloatingControl] Feedback action failed: {FailureMessageSanitizer.Sanitize(ex.Message)}");
                success = false;
            }

            if (revision != _lastCoordinatorRevision || !ShowDetailedFeedback)
            {
                return;
            }

            var message = Loc.Instance[success ? doneKey : failedKey];
            var text = success ? keepText : textOnFailure;
            if (_overlayCoordinator is not null)
            {
                _overlayCoordinator.ReplacePresentedFeedback(state => state with
                {
                    FeedbackText = message, FeedbackIsError = !success, DeliverySucceeded = false,
                    RecoveryText = text, Delivery = null, RetryRecordId = null,
                });
            }
            else
            {
                FeedbackText = message;
                FeedbackIsError = !success;
                _recoveryText = text;
                _delivery = null;
                _retryRecordId = null;
            }
        }
        finally
        {
            _feedbackActionRunning = false;
            RefreshLauncherState();
        }
    }

    [RelayCommand(CanExecute = nameof(CanRetryRecording))]
    private async Task RetryRecording()
    {
        if (_retryRecordId is not { } recordId || !CanRetryRecording() || _overlayCoordinator is not { } coordinator)
        {
            return;
        }

        // Shown as work, not as feedback: a retry can take longer than feedback stays up.
        var token = coordinator.Acquire(OverlayRequester.System);
        coordinator.Show(token, new DictationOverlayState
        {
            IsOverlayVisible = true, StatusText = Loc.Instance["Overlay.TryingAgain"],
        });
        try
        {
            await _actions.Retry!(recordId);
            coordinator.Show(token, new DictationOverlayState
            {
                ShowFeedback = true, FeedbackText = Loc.Instance["Overlay.RecoveryCopied"],
            });
        }
        catch (Exception ex)
        {
            coordinator.Show(token, new DictationOverlayState
            {
                ShowFeedback = true,
                FeedbackIsError = true,
                FeedbackText = FailureMessageSanitizer.Sanitize(ex.Message) ?? Loc.Instance["Common.UnknownError"],
                FeedbackDurationMilliseconds = AppSettings.MaxPreviewBubbleAutoHideMilliseconds,
                RetryRecordId = recordId,
            });
        }
    }

    /// <summary>Keeps feedback with buttons up while the pointer is on it.</summary>
    public void HoldFeedback(bool hold) => _overlayCoordinator?.HoldPresentedFeedback(hold);

    [RelayCommand]
    private void ToggleProfiles()
    {
        MicrophoneChoices = [];
        ProfileChoices = ProfileChoices.Count > 0 || !HasProfiles
            ? []
            : [
                new OverlayChoice(Loc.Instance["Overlay.NoProfile"], _activeProfileId is null),
                .. _actions.Profiles().Select(profile =>
                    new OverlayChoice(profile.Name, profile.Id == _activeProfileId, ProfileId: profile.Id)),
            ];
    }

    [RelayCommand]
    private void ToggleMicrophones()
    {
        ProfileChoices = [];
        if (MicrophoneChoices.Count > 0)
        {
            MicrophoneChoices = [];
            return;
        }

        var (all, current) = _actions.Microphones();
        MicrophoneChoices =
            [.. all.Where(device => device.PersistentId != current?.PersistentId)
                .Select(device => new OverlayChoice(device.Name, false, Device: device))];
    }

    [RelayCommand]
    private async Task Choose(OverlayChoice choice)
    {
        ProfileChoices = [];
        MicrophoneChoices = [];
        if (!ShowRecordingControls || _presentedToken is not { } owner)
        {
            return;
        }

        if (choice.Device is { } device)
        {
            await RunControlCommandAsync(() => _actions.SwitchMicrophone?.Invoke(owner, device) ?? Task.CompletedTask);
        }
        else if (!choice.IsCurrent)
        {
            await RunControlCommandAsync(() => _actions.SwitchProfile?.Invoke(owner, choice.ProfileId) ?? Task.CompletedTask);
        }
    }

    private void PushLevel(float level)
    {
        // Speech is typically well below 0.1, so it is scaled up for a meter that moves,
        // as in the recorder and the setup guide.
        AudioLevel = Math.Clamp(level * 8, 0f, 1f);
        Levels = [.. Levels.TakeLast(LevelCount - 1), AudioLevel];
        if (level >= SilentLevel)
        {
            _heardSound = true;
            ShowNoSound = false;
        }
    }

    private void CheckForSound()
    {
        if (_heardSound || ShowNoSound || !ShowRecordingControls || RecordingSeconds < s_noSoundDelay.TotalSeconds)
        {
            return;
        }

        var (all, current) = _actions.Microphones();
        if (current is null)
        {
            return;
        }

        NoSoundText = Loc.Instance.GetString("Overlay.NoSoundFrom", current.Name);
        HasOtherMicrophones = all.Count > 1 && _actions.SwitchMicrophone is not null;
        ShowNoSound = true;
    }

    [ObservableProperty]
    private bool _hasOtherMicrophones;

    public event EventHandler? OpenRecorderRequested;
    public event EventHandler? OpenSettingsRequested;

    public void SetLauncherExpanded(bool expanded) => IsLauncherExpanded = expanded && ShowLauncher;

    public double LauncherButtonHeight => IsLauncherExpanded ? 28 : IsSideDock ? 28 : 10;
    public string LauncherActionLabel => Loc.Instance[IsLauncherExpanded ? "Overlay.StartDictation" : "Overlay.ShowControls"];

    [RelayCommand(CanExecute = nameof(CanStartDictation))]
    private async Task ActivateLauncher()
    {
        if (!CanStartDictation())
            return;
        if (!IsLauncherExpanded)
            SetLauncherExpanded(true);
        else
            await StartDictation();
    }

    [RelayCommand]
    private void OpenRecorder() => OpenRecorderRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void OpenSettings() => OpenSettingsRequested?.Invoke(this, EventArgs.Empty);

    private bool CanStartDictation() => ShowLauncher && !_startingControl && _startDictation is not null;
    private bool CanStopDictation() => ShowRecordingControls && _presentedToken is { } owner && !_stoppingControls.Contains(owner)
        && (_stopDictation is not null || _stopPresentedWork is not null);
    private bool CanCancelDictation() => ShowCancel && _presentedToken is { } owner && !_cancelingControls.Contains(owner)
        && (_cancelDictation is not null || _cancelPresentedWork is not null);

    [RelayCommand(CanExecute = nameof(CanStartDictation))]
    private async Task StartDictation()
    {
        if (CanStartDictation())
            await RunControlCommandAsync(_startDictation!);
    }

    [RelayCommand(CanExecute = nameof(CanStopDictation), AllowConcurrentExecutions = true)]
    private async Task StopDictation()
    {
        if (CanStopDictation() && _presentedToken is { } owner)
            await RunControlCommandAsync(() => _stopPresentedWork?.Invoke(owner) ?? _stopDictation!(), owner, _stoppingControls);
    }

    [RelayCommand(CanExecute = nameof(CanCancelDictation), AllowConcurrentExecutions = true)]
    private async Task CancelDictation()
    {
        if (CanCancelDictation() && _presentedToken is { } owner)
            await RunControlCommandAsync(() => _cancelPresentedWork?.Invoke(owner) ?? _cancelDictation!(), owner, _cancelingControls);
    }

    private async Task RunControlCommandAsync(Func<Task> command, OverlayPresentationToken? owner = null,
        HashSet<OverlayPresentationToken>? lane = null)
    {
        if (lane is not null && owner is not null) lane.Add(owner);
        else _startingControl = true;
        RefreshLauncherState();
        try
        {
            await command();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine($"[FloatingControl] {ex.GetType().Name}: {FailureMessageSanitizer.Sanitize(ex.Message)}");
            if (owner is null || ReferenceEquals(owner, _presentedToken))
                ShowSystemErrorFeedback(Loc.Instance["Overlay.ControlFailed"]);
        }
        finally
        {
            if (lane is not null && owner is not null) lane.Remove(owner);
            else _startingControl = false;
            RefreshLauncherState();
        }
    }

    private void RefreshLauncherState()
    {
        if (!ShowLauncher)
            IsLauncherExpanded = false;
        OnPropertyChanged(nameof(ShowLauncher));
        OnPropertyChanged(nameof(ShowCompactLauncher));
        OnPropertyChanged(nameof(ShowLauncherActions));
        OnPropertyChanged(nameof(IsCompact));
        OnPropertyChanged(nameof(ShowWorkflow));
        OnPropertyChanged(nameof(ShowProgress));
        OnPropertyChanged(nameof(ShowRecordingControls));
        OnPropertyChanged(nameof(ShowProcessingControls));
        OnPropertyChanged(nameof(ShowCancel));
        OnPropertyChanged(nameof(IsNarrow));
        OnPropertyChanged(nameof(ShowProgressText));
        OnPropertyChanged(nameof(PanelOrientation));
        OnPropertyChanged(nameof(RecordingAlignment));
        OnPropertyChanged(nameof(ControlsDock));
        OnPropertyChanged(nameof(PanelWidth));
        OnPropertyChanged(nameof(WaveformWidth));
        OnPropertyChanged(nameof(ShowRecordingHint));
        OnPropertyChanged(nameof(ShowContext));
        OnPropertyChanged(nameof(HasProfiles));
        OnPropertyChanged(nameof(ShowSuccessConfirmation));
        OnPropertyChanged(nameof(ShowDetailedFeedback));
        OnPropertyChanged(nameof(QuietMarkWidth));
        OnPropertyChanged(nameof(QuietMarkHeight));
        OnPropertyChanged(nameof(LauncherButtonWidth));
        OnPropertyChanged(nameof(LauncherButtonHeight));
        OnPropertyChanged(nameof(IsSideDock));
        OnPropertyChanged(nameof(ControlOrientation));
        OnPropertyChanged(nameof(HasRecoveryText));
        OnPropertyChanged(nameof(HasUndo));
        OnPropertyChanged(nameof(HasUseOriginal));
        OnPropertyChanged(nameof(HasRetry));
        OnPropertyChanged(nameof(HasFeedbackActions));
        CopyRecoveryCommand.NotifyCanExecuteChanged();
        UndoDeliveryCommand.NotifyCanExecuteChanged();
        UseOriginalTextCommand.NotifyCanExecuteChanged();
        RetryRecordingCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(QuietWidth));
        OnPropertyChanged(nameof(QuietHeight));
        OnPropertyChanged(nameof(HasVisibleContent));
        ActivateLauncherCommand.NotifyCanExecuteChanged();
        StartDictationCommand.NotifyCanExecuteChanged();
        StopDictationCommand.NotifyCanExecuteChanged();
        CancelDictationCommand.NotifyCanExecuteChanged();
    }

    public bool HasActionResultUrl => !string.IsNullOrWhiteSpace(ActionResultUrl);

    // Floating live text is shown by LiveTextWindow instead.
    public bool ShowInlinePartialText =>
        !_settings.Current.LiveTextFloating && !string.IsNullOrEmpty(PartialText);

    public string RecordingTimerText
    {
        get
        {
            var totalSeconds = Math.Max(0, (int)Math.Floor(RecordingSeconds));
            var minutes = totalSeconds / 60;
            var seconds = totalSeconds % 60;
            return $"{minutes}:{seconds:00}";
        }
    }

    public string FeedbackForeground => FeedbackIsError ? "#FFB4A9" : "#66E3A2";
    public Symbol FeedbackSymbol => FeedbackIsError ? Symbol.ErrorCircle : Symbol.CheckmarkCircle;

    partial void OnIsRecordingChanged(bool value)
    {
        if (!value)
        {
            // Nothing changes the words any more.
            SettledText = PartialText ?? "";
            TentativeText = "";
        }

        RefreshLauncherState();
    }

    partial void OnIsOverlayVisibleChanged(bool value)
    {
        RefreshLauncherState();
    }

    partial void OnShowFeedbackChanged(bool value)
    {
        RefreshLauncherState();

        _feedbackTimer.Stop();
        if (value && !_applyingCoordinatorPresentation)
        {
            ArmFeedbackAutoHideTimer();
        }
    }

    private void RestartFeedbackTimer()
    {
        _feedbackTimer.Stop();
        ArmFeedbackAutoHideTimer();
    }

    private void ArmFeedbackAutoHideTimer()
    {
        var globalMilliseconds = AppSettings.NormalizePreviewBubbleAutoHideMilliseconds(
            _settings.Current.PreviewBubbleAutoHideMilliseconds);
        var milliseconds = globalMilliseconds == 0
            ? 0
            : AppSettings.NormalizePreviewBubbleAutoHideMilliseconds(
                FeedbackDurationMilliseconds ?? globalMilliseconds
            );

        if (milliseconds <= 0)
        {
            _feedbackTimer.Stop();
            ShowFeedback = false;
            FeedbackText = null;
            ActionResultUrl = null;
            FeedbackDurationMilliseconds = null;
            OnPropertyChanged(nameof(HasVisibleContent));
            return;
        }

        _feedbackTimer.Interval = TimeSpan.FromMilliseconds(milliseconds);
        _feedbackTimer.Start();
    }

    partial void OnRecordingSecondsChanged(double value)
    {
        OnPropertyChanged(nameof(RecordingTimerText));
    }

    partial void OnFeedbackIsErrorChanged(bool value)
    {
        OnPropertyChanged(nameof(FeedbackForeground));
        OnPropertyChanged(nameof(FeedbackSymbol));
    }

    partial void OnActionResultUrlChanged(string? value)
    {
        OnPropertyChanged(nameof(HasActionResultUrl));
    }

    partial void OnPartialTextChanged(string? oldValue, string? newValue)
    {
        var text = newValue ?? "";
        var settled = IsRecording ? LiveTextSplit.SettledLength(oldValue, text) : text.Length;
        SettledText = text[..settled];
        TentativeText = text[settled..];
        OnPropertyChanged(nameof(ShowInlinePartialText));
        OnPropertyChanged(nameof(ShowRecordingHint));
    }

    [RelayCommand]
    private void OpenActionResult()
    {
        var url = ActionResultUrl;
        if (string.IsNullOrWhiteSpace(url) || _openUrl(url))
        {
            return;
        }

        // Swap the presented feedback in place so the coordinator stays the sole render
        // path and re-arms its expiry for the replacement; rewriting VM properties here
        // would leave the original expiry armed and cut the replacement short. When the
        // feedback already expired, surface the failure as a fresh system toast instead.
        var message = Loc.Instance["ActionResult.OpenFailed"];
        if (_overlayCoordinator is null
            || !_overlayCoordinator.ReplacePresentedFeedback(state => state with
            {
                ActionResultUrl = null,
                FeedbackDurationMilliseconds = null,
                FeedbackText = message,
                FeedbackIsError = true,
                ShowFeedback = true,
            }))
        {
            ShowSystemErrorFeedback(message);
        }
    }

    // Sole-render-path invariant: with a coordinator wired, every repaint must flow through
    // its arbitration — a direct property write here would be invisible to the coordinator,
    // which suppresses repaints while its own presented state is unchanged and so could
    // never paint over it again.
    private void ShowSystemErrorFeedback(string message)
    {
        // ReSharper disable once InlineTemporaryVariable -- the pattern variable is the null-checked snapshot of a field another thread can clear.
        if (_overlayCoordinator is { } coordinator)
        {
            coordinator.Show(
                coordinator.Acquire(OverlayRequester.System),
                new DictationOverlayState
                {
                    ShowFeedback = true,
                    FeedbackIsError = true,
                    FeedbackText = message,
                }
            );
            return;
        }

        _postToUiThread(() =>
        {
            ActionResultUrl = null;
            FeedbackDurationMilliseconds = null;
            FeedbackText = message;
            FeedbackIsError = true;
            ShowFeedback = true;
            RestartFeedbackTimer();
        });
    }

    internal void ApplyState(DictationOverlayState state)
    {
        ApplyStateCore(state, restartFeedbackTimer: true);
    }

    private void OnCoordinatorPresentationChanged(
        object? sender,
        OverlayPresentationChangedEventArgs presentation
    )
    {
        if (presentation.Revision <= _lastCoordinatorRevision)
        {
            return;
        }

        _lastCoordinatorRevision = presentation.Revision;
        _dictationOwnsPresentation = presentation.Requester == OverlayRequester.Dictation;
        _presentedToken = presentation.Token;
        _feedbackTimer.Stop();
        _applyingCoordinatorPresentation = true;
        try
        {
            ApplyStateCore(presentation.State, restartFeedbackTimer: false);
        }
        finally
        {
            _applyingCoordinatorPresentation = false;
        }
    }

    private void ApplyStateCore(
        DictationOverlayState state,
        bool restartFeedbackTimer
    )
    {
        var wasShowingFeedback = ShowFeedback;
        _deliverySucceeded = state.DeliverySucceeded;
        _recoveryText = state.RecoveryText;
        _retryRecordId = state.RetryRecordId;
        _delivery = state.Delivery;
        IsOverlayVisible = state.IsOverlayVisible;
        FeedbackIsError = state.FeedbackIsError;
        FeedbackDurationMilliseconds = state.FeedbackDurationMilliseconds;
        FeedbackText = state.FeedbackText;
        ActionResultUrl = state.ActionResultUrl;
        StatusText = state.StatusText;
        PartialText = state.PartialText;
        LlmResponseText = state.LlmResponseText;
        _activeProfileId = state.ActiveProfileId;
        ActiveProfileName = state.ActiveProfileName;
        ActiveLanguage = state.ActiveLanguage;
        ActiveAppName = state.ActiveAppName;
        if (_sessionStartedAtUtc != state.SessionStartedAtUtc)
        {
            _heardSound = false;
            ShowNoSound = false;
        }

        _sessionStartedAtUtc = state.SessionStartedAtUtc;
        IsRecording = state.IsRecording;
        ShowFeedback = state.ShowFeedback;
        if (restartFeedbackTimer && wasShowingFeedback && state.ShowFeedback)
        {
            RestartFeedbackTimer();
        }

        if (IsRecording && _sessionStartedAtUtc is not null)
        {
            RefreshRecordingSeconds();
            _recordingTimer.Start();
        }
        else
        {
            _recordingTimer.Stop();
            RecordingSeconds = 0;
            AudioLevel = 0f;
            Levels = [];
            _heardSound = false;
            ShowNoSound = false;
            ProfileChoices = [];
            MicrophoneChoices = [];
        }

        RefreshPanel();
    }

    private void RefreshRecordingSeconds()
    {
        if (_sessionStartedAtUtc is not { } startedAt)
        {
            RecordingSeconds = 0;
            return;
        }

        RecordingSeconds = Math.Max(0, (DateTime.UtcNow - startedAt).TotalSeconds);
    }

    internal void RecordingTimerTick()
    {
        RefreshRecordingSeconds();
        CheckForSound();
    }

    internal bool IsFeedbackTimerRunning => _feedbackTimer.IsEnabled;

    internal TimeSpan FeedbackTimerInterval => _feedbackTimer.Interval;

    private void RefreshPanel()
    {
        RefreshLauncherState();
        OnPropertyChanged(nameof(ShowInlinePartialText));
    }
}
