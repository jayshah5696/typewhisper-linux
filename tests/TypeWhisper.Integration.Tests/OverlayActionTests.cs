using Microsoft.Extensions.DependencyInjection;
using TypeWhisper.Core.Interfaces;
using TypeWhisper.Core.Models;
using TypeWhisper.Linux.Services;
using Xunit;

namespace TypeWhisper.Integration.Tests;

[Trait("Category", "Integration")]
public sealed class OverlayActionTests
{
    [Fact]
    public Task SwitchedProfile_IsUsed_AndNoAppMatchReplacesIt() => BoundedTest.RunAsync(async () =>
    {
        await using var fixture = new OrchestratorCompositionFixture(focusedApp: ("editor", "Notes"));
        var profiles = fixture.Provider.GetRequiredService<IProfileService>();
        profiles.AddProfile(new Profile { Id = "matched", Name = "Matched", ProcessNames = ["editor"] });
        profiles.AddProfile(new Profile { Id = "chosen", Name = "Chosen", InputLanguage = "de" });
        var coordinator = fixture.Provider.GetRequiredService<OverlayCoordinator>();
        fixture.Plugin.EnqueueText("Guten Tag");
        await fixture.Orchestrator.StartAsync();
        var owner = coordinator.PresentedToken!;

        // At once, so the app match is still on its way and must lose.
        await fixture.Orchestrator.SwitchProfileAsync(owner, "chosen");
        await BoundedTest.WaitAsync(fixture.RecordingStarted.Task);

        Assert.Equal(("chosen", "Chosen", "DE"), (coordinator.PresentedState.ActiveProfileId,
            coordinator.PresentedState.ActiveProfileName, coordinator.PresentedState.ActiveLanguage));
        fixture.FeedNonSilentAudio();
        await fixture.Orchestrator.StopAsync();
        Assert.Equal("Chosen", Assert.Single(fixture.History.Records).ProfileName);

        // The choice was for that recording only.
        fixture.Plugin.EnqueueText("Good day");
        await fixture.Orchestrator.StartAsync();
        await fixture.Orchestrator.SwitchProfileAsync(owner, "chosen");
        fixture.FeedNonSilentAudio();
        await fixture.Orchestrator.StopAsync();
        Assert.Equal(["Chosen", "Matched"],
            fixture.History.Records.OrderBy(record => record.Timestamp).Select(record => record.ProfileName));
    });

    [Fact]
    public Task Undo_TakesBackThePaste_AndUseOriginalInsertsTheHeardWords() => BoundedTest.RunAsync(async () =>
    {
        await using var fixture = new OrchestratorCompositionFixture(
            focusedApp: ("editor", "Notes"), pipeline: new UppercasePipeline());
        fixture.Settings.Update(current => current with { AppInsertionStrategies = Pasting });
        var coordinator = fixture.Provider.GetRequiredService<OverlayCoordinator>();
        fixture.Plugin.EnqueueText("heard words");
        await DictateAsync(fixture);
        var delivery = Assert.IsType<OverlayDelivery>(coordinator.PresentedState.Delivery);
        Assert.True(delivery.CanUndo);
        Assert.Equal("heard words", delivery.OriginalText);
        var pastes = fixture.InsertionPlatform.PasteAttemptCount;

        Assert.True(await fixture.Orchestrator.UndoDeliveryAsync(delivery));
        Assert.Equal(1, fixture.InsertionPlatform.UndoCount);
        Assert.Equal(pastes, fixture.InsertionPlatform.PasteAttemptCount);

        Assert.True(await fixture.Orchestrator.UseOriginalAsync(delivery));
        Assert.Equal(2, fixture.InsertionPlatform.UndoCount);
        Assert.Equal(pastes + 1, fixture.InsertionPlatform.PasteAttemptCount);
        Assert.Contains("heard words ", fixture.InsertionPlatform.ClipboardWrites);
    });

    [Fact]
    public Task Undo_IsNotOfferedInATerminal() => BoundedTest.RunAsync(async () =>
    {
        await using var fixture = new OrchestratorCompositionFixture(focusedApp: ("kitty", "Shell"));
        fixture.Settings.Update(current => current with { AppInsertionStrategies = Pasting });
        fixture.Plugin.EnqueueText("list files");

        await DictateAsync(fixture);

        var delivery = fixture.Provider.GetRequiredService<OverlayCoordinator>().PresentedState.Delivery;
        Assert.False(Assert.IsType<OverlayDelivery>(delivery).CanUndo);
        Assert.False(await fixture.Orchestrator.UndoDeliveryAsync(delivery));
        Assert.Equal(0, fixture.InsertionPlatform.UndoCount);
    });

    [Fact]
    public Task FailedTranscription_OffersTheSavedEntryForRetry() => BoundedTest.RunAsync(async () =>
    {
        await using var fixture = new OrchestratorCompositionFixture();
        var coordinator = fixture.Provider.GetRequiredService<OverlayCoordinator>();
        fixture.Plugin.EnqueueFailure("model fault");
        await DictateAsync(fixture);

        Assert.Equal(Assert.Single(fixture.History.Records).Id, coordinator.PresentedState.RetryRecordId);

        fixture.Settings.Update(current => current with { SaveToHistoryEnabled = false });
        fixture.Plugin.EnqueueFailure("model fault");
        await DictateAsync(fixture);
        Assert.True(coordinator.PresentedState.FeedbackIsError);
        Assert.Null(coordinator.PresentedState.RetryRecordId);
    });

    private static Dictionary<string, TextInsertionStrategy> Pasting => new()
    {
        ["editor"] = TextInsertionStrategy.ClipboardPaste, ["kitty"] = TextInsertionStrategy.ClipboardPaste,
    };

    private static async Task DictateAsync(OrchestratorCompositionFixture fixture)
    {
        Assert.True(await fixture.Orchestrator.StartAsync() > 0);
        fixture.FeedNonSilentAudio();
        await fixture.Orchestrator.StopAsync();
    }

    private sealed class UppercasePipeline : IPostProcessingPipeline
    {
        public Task<PostProcessingResult> ProcessAsync(string rawText, PipelineOptions options, CancellationToken ct = default) =>
            Task.FromResult(new PostProcessingResult { Text = rawText.ToUpperInvariant() });
    }
}
