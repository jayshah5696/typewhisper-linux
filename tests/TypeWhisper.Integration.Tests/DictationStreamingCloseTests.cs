using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using TypeWhisper.Integration.Tests.TestDoubles;
using TypeWhisper.Linux.Models;
using TypeWhisper.Linux.Services;
using TypeWhisper.PluginSDK.Models;
using Xunit;

namespace TypeWhisper.Integration.Tests;

/// <summary>
///     Streamed text is delivered while the finished session closes in the background, and the next
///     dictation opens its session only after that close.
/// </summary>
public sealed class DictationStreamingCloseTests
{
    // The coordinator gives up on a close after this long, so text that waited for one arrives later.
    private static readonly TimeSpan s_closeDeadline = TimeSpan.FromSeconds(2);

    [Fact]
    [Trait("Category", "Integration")]
    public Task StreamedText_IsDeliveredBeforeAnUnansweredClose() =>
        BoundedTest.RunAsync(async () =>
        {
            // Never answered: disposing the fixture also shows that shutdown does not wait for it.
            var session = NeverClosingSession("Streamed text.");
            await using var fixture = await CreateStreamingFixtureAsync(session);

            var (result, sinceClose) = await DictateAsync(fixture, session);

            Assert.Equal("ready", result.Status);
            Assert.Equal("Streamed text.", result.Text);
            Assert.Equal(0, fixture.Plugin.TranscriptionCount);
            Assert.True(sinceClose < s_closeDeadline, $"Delivery took {sinceClose.TotalMilliseconds:0} ms after the close began.");
        });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Category", "Integration")]
    public Task NextDictation_OpensItsSessionAfterTheEarlierOneClosed(bool providerAnswers) =>
        BoundedTest.RunAsync(async () =>
        {
            var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var first = new ScriptedStreamingSession("First text.") { CloseAnswered = answer.Task };
            await using var fixture = await CreateStreamingFixtureAsync(first);
            Assert.Equal("First text.", (await DictateAsync(fixture, first)).Result.Text);

            var second = new ScriptedStreamingSession("Second text.");
            fixture.Plugin.StreamingSession = second;
            var sessionId = await BoundedTest.WaitAsync(fixture.Orchestrator.StartAsync());
            fixture.FeedNonSilentAudio();
            await Task.Delay(TimeSpan.FromMilliseconds(100));
            Assert.Single(fixture.Plugin.StreamingPrompts);

            // Without an answer the close gives up at its deadline and the session still opens.
            if (providerAnswers)
                answer.SetResult();
            // The audio spoken during the wait reaches the new session.
            await BoundedTest.WaitAsync(second.FirstAudio.Task);
            Assert.Equal(2, fixture.Plugin.StreamingPrompts.Count);
            Assert.Equal(providerAnswers, first.Disposed);

            var resultTask = fixture.WaitForResultAsync(sessionId);
            await BoundedTest.WaitAsync(fixture.Orchestrator.StopAsync());
            Assert.Equal("Second text.", (await BoundedTest.WaitAsync(resultTask)).Text);
        });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Category", "Integration")]
    public Task NextDictation_StoppedDuringTheEarlierClose_IsTranscribedAfterIt(bool providerAnswers) =>
        BoundedTest.RunAsync(async () =>
        {
            var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var first = new ScriptedStreamingSession("First text.") { CloseAnswered = answer.Task };
            await using var fixture = await CreateStreamingFixtureAsync(first);
            await DictateAsync(fixture, first);

            fixture.Plugin.StreamingSession = new ScriptedStreamingSession("Never used.");
            fixture.Plugin.EnqueueText("Recorded text.");
            var sessionId = await BoundedTest.WaitAsync(fixture.Orchestrator.StartAsync());
            fixture.FeedNonSilentAudio();
            var resultTask = fixture.WaitForResultAsync(sessionId);
            var stop = fixture.Orchestrator.StopAsync();
            await Task.Delay(TimeSpan.FromMilliseconds(300));
            // A provider that allows one request at a time would reject the recording here.
            Assert.Equal(0, fixture.Plugin.TranscriptionCount);

            // Without an answer the close gives up at its deadline and the recording still goes out.
            if (providerAnswers)
                answer.SetResult();
            await BoundedTest.WaitAsync(stop);
            Assert.Equal("Recorded text.", (await BoundedTest.WaitAsync(resultTask)).Text);
            Assert.Single(fixture.Plugin.StreamingPrompts);
        });

    [Fact]
    [Trait("Category", "Integration")]
    public Task BatchFallback_StartsAfterTheEmptyStreamClosed() =>
        BoundedTest.RunAsync(async () =>
        {
            // The recording goes to the same provider, which may allow one session at a time.
            var session = new ScriptedStreamingSession("") { CloseAnswered = Task.Delay(TimeSpan.FromMilliseconds(200)) };
            await using var fixture = await CreateStreamingFixtureAsync(session);
            var closedFirst = false;
            fixture.Plugin.EnqueueResult(_ =>
            {
                closedFirst = session.Disposed;
                return Task.FromResult(new PluginTranscriptionResult("Batch text.", "en", 1));
            });

            var (result, _) = await DictateAsync(fixture, session);

            Assert.Equal("Batch text.", result.Text);
            Assert.True(closedFirst);
        });

    private static ScriptedStreamingSession NeverClosingSession(string text) =>
        new(text) { CloseAnswered = new TaskCompletionSource().Task };

    private static async Task<OrchestratorCompositionFixture> CreateStreamingFixtureAsync(ScriptedStreamingSession session)
    {
        var fixture = new OrchestratorCompositionFixture();
        fixture.Plugin.SupportsStreaming = true;
        fixture.Plugin.StreamingSession = session;
        fixture.Settings.Update(current => current with
        {
            LiveTranscriptionEnabled = true,
            LiveTranscriptionStreamingEnabled = true,
        });
        // A recording only streams on an engine that is already active.
        await fixture.Provider.GetRequiredService<ModelManagerService>()
            .LoadModelAsync(fixture.Settings.Current.SelectedModelId!);
        return fixture;
    }

    private static async Task<(DictationSessionResult Result, TimeSpan SinceClose)> DictateAsync(
        OrchestratorCompositionFixture fixture,
        ScriptedStreamingSession session)
    {
        var sessionId = await BoundedTest.WaitAsync(fixture.Orchestrator.StartAsync());
        Assert.True(sessionId > 0);
        fixture.FeedNonSilentAudio();
        await BoundedTest.WaitAsync(session.FirstAudio.Task);
        var closing = new Stopwatch();
        _ = session.CloseStarted.Task.ContinueWith(
            _ => closing.Start(),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        var resultTask = fixture.WaitForResultAsync(sessionId);
        await BoundedTest.WaitAsync(fixture.Orchestrator.StopAsync());
        var result = await BoundedTest.WaitAsync(resultTask);
        return (result, closing.Elapsed);
    }
}
