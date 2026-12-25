using TypeWhisper.Core.Interfaces;
using TypeWhisper.Core.Models;
using TypeWhisper.Linux.Services;
using TypeWhisper.Linux.Services.Localization;
using TypeWhisper.Linux.ViewModels;
using Xunit;

namespace TypeWhisper.Linux.Tests;

public sealed class DictationOverlayViewModelTests
{
    [Fact]
    public void AudioLevel_ServiceDeliveryUpdatesBeforeJobReturnsWithoutConsumerPost()
    {
        var serviceJobs = new List<Action>();
        var consumerPostCount = 0;
        using var audio = new AudioRecordingService(
            _ => { },
            () => 0,
            () => { },
            postToUiThread: serviceJobs.Add
        );
        var sut = new DictationOverlayViewModel(
            new FakeSettingsService(AppSettings.Default),
            _ => consumerPostCount++,
            audio
        )
        {
            IsRecording = true,
        };
        Assert.True(audio.StartPreview());

        audio.ProcessAudioBufferForTest([0.1f]);
        var serviceDelivery = Assert.Single(serviceJobs);

        serviceDelivery();

        Assert.Equal(0, consumerPostCount);
        Assert.Equal(0.8, sut.AudioLevel, precision: 5);
    }

    [Fact]
    public void AudioLevel_StoppedOverlayIgnoresLaterServiceDelivery()
    {
        var serviceJobs = new List<Action>();
        var consumerPostCount = 0;
        using var audio = new AudioRecordingService(
            _ => { },
            () => 0,
            () => { },
            postToUiThread: serviceJobs.Add
        );
        var sut = new DictationOverlayViewModel(
            new FakeSettingsService(AppSettings.Default),
            action =>
            {
                consumerPostCount++;
                action();
            },
            audio
        );
        Assert.True(audio.StartPreview());

        audio.ProcessAudioBufferForTest([0.1f]);
        Assert.Single(serviceJobs)();

        Assert.Equal(0, consumerPostCount);
        Assert.Equal(0, sut.AudioLevel);
    }

    [Fact]
    public void Action_result_uses_plugin_duration_override_and_offers_url()
    {
        var settings = new FakeSettingsService(
            AppSettings.Default with { PreviewBubbleAutoHideMilliseconds = 1200 }
        );
        var sut = CreateViewModel(settings);

        sut.ApplyState(
            new DictationOverlayState
            {
                ShowFeedback = true,
                FeedbackText = "Issue created",
                ActionResultUrl = "https://example.com/issues/42",
                FeedbackDurationMilliseconds = 5000,
            }
        );

        Assert.True(sut.ShowFeedback);
        Assert.True(sut.HasActionResultUrl);
        Assert.Equal("https://example.com/issues/42", sut.ActionResultUrl);
        Assert.Equal(TimeSpan.FromSeconds(5), sut.FeedbackTimerInterval);
    }

    [Fact]
    public void Global_zero_hides_action_feedback_even_with_plugin_duration()
    {
        var settings = new FakeSettingsService(
            AppSettings.Default with { PreviewBubbleAutoHideMilliseconds = 0 }
        );
        var sut = CreateViewModel(settings);

        sut.ApplyState(
            new DictationOverlayState
            {
                ShowFeedback = true,
                FeedbackText = "Issue created",
                ActionResultUrl = "https://example.com/issues/42",
                FeedbackDurationMilliseconds = 5000,
            }
        );

        Assert.False(sut.ShowFeedback);
        Assert.False(sut.HasActionResultUrl);
        Assert.Null(sut.ActionResultUrl);
    }

    [Fact]
    public void OpenActionResultCommand_never_opens_until_explicitly_invoked()
    {
        var openedUrls = new List<string?>();
        var sut = new DictationOverlayViewModel(
            new FakeSettingsService(AppSettings.Default),
            static action => action(),
            openUrl: url =>
            {
                openedUrls.Add(url);
                return true;
            }
        );

        sut.ApplyState(
            new DictationOverlayState
            {
                ShowFeedback = true,
                FeedbackText = "Issue created",
                ActionResultUrl = "https://example.com/issues/42",
                FeedbackDurationMilliseconds = 5000,
            }
        );

        Assert.Empty(openedUrls);

        sut.OpenActionResultCommand.Execute(null);

        Assert.Equal(["https://example.com/issues/42"], openedUrls);
    }

