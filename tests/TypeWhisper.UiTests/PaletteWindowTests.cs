using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using TypeWhisper.Core.Models;
using TypeWhisper.Linux.Services;
using TypeWhisper.Linux.Services.Localization;
using TypeWhisper.Linux.ViewModels;
using TypeWhisper.Linux.Views;
using Xunit;

namespace TypeWhisper.UiTests;

[Collection("ui")]
public sealed class PaletteWindowTests(UiSession ui)
{
    private static readonly PromptAction[] s_actions =
    [
        new() { Id = "a", Name = "Translate to English", SystemPrompt = "Translate", Icon = "🌐" },
        new() { Id = "b", Name = "Reply", SystemPrompt = "Reply", Icon = "💬" },
    ];

    [Fact]
    public Task Typed_instruction_runs_once_and_enter_replaces_after_the_preview() => WithPrompts(async (window, picked) =>
    {
        window.KeyTextInput("make it rhyme");
        Dispatcher.UIThread.RunJobs();
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);

        Assert.Equal(PromptPaletteChoices.OneOffId, (await picked)?.Id);
        window.UpdateResult("Roses are");
        Assert.True(window.IsVisible);

        var review = window.ReviewAsync("Roses are red");
        Dispatcher.UIThread.RunJobs();
        Assert.False(review.IsCompleted);
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);

        Assert.Equal(PromptResultChoice.Replace, await review);
    });

    [Fact]
    public Task Without_a_saved_prompt_it_waits_for_a_typed_instruction() => WithPrompts(async (window, picked) =>
    {
        window.SetActions([]);
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Assert.False(picked.IsCompleted);

        window.KeyTextInput("make it rhyme");
        Dispatcher.UIThread.RunJobs();
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);

        Assert.Equal(PromptPaletteChoices.OneOffId, (await picked)?.Id);
    });

    [Fact]
    public Task Escape_during_the_preview_discards_the_result() => WithPrompts(async (window, picked) =>
    {
        using var run = new CancellationTokenSource();
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Assert.Equal("a", (await picked)?.Id);
        window.AttachRunCancellation(run);
        var review = window.ReviewAsync("Result");
        Dispatcher.UIThread.RunJobs();

        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);

        Assert.Equal(PromptResultChoice.Discard, await review);
        Assert.True(run.IsCancellationRequested);
        Assert.False(window.IsVisible);
    });

    [Theory]
    [InlineData("", "text two")]
    [InlineData("text", null)]
    public async Task A_digit_inserts_a_recent_entry_only_before_a_search(string search, string? expected)
    {
        await ui.Session.Dispatch(async () =>
        {
            string? inserted = null;
            var window = new RecentTranscriptionsPaletteWindow(
                new RecentTranscriptionsPaletteViewModel(Entries(3), item => inserted = item.FinalText));
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                window.KeyTextInput(search);
                window.KeyPressQwerty(PhysicalKey.Digit2, RawInputModifiers.None);
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(TimeSpan.FromMilliseconds(50));
                Dispatcher.UIThread.RunJobs();

                Assert.Equal(expected, inserted);
                Assert.Equal(expected is null, window.IsVisible);
            }
            finally
            {
                window.Close();
            }

            return true;
        }, CancellationToken.None);
    }

    /// <summary>At least eight entries must be readable without scrolling, in every language and theme.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    [InlineData("ru")]
    [InlineData("ja")]
    public async Task Palettes_render(string language)
    {
        await ui.Session.Dispatch(async () =>
        {
            var previous = Loc.Instance.CurrentLanguage;
            Loc.Instance.CurrentLanguage = language;
            try
            {
                foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
                {
                    Application.Current!.RequestedThemeVariant = theme;
                    var recents = new RecentTranscriptionsPaletteWindow(
                        new RecentTranscriptionsPaletteViewModel(Entries(12), _ => { }));
                    recents.Show();
                    Dispatcher.UIThread.RunJobs();
                    var list = recents.FindControl<ListBox>("EntriesList")!;
                    var eighth = list.ContainerFromIndex(7);
                    Assert.NotNull(eighth);
                    Assert.True(eighth.Bounds.Bottom <= list.Bounds.Height, $"{eighth.Bounds.Bottom} > {list.Bounds.Height}");
                    Save(recents, $"Recents-{language}-{theme}");
                    recents.FindControl<Expander>("Details")!.IsExpanded = true;
                    Save(recents, $"Recents-{language}-{theme}-details");
                    recents.Close();

                    var prompts = OpenPrompts(out var picked);
                    Save(prompts, $"PromptPalette-{language}-{theme}");
                    prompts.KeyTextInput("make it rhyme");
                    Save(prompts, $"PromptPalette-{language}-{theme}-typed");
                    prompts.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                    await picked;
                    prompts.UpdateResult("Roses are");
                    Save(prompts, $"PromptPalette-{language}-{theme}-running");
                    _ = prompts.ReviewAsync("Roses are red, violets are blue.\nThis text was rewritten.");
                    Save(prompts, $"PromptPalette-{language}-{theme}-review");
                    prompts.Close();
                }
            }
            finally
            {
                Loc.Instance.CurrentLanguage = previous;
                Application.Current!.RequestedThemeVariant = ThemeVariant.Default;
            }

            return true;
        }, CancellationToken.None);
    }

    private Task<bool> WithPrompts(Func<PromptPaletteWindow, Task<PromptAction?>, Task> test) =>
        ui.Session.Dispatch(async () =>
        {
            var window = OpenPrompts(out var picked);
            try
            {
                await test(window, picked);
            }
            finally
            {
                window.Close();
            }

            return true;
        }, CancellationToken.None);

    private static PromptPaletteWindow OpenPrompts(out Task<PromptAction?> picked)
    {
        var window = new PromptPaletteWindow { SourceText = "The text that was\nselected in the other app." };
        window.SetActions(s_actions);
        picked = window.ShowAndWaitAsync();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static RecentTranscriptionEntry[] Entries(int count) =>
    [
        .. Enumerable.Range(1, count).Select(index => new RecentTranscriptionEntry(
            $"{index}", index == 2 ? "text two" : $"A longer text number {index} that goes on past the end of the line in this list",
            DateTime.UtcNow.AddMinutes(-index), "Editor", "code", RecentTranscriptionSource.Session)),
    ];

    private static void Save(Window window, string name)
    {
        Dispatcher.UIThread.RunJobs();
        if (UiEnvironment.SnapshotDir.Length > 0)
        {
            window.CaptureRenderedFrame()?.Save(Path.Join(UiEnvironment.SnapshotDir, name + ".png"), PngBitmapEncoderOptions.Default);
        }
    }
}
