using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Moq;
using TypeWhisper.Core.Interfaces;
using TypeWhisper.Core.Models;
using TypeWhisper.Linux.Services;
using TypeWhisper.Linux.Services.ActiveWindow;
using TypeWhisper.Linux.Services.Localization;
using TypeWhisper.Linux.Services.Plugins;
using TypeWhisper.Linux.Services.Plugins.TranscriptionWorkers;
using TypeWhisper.Linux.ViewModels.Sections;
using TypeWhisper.PluginSDK;
using TypeWhisper.PluginSDK.Models;
using TypeWhisper.Tests;
using Xunit;

namespace TypeWhisper.Linux.Tests;

// ReSharper disable AccessToDisposedClosure -- every lambda has run before its test disposes the context.
public sealed class DictationLocalModelCardsTests
{
    [Fact]
    public void Cards_ListOnlyDownloadableModelsWithSizeAndState()
    {
        var local = new DownloadableEngine();
        local.Downloaded.Add("small");
        using var context = new CardsTestContext(local, new CloudEngine());

        Assert.Equal(["Large", "Small", "Medium"], context.Sut.LocalModelCards.Select(card => card.DisplayName));
        var small = context.Card("small");
        var large = context.Card("large");
        Assert.Equal($"{Loc.Instance["Dictation.ModelDownloadSize"]}: ~200 MB · Local engine", small.DetailText);
        Assert.Equal(Loc.Instance["Dictation.ModelCardDownloaded"], small.BadgeText);
        Assert.True(small is { ShowUse: true, CanUse: true, ShowRemove: true, ShowDownload: false });
        Assert.Equal(Loc.Instance["Dictation.ModelCardRecommended"], large.BadgeText);
        Assert.True(large is { ShowDownload: true, CanDownload: true, ShowUse: false, ShowRemove: false });
        Assert.True(context.Sut.HasLocalModelCards);
    }

