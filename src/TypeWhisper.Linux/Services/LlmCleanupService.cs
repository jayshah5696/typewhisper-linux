using System.Diagnostics;
using TypeWhisper.Core.Interfaces;
using TypeWhisper.Core.Models;
using TypeWhisper.Core.Services;
using TypeWhisper.Linux.Services.Localization;
using TypeWhisper.PluginSDK;

namespace TypeWhisper.Linux.Services;

public sealed record CleanupResult(string Text, CleanupOutcome Outcome);

/// <summary>
///     Applies rule-based and optional LLM cleanup to transcribed text.
///     Light cleanup is always local (no LLM). Medium / High first run the
///     local pass, then send the lightened text to the configured LLM
///     provider, falling back to Light when unavailable, failed or over the wait limit.
/// </summary>
public sealed class LlmCleanupService
{
    private readonly CleanupService _cleanup;
    private readonly PromptProcessingService _promptProcessing;
    private readonly IErrorLogService? _errorLog;

    // Last cleanup failure written to the error log. A broken provider fails on every dictation,
    // so only a change of message is worth a new entry.
    private string? _lastLoggedFailure;

    public LlmCleanupService(
        CleanupService cleanup,
        PromptProcessingService promptProcessing,
        IErrorLogService? errorLog = null
    )
    {
        _cleanup = cleanup;
        _promptProcessing = promptProcessing;
        _errorLog = errorLog;
    }

    public async Task<string> CleanAsync(
        string text,
        CleanupLevel level,
        Func<string, Task>? statusCallback = null,
        LlmCallCapture? capture = null,
        TimeSpan? timeout = null,
        CancellationToken ct = default,
        string? sourceLanguage = null,
        string? providerOverride = null,
        bool preparedLightText = false,
        ProfileStylePreset? stylePreset = null,
        bool isDraft = false,
        TimeSpan? draftTimeout = null,
        string? referenceContext = null,
        Action? referenceContextSent = null
    )
    {
        return (await CleanWithResultAsync(text, level, statusCallback, capture, timeout, ct,
            sourceLanguage, providerOverride, preparedLightText, stylePreset, isDraft, draftTimeout,
            referenceContext, referenceContextSent)).Text;
    }

    public async Task<CleanupResult> CleanWithResultAsync(
        string text,
        CleanupLevel level,
        Func<string, Task>? statusCallback = null,
        LlmCallCapture? capture = null,
        TimeSpan? timeout = null,
        CancellationToken ct = default,
        string? sourceLanguage = null,
        string? providerOverride = null,
        bool preparedLightText = false,
        ProfileStylePreset? stylePreset = null,
        bool isDraft = false,
        TimeSpan? draftTimeout = null,
        string? referenceContext = null,
        Action? referenceContextSent = null,
        Action? fellBackToLight = null
    )
    {
        ct.ThrowIfCancellationRequested();
        // Medium/High intentionally fall through to the LLM cleanup path below.
        switch (level)
        {
            case CleanupLevel.None:
                return new CleanupResult(text, new CleanupOutcome(level, level));
            case CleanupLevel.Light:
                return new CleanupResult(_cleanup.Clean(text, CleanupLevel.Light, sourceLanguage, stylePreset), new CleanupOutcome(level, level));
            case CleanupLevel.Medium:
            case CleanupLevel.High:
                break;
        }

        var lightText = preparedLightText ? text : PrepareLiveInput(text, sourceLanguage, stylePreset);
        if (_promptProcessing.HasNoProviderForRequest(providerOverride))
        {
            await NotifyStatusAsync(
                statusCallback,
                "Cleanup provider unavailable. Using Light cleanup."
            );
            return Fallback(CleanupFallbackReason.ProviderUnavailable);
        }

        await NotifyStatusAsync(
            statusCallback,
            Loc.Instance[level == CleanupLevel.Medium ? "Overlay.ApplyingMediumCleanup" : "Overlay.ApplyingHighCleanup"]
        );

        try
        {
            var prompt = CleanupService.GetLlmSystemPrompt(level, stylePreset);
            var cleaned = await ProcessWithinBudgetAsync(
                prompt,
                lightText,
                capture,
                isDraft ? draftTimeout ?? TimeSpan.FromSeconds(5) : timeout ?? Timeout.InfiniteTimeSpan,
                providerOverride,
                isDraft,
                ct,
                referenceContext,
                referenceContextSent
            );
            ct.ThrowIfCancellationRequested();
            // Cleanup works again, so the same failure recurring later is worth logging afresh.
            if (!isDraft) _lastLoggedFailure = null;
            if (string.IsNullOrWhiteSpace(cleaned))
            {
                await NotifyStatusAsync(statusCallback, CleanupOutcomeText.ForFallback(CleanupFallbackReason.EmptyResponse));
                return Fallback(CleanupFallbackReason.EmptyResponse);
            }
            return new CleanupResult(cleaned.Trim(), new CleanupOutcome(level, level));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            throw new OperationCanceledException(ct);
        }
        catch (CleanupDeadlineExceededException)
        {
            if (isDraft) return Fallback(CleanupFallbackReason.TimedOut);
            return await CreateTimeoutResultAsync(lightText, level, statusCallback, ct);
        }
        catch (Exception ex)
        {
            if (isDraft) return Fallback(CleanupFallbackReason.ProviderFailed);
            var safeMessage =
                FailureMessageSanitizer.Sanitize(ex.Message, text, lightText, CleanupService.GetLlmSystemPrompt(level, stylePreset))
                ?? Loc.Instance["Common.UnknownError"];
            Trace.WriteLine($"[LlmCleanupService] Cleanup failed: {safeMessage}");
            // User-actionable: the requested Medium/High cleanup silently degraded to
            // Light because the LLM call failed (key, network, provider outage).
            var failure = $"AI cleanup failed and fell back to Light cleanup: {safeMessage}";
            // A configuration failure is already one entry from PromptProcessingService; wrapping it
            // here would describe the same event twice. One with an HTTP status came from the provider.
            var alreadyLogged =
                ex is PluginRequestException { FailureKind: PluginRequestFailureKind.Configuration, HttpStatusCode: null };
            if (!alreadyLogged
                && !string.Equals(failure, _lastLoggedFailure, StringComparison.Ordinal))
            {
                _lastLoggedFailure = failure;
                _errorLog?.AddEntry(failure, ErrorCategory.Prompt);
            }

            await NotifyStatusAsync(statusCallback, Loc.Instance["Overlay.CleanupFailedUsingLight"]);
            return Fallback(CleanupFallbackReason.ProviderFailed);
        }

        CleanupResult Fallback(CleanupFallbackReason reason) =>
            new(lightText, new CleanupOutcome(level, CleanupLevel.Light, reason));
    }