    [Fact]
    public void CoordinatorPresentation_RendersPropertiesWithoutViewModelExpiryTimer()
    {
        var settings = new FakeSettingsService(
            AppSettings.Default with { PreviewBubbleAutoHideMilliseconds = 1500 }
        );
        var scheduler = new FakeScheduler();
        var coordinator = new OverlayCoordinator(
            settings,
            static action => action(),
            scheduler.Schedule
        );
        var sut = new DictationOverlayViewModel(
            settings,
            static action => action(),
            overlayCoordinator: coordinator
        );
        var token = coordinator.Acquire(OverlayRequester.Dictation);

        Assert.True(coordinator.Show(token, new DictationOverlayState
        {
            ShowFeedback = true,
            FeedbackText = "Coordinator feedback",
            FeedbackIsError = true,
            FeedbackDurationMilliseconds = 5000,
        }));

        Assert.True(sut.ShowFeedback);
        Assert.Equal("Coordinator feedback", sut.FeedbackText);
        Assert.True(sut.FeedbackIsError);
        Assert.True(sut.HasVisibleContent);
        Assert.False(sut.IsFeedbackTimerRunning);
        Assert.Equal(TimeSpan.FromSeconds(5), scheduler.LastDelay);
    }

    [Fact]
    public void OpenActionResult_Failure_ReplacesCoordinatorFeedbackAndReArmsExpiry()
    {
        var settings = new FakeSettingsService(
            AppSettings.Default with { PreviewBubbleAutoHideMilliseconds = 1500 }
        );
        var scheduler = new FakeScheduler();
        var coordinator = new OverlayCoordinator(
            settings,
            static action => action(),
            scheduler.Schedule
        );
        var sut = new DictationOverlayViewModel(
            settings,
            static action => action(),
            openUrl: _ => false,
            overlayCoordinator: coordinator
        );
        var token = coordinator.Acquire(OverlayRequester.Transform);
        Assert.True(coordinator.Show(token, new DictationOverlayState
        {
            ShowFeedback = true,
            FeedbackText = "Issue created",
            ActionResultUrl = "https://example.com/issues/42",
            FeedbackDurationMilliseconds = 5000,
        }));
        Assert.True(sut.HasActionResultUrl);
        Assert.Equal(TimeSpan.FromSeconds(5), scheduler.LastDelay);

        sut.OpenActionResultCommand.Execute(null);

        // The replacement must be the coordinator's presented state — a VM-local rewrite
        // would leave the original expiry armed and be invisible to arbitration.
        var openFailed = Loc.Instance["ActionResult.OpenFailed"];
        Assert.Equal(openFailed, coordinator.PresentedState.FeedbackText);
        Assert.Null(coordinator.PresentedState.ActionResultUrl);
        Assert.Equal(openFailed, sut.FeedbackText);
        Assert.True(sut.FeedbackIsError);
        Assert.False(sut.HasActionResultUrl);
        // Expiry is re-armed for the replacement: the global duration, not the remainder
        // of the original 5 s claim.
        Assert.Equal(TimeSpan.FromMilliseconds(1500), scheduler.LastDelay);

        scheduler.FirePending();

        Assert.False(sut.ShowFeedback);
        Assert.Equal(DictationOverlayState.Hidden, coordinator.PresentedState);
    }

    [Fact]
    public void DetectionFailureToast_RoutesThroughCoordinatorAndWaitsBehindRecording()
    {
        var settings = new FakeSettingsService(
            AppSettings.Default with { PreviewBubbleAutoHideMilliseconds = 1500 }
        );
        var scheduler = new FakeScheduler();
        var coordinator = new OverlayCoordinator(
            settings,
            static action => action(),
            scheduler.Schedule
        );
        var tracker = new FakeDetectionFailureTracker();
        var sut = new DictationOverlayViewModel(
            settings,
            static action => action(),
            overlayCoordinator: coordinator,
            failureTracker: tracker
        );
        var token = coordinator.Acquire(OverlayRequester.Dictation);
        Assert.True(coordinator.Show(token, new DictationOverlayState
        {
            IsOverlayVisible = true,
            IsRecording = true,
            StatusText = "Recording",
        }));
        Assert.True(sut.IsRecording);

        tracker.RaiseFailure("Focus detection failed");

        // The toast competes in arbitration and loses to the live recording instead of
        // overpainting it with a direct property write the coordinator cannot see.
        Assert.True(sut.IsRecording);
        Assert.False(sut.ShowFeedback);

        Assert.True(coordinator.Release(token));

        Assert.True(sut.ShowFeedback);
        // The toast carries the localized generic message; the detailed reason goes
        // to the error log via the tracker, not the overlay.
        Assert.Equal(Loc.Instance["Overlay.WindowDetectionFailed"], sut.FeedbackText);
        Assert.Equal("Focus detection failed", tracker.LastFailureReason);
        Assert.True(sut.FeedbackIsError);
    }

