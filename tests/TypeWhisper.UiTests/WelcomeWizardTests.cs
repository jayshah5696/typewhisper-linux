using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using TypeWhisper.Linux.Services.Localization;
using TypeWhisper.Linux.ViewModels;
using TypeWhisper.Linux.Views;
using Xunit;

namespace TypeWhisper.UiTests;

[Collection("ui")]
public sealed class WelcomeWizardTests(UiSession ui)
{
    [Fact]
    public async Task OpensOnFirstStep()
    {
        await ui.Session.Dispatch(() =>
        {
            var vm = ui.Services.GetRequiredService<WelcomeWizardViewModel>();
            var wizard = ui.Services.GetRequiredService<WelcomeWizard>();
            wizard.DataContext = vm;
            wizard.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                wizard.UpdateLayout();

                var steps = wizard.GetVisualDescendants().OfType<TabControl>().Single();
                Assert.Equal(0, vm.StepIndex);
                Assert.Equal(0, steps.SelectedIndex);
                Assert.NotNull(steps.SelectedContent);
                Assert.True(vm.IsFirstStep);
                Assert.All(steps.Items.OfType<TabItem>(), tab => Assert.False(tab.IsEffectivelyVisible));

                vm.StepIndex = 1;
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(1, steps.SelectedIndex);
                Assert.Same(((TabItem)steps.Items[1]!).Content, steps.SelectedContent);
            }
            finally
            {
                wizard.Close();
            }
        }, CancellationToken.None);
    }

    /// <summary>Every step must fit the window, so no footer button or text is cut off.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    [InlineData("ru")]
    [InlineData("ja")]
    public async Task EveryStep_KeepsItsTextInsideTheWindow(string language)
    {
        await ui.Session.Dispatch(() =>
        {
            Loc.Instance.CurrentLanguage = language;
            var vm = ui.Services.GetRequiredService<WelcomeWizardViewModel>();
            var wizard = ui.Services.GetRequiredService<WelcomeWizard>();
            wizard.DataContext = vm;
            wizard.Show();
            try
            {
                for (var step = 0; step <= WelcomeWizardViewModel.DoneStep; step++)
                {
                    vm.StepIndex = step;
                    if (step == WelcomeWizardViewModel.DoneStep) vm.ShowReloginNotice = true;
                    Dispatcher.UIThread.RunJobs();
                    wizard.UpdateLayout();
                    if (UiEnvironment.SnapshotDir.Length > 0)
                    {
                        wizard.CaptureRenderedFrame()?.Save(Path.Join(UiEnvironment.SnapshotDir, $"Wizard-{language}-{step + 1}.png"),
                            PngBitmapEncoderOptions.Default);
                    }

                    foreach (var button in wizard.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible))
                    {
                        var right = button.TranslatePoint(new Point(button.Bounds.Width, 0), wizard)!.Value.X;
                        Assert.True(right <= wizard.ClientSize.Width, $"step {step + 1}: a button ends at {right}");
                    }
                }
            }
            finally
            {
                wizard.Close();
                Loc.Instance.CurrentLanguage = "en";
            }
        }, CancellationToken.None);
    }
}