    internal string PrepareLiveInput(string text, string? language = null, ProfileStylePreset? stylePreset = null) =>
        _cleanup.Clean(text, CleanupLevel.Light, language, stylePreset);

    // The caller supplies the prepared Light text, including when its wait for a draft
    // consumed the final budget before a new provider request could start.
    internal async Task<CleanupResult> CreateTimeoutResultAsync(string lightText, CleanupLevel level,
        Func<string, Task>? statusCallback, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        const string failure = "AI cleanup exceeded its wait limit and fell back to Light cleanup.";
        if (!string.Equals(failure, _lastLoggedFailure, StringComparison.Ordinal))
        {
            _lastLoggedFailure = failure;
            _errorLog?.AddEntry(failure, ErrorCategory.Prompt);
        }
        await NotifyStatusAsync(statusCallback, Loc.Instance["Dictation.CleanupTimedOut"]);
        ct.ThrowIfCancellationRequested();
        return new CleanupResult(lightText, new CleanupOutcome(level, CleanupLevel.Light, CleanupFallbackReason.TimedOut));
    }

    // Drafts have their own budget. Final cleanup has a deadline only when its caller
    // supplies the user's wait limit; speculative work never holds a shared request gate.
    private async Task<string> ProcessWithinBudgetAsync(
        string prompt, string text, LlmCallCapture? capture, TimeSpan timeout,
        string? providerOverride, bool isDraft, CancellationToken ct, string? referenceContext,
        Action? referenceContextSent)
    {
        var requestCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var timerCts = new CancellationTokenSource();
        var completed = false;
        var request = Task.Run(async () =>
        {
            requestCts.Token.ThrowIfCancellationRequested();
            return await _promptProcessing.ProcessSystemPromptAsync(
                prompt, text, capture, providerOverride,
                reportProviderProblems: !isDraft, ct: requestCts.Token,
                referenceContext: referenceContext,
                referenceContextSent: referenceContextSent).ConfigureAwait(false);
        }, requestCts.Token);
        try
        {
            var deadline = Task.Delay(timeout > TimeSpan.Zero ? timeout : Timeout.InfiniteTimeSpan, timerCts.Token);
            var winner = await Task.WhenAny(request, deadline).WaitAsync(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (winner != request)
                throw new CleanupDeadlineExceededException();
            var result = await request.ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            completed = true;
            return result;
        }
        finally
        {
            await timerCts.CancelAsync().ConfigureAwait(false);
            var cancellation = completed ? Task.CompletedTask : requestCts.CancelAsync();
            // A cancellation callback can also stall. Observe it and dispose the source only
            // after both tasks finish; never let late provider work mutate an inserted result.
            _ = Task.WhenAll(request, cancellation).ContinueWith(
                task => { _ = task.Exception; requestCts.Dispose(); },
                CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    private sealed class CleanupDeadlineExceededException : TimeoutException;

    private static async Task NotifyStatusAsync(Func<string, Task>? statusCallback, string message)
    {
        if (statusCallback is null)
        {
            return;
        }

        try
        {
            await statusCallback(message);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[LlmCleanupService] Status callback failed: {ex.Message}");
        }
    }
}