    [Fact]
    public void Toggle_ListsModelsThatAreNeitherDownloadedNorRecommended()
    {
        var local = new DownloadableEngine();
        local.Downloaded.Add("small");
        using var context = new CardsTestContext(local);

        Assert.True(context.Card("small").IsListed);
        Assert.True(context.Card("large").IsListed);
        Assert.False(context.Card("medium").IsListed);
        Assert.True(context.Sut.ShowLocalModelsToggle);
        Assert.Equal(Loc.Instance.GetString("Dictation.ShowAllLocalModels", 3), context.Sut.LocalModelsToggleText);

        context.Sut.ToggleLocalModelsCommand.Execute(null);

        Assert.True(context.Card("medium").IsListed);
        Assert.Equal(Loc.Instance["Dictation.ShowFewerLocalModels"], context.Sut.LocalModelsToggleText);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FailedDownloadRemainsVisibleInShortList(bool collapseBeforeFailure)
    {
        var local = new DownloadableEngine { DownloadGate = new TaskCompletionSource() };
        using var context = new CardsTestContext(local);
        context.Sut.ToggleLocalModelsCommand.Execute(null);
        var card = context.Card("medium");
        var download = context.Sut.DownloadLocalModelCommand.ExecuteAsync(card);
        await local.DownloadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (collapseBeforeFailure)
            context.Sut.ToggleLocalModelsCommand.Execute(null);

        local.DownloadGate.SetException(new IOException("Connection lost"));
        await download.WaitAsync(TimeSpan.FromSeconds(5));
        if (!collapseBeforeFailure)
            context.Sut.ToggleLocalModelsCommand.Execute(null);

        Assert.True(card.IsListed);
        Assert.True(card.IsFailed);
        Assert.Contains("Connection lost", card.StateText);
        Assert.True(card is { ShowDownload: true, CanDownload: true });
    }

    [Theory]
    [InlineData(true, "Dictation.GpuRuntimeCleared")]
    [InlineData(false, "Dictation.CudaDownloadingShort")]
    public async Task CudaGuidanceDoesNotSuggestHiddenDownload(bool cleared, string expected)
    {
        var local = new DownloadableEngine { ProvisionsCudaRuntimeOnDemand = true };
        local.Downloaded.Add("small");
        using var context = new CardsTestContext(local);
        context.Commands.RaiseSnapshotChangedForTests(context.Commands.GetSnapshot() with
        {
            HasCudaGpu = true, HasCudaRuntimeLibraries = true,
        });
        context.OnUi(() => context.Sut.UseLocalModelCommand.Execute(context.Card("small")));
        await context.WaitUntilAsync(() => context.Card("small").IsActive);
        if (cleared)
            await context.OnUiAsync(() => context.Sut.ClearGpuRuntimeCommand.ExecuteAsync(null));
        else
            context.Sut.IsDownloadingCudaRuntime = true;

        context.OnUi(() => context.Sut.LocalModelAcceleration = AppSettings.LocalModelAccelerationNvidiaCuda);
        await context.WaitUntilAsync(() => context.Sut.LocalModelAcceleration == AppSettings.LocalModelAccelerationCpu);
        Assert.False(context.Sut.ShowDownloadCudaRuntimeAction);
        Assert.Equal(Loc.Instance[expected], context.Sut.CudaSetupStatus);
    }

    [Fact]
    public async Task EngineThatProvidesCudaOffersDownloadEvenWithASystemToolkit()
    {
        var local = new DownloadableEngine { ProvisionsCudaRuntimeOnDemand = true };
        local.Downloaded.Add("small");
        using var context = new CardsTestContext(local);
        context.Commands.RaiseSnapshotChangedForTests(context.Commands.GetSnapshot() with
        {
            HasCudaGpu = true, HasCudaRuntimeLibraries = true,
        });
        context.OnUi(() => context.Sut.UseLocalModelCommand.Execute(context.Card("small")));
        await context.WaitUntilAsync(() => context.Card("small").IsActive);
        context.OnUi(() => context.Sut.LocalModelAcceleration = AppSettings.LocalModelAccelerationNvidiaCuda);
        await context.WaitUntilAsync(() => context.Sut.LocalModelAcceleration == AppSettings.LocalModelAccelerationCpu);

        Assert.True(context.Sut.ShowDownloadCudaRuntimeAction);
        Assert.False(context.Sut.ShowCudaLibraryPathAction);
        Assert.Equal(Loc.Instance["Dictation.CudaRuntimeMissing"], context.Sut.CudaSetupStatus);
    }

    [Fact]
    public async Task CanceledGpuFileDownload_IsNotShownAsActiveAndCanBeTriedAgain()
    {
        var local = new DownloadableEngine { DownloadGate = new TaskCompletionSource(), GpuFilesMissing = true };
        local.Downloaded.Add("small");
        using var context = new CardsTestContext(local);
        context.Settings.Object.Update(s => s with { LocalModelAcceleration = AppSettings.LocalModelAccelerationVulkan });
        var small = context.Card("small");
        context.OnUi(() => context.Sut.UseLocalModelCommand.Execute(small));
        await context.WaitUntilAsync(() => local.DownloadStarted.Task.IsCompleted && small.ShowCancel);
        Assert.Equal(Loc.Instance["Dictation.ModelCardStateDownloadingGpu"], small.StateText);

        context.OnUi(() => context.Sut.CancelLocalModelDownloadCommand.Execute(small));
        await context.WaitUntilAsync(() => local.LoadCount == 1 && !small.ShowProgress);

        Assert.False(small.IsActive);
        Assert.Equal(Loc.Instance["Dictation.ModelCardGpuCanceled"], small.BadgeText);
        Assert.Equal(Loc.Instance["Dictation.ModelCardStateGpuCanceled"], small.StateText);
        Assert.Equal(Loc.Instance["Dictation.ModelCardRetry"], small.UseText);
        Assert.True(small is { ShowUse: true, CanUse: true });

        // Without a graphics card in use there is nothing to try again.
        context.OnUi(() => context.Sut.LocalModelAcceleration = AppSettings.LocalModelAccelerationCpu);
        await context.WaitUntilAsync(() => small is { IsActive: true, CanUse: false });
        context.Settings.Object.Update(s => s with { LocalModelAcceleration = AppSettings.LocalModelAccelerationVulkan });

        local.DownloadGate.SetResult();
        await context.Models.EnsureModelLoadedAsync(small.ModelId);
        await context.WaitUntilAsync(() => small is { IsActive: false, CanUse: true });
        Assert.True(local.GpuFilesMissing);
        context.OnUi(() => context.Sut.UseLocalModelCommand.Execute(small));
        await context.WaitUntilAsync(() => !local.GpuFilesMissing && small is { IsActive: true, CanUse: false });
    }

    [Fact]
    public async Task DownloadCudaRuntime_AlsoMovesAModelWhoseOwnDownloadWasCanceled()
    {
        var local = new DownloadableEngine
        {
            ProvisionsCudaRuntimeOnDemand = true, IsCudaRuntimeProvisioned = true, DownloadGate = new TaskCompletionSource(),
        };
        local.Downloaded.Add("small");
        using var context = new CardsTestContext(local);
        context.Commands.RaiseSnapshotChangedForTests(context.Commands.GetSnapshot() with { HasCudaGpu = true });
        var small = context.Card("small");
        context.OnUi(() => context.Sut.UseLocalModelCommand.Execute(small));
        await context.WaitUntilAsync(() => context.Models.ActiveTranscriptionPlugin is not null && context.Sut.CanUseCuda);
        context.OnUi(() => context.Sut.LocalModelAcceleration = AppSettings.LocalModelAccelerationNvidiaCuda);
        await context.WaitUntilAsync(() => local.LoadCount == 2 && small.IsActive);

        local.GpuFilesMissing = true;
        local.IsCudaRuntimeProvisioned = false;
        var reload = context.Models.DownloadAndLoadModelAsync(small.ModelId);
        await context.WaitUntilAsync(() => local.DownloadStarted.Task.IsCompleted && small.ShowCancel);
        context.OnUi(() => context.Sut.CancelLocalModelDownloadCommand.Execute(small));
        await reload.WaitAsync(TimeSpan.FromSeconds(5));
        await context.WaitUntilAsync(() => local.LoadCount == 3 && small is { IsActive: false, CanUse: true });

        context.OnUi(() => context.Sut.DownloadCudaRuntimeCommand.Execute(null));
        await context.WaitUntilAsync(() => local.LoadCount == 4 && small.IsActive);
    }

    [Fact]
    public async Task Download_ShowsProgressAndCancelThenLeavesSelectionAlone()
    {
        var local = new DownloadableEngine { DownloadGate = new TaskCompletionSource() };
        local.Downloaded.Add("small");
        using var context = new CardsTestContext(local);
        var large = context.Card("large");

        var download = context.Sut.DownloadLocalModelCommand.ExecuteAsync(large);
        await local.DownloadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        local.LastProgress!.Report(0.25);
        await context.WaitUntilAsync(() => large.PercentText == "25%");

        Assert.Equal(Loc.Instance["Dictation.ModelCardDownloading"], large.BadgeText);
        Assert.True(large is { ShowProgress: true, IsProgressIndeterminate: false, ShowCancel: true, ShowDownload: false });
        Assert.False(context.Card("small").CanDownload);
        Assert.False(context.Card("small").CanRemove);
        Assert.False(context.Sut.CanChangeModelStorage);

        local.DownloadGate.SetResult();
        await download.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(Loc.Instance["Dictation.ModelCardDownloaded"], large.BadgeText);
        Assert.True(large is { ShowProgress: false, ShowCancel: false, ShowUse: true, ShowRemove: true });
        Assert.True(context.Sut.CanChangeModelStorage);
        Assert.Null(context.Sut.SelectedModel);
        Assert.Equal(0, local.LoadCount);
        Assert.Equal(Loc.Instance.GetString("Dictation.ModelDownloaded", "Large"), context.Sut.StatusText);
    }

    [Fact]
    public async Task Cancel_StopsDownloadAndRestoresCard()
    {
        var local = new DownloadableEngine { DownloadGate = new TaskCompletionSource() };
        using var context = new CardsTestContext(local);
        var large = context.Card("large");

        var download = context.Sut.DownloadLocalModelCommand.ExecuteAsync(large);
        await local.DownloadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await context.WaitUntilAsync(() => large.ShowCancel);
        context.Sut.CancelLocalModelDownloadCommand.Execute(large);
        await download.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(Loc.Instance["Dictation.ModelCardRecommended"], large.BadgeText);
        Assert.True(large is { ShowDownload: true, CanDownload: true, ShowProgress: false, ShowCancel: false });
        Assert.DoesNotContain("large", local.Downloaded);
        Assert.Equal(Loc.Instance.GetString("Dictation.ModelDownloadCanceled", "Large"), context.Sut.StatusText);
    }

    [Fact]
    public async Task Use_SelectsAndLoadsTheModel()
    {
        var local = new DownloadableEngine();
        local.Downloaded.Add("small");
        using var context = new CardsTestContext(local);
        var small = context.Card("small");

        context.OnUi(() => context.Sut.UseLocalModelCommand.Execute(small));
        await context.WaitUntilAsync(() => local.LoadCount == 1 && small.IsActive);

        Assert.Equal(small.ModelId, context.Sut.SelectedModel?.ModelId);
        Assert.Equal(small.ModelId, context.Settings.Object.Current.SelectedModelId);
        Assert.Equal(Loc.Instance["Dictation.ModelCardActive"], small.BadgeText);
        Assert.Equal(Loc.Instance["Dictation.ModelCardInUse"], small.UseText);
        Assert.False(small.CanUse);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FailedDeleteReturnsVisibleErrorAndPreservesDefault(bool fromCard)
    {
        var local = new DownloadableEngine { DenyDelete = true };
        local.Downloaded.Add("small");
        using var context = new CardsTestContext(local);
        var card = context.Card("small");
        context.OnUi(() => context.Sut.UseLocalModelCommand.Execute(card));
        await context.WaitUntilAsync(() => card.IsActive);

        string? message = null;
        await context.OnUiAsync(async () => message = fromCard
            ? await context.Sut.DeleteLocalModelAsync(card)
            : await context.Sut.DeleteModelAsync(context.Sut.SelectedModel!));

        Assert.Equal(Loc.Instance.GetString("Dictation.ModelDeleteFailed", "Read-only folder"), message);
        Assert.Equal(card.ModelId, context.Sut.SelectedModel?.ModelId);
        Assert.Equal(card.ModelId, context.Settings.Object.Current.SelectedModelId);
        Assert.True(card.ShowRemove);
        Assert.Equal(ModelDeleteOutcome.Failed, await context.Models.TryDeleteModelAsync(card.ModelId, CancellationToken.None));
    }

    [Fact]
    public async Task Remove_DeletesAnotherModelAndKeepsTheSelection()
    {
        var local = new DownloadableEngine();
        local.Downloaded.UnionWith(["small", "large"]);
        using var context = new CardsTestContext(local);
        context.OnUi(() => context.Sut.UseLocalModelCommand.Execute(context.Card("small")));
        await context.WaitUntilAsync(() => context.Card("small").IsActive);
        var large = context.Card("large");

        await context.OnUiAsync(() => context.Sut.DeleteLocalModelAsync(large));

        Assert.DoesNotContain("large", local.Downloaded);
        Assert.True(large.ShowDownload);
        Assert.Equal(context.Card("small").ModelId, context.Sut.SelectedModel?.ModelId);
    }

    [Fact]
    public async Task DeleteModel_DeletesTheNamedModelAfterAnotherWasSelected()
    {
        var local = new DownloadableEngine();
        local.Downloaded.UnionWith(["small", "large"]);
        using var context = new CardsTestContext(local);
        context.OnUi(() => context.Sut.UseLocalModelCommand.Execute(context.Card("small")));
        await context.WaitUntilAsync(() => context.Card("small").IsActive);
        var named = context.Sut.SelectedModel!;
        context.OnUi(() => context.Sut.UseLocalModelCommand.Execute(context.Card("large")));
        await context.WaitUntilAsync(() => context.Card("large").IsActive);

        await context.OnUiAsync(() => context.Sut.DeleteModelAsync(named));

        Assert.Equal(["large"], local.Downloaded);
        Assert.Equal(context.Card("large").ModelId, context.Sut.SelectedModel?.ModelId);
    }

    [Fact]
    public async Task DeleteModel_DeletesTheNamedModelAfterItWasRenamed()
    {
        var local = new DownloadableEngine { TranscriptionModels = [new PluginModelInfo("small-v1", "Small")] };
        local.Downloaded.Add("small-v1");
        using var context = new CardsTestContext(FormerSmall, local);
        var named = context.Sut.SelectedModel!;
        local.Downloaded.Remove("small-v1");
        local.Downloaded.Add("small");
        local.TranscriptionModels = [new PluginModelInfo("small", "Small") { FormerIds = ["small-v1"] }];
        await RefreshModelListAsync(context);
        Assert.Equal(context.Card("small").ModelId, context.Sut.SelectedModel?.ModelId);

        await context.OnUiAsync(() => context.Sut.DeleteModelAsync(named));

        Assert.Empty(local.Downloaded);
        Assert.Null(context.Settings.Object.Current.SelectedModelId);
        Assert.Null(context.Sut.SelectedModel);
    }

    [Fact]
    public async Task Download_OfTheSelectedModel_AlsoLoadsIt()
    {
        var local = new DownloadableEngine { DownloadGate = new TaskCompletionSource() };
        using var context = new CardsTestContext(local);
        var large = context.Card("large");
        context.OnUi(() => context.Sut.SelectedModel = context.Sut.ModelOptions.Single(option => option.ModelId == large.ModelId));
        await context.WaitUntilAsync(() => local.DownloadStarted.Task.IsCompleted && large.ShowCancel);
        context.OnUi(() => context.Sut.CancelLocalModelDownloadCommand.Execute(large));
        await context.WaitUntilAsync(() => large.ShowDownload);
        local.DownloadGate.SetResult();

        await context.OnUiAsync(() => context.Sut.DownloadLocalModelCommand.ExecuteAsync(large));
        await context.WaitUntilAsync(() => large.IsActive);

        Assert.Equal(1, local.LoadCount);
        Assert.Equal(large.ModelId, context.Models.ActiveModelId);
    }

    [Fact]
    public void UnavailableStorage_ShowsCardsAsNotDownloaded()
    {
        var local = new DownloadableEngine { StorageUnavailable = true };
        local.Downloaded.Add("small");
        using var context = new CardsTestContext(local);

        Assert.True(context.Card("small").ShowDownload);
        Assert.False(context.Card("small").ShowRemove);
    }

    [Fact]
    public async Task DeleteOutsideTheViewModel_UpdatesTheCard()
    {
        var local = new DownloadableEngine();
        local.Downloaded.Add("small");
        using var context = new CardsTestContext(local);
        var small = context.Card("small");
        Assert.True(small.ShowRemove);

        Assert.Equal(ModelDeleteOutcome.Deleted, await context.Models.TryDeleteModelAsync(small.ModelId, CancellationToken.None));
        await context.WaitUntilAsync(() => small.ShowDownload);

        Assert.False(small.ShowRemove);
        Assert.Equal(Loc.Instance["Dictation.ModelCardNotDownloaded"], small.BadgeText);
    }

    [Fact]
    public void Search_ListsHiddenMatchesAndIncludesProviderAndIdentityWithoutSavingSettings()
    {
        using var context = new CardsTestContext(new DownloadableEngine());
        context.Settings.Invocations.Clear();
        var cards = context.Sut.LocalModelCards.ToArray();

        context.Sut.LocalModelSearch = "  medium  ";
        Assert.Equal(["Medium"], cards.Where(card => card.IsListed).Select(card => card.DisplayName));
        context.Sut.LocalModelSearch = "LOCAL ENGINE";
        Assert.All(cards, card => Assert.True(card.IsListed));
        context.Sut.LocalModelSearch = "com.test.local:small";
        Assert.Equal(["Small"], cards.Where(card => card.IsListed).Select(card => card.DisplayName));
        context.Sut.LocalModelSearch = "";
        Assert.False(context.Card("medium").IsListed);
        Assert.Equal(cards, context.Sut.LocalModelCards);
        context.Settings.Verify(settings => settings.Update(It.IsAny<Func<AppSettings, AppSettings>>()), Times.Never);
    }

    [Fact]
    public void LanguageFilters_RequireEveryLanguageAndRejectUnknownMetadata()
    {
        using var context = new CardsTestContext(new DownloadableEngine());
        context.Sut.ShowAllLocalModels = true;
        var languages = context.Sut.LocalModelLanguageFilters.ToArray();
        languages.Single(option => option.Code == "en").IsSelected = true;
        Assert.Equal(["Large", "Small"], context.Sut.LocalModelCards.Where(card => card.IsListed).Select(card => card.DisplayName));
        languages.Single(option => option.Code == "de").IsSelected = true;
        Assert.Equal(["Large"], context.Sut.LocalModelCards.Where(card => card.IsListed).Select(card => card.DisplayName));
        Assert.Equal(languages, context.Sut.LocalModelLanguageFilters);
        Assert.Equal("auto", context.Sut.Language);
        context.Sut.ClearLocalModelFiltersCommand.Execute(null);
        Assert.All(languages, option => Assert.False(option.IsSelected));
        Assert.All(context.Sut.LocalModelCards, card => Assert.True(card.IsListed));
    }

    [Fact]
    public async Task Filters_KeepSelectedAndDownloadingCardsReachable()
    {
        var local = new DownloadableEngine { DownloadGate = new TaskCompletionSource() };
        local.Downloaded.Add("small");
        using var context = new CardsTestContext(local);
        context.Sut.UseLocalModelCommand.Execute(context.Card("small"));
        await context.WaitUntilAsync(() => context.Card("small").IsActive);
        var download = context.Sut.DownloadLocalModelCommand.ExecuteAsync(context.Card("large"));
        await local.DownloadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await context.WaitUntilAsync(() => context.Card("large").ShowCancel);

        context.Sut.LocalModelSearch = "no match";
        context.Sut.LivePreviewModelsOnly = true;
        Assert.True(context.Card("small").IsListed);
        Assert.True(context.Card("large").IsListed);
        Assert.False(context.Card("medium").IsListed);
        context.Sut.CancelLocalModelDownloadCommand.Execute(context.Card("large"));
        await download.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(context.Card("large").IsListed);
        Assert.True(context.Card("small").IsListed);
    }

    [Fact]
    public void LiveFilter_RequiresKnownPerModelSupport()
    {
        using var context = new CardsTestContext(new DownloadableEngine());
        context.Sut.LivePreviewModelsOnly = true;
        Assert.Equal(["Large"], context.Sut.LocalModelCards.Where(card => card.IsListed).Select(card => card.DisplayName));
    }

    [Theory]
    [InlineData("de")]
    [InlineData("es")]
    [InlineData("ru")]
    [InlineData("ja")]
    [InlineData("zh")]
    public async Task LanguageChange_PreservesFiltersAndOperationProgressWithoutSaving(string language)
    {
        var originalLanguage = Loc.Instance.CurrentLanguage;
        try
        {
            Loc.Instance.CurrentLanguage = "en";
            var local = new DownloadableEngine { DownloadGate = new TaskCompletionSource() };
            using var context = new CardsTestContext(local);
            context.Sut.LocalModelSearch = "Large";
            context.Sut.LocalModelLanguageFilters.Single(option => option.Code == "en").IsSelected = true;
            var large = context.Card("large");
            var download = context.Sut.DownloadLocalModelCommand.ExecuteAsync(large);
            await local.DownloadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            local.LastProgress!.Report(0.25);
            await context.WaitUntilAsync(() => large.PercentText == "25%");
            var options = context.Sut.LocalModelLanguageFilters.ToArray();
            context.Settings.Invocations.Clear();

            Loc.Instance.CurrentLanguage = language;
            Assert.Equal(options, context.Sut.LocalModelLanguageFilters);
            await context.WaitUntilAsync(() => !ReferenceEquals(options[0], context.Sut.LocalModelLanguageFilters[0]));
            Assert.True(context.Sut.LocalModelLanguageFilters.Single(option => option.Code == "en").IsSelected);
            Assert.Equal("Large", context.Sut.LocalModelSearch);
            Assert.Equal("25%", large.PercentText);
            Assert.True(large.ShowCancel);
            Assert.Equal(Loc.Instance["Dictation.ModelCardDownloading"], large.BadgeText);
            Assert.Contains(Loc.Instance["Dictation.ModelStreaming"], large.CapabilityText);
            Assert.Equal(Loc.Instance.GetString("Dictation.ModelFilterResults", 1, 3), context.Sut.LocalModelResultsText);
            context.Settings.Verify(settings => settings.Update(It.IsAny<Func<AppSettings, AppSettings>>()), Times.Never);
            context.Sut.CancelLocalModelDownloadCommand.Execute(large);
            await download.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            Loc.Instance.CurrentLanguage = originalLanguage;
        }
    }

    [Fact]
    public void Comparison_UsesTheUsersLanguageAndTheRunWithoutAGraphicsCard()
    {
        var originalLanguage = Loc.Instance.CurrentLanguage;
        try
        {
            var local = new DownloadableEngine
            {
                TranscriptionModels =
                [
                    new("measured", "Measured")
                    {
                        ReferenceBenchmarks =
                        [
                            new("FLEURS test", "en", "WER percent", 4, "https://example.org", ""),
                            new("FLEURS test", "de", "WER percent", 10, "https://example.org", ""),
                            new("30-second dictation reference", "und", "seconds", 3, "https://example.org", "CPU"),
                            new("30-second dictation reference", "und", "seconds", 1.2, "https://example.org", "Vulkan"),
                        ],
                    },
                    new("other", "Other") { ReferenceBenchmarks = [new("LibriSpeech", "en", "WER", 2, "https://example.org", "")] },
                ],
            };
            Loc.Instance.CurrentLanguage = "de";
            using var context = new CardsTestContext(local);
            var measured = context.Card("measured");
            Assert.Equal(90, measured.Accuracy);
            Assert.Equal(80, measured.Speed, 3);

            // No German or Japanese result for this one, so English stands in and says so.
            Loc.Instance.CurrentLanguage = "ja";
            Assert.Equal(96, measured.Accuracy);

            // A result from other recordings cannot be compared, so it gets no bar and no ability is guessed.
            var other = context.Card("other");
            Assert.False(other.HasComparison);
            Assert.Equal("", other.CapabilityText);
        }
        finally
        {
            Loc.Instance.CurrentLanguage = originalLanguage;
        }
    }

    [Fact]
    public void BestForUser_IsOneRecommendedModelThatKnowsTheLanguage()
    {
        var local = new DownloadableEngine
        {
            TranscriptionModels =
            [
                new("blocked", "Blocked") { IsRecommended = true, UnavailableReason = "Terms need review" },
                new("french", "French") { IsRecommended = true, Languages = ["fr"] },
                new("first", "First") { IsRecommended = true, Languages = ["en", "de"] },
                new("second", "Second") { IsRecommended = true, Languages = ["en"] },
            ],
        };
        using var context = new CardsTestContext(local);

        Assert.Equal("First", Assert.Single(context.Sut.LocalModelCards, card => card.IsBestForUser).DisplayName);
        // The list opens with it, and a model for another language does not come before one for this one.
        Assert.Equal(["First", "Blocked", "Second", "French"], context.Sut.LocalModelCards.Select(card => card.DisplayName));
    }

    [Fact]
    public void Metadata_ShowsDownloadSizeTermsAndReferenceProvenanceAndBlocksUnavailableActions()
    {
        var local = new DownloadableEngine
        {
            TranscriptionModels =
            [
                new("restricted", "Restricted")
                {
                    SizeDescription = "400 MiB", Languages = ["en"], SupportsStreaming = false,
                    SupportsTranslation = true, License = "Publisher terms", LicenseUrl = "https://example.org/terms",
                    UnavailableReason = "Terms need review",
                    ReferenceBenchmarks = [new("LibriSpeech", "en", "WER", 4.2, "https://example.org/results", "Publisher CPU run")],
                },
            ],
        };
        local.Downloaded.Add("restricted");
        using var context = new CardsTestContext(local);
        var card = context.Card("restricted");
        Assert.Contains("400 MiB", card.DetailText);
        Assert.Contains(Loc.Instance["Dictation.ModelDownloadSize"], card.DetailText);
        Assert.Contains("Terms need review", card.StateText);
        Assert.Contains("Publisher terms", card.LicenseText);
        Assert.Equal("https://example.org/terms", card.LicenseUrl);
        Assert.Contains("LibriSpeech", card.ReferenceBenchmarkText);
        Assert.Contains("WER", card.ReferenceBenchmarkText);
        Assert.Contains("https://example.org/results", card.ReferenceBenchmarkText);
        Assert.Contains("Publisher CPU run", card.ReferenceBenchmarkText);
        Assert.False(card.CanUse);
        Assert.False(card.CanDownload);
        Assert.True(card.CanRemove);
    }

    [Fact]
    public async Task Devices_OpeningAndChangingModeNeverProbesOrSavesAndRefreshIsExplicit()
    {
        var hardware = new HardwareProbe();
        var local = new DownloadableEngine { HardwareSelection = hardware };
        var settings = new AppSettings { SelectedModelId = ModelManagerService.GetPluginModelId(local.PluginId, "small") }
            .WithLocalModelDevice(local.PluginId, "vulkan", "pci:saved");
        using var context = new CardsTestContext(settings, local);
        context.Settings.Invocations.Clear();
        Assert.True(context.Sut.ShowLocalModelDevices);
        Assert.Equal(0, hardware.Calls);
        context.Sut.LocalModelAcceleration = AppSettings.LocalModelAccelerationVulkan;
        await context.WaitUntilAsync(() => context.Sut.LocalModelDeviceOptions.Any(option => option.StableId == "pci:saved"));
        Assert.Equal(AppSettings.LocalModelAccelerationVulkan, context.Settings.Object.Current.LocalModelAcceleration);
        Assert.Equal("pci:saved", context.Sut.SelectedLocalModelDevice?.StableId);
        Assert.Equal(0, hardware.Calls);
        context.Settings.Invocations.Clear();

        await context.Sut.RefreshLocalModelDevicesCommand.ExecuteAsync(null);
        await context.WaitUntilAsync(() => context.Sut.LocalModelDeviceOptions.Any(option => option.StableId == "pci:gpu"));
        Assert.Equal(1, hardware.Calls);
        Assert.DoesNotContain(context.Sut.LocalModelDeviceOptions, option => option.StableId == "software");
        Assert.DoesNotContain(context.Sut.LocalModelDeviceOptions, option => option.StableId == "unsupported");
        Assert.Contains(context.Sut.LocalModelDeviceOptions, option => option.StableId == "pci:saved");
        context.Settings.Verify(s => s.Update(It.IsAny<Func<AppSettings, AppSettings>>()), Times.Never);

        var options = context.Sut.LocalModelDeviceOptions.ToArray();
        context.Sut.SelectedLocalModelDevice = options.Single(option => option.StableId == "pci:gpu");
        Assert.Equal(options, context.Sut.LocalModelDeviceOptions);
        Assert.Equal("pci:gpu", context.Settings.Object.Current.GetLocalModelDevice(local.PluginId, "vulkan"));
        Assert.Equal(0, local.LoadCount);
        Assert.Null(context.Models.ActiveModelId);
    }

    [Fact]
    public async Task DeviceChoicesAndModelSelectorSurviveUnchangedProviderNotifications()
    {
        var local = new DownloadableEngine { HardwareSelection = new HardwareProbe() };
        var settings = new AppSettings { SelectedModelId = ModelManagerService.GetPluginModelId(local.PluginId, "small"), LocalModelAcceleration = "vulkan" }
            .WithLocalModelDevice(local.PluginId, "vulkan", "pci:gpu");
        using var context = new CardsTestContext(settings, local);
        await context.Sut.RefreshLocalModelDevicesCommand.ExecuteAsync(null);
        await context.WaitUntilAsync(() => context.Sut.LocalModelDeviceOptions.Any(option => option.StableId == "pci:gpu"));
        var models = context.Sut.ModelOptions.ToArray();
        var devices = context.Sut.LocalModelDeviceOptions.ToArray();
        context.Settings.Invocations.Clear();
        context.NotifyPluginStateChanged();
        await context.WaitUntilAsync(() => true);
        Assert.Same(models[0], context.Sut.ModelOptions[0]);
        Assert.Same(devices[0], context.Sut.LocalModelDeviceOptions[0]);
        Assert.Equal("pci:gpu", context.Sut.SelectedLocalModelDevice?.StableId);
        context.Settings.Verify(s => s.Update(It.IsAny<Func<AppSettings, AppSettings>>()), Times.Never);
    }

    [Fact]
    public async Task Devices_LateRefreshCannotReplaceChoicesForAnotherModel()
    {
        var hardware = new HardwareProbe { Gate = new TaskCompletionSource<IReadOnlyList<TranscriptionDevice>>() };
        var local = new DownloadableEngine { HardwareSelection = hardware };
        var settings = new AppSettings { SelectedModelId = ModelManagerService.GetPluginModelId(local.PluginId, "small"), LocalModelAcceleration = "vulkan" };
        using var context = new CardsTestContext(settings, local);
        var refresh = context.Sut.RefreshLocalModelDevicesCommand.ExecuteAsync(null);
        await context.WaitUntilAsync(() => hardware.Calls == 1);
        context.Sut.SelectedModel = null;
        hardware.Gate.SetResult(HardwareProbe.Devices);
        await refresh;
        await context.WaitUntilAsync(() => !context.Sut.IsDiscoveringLocalModelDevices);
        Assert.False(context.Sut.ShowLocalModelDevices);
        Assert.DoesNotContain(context.Sut.LocalModelDeviceOptions, option => option.StableId == "pci:gpu");
        Assert.Equal(0, local.LoadCount);
    }

    [Fact]
    public async Task Devices_LanguageChangeDefersChoicesAndKeepsSavedIdentityWithoutSaving()
    {
        var original = Loc.Instance.CurrentLanguage;
        try
        {
            Loc.Instance.CurrentLanguage = "en";
            var local = new DownloadableEngine { HardwareSelection = new HardwareProbe() };
            var settings = new AppSettings { SelectedModelId = ModelManagerService.GetPluginModelId(local.PluginId, "small"), LocalModelAcceleration = "vulkan" }
                .WithLocalModelDevice(local.PluginId, "vulkan", "pci:gpu");
            using var context = new CardsTestContext(settings, local);
            await context.Sut.RefreshLocalModelDevicesCommand.ExecuteAsync(null);
            await context.WaitUntilAsync(() => context.Sut.LocalModelDeviceOptions.Any(option => option.StableId == "pci:gpu"));
            var options = context.Sut.LocalModelDeviceOptions.ToArray();
            context.Settings.Invocations.Clear();
            Loc.Instance.CurrentLanguage = "de";
            Assert.Equal(options, context.Sut.LocalModelDeviceOptions);
            await context.WaitUntilAsync(() => !ReferenceEquals(options[0], context.Sut.LocalModelDeviceOptions[0]));
            Assert.Equal("pci:gpu", context.Sut.SelectedLocalModelDevice?.StableId);
            context.Settings.Verify(s => s.Update(It.IsAny<Func<AppSettings, AppSettings>>()), Times.Never);
        }
        finally { Loc.Instance.CurrentLanguage = original; }
    }

    [Fact]
    public async Task HardwareStatus_ReportsRequestedUnloadedThenActualDeviceAndFallbackThenUnloaded()
    {
        var local = new DownloadableEngine { HardwareSelection = new HardwareProbe() };
        local.Downloaded.Add("small");
        var settings = new AppSettings { SelectedModelId = ModelManagerService.GetPluginModelId(local.PluginId, "small"), LocalModelAcceleration = "cpu" };
        using var context = new CardsTestContext(settings, local);
        Assert.Contains(Loc.Instance["Dictation.HardwareUnloaded"], context.Sut.AccelerationStatusText);
        Assert.DoesNotContain(Loc.Instance["Dictation.AccelCpuActive"], context.Sut.AccelerationStatusText);
        await context.Models.EnsureModelLoadedAsync(settings.SelectedModelId);
        local.AccelerationStatus = new(TranscriptionAccelerationBackend.Vulkan, "Vulkan")
        {
            IsModelLoaded = true,
            ActiveDevice = HardwareProbe.Devices[1],
            FallbackReason = "original GPU failure",
        };
        Assert.Contains("Native GPU", context.Sut.AccelerationStatusText);
        Assert.Contains("pci:gpu", context.Sut.AccelerationStatusText);
        Assert.Contains("original GPU failure", context.Sut.AccelerationStatusText);
        local.AccelerationStatus = local.AccelerationStatus with { IsModelLoaded = false };
        Assert.Contains(Loc.Instance["Dictation.HardwareUnloaded"], context.Sut.AccelerationStatusText);
        Assert.DoesNotContain("Native GPU", context.Sut.AccelerationStatusText);
        await context.Models.UnloadModelAsync();
        Assert.Contains("original GPU failure", context.Sut.AccelerationStatusText);
        Assert.DoesNotContain("Native GPU", context.Sut.AccelerationStatusText);
    }

    [Fact]
    public async Task HardwareCpuRetry_LoadsSameDownloadedModelEvenWhenNothingIsActive()
    {
        var probe = new HardwareProbe { Fault = new IOException("broken driver") };
        var local = new DownloadableEngine { HardwareSelection = probe };
        local.Downloaded.Add("small");
        var settings = new AppSettings { SelectedModelId = ModelManagerService.GetPluginModelId(local.PluginId, "small"), LocalModelAcceleration = "vulkan" };
        using var context = new CardsTestContext(settings, local);
        context.Settings.Invocations.Clear();
        await context.Sut.RefreshLocalModelDevicesCommand.ExecuteAsync(null);
        Assert.Contains("broken driver", context.Sut.LocalModelDeviceDiscoveryText);
        Assert.Equal("vulkan", context.Sut.LocalModelAcceleration);
        Assert.Equal(0, local.LoadCount);
        context.Settings.Verify(s => s.Update(It.IsAny<Func<AppSettings, AppSettings>>()), Times.Never);

        await context.Sut.RetryLocalModelOnCpuCommand.ExecuteAsync(null);
        Assert.Equal(1, local.LoadCount);
        Assert.Equal(settings.SelectedModelId, context.Models.ActiveModelId);
        Assert.Equal(settings.SelectedModelId, context.Settings.Object.Current.SelectedModelId);
        Assert.Equal("cpu", context.Settings.Object.Current.LocalModelAcceleration);
        Assert.Equal(1, probe.Calls);
    }

    [Fact]
    public async Task RawTest_ShowsOnlyRawResultAndConfirmedDeviceWithoutSavingSelection()
    {
        var local = new DownloadableEngine();
        local.Downloaded.UnionWith(["small", "large"]);
        var worker = new TestWorker();
        await using var isolated = new IsolatedTranscriptionEngine(local,
            (_, _, _) => Task.FromResult<ITranscriptionWorkerConnection>(worker), (_, _) => { });
        using var context = new CardsTestContext(AppSettings.Default with
        {
            SelectedModelId = "plugin:com.test.local:small", LocalModelAcceleration = "cpu",
        }, isolated);
        var card = context.Card("large");
        Assert.True(card.CanTest);
        var settings = context.Settings.Object.Current;
        var selected = context.Sut.SelectedModel;
        context.Settings.Invocations.Clear();

        await context.Sut.TestLocalModelCommand.ExecuteAsync(card);

        Assert.Equal("He bent his face over her hair.", card.TestTranscript);
        Assert.Contains("CPU", card.TestStatusText, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("large", worker.Request?.ModelId);
        Assert.Null(worker.Request?.Prompt);
        Assert.False(worker.Request?.Translate);
        Assert.Equal("en", worker.Request?.Language);
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(worker.Audio![..4]));
        Assert.True(worker.Disposed);
        Assert.Equal(settings, context.Settings.Object.Current);
        Assert.Same(selected, context.Sut.SelectedModel);
        Assert.Equal(0, local.LoadCount);
        Assert.Null(local.SelectedModelId);
        context.Settings.Verify(s => s.Update(It.IsAny<Func<AppSettings, AppSettings>>()), Times.Never);
    }

    [Fact]
    public async Task ModelStatus_NamesTheConfirmedBackendAndWarnsWhenItIsNotTheChosenOne()
    {
        var local = new DownloadableEngine();
        local.Downloaded.Add("small");
        var id = ModelManagerService.GetPluginModelId(local.PluginId, "small");
        using var context = new CardsTestContext(new AppSettings { SelectedModelId = id, LocalModelAcceleration = "vulkan" }, local);
        var ready = Loc.Instance["Dictation.StatusReady"];
        await context.Models.EnsureModelLoadedAsync(id);

        // A capability or a preference is not proof, so an unconfirmed device is not named.
        local.AccelerationStatus = new(TranscriptionAccelerationBackend.Vulkan, "Vulkan");
        context.Refresh();
        Assert.Equal(ready, context.Sut.ModelStatusText);

        local.AccelerationStatus = new(TranscriptionAccelerationBackend.Vulkan, "Vulkan")
        {
            IsModelLoaded = true,
            ActiveDevice = new(TranscriptionAccelerationBackend.Vulkan, "pci:gpu", "Radeon 780M (RADV PHOENIX)", TranscriptionDeviceKind.IntegratedGpu),
        };
        context.Refresh();
        Assert.Equal($"{ready} · Vulkan · Radeon 780M", context.Sut.ModelStatusText);
        Assert.False(context.Sut.HasModelCpuWarning);

        local.AccelerationStatus = new(TranscriptionAccelerationBackend.Cpu, "CPU", "the driver failed") { IsModelLoaded = true };
        context.Refresh();
        Assert.Equal($"{ready} · CPU", context.Sut.ModelStatusText);
        Assert.True(context.Sut.HasModelCpuWarning);
        Assert.Contains("the driver failed", context.Sut.ModelCpuWarning, StringComparison.Ordinal);
        Assert.Contains("Vulkan", context.Sut.ModelCpuWarning, StringComparison.Ordinal);

        await context.Models.UnloadModelAsync();
        context.Refresh();
        Assert.False(context.Sut.HasModelCpuWarning);
    }

    [Fact]
    public async Task ModelStatus_DoesNotWarnWhenTheUserChoseTheCpu()
    {
        var local = new DownloadableEngine();
        local.Downloaded.Add("small");
        var id = ModelManagerService.GetPluginModelId(local.PluginId, "small");
        using var context = new CardsTestContext(new AppSettings { SelectedModelId = id, LocalModelAcceleration = "cpu" }, local);
        await context.Models.EnsureModelLoadedAsync(id);
        local.AccelerationStatus = new(TranscriptionAccelerationBackend.Cpu, "CPU") { IsModelLoaded = true };
        context.Refresh();
        Assert.Equal($"{Loc.Instance["Dictation.StatusReady"]} · CPU", context.Sut.ModelStatusText);
        Assert.False(context.Sut.HasModelCpuWarning);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void Card_SaysItCanUseTheGpuOnlyForModelsThatDeclareItOnAPcThatHasOne(bool pcHasVulkan, bool expected)
    {
        IReadOnlyList<TranscriptionAccelerationBackend> cpuOnly = [TranscriptionAccelerationBackend.Cpu];
        IReadOnlyList<TranscriptionAccelerationBackend> vulkan = [TranscriptionAccelerationBackend.Cpu, TranscriptionAccelerationBackend.Vulkan];
        // The engine itself lists Vulkan; that alone must not label a model.
        var local = new DownloadableEngine
        {
            TranscriptionModels =
            [
                new("gpu", "GPU") { SupportedAccelerationBackends = vulkan },
                new("cpu", "CPU") { SupportedAccelerationBackends = cpuOnly },
                new("unknown", "Unknown"),
            ],
        };
        using var context = new CardsTestContext(AppSettings.Default, pcHasVulkan, null, local);
        var label = Loc.Instance["Dictation.ModelCanUseGpu"];
        Assert.Equal(expected, context.Card("gpu").CapabilityText.Contains(label, StringComparison.Ordinal));
        Assert.DoesNotContain(label, context.Card("cpu").CapabilityText, StringComparison.Ordinal);
        Assert.DoesNotContain(label, context.Card("unknown").CapabilityText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RawTest_KeepsItsMeasuredSpeedOnTheCardAfterARestart()
    {
        var directory = TestPaths.CreateTempDirectory("model-tests");
        try
        {
            var path = Path.Join(directory, "model-tests.json");
            var published = new PluginModelBenchmark("30-second dictation reference", "en", "Seconds", 9, "https://example.test", "CPU");
            var local = new DownloadableEngine { TranscriptionModels = [new("small", "Small") { ReferenceBenchmarks = [published] }] };
            local.Downloaded.Add("small");
            await using var isolated = new IsolatedTranscriptionEngine(local,
                (_, _, _) => Task.FromResult<ITranscriptionWorkerConnection>(new TestWorker()), (_, _) => { });
            using (var context = new CardsTestContext(AppSettings.Default, false, new LocalModelTestStore(path), isolated))
            {
                var card = context.Card("small");
                Assert.False(card.HasMeasuredSpeed);
                Assert.True(card.HasSpeed);
                context.Settings.Invocations.Clear();
                await context.Sut.TestLocalModelCommand.ExecuteAsync(card);
                Assert.True(card.HasMeasuredSpeed);
                Assert.False(card.HasSpeed);
                Assert.Contains("CPU", card.MeasuredSpeedText, StringComparison.Ordinal);
                context.Settings.Verify(s => s.Update(It.IsAny<Func<AppSettings, AppSettings>>()), Times.Never);
            }

            using var restarted = new CardsTestContext(AppSettings.Default, false, new LocalModelTestStore(path), isolated);
            Assert.True(restarted.Card("small").HasMeasuredSpeed);
        }
        finally { TestPaths.DeleteDirectory(directory); }
    }

    [Fact]
    public async Task RawTest_OfAnEngineWithoutAWorkerNeedsItsModelInUse()
    {
        var local = new DownloadableEngine();
        local.Downloaded.Add("small");
        local.Downloaded.Add("large");
        var id = ModelManagerService.GetPluginModelId(local.PluginId, "small");
        using var context = new CardsTestContext(new AppSettings { SelectedModelId = id }, local);
        Assert.False(context.Card("small").CanTest);

        await context.Models.EnsureModelLoadedAsync(id);
        local.AccelerationStatus = new(TranscriptionAccelerationBackend.Vulkan, "Vulkan") { IsModelLoaded = true };
        context.Refresh();
        // Testing the other model would replace the one in use.
        Assert.False(context.Card("large").CanTest);
        var card = context.Card("small");
        Assert.True(card.CanTest);
        context.Settings.Invocations.Clear();
        await context.Sut.TestLocalModelCommand.ExecuteAsync(card);

        Assert.Null(card.TestError);
        Assert.True(card.HasMeasuredSpeed);
        Assert.Equal(("small", 1), (local.SelectedModelId, local.LoadCount));
        context.Settings.Verify(s => s.Update(It.IsAny<Func<AppSettings, AppSettings>>()), Times.Never);
    }

    [Fact]
    public void TestStore_IgnoresADamagedFileAndCanSaveAgain()
    {
        var directory = TestPaths.CreateTempDirectory("model-tests");
        try
        {
            var path = Path.Join(directory, "model-tests.json");
            File.WriteAllText(path, "{ not json");
            var store = new LocalModelTestStore(path);
            Assert.Null(store.Get("small"));
            var measured = new LocalModelTestMeasurement(7.5, 0.2, TranscriptionAccelerationBackend.Vulkan, "Radeon");
            store.Save("small", measured);
            Assert.Equal(measured, new LocalModelTestStore(path).Get("small"));
        }
        finally { TestPaths.DeleteDirectory(directory); }
    }

    [Fact]
    public async Task RawVulkanTestDoesNotRequireOptionalCudaFiles()
    {
        var local = new DownloadableEngine { ProvisionsCudaRuntimeOnDemand = true, HardwareSelection = new HardwareProbe() };
        local.Downloaded.Add("small");
        var started = new List<TranscriptionAccelerationPreference>();
        await using var isolated = new IsolatedTranscriptionEngine(local, (preference, _, _) =>
        {
            started.Add(preference);
            return Task.FromResult<ITranscriptionWorkerConnection>(new TestWorker());
        }, (_, _) => { });
        using var context = new CardsTestContext(new AppSettings { LocalModelAcceleration = "vulkan" }, isolated);
        var result = await context.Models.TestModelAsync(context.Card("small").ModelId, CancellationToken.None);
        Assert.Equal("He bent his face over her hair.", result.Transcription.Text);
        Assert.Contains(TranscriptionAccelerationPreference.Vulkan, started);
        Assert.Equal(0, local.CudaPrepareCalls);
        Assert.False(local.IsCudaRuntimeProvisioned);
    }

    [Fact]
    public async Task RawTest_LegacyAutoCpuProviderDoesNotProbeOrRequestCuda()
    {
        var local = new DownloadableEngine
        {
            SupportedAccelerationBackends = [TranscriptionAccelerationBackend.Cpu, TranscriptionAccelerationBackend.Vulkan],
        };
        local.Downloaded.Add("small");
        TranscriptionAccelerationPreference? started = null;
        await using var isolated = new IsolatedTranscriptionEngine(local,
            (preference, _, _) =>
            {
                started = preference;
                return Task.FromResult<ITranscriptionWorkerConnection>(new TestWorker());
            }, (_, _) => { });
        using var context = new CardsTestContext(isolated);
        context.Models.CudaRuntimePreflight = () => throw new InvalidOperationException("Must not probe CUDA for this provider");
        var card = context.Card("small");
        await context.Sut.TestLocalModelCommand.ExecuteAsync(card);
        Assert.Equal(TranscriptionAccelerationPreference.Cpu, started);
        Assert.Equal("He bent his face over her hair.", card.TestTranscript);
    }

    [Fact]
    public async Task RawTest_RefusesBusyLeaseAndRecordingAndCancelsWhenRecordingStarts()
    {
        var local = new DownloadableEngine();
        local.Downloaded.UnionWith(["small", "large"]);
        var worker = new TestWorker { Wait = new TaskCompletionSource() };
        await using var isolated = new IsolatedTranscriptionEngine(local,
            (_, _, _) => Task.FromResult<ITranscriptionWorkerConnection>(worker), (_, _) => { });
        using var context = new CardsTestContext(isolated);
        var card = context.Card("large");
        var liveModelId = context.Card("small").ModelId;
        await context.Models.LoadModelAsync(liveModelId);
        await using (var lease = await context.Models.TryAcquireTranscriptionAsync(liveModelId))
        {
            Assert.NotNull(lease);
            await Assert.ThrowsAsync<InvalidOperationException>(() => context.Models.TestModelAsync(card.ModelId, CancellationToken.None));
        }
        context.Sut.IsRecording = true;
        Assert.False(card.CanTest);
        context.Sut.IsRecording = false;
        var task = context.Sut.TestLocalModelCommand.ExecuteAsync(card);
        await worker.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(card.IsTesting);
        Assert.False(context.Sut.CanChangeModelStorage);
        context.Sut.LocalModelSearch = "no match";
        Assert.True(card.IsListed);
        context.Sut.IsRecording = true;
        await task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(card.IsTesting);
        Assert.Empty(card.TestTranscript);
        Assert.True(worker.Disposed);
    }

    [Fact]
    public void RawTest_IsUnavailableForUnisolatedOrNonEnglishModels()
    {
        var local = new DownloadableEngine();
        local.Downloaded.Add("small");
        using var context = new CardsTestContext(local);
        Assert.False(context.Card("small").CanTest);
        Assert.False(context.Models.SupportsRawModelTest(context.Card("small").ModelId));
    }

    [Fact]
    public async Task Link_ShowsExternalOwnershipAndUnlinkWithoutSelectingOrSaving()
    {
        var local = new DownloadableEngine();
        var linking = new ModelLinkProbe(local);
        local.ModelLinking = linking;
        using var context = new CardsTestContext(local);
        var card = context.Card("large");
        context.Settings.Invocations.Clear();
        Assert.True(card is { ShowLink: true, CanLink: true });
        await context.Sut.LinkLocalModelAsync(card, "/public/model.gguf");
        Assert.Equal("/public/model.gguf", card.LinkedPath);
        Assert.Equal(Loc.Instance["Dictation.ModelUnlink"], card.RemoveText);
        Assert.True(card.ShowRemove);
        Assert.False(card.ShowLink);
        Assert.Equal(0, local.LoadCount);
        Assert.Null(context.Sut.SelectedModel);
        Assert.Null(context.Settings.Object.Current.SelectedModelId);
        context.Settings.Verify(s => s.Update(It.IsAny<Func<AppSettings, AppSettings>>()), Times.Never);
        await context.Sut.DeleteLocalModelAsync(card);
        Assert.Null(card.LinkedPath);
        Assert.Equal(1, linking.Unlinks);
    }

    [Fact]
    public async Task Link_MissingSourceStillShowsUnlinkForANonRecommendedModel()
    {
        var local = new DownloadableEngine();
        local.ModelLinking = new ModelLinkProbe(local);
        using var context = new CardsTestContext(local);
        var card = context.Card("medium");
        await context.Sut.LinkLocalModelAsync(card, "/public/removed.gguf");
        local.Downloaded.Remove("medium");
        context.NotifyPluginStateChanged();
        await context.WaitUntilAsync(() => !context.Card("medium").ShowUse);
        card = context.Card("medium");
        Assert.True(card.IsListed);
        Assert.True(card.ShowRemove);
        Assert.Equal(Loc.Instance["Dictation.ModelUnlink"], card.RemoveText);
    }

    [Fact]
    public async Task Link_FailureAndCancellationNeverMakeAFileReadyOrHideTheBusyCard()
    {
        var local = new DownloadableEngine();
        var linking = new ModelLinkProbe(local) { Wait = new TaskCompletionSource() };
        local.ModelLinking = linking;
        using var context = new CardsTestContext(local);
        var card = context.Card("medium");
        Assert.False(card.IsListed);
        var running = context.Sut.LinkLocalModelAsync(card, "/public/model.gguf");
        await linking.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(card.IsLinking);
        Assert.True(card.IsListed);
        Assert.False(context.Sut.CanChangeModelStorage);
        context.Sut.CancelLocalModelLinkCommand.Execute(null);
        await running;
        Assert.False(card.IsLinking);
        Assert.False(card.ShowRemove);
        Assert.Null(card.LinkedPath);
        linking.Fault = new InvalidDataException("unexpected file size");
        await context.Sut.LinkLocalModelAsync(card, "/public/wrong.gguf");
        Assert.Contains("unexpected file size", card.LinkStatusText, StringComparison.Ordinal);
        Assert.False(card.ShowRemove);
        context.Sut.IsRecording = true;
        Assert.False(card.CanLink);
    }

    private sealed class ModelLinkProbe(DownloadableEngine engine) : ITranscriptionModelLinking
    {
        private readonly Dictionary<string, string> _paths = [];
        public TaskCompletionSource? Wait { get; init; }
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Unlinks { get; private set; }
        public Exception? Fault { get; set; }
        public string? GetLinkedModelPath(string modelId) => _paths.GetValueOrDefault(modelId);
        public async Task LinkModelAsync(string modelId, string sourcePath, CancellationToken ct)
        {
            if (Fault is not null) throw Fault;
            Entered.TrySetResult();
            if (Wait is not null) await Wait.Task.WaitAsync(ct);
            _paths[modelId] = sourcePath;
            engine.Downloaded.Add(modelId);
        }
        public void Unlink(string modelId) { if (_paths.Remove(modelId)) Unlinks++; }
    }

    private sealed class TestWorker : ITranscriptionWorkerConnection
    {
        public TranscriptionAccelerationPreference Acceleration => TranscriptionAccelerationPreference.Cpu;
        public int ProcessId => 1234;
        public string? AssetDirectory => null;
        public IReadOnlyList<string> Capabilities => [TranscriptionWorkerCapabilities.HardwareSelection];
        public bool IsAlive => !Disposed;
        public bool Disposed { get; private set; }
        public TaskCompletionSource? Wait { get; init; }
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TranscriptionWorkerMessage? Request { get; private set; }
        public byte[]? Audio { get; private set; }
        public TranscriptionWorkerState? State { get; private set; }
        public async Task<TranscriptionWorkerMessage> SendAsync(TranscriptionWorkerMessage request, ReadOnlyMemory<byte> payload, CancellationToken ct, IProgress<double>? progress = null)
        {
            if (request.Command == TranscriptionWorkerCommands.DiscoverDevices) return new() { Devices = HardwareProbe.Devices.ToArray() };
            State = new(request.ModelId, request.ModelId, new(TranscriptionAccelerationBackend.Cpu, "CPU")
            { IsModelLoaded = true, ActiveDevice = TranscriptionHardwareSelector.CpuDevice });
            if (request.Command != TranscriptionWorkerCommands.Transcribe) return new() { State = State };
            Request = request;
            Audio = payload.ToArray();
            Entered.TrySetResult();
            if (Wait is not null) await Wait.Task.WaitAsync(ct);
            return new() { State = State, Result = new("He bent his face over her hair.", "en", 1, null, null, null) };
        }
        public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
    }

    private sealed class HardwareProbe : ITranscriptionHardwareSelection
    {
        public static IReadOnlyList<TranscriptionDevice> Devices { get; } =
        [
            new(TranscriptionAccelerationBackend.Cpu, "cpu", "CPU", TranscriptionDeviceKind.Cpu),
            new(TranscriptionAccelerationBackend.Vulkan, "pci:gpu", "Native GPU", TranscriptionDeviceKind.IntegratedGpu),
            new(TranscriptionAccelerationBackend.Vulkan, "software", "llvmpipe", TranscriptionDeviceKind.SoftwareGpu),
            new(TranscriptionAccelerationBackend.NvidiaCuda, "unsupported", "CUDA", TranscriptionDeviceKind.DiscreteGpu),
        ];
        public int Calls { get; private set; }
        public Exception? Fault { get; init; }
        public TaskCompletionSource<IReadOnlyList<TranscriptionDevice>>? Gate { get; init; }
        public Task<IReadOnlyList<TranscriptionDevice>> DiscoverDevicesAsync(string modelId, CancellationToken ct)
        {
            Calls++;
            if (Fault is not null) { throw Fault; }
            return Gate?.Task ?? Task.FromResult(Devices);
        }
        public void ConfigureHardware(TranscriptionHardwareRequest request) { }
    }

    [Fact]
    public async Task DefaultSavedUnderAFormerId_ShowsTheCurrentModelActiveWithoutSavingOrLoadingIt()
    {
        var local = new DownloadableEngine();
        local.Downloaded.Add("small");
        using var context = new CardsTestContext(FormerSmall, local);
        var small = context.Card("small");

        Assert.Equal(small.ModelId, context.Sut.SelectedModel?.ModelId);
        Assert.Equal("Local engine", context.Sut.EngineName);
        Assert.Equal(Loc.Instance["Dictation.StatusReady"], context.Sut.ModelStatusText);
        Assert.True(small.IsActive);
        Assert.Equal(Loc.Instance["Dictation.ModelCardActive"], small.BadgeText);
        Assert.False(small.CanUse);

        await Task.Delay(TimeSpan.FromMilliseconds(50));
        Assert.Equal(FormerSmall, context.Settings.Object.Current.SelectedModelId);
        Assert.Equal(0, local.LoadCount);
    }

    [Fact]
    public async Task ModelRenamedWhileShown_StaysSelectedAfterTheListRefresh()
    {
        var local = new DownloadableEngine { TranscriptionModels = [new PluginModelInfo("small-v1", "Small")] };
        local.Downloaded.UnionWith(["small-v1", "small"]);
        using var context = new CardsTestContext(FormerSmall, local);
        Assert.Equal(FormerSmall, context.Sut.SelectedModel?.ModelId);

        local.TranscriptionModels = [new PluginModelInfo("small", "Small") { FormerIds = ["small-v1"] }];
        await RefreshModelListAsync(context);

        Assert.Equal(context.Card("small").ModelId, context.Sut.SelectedModel?.ModelId);
        Assert.True(context.Card("small").IsActive);
    }

    // A language change rebuilds the model list in the background.
    private static async Task RefreshModelListAsync(CardsTestContext context)
    {
        var language = Loc.Instance.CurrentLanguage;
        try
        {
            Loc.Instance.CurrentLanguage = language == "de" ? "en" : "de";
        }
        finally
        {
            Loc.Instance.CurrentLanguage = language;
        }

        await context.WaitUntilAsync(() =>
            context.Sut.LocalModelCards.Any(card => card.ModelId.EndsWith(":small", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Remove_OfADefaultSavedUnderAFormerId_ClearsTheSelection()
    {
        var local = new DownloadableEngine();
        local.Downloaded.Add("small");
        using var context = new CardsTestContext(FormerSmall, local);

        await context.Sut.DeleteLocalModelAsync(context.Card("small"));

        Assert.DoesNotContain("small", local.Downloaded);
        Assert.Null(context.Settings.Object.Current.SelectedModelId);
        Assert.Null(context.Sut.SelectedModel);
    }

    private const string FormerSmall = "plugin:com.test.local:small-v1";

    private sealed class CardsTestContext : IDisposable
    {
        private readonly ConcurrentQueue<Action> _pending = new();
        private readonly AudioRecordingService _audio;
        private readonly PluginManager _pluginManager;

        public CardsTestContext(params ITranscriptionEngineRole[] engines)
            : this(AppSettings.Default with { SelectedModelId = null }, engines) { }

        public CardsTestContext(string? savedModelId, params ITranscriptionEngineRole[] engines)
            : this(AppSettings.Default with { SelectedModelId = savedModelId }, engines) { }

        public CardsTestContext(AppSettings settings, params ITranscriptionEngineRole[] engines)
            : this(settings, null, null, engines) { }

        public CardsTestContext(AppSettings settings, bool? hasVulkanGpu, LocalModelTestStore? tests, params ITranscriptionEngineRole[] engines)
        {
            Settings = TestPluginManagerFactory.CreateSettings(settings);
            _pluginManager = TestPluginManagerFactory.Create();
            PluginManagerTestAccess.SetTranscriptionEngines(_pluginManager, engines);
            var commands = Commands = new SystemCommandAvailabilityService(new FakeProcessRunner());
            if (hasVulkanGpu is { } vulkan) commands.SetVulkanGpuForTest(vulkan);
            Models = new ModelManagerService(_pluginManager, Settings.Object, commands)
            {
                CudaRuntimePreflight = () => (false, "CUDA not available in test"),
            };
            var devices = new FakeAudioDeviceEnumerator(new FakeDevice(0, "Default Mic", 1, isDefault: true));
            _audio = new AudioRecordingService(
                devices.GetDevices, static _ => { }, static () => 0, static () => { },
                postToUiThread: static _ => { });
            // ReSharper disable once InconsistentNaming -- "a11y" is the standard numeronym for accessibility.
            var a11yBus = new Mock<IAccessibilityBusActivation>();
            a11yBus.Setup(bus => bus.IsActivatedAsync(It.IsAny<CancellationToken>())).ReturnsAsync(false);
            Sut = new DictationSectionViewModel(
                (DictationOrchestrator)RuntimeHelpers.GetUninitializedObject(typeof(DictationOrchestrator)),
                Models,
                _audio,
                Settings.Object,
                _pluginManager,
                commands,
                new CudaLibraryPathSetupService(
                    new TypeWhisper.Linux.Services.ManagedArtifacts.ManagedFileTransaction(),
                    () => "", () => null, () => null, () => "/usr/local/cuda/lib64"),
                a11yBus.Object,
                devices.GetDevices,
                dispatchNotification: _pending.Enqueue,
                modelTests: tests);
        }

        /// <summary>Delivers the change notice the app sends when a model's status moves.</summary>
        public void Refresh()
        {
            NotifyPluginStateChanged();
            while (_pending.TryDequeue(out var job)) job();
        }

        public SystemCommandAvailabilityService Commands { get; }
        public DictationSectionViewModel Sut { get; }
        public ModelManagerService Models { get; }
        public Mock<ISettingsService> Settings { get; }

        public void NotifyPluginStateChanged() =>
            ((EventHandler?)typeof(PluginManager).GetField("PluginStateChanged", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .GetValue(_pluginManager))?.Invoke(_pluginManager, EventArgs.Empty);

        public LocalModelCard Card(string modelId) =>
            Sut.LocalModelCards.Single(card => card.ModelId.EndsWith(":" + modelId, StringComparison.Ordinal));

        /// <summary>Runs like a click: what the view model awaits here resumes only in <see cref="WaitUntilAsync" />.</summary>
        public void OnUi(Action action)
        {
            var previous = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(new QueueContext(_pending));
            try
            {
                action();
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previous);
            }
        }

        public async Task OnUiAsync(Func<Task> action)
        {
            var task = Task.CompletedTask;
            OnUi(() => task = action());
            await WaitUntilAsync(() => task.IsCompleted);
            await task;
        }

        public async Task WaitUntilAsync(Func<bool> predicate)
        {
            for (var attempt = 0; attempt < 500; attempt++)
            {
                var reached = false;
                OnUi(() =>
                {
                    while (_pending.TryDequeue(out var job))
                    {
                        job();
                    }

                    reached = predicate();
                });
                if (reached)
                {
                    return;
                }

                await Task.Delay(10);
            }

            Assert.True(predicate(), "Condition was not reached before the test deadline.");
        }

        public void Dispose()
        {
            _audio.Dispose();
            Models.Dispose();
            _pluginManager.Dispose();
        }
    }

    [Fact]
    public async Task NativeCudaPreparationDoesNotChangeTheRequestedModeAndCanBeCanceled()
    {
        var engine = new DownloadableEngine { HardwareSelection = new HardwareProbe(), ProvisionsCudaRuntimeOnDemand = true };
        using var context = new CardsTestContext(new AppSettings
        {
            SelectedModelId = "plugin:com.test.local:small", LocalModelAcceleration = AppSettings.LocalModelAccelerationCpu,
        }, engine);
        await context.WaitUntilAsync(() => context.Sut.SelectedModel is not null);
        var mode = context.Sut.LocalModelAcceleration;
        context.Settings.Invocations.Clear();
        Assert.Equal(0, engine.CudaPrepareCalls);
        await context.Sut.DownloadCudaRuntimeCommand.ExecuteAsync(null);
        Assert.Equal(1, engine.CudaPrepareCalls);
        Assert.Equal(mode, context.Sut.LocalModelAcceleration);
        context.Settings.Verify(value => value.Update(It.IsAny<Func<AppSettings, AppSettings>>()), Times.Never);
        Assert.DoesNotContain("restart", context.Sut.CudaSetupStatus, StringComparison.OrdinalIgnoreCase);

        engine.CudaPreparation = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var running = context.Sut.DownloadCudaRuntimeCommand.ExecuteAsync(null);
        await context.WaitUntilAsync(() => engine.CudaPrepareCalls == 2);
        Assert.False(context.Sut.CanChangeModelStorage);
        context.Sut.CancelCudaRuntimeDownloadCommand.Execute(null);
        await running.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(context.Sut.IsDownloadingCudaRuntime);
        Assert.Equal(mode, context.Sut.LocalModelAcceleration);
        Assert.Contains("cancel", context.Sut.CudaSetupStatus, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class QueueContext(ConcurrentQueue<Action> queue) : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => queue.Enqueue(() => d(state));
    }

    private sealed class DownloadableEngine : ITranscriptionEngineRole
    {
        public HashSet<string> Downloaded { get; } = [];
        public TaskCompletionSource? DownloadGate { get; init; }
        public TaskCompletionSource DownloadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public IProgress<double>? LastProgress { get; private set; }
        public int LoadCount { get; private set; }

        public string PluginId => "com.test.local";
        public string ProviderId => "local";
        public string ProviderDisplayName => "Local engine";
        public bool IsConfigured => true;
        public bool SupportsModelDownload => true;
        public ITranscriptionModelLinking? ModelLinking { get; set; }
        public Task ClearCudaRuntimeAsync(CancellationToken ct) => Task.CompletedTask;
        public bool SupportsTranslation => false;
        public bool ProvisionsCudaRuntimeOnDemand { get; init; }
        public bool IsCudaRuntimeProvisioned { get; set; }
        public int CudaPrepareCalls { get; private set; }
        public TaskCompletionSource? CudaPreparation { get; set; }
        public async Task EnsureCudaRuntimeReadyAsync(IProgress<double>? progress, CancellationToken ct)
        {
            CudaPrepareCalls++;
            if (CudaPreparation is not null) await CudaPreparation.Task.WaitAsync(ct);
            GpuFilesMissing = false;
            IsCudaRuntimeProvisioned = true;
        }
        public string? SelectedModelId { get; private set; }

        public IReadOnlyList<PluginModelInfo> TranscriptionModels { get; set; } =
        [
            new("small", "Small") { SizeDescription = "~200 MB", Languages = ["en"], SupportsStreaming = false, FormerIds = ["small-v1"] },
            new("large", "Large") { IsRecommended = true, Languages = ["en", "de"], SupportsStreaming = true },
            new("medium", "Medium"),
        ];

        public TranscriptionAccelerationPreference AccelerationPreference { get; private set; } = TranscriptionAccelerationPreference.Cpu;
        public void SetAccelerationPreference(TranscriptionAccelerationPreference preference) => AccelerationPreference = preference;
        public bool StorageUnavailable { get; init; }
        public ITranscriptionHardwareSelection? HardwareSelection { get; init; }
        public TranscriptionAccelerationStatus AccelerationStatus { get; set; } = new(TranscriptionAccelerationBackend.Cpu, "CPU") { IsModelLoaded = false };

        public bool IsModelDownloaded(string modelId)
        {
            if (StorageUnavailable)
            {
                throw new IOException("The model folder is not available.");
            }

            lock (Downloaded)
            {
                return Downloaded.Contains(modelId);
            }
        }

        public async Task DownloadModelAsync(string modelId, IProgress<double>? progress, CancellationToken ct)
        {
            LastProgress = progress;
            DownloadStarted.TrySetResult();
            if (DownloadGate is not null)
            {
                await DownloadGate.Task.WaitAsync(ct);
            }

            lock (Downloaded)
            {
                Downloaded.Add(modelId);
            }
        }

        public bool GpuFilesMissing { get; set; }

        public IReadOnlyList<TranscriptionAccelerationBackend> SupportedAccelerationBackends { get; init; } =
        [
            TranscriptionAccelerationBackend.Cpu, TranscriptionAccelerationBackend.NvidiaCuda,
            TranscriptionAccelerationBackend.Vulkan,
        ];

        public bool NeedsAccelerationDownload(string modelId, TranscriptionAccelerationPreference preference) =>
            GpuFilesMissing;

        public async Task DownloadAccelerationFilesAsync(
            string modelId, TranscriptionAccelerationPreference preference, IProgress<double>? progress, CancellationToken ct)
        {
            DownloadStarted.TrySetResult();
            await DownloadGate!.Task.WaitAsync(ct);
            GpuFilesMissing = false;
        }

        public bool DenyDelete { get; init; }

        public Task DeleteModelAsync(string modelId, CancellationToken ct)
        {
            if (DenyDelete)
                throw new UnauthorizedAccessException("Read-only folder");

            lock (Downloaded)
            {
                Downloaded.Remove(modelId);
                (ModelLinking as ModelLinkProbe)?.Unlink(modelId);
            }

            return Task.CompletedTask;
        }

        public Task LoadModelAsync(string modelId, CancellationToken ct)
        {
            LoadCount++;
            SelectedModelId = modelId;
            return Task.CompletedTask;
        }

        public void SelectModel(string modelId) => SelectedModelId = modelId;

        public Task UnloadModelAsync() => Task.CompletedTask;

        public Task<PluginTranscriptionResult> TranscribeAsync(
            byte[] wavAudio, string? language, bool translate, string? prompt, CancellationToken ct) =>
            Task.FromResult(new PluginTranscriptionResult("raw", language, 7.5));
    }

    private sealed class CloudEngine : ITranscriptionEngineRole
    {
        public string PluginId => "com.test.cloud";
        public string ProviderId => "cloud";
        public string ProviderDisplayName => "Cloud engine";
        public bool IsConfigured => true;
        public bool SupportsTranslation => false;
        public string? SelectedModelId => null;
        public IReadOnlyList<PluginModelInfo> TranscriptionModels { get; } = [new("cloud-1", "Cloud one")];

        public void SelectModel(string modelId) { }

        public Task<PluginTranscriptionResult> TranscribeAsync(
            byte[] wavAudio, string? language, bool translate, string? prompt, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