    [Fact]
    public void DetectionFailureWithPersistentBanner_DoesNotShowToast()
    {
        var settings = new FakeSettingsService(AppSettings.Default);
        var tracker = new FakeDetectionFailureTracker();
        var sut = new DictationOverlayViewModel(
            settings,
            static action => action(),
            failureTracker: tracker
        );

        tracker.RaiseFailure("Focus detection failed", shouldShowPersistentBanner: true);

        // The persistent banner owns the messaging; a toast on top would be redundant.
        Assert.False(sut.ShowFeedback);
        Assert.Null(sut.FeedbackText);
    }

    [Fact]
    public void LegacyApplyState_RemainsFunctionalAndOwnsFeedbackExpiry()
    {
        var settings = new FakeSettingsService(
            AppSettings.Default with { PreviewBubbleAutoHideMilliseconds = 1500 }
        );
        var sut = CreateViewModel(settings);

        sut.ApplyState(new DictationOverlayState
        {
            ShowFeedback = true,
            FeedbackText = "Legacy feedback",
        });

        Assert.True(sut.ShowFeedback);
        Assert.Equal("Legacy feedback", sut.FeedbackText);
        Assert.True(sut.IsFeedbackTimerRunning);
        Assert.Equal(TimeSpan.FromMilliseconds(1500), sut.FeedbackTimerInterval);
    }

    [Fact]
    public void FloatingControl_IsOptIn_AndRefreshesWithoutReplacingRecording()
    {
        var settings = new FakeSettingsService(AppSettings.Default);
        var sut = CreateViewModel(settings);
        Assert.False(sut.HasVisibleContent);

        settings.Change(settings.Current with { ShowFloatingControl = true });
        Assert.True(sut.ShowCompactLauncher);
        Assert.True(sut.HasVisibleContent);
        sut.SetLauncherExpanded(true);
        Assert.True(sut.ShowLauncherActions);

        sut.ApplyState(new DictationOverlayState
        {
            IsOverlayVisible = true,
            IsRecording = true,
            StatusText = "Current recording",
        });
        settings.Change(settings.Current with { ShowFloatingControl = false });
        Assert.False(sut.ShowLauncher);
        Assert.False(sut.IsLauncherExpanded);
        Assert.True(sut.HasVisibleContent);
        Assert.Equal("Current recording", sut.StatusText);
    }

    [Fact]
    public async Task ExpandingLauncher_DoesNotStartRecording_AndStartIsSerialized()
    {
        var settings = new FakeSettingsService(AppSettings.Default with { ShowFloatingControl = true });
        var started = 0;
        var completion = new TaskCompletionSource();
        var sut = new DictationOverlayViewModel(settings, action => action(),
            startDictation: () => { started++; return completion.Task; });

        sut.SetLauncherExpanded(true);
        Assert.Equal(0, started);
        var first = sut.StartDictationCommand.ExecuteAsync(null);
        Assert.Equal(1, started);
        Assert.False(sut.StartDictationCommand.CanExecute(null));
        await sut.StartDictationCommand.ExecuteAsync(null);
        Assert.Equal(1, started);
        Assert.False(sut.IsRecording);
        completion.SetResult();
        await first;
        Assert.True(sut.StartDictationCommand.CanExecute(null));
    }

    [Fact]
    public async Task PrimaryLauncherClick_ExpandsBeforeStartingWithoutHover()
    {
        var started = 0;
        var sut = new DictationOverlayViewModel(
            new FakeSettingsService(AppSettings.Default with { ShowFloatingControl = true }),
            action => action(), startDictation: () => { started++; return Task.CompletedTask; });
        await sut.ActivateLauncherCommand.ExecuteAsync(null);
        Assert.True(sut.IsLauncherExpanded);
        Assert.Equal(0, started);
        await sut.ActivateLauncherCommand.ExecuteAsync(null);
        Assert.Equal(1, started);
    }

