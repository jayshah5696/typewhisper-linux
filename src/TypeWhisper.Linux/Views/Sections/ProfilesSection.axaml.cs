using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Microsoft.Extensions.DependencyInjection;
using TypeWhisper.Linux.Services;
using TypeWhisper.Linux.Services.Localization;
using TypeWhisper.Linux.ViewModels.Sections;

namespace TypeWhisper.Linux.Views.Sections;

public partial class ProfilesSection : UserControl
{
    public ProfilesSection()
    {
        InitializeComponent();
        AttachedToVisualTree += (_, _) =>
            (DataContext as ProfilesSectionViewModel)?.ActivateLiveContext();
        DetachedFromVisualTree += (_, _) =>
            (DataContext as ProfilesSectionViewModel)?.DeactivateLiveContext();
    }

    // Re-poll providers for current models whenever the per-profile model
    // dropdown opens, so newly added models appear without a manual "Validate".
    private void OnModelDropDownOpened(object? sender, EventArgs e)
    {
        if (DataContext is ProfilesSectionViewModel viewModel)
        {
            _ = viewModel.RefreshProviderModelsAsync();
        }
    }

    private void OnProcessNameKeyDown(object? sender, KeyEventArgs e)
    {
        // Commit the typed process name as a chip when the user presses Enter,
        // matching the UX convention of chip-style tag inputs.
        if (e.Key != Key.Enter || DataContext is not ProfilesSectionViewModel viewModel)
        {
            return;
        }

        if (viewModel.AddProcessNameChipCommand.CanExecute(null))
        {
            viewModel.AddProcessNameChipCommand.Execute(null);
        }

        e.Handled = true;
    }

    private void OnUrlPatternKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || DataContext is not ProfilesSectionViewModel viewModel)
        {
            return;
        }

        if (viewModel.AddUrlPatternChipCommand.CanExecute(null))
        {
            viewModel.AddUrlPatternChipCommand.Execute(null);
        }

        e.Handled = true;
    }
}