    [Fact]
    public async Task FailedLauncherCommand_ReportsErrorWithoutClaimingRecording()
    {
        var sut = new DictationOverlayViewModel(
            new FakeSettingsService(AppSettings.Default with { ShowFloatingControl = true }),
            action => action(), startDictation: () => Task.FromException(new InvalidOperationException("Fixture fault")));

        await sut.StartDictationCommand.ExecuteAsync(null);

        Assert.True(sut.ShowFeedback);
        Assert.True(sut.FeedbackIsError);
        Assert.False(sut.IsRecording);
        Assert.False(sut.ShowLauncher);
    }

    [Fact]
    public async Task RecordingControls_OnlyOperateOnDictation_AndLateCollapseCannotHideIt()
    {
        var settings = new FakeSettingsService(AppSettings.Default with { ShowFloatingControl = true });
        var coordinator = new OverlayCoordinator(settings, action => action());
        var stopped = 0;
        var canceled = 0;
        var sut = new DictationOverlayViewModel(settings, action => action(), overlayCoordinator: coordinator,
            stopDictation: () => { stopped++; return Task.CompletedTask; },
            cancelDictation: () => { canceled++; return Task.CompletedTask; });
        sut.SetLauncherExpanded(true);
        var transform = coordinator.Acquire(OverlayRequester.Transform);
        coordinator.Show(transform, new DictationOverlayState { IsOverlayVisible = true, IsRecording = true });
        Assert.False(sut.ShowRecordingControls);
        await sut.StopDictationCommand.ExecuteAsync(null);
        await sut.CancelDictationCommand.ExecuteAsync(null);
        Assert.Equal(0, stopped + canceled);

        coordinator.Release(transform);
        var dictation = coordinator.Acquire(OverlayRequester.Dictation);
        coordinator.Show(dictation, new DictationOverlayState { IsOverlayVisible = true, IsRecording = true });
        sut.SetLauncherExpanded(false);
        Assert.True(sut.ShowRecordingControls);
        Assert.True(sut.IsOverlayVisible);
        await sut.StopDictationCommand.ExecuteAsync(null);
        await sut.CancelDictationCommand.ExecuteAsync(null);
        Assert.Equal(1, stopped);
        Assert.Equal(1, canceled);
        Assert.False(sut.ShowLauncherActions);
    }

    [Fact]
    public async Task Finishing_RemainsCancelableDuringStop_AndNewRecordingCanStopIndependently()
    {
        var settings = new FakeSettingsService(AppSettings.Default with { ShowFloatingControl = true });
        var coordinator = new OverlayCoordinator(settings, action => action());
        var completion = new TaskCompletionSource();
        var stops = 0;
        var cancels = new List<OverlayPresentationToken>();
        var sut = new DictationOverlayViewModel(settings, action => action(), overlayCoordinator: coordinator,
            stopDictation: () =>
            {
                stops++;
                coordinator.Show(coordinator.PresentedToken!, new DictationOverlayState { IsOverlayVisible = true });
                return completion.Task;
            },
            cancelPresentedWork: token => { cancels.Add(token); return Task.CompletedTask; });
        var first = coordinator.Acquire(OverlayRequester.Dictation);
        coordinator.Show(first, new DictationOverlayState { IsOverlayVisible = true, IsRecording = true });
        var pending = sut.StopDictationCommand.ExecuteAsync(null);
        Assert.True(sut.ShowProcessingControls);
        Assert.True(sut.CancelDictationCommand.CanExecute(null));
        await sut.CancelDictationCommand.ExecuteAsync(null);
        Assert.Same(first, Assert.Single(cancels));
        var second = coordinator.Acquire(OverlayRequester.Dictation);
        coordinator.Show(second, new DictationOverlayState { IsOverlayVisible = true, IsRecording = true });
        Assert.True(sut.StopDictationCommand.CanExecute(null));
        var next = sut.StopDictationCommand.ExecuteAsync(null);
        Assert.Equal(2, stops);
        completion.SetResult();
        await Task.WhenAll(pending, next);
    }

    [Fact]
    public void CompactSuccess_NeverHidesCopyWarningsOrActionResults()
    {
        var sut = CreateViewModel(new FakeSettingsService(AppSettings.Default with { OverlaySize = OverlaySize.Compact }));
        sut.ApplyState(new DictationOverlayState { ShowFeedback = true, DeliverySucceeded = true, FeedbackText = "Typed text" });
        Assert.True(sut.ShowSuccessConfirmation);
        Assert.False(sut.ShowDetailedFeedback);
        sut.ApplyState(new DictationOverlayState { ShowFeedback = true, FeedbackText = "Copied to clipboard" });
        Assert.False(sut.ShowSuccessConfirmation);
        Assert.True(sut.ShowDetailedFeedback);
        sut.ApplyState(new DictationOverlayState { ShowFeedback = true, DeliverySucceeded = true,
            ActionResultUrl = "https://example.com/result" });
        Assert.False(sut.ShowSuccessConfirmation);
        Assert.True(sut.ShowDetailedFeedback);
    }

    [Fact]
    public async Task RecoveryCopy_UsesTheFailedText_AndCannotReplaceANewerRecording()
    {
        var settings = new FakeSettingsService(AppSettings.Default with { ShowFloatingControl = true });
        var coordinator = new OverlayCoordinator(settings, action => action());
        var completion = new TaskCompletionSource<bool>();
        string? copied = null;
        var sut = new DictationOverlayViewModel(settings, action => action(), overlayCoordinator: coordinator,
            copyRecoveryText: text => { copied = text; return completion.Task; });
        var first = coordinator.Acquire(OverlayRequester.Dictation);
        coordinator.Show(first, new DictationOverlayState { ShowFeedback = true, FeedbackIsError = true, RecoveryText = "failed session text" });
        var copy = sut.CopyRecoveryCommand.ExecuteAsync(null);
        Assert.Equal("failed session text", copied);
        var newer = coordinator.Acquire(OverlayRequester.Dictation);
        coordinator.Show(newer, new DictationOverlayState { IsOverlayVisible = true, IsRecording = true });
        completion.SetResult(true);
        await copy;
        Assert.True(sut.ShowRecordingControls);
        Assert.False(sut.ShowFeedback);
        Assert.False(sut.HasRecoveryText);
    }

    [Fact]
    public async Task RecoveryCopyFailure_KeepsTextAndShowsAnImmediateRetryMessage()
    {
        var settings = new FakeSettingsService(AppSettings.Default with { ShowFloatingControl = true });
        var coordinator = new OverlayCoordinator(settings, action => action());
        var sut = new DictationOverlayViewModel(settings, action => action(), overlayCoordinator: coordinator,
            copyRecoveryText: _ => Task.FromException<bool>(new IOException("Clipboard fixture fault")));
        var owner = coordinator.Acquire(OverlayRequester.Dictation);
        coordinator.Show(owner, new DictationOverlayState { ShowFeedback = true, FeedbackIsError = true,
            FeedbackText = "Insertion failed", RecoveryText = "Keep these words" });
        await sut.CopyRecoveryCommand.ExecuteAsync(null);
        Assert.Equal(Loc.Instance["Overlay.RecoveryCopyFailed"], sut.FeedbackText);
        Assert.True(sut.HasRecoveryText);
        Assert.True(sut.CopyRecoveryCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(OverlayPosition.Top, false)]
    [InlineData(OverlayPosition.Left, true)]
    [InlineData(OverlayPosition.Right, true)]
    public void QuietMarker_FollowsEdgeOrientation(OverlayPosition edge, bool vertical)
    {
        var sut = CreateViewModel(new FakeSettingsService(AppSettings.Default with { ShowFloatingControl = true, OverlayPosition = edge }));
        Assert.Equal(vertical ? 10 : 28, sut.LauncherButtonWidth);
        Assert.Equal(vertical ? 28 : 10, sut.LauncherButtonHeight);
        sut.SetLauncherExpanded(true);
        Assert.Equal(32, sut.LauncherButtonWidth);
        Assert.Equal(28, sut.LauncherButtonHeight);
    }

    [Theory]
    [InlineData(OverlaySize.Full, OverlayPosition.Bottom, false, true)]
    [InlineData(OverlaySize.Full, OverlayPosition.Left, false, true)]
    [InlineData(OverlaySize.Compact, OverlayPosition.Bottom, false, false)]
    [InlineData(OverlaySize.Compact, OverlayPosition.Left, true, false)]
    public void Size_DecidesWhatThePanelShows(OverlaySize size, OverlayPosition edge, bool narrow, bool context)
    {
        var (sut, _, _) = CreateRecording(new OverlayActions(), size: size, edge: edge);

        Assert.True(sut.ShowRecordingControls);
        Assert.Equal(narrow, sut.IsNarrow);
        Assert.Equal(context, sut.ShowContext);
        Assert.Equal(context, sut.ShowRecordingHint);
    }

    [Fact]
    public void AnotherWorkflow_ShowsItsStatusWithoutDictationControls()
    {
        var settings = new FakeSettingsService(AppSettings.Default with { OverlaySize = OverlaySize.Compact });
        var coordinator = new OverlayCoordinator(settings, action => action());
        var sut = new DictationOverlayViewModel(settings, action => action(), overlayCoordinator: coordinator,
            stopDictation: () => Task.CompletedTask, cancelDictation: () => Task.CompletedTask);

        coordinator.Show(coordinator.Acquire(OverlayRequester.Transform),
            new DictationOverlayState { IsOverlayVisible = true, IsRecording = true, StatusText = "Speak the edit" });

        Assert.True(sut.ShowWorkflow);
        Assert.True(sut.ShowRecordingHint);
        Assert.Equal("Speak the edit", sut.StatusText);
        Assert.False(sut.ShowCancel);
        Assert.False(sut.ShowContext);
    }

    [Fact]
    public void LiveText_DimsOnlyTheWordsThatMayStillChange()
    {
        var (sut, coordinator, token) = CreateRecording(new OverlayActions());

        coordinator.Update(token, state => state with { PartialText = "Let us meat" });
        Assert.Equal(("", "Let us meat"), (sut.SettledText, sut.TentativeText));
        coordinator.Update(token, state => state with { PartialText = "Let us meet on" });
        Assert.Equal(("Let us ", "meet on"), (sut.SettledText, sut.TentativeText));
        Assert.False(sut.ShowRecordingHint);

        // Once the recording stops, all of it is what was heard.
        coordinator.Update(token, state => state with { IsRecording = false });
        Assert.Equal(("Let us meet on", ""), (sut.SettledText, sut.TentativeText));
    }

    [Fact]
    public async Task ChoosingAProfile_SwitchesTheRecordingThatShowsTheList()
    {
        var work = Profile("work", "Work");
        var switches = new List<(OverlayPresentationToken, string?)>();
        var (sut, coordinator, token) = CreateRecording(new OverlayActions
        {
            Profiles = () => [work, Profile("chat", "Chat")],
            SwitchProfile = (owner, id) => { switches.Add((owner, id)); return Task.CompletedTask; },
        });
        coordinator.Update(token, state => state with
        {
            ActiveProfileId = "work", ActiveProfileName = "Work", ActiveLanguage = DictationOverlayState.AutomaticLanguage,
        });

        sut.ToggleProfilesCommand.Execute(null);
        Assert.Equal([Loc.Instance["Overlay.NoProfile"], "Work", "Chat"], sut.ProfileChoices.Select(choice => choice.Name));
        Assert.Equal("Work", Assert.Single(sut.ProfileChoices, choice => choice.IsCurrent).Name);
        await sut.ChooseCommand.ExecuteAsync(sut.ProfileChoices[1]);
        Assert.Empty(switches);
        Assert.Empty(sut.ProfileChoices);

        sut.ToggleProfilesCommand.Execute(null);
        await sut.ChooseCommand.ExecuteAsync(sut.ProfileChoices[2]);
        sut.ToggleProfilesCommand.Execute(null);
        await sut.ChooseCommand.ExecuteAsync(sut.ProfileChoices[0]);
        Assert.Equal([(token, "chat"), (token, null)], switches);
    }

    [Fact]
    public async Task OpenProfileList_ClosesWithTheRecording_AndCannotSwitchTheNextOne()
    {
        var switched = 0;
        var (sut, coordinator, token) = CreateRecording(new OverlayActions
        {
            Profiles = () => [Profile("work", "Work")],
            SwitchProfile = (_, _) => { switched++; return Task.CompletedTask; },
        });
        sut.ToggleProfilesCommand.Execute(null);
        var choice = sut.ProfileChoices[1];

        coordinator.Update(token, state => state with { IsRecording = false });
        Assert.Empty(sut.ProfileChoices);
        await sut.ChooseCommand.ExecuteAsync(choice);
        Assert.Equal(0, switched);
    }

    [Theory]
    [InlineData(0f, 5, true)]
    [InlineData(0.0005f, 5, true)]
    [InlineData(0f, 1, false)]
    [InlineData(0.02f, 5, false)]
    public async Task SilentMicrophone_IsNamedAfterAMoment_AndCanBeReplaced(float level, int seconds, bool warned)
    {
        var headset = new AudioInputDevice(1, "Headset", 1, true, "headset");
        var webcam = new AudioInputDevice(2, "Webcam", 1, false, "webcam");
        AudioInputDevice? chosen = null;
        var jobs = new List<Action>();
        using var audio = new AudioRecordingService(_ => { }, () => 0, () => { }, postToUiThread: jobs.Add);
        Assert.True(audio.StartPreview());
        var (sut, coordinator, token) = CreateRecording(new OverlayActions
        {
            Microphones = () => ([headset, webcam], headset),
            SwitchMicrophone = (_, device) => { chosen = device; return Task.CompletedTask; },
        }, audio);
        coordinator.Update(token, state => state with { SessionStartedAtUtc = DateTime.UtcNow.AddSeconds(-seconds) });
        audio.ProcessAudioBufferForTest([level]);
        jobs.ForEach(job => job());

        sut.RecordingTimerTick();

        Assert.Equal(warned, sut.ShowNoSound);
        if (!warned)
        {
            return;
        }

        Assert.Contains("Headset", sut.NoSoundText, StringComparison.Ordinal);
        sut.ToggleMicrophonesCommand.Execute(null);
        await sut.ChooseCommand.ExecuteAsync(Assert.Single(sut.MicrophoneChoices));
        Assert.Equal(webcam, chosen);
    }

    [Fact]
    public void SoundAfterTheWarning_TakesItBack()
    {
        var jobs = new List<Action>();
        using var audio = new AudioRecordingService(_ => { }, () => 0, () => { }, postToUiThread: jobs.Add);
        Assert.True(audio.StartPreview());
        var (sut, coordinator, token) = CreateRecording(new OverlayActions
        {
            Microphones = () => ([], new AudioInputDevice(1, "Headset", 1, true, "headset")),
        }, audio);
        coordinator.Update(token, state => state with { SessionStartedAtUtc = DateTime.UtcNow.AddSeconds(-9) });
        sut.RecordingTimerTick();
        Assert.True(sut.ShowNoSound);

        audio.ProcessAudioBufferForTest([0.1f]);
        jobs.ForEach(job => job());
        sut.RecordingTimerTick();

        Assert.False(sut.ShowNoSound);
    }

    [Fact]
    public async Task Undo_ReportsTheOutcomeAndKeepsTheTextCopyable()
    {
        var (sut, coordinator, token) = CreateRecording(new OverlayActions { Undo = _ => Task.FromResult(true) });
        coordinator.Show(token, Delivered(new OverlayDelivery("Hello there.", null, true)));
        Assert.True(sut.HasUndo);
        Assert.False(sut.HasUseOriginal);

        await sut.UndoDeliveryCommand.ExecuteAsync(null);

        Assert.Equal(Loc.Instance["Overlay.Undone"], sut.FeedbackText);
        Assert.False(sut.FeedbackIsError);
        Assert.False(sut.HasUndo);
        Assert.True(sut.HasRecoveryText);
    }

    [Fact]
    public async Task UseOriginal_ThatFails_OffersTheOriginalWordsToCopy()
    {
        string? copied = null;
        var (sut, coordinator, token) = CreateRecording(
            new OverlayActions { UseOriginal = _ => Task.FromResult(false) },
            copy: text => { copied = text; return Task.FromResult(true); });
        coordinator.Show(token, Delivered(new OverlayDelivery("Hello there.", "um hello there", true)));

        await sut.UseOriginalTextCommand.ExecuteAsync(null);
        Assert.True(sut.FeedbackIsError);
        await sut.CopyRecoveryCommand.ExecuteAsync(null);

        Assert.Equal("um hello there", copied);
    }

    [Fact]
    public async Task Retry_ShowsProgressThenTheOutcome_AndAFailureCanBeRetriedAgain()
    {
        var attempts = new Queue<TaskCompletionSource>([new TaskCompletionSource(), new TaskCompletionSource()]);
        var first = attempts.Peek();
        var ids = new List<string>();
        var (sut, coordinator, token) = CreateRecording(new OverlayActions
        {
            Retry = id => { ids.Add(id); return attempts.Dequeue().Task; },
        });
        var second = attempts.Last();
        coordinator.Show(token, new DictationOverlayState
        {
            ShowFeedback = true, FeedbackIsError = true, FeedbackText = "Model failed", RetryRecordId = "record-1",
        });
        Assert.True(sut.HasRetry);

        var retry = sut.RetryRecordingCommand.ExecuteAsync(null);
        Assert.True(sut.ShowProgress);
        Assert.Equal(Loc.Instance["Overlay.TryingAgain"], sut.StatusText);
        first.SetException(new InvalidOperationException("Still no model"));
        await retry;
        Assert.Equal("Still no model", sut.FeedbackText);
        Assert.True(sut.HasRetry);

        retry = sut.RetryRecordingCommand.ExecuteAsync(null);
        second.SetResult();
        await retry;
        Assert.Equal(Loc.Instance["Overlay.RecoveryCopied"], sut.FeedbackText);
        Assert.False(sut.HasRetry);
        Assert.Equal(["record-1", "record-1"], ids);
    }

    private static DictationOverlayState Delivered(OverlayDelivery delivery) => new()
    {
        ShowFeedback = true, DeliverySucceeded = true, FeedbackText = "Inserted", Delivery = delivery,
    };

    private static Profile Profile(string id, string name) => new() { Id = id, Name = name };

    private static (DictationOverlayViewModel, OverlayCoordinator, OverlayPresentationToken) CreateRecording(
        OverlayActions actions, AudioRecordingService? audio = null, Func<string, Task<bool>>? copy = null,
        OverlaySize size = OverlaySize.Full, OverlayPosition edge = OverlayPosition.Bottom)
    {
        var settings = new FakeSettingsService(AppSettings.Default with { OverlaySize = size, OverlayPosition = edge });
        var coordinator = new OverlayCoordinator(settings, action => action());
        var sut = new DictationOverlayViewModel(settings, action => action(), audio, overlayCoordinator: coordinator,
            stopDictation: () => Task.CompletedTask, cancelDictation: () => Task.CompletedTask,
            copyRecoveryText: copy, actions: actions);
        var token = coordinator.Acquire(OverlayRequester.Dictation);
        coordinator.Show(token, new DictationOverlayState { IsOverlayVisible = true, IsRecording = true });
        return (sut, coordinator, token);
    }

    private static DictationOverlayViewModel CreateViewModel(FakeSettingsService settings)
    {
        return new DictationOverlayViewModel(settings, static action => action());
    }

    private sealed class FakeDetectionFailureTracker : IDetectionFailureTracker
    {
        public bool ShouldShowPersistentBanner => false;

        public string? LastFailureReason { get; private set; }

        public event EventHandler<DetectionFailureEvent>? OnFailure;

        public void RecordSuccess()
        {
        }

        public void RecordFailure(string compositor, string reason)
        {
            RaiseFailure(reason);
        }

        public void RaiseFailure(string reason, bool shouldShowPersistentBanner = false)
        {
            LastFailureReason = reason;
            OnFailure?.Invoke(
                this,
                new DetectionFailureEvent(reason, shouldShowPersistentBanner)
            );
        }
    }

    private sealed class FakeSettingsService(AppSettings current) : ISettingsService
    {
        public AppSettings Current { get; private set; } = current;

        public AppSettings Load()
        {
            return Current;
        }

        public void Save(AppSettings settings)
        {
            Change(settings);
        }

        public AppSettings Update(Func<AppSettings, AppSettings> mutate)
        {
            var updated = mutate(Current);
            Change(updated);
            return updated;
        }

        public void Change(AppSettings settings)
        {
            Current = settings;
            SettingsChanged?.Invoke(settings);
        }

        public event Action<AppSettings>? SettingsChanged;
    }
}
