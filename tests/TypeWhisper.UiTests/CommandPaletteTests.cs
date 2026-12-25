using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using TypeWhisper.Linux;
using TypeWhisper.Linux.Services;
using TypeWhisper.Linux.Services.Localization;
using TypeWhisper.Linux.ViewModels;
using Xunit;

namespace TypeWhisper.UiTests;

[Collection("ui")]
public sealed class CommandPaletteTests(UiSession ui)
{
    [Fact]
    public async Task EverySetting_CanBeFoundByNameAndIsFocusedOnItsPage()
    {
        var missing = await ui.Session.Dispatch(() =>
        {
            var viewModel = ui.Services.GetRequiredService<MainWindowViewModel>();
            var window = new MainWindow(viewModel) { Width = 1200, Height = 780 };
            window.Show();
            var problems = new List<string>();
            try
            {
                foreach (var (labelKey, section) in SettingsCatalog.All)
                {
                    var label = Loc.Instance[labelKey];
                    MainWindowRenderTests.Settle();
                    window.KeyPressQwerty(PhysicalKey.K, RawInputModifiers.Control);
                    MainWindowRenderTests.Settle();
                    window.KeyTextInput(label);
                    MainWindowRenderTests.Settle();
                    // Other pages can have a setting with the same name; choose this one as a person would.
                    var page = viewModel.NavItems.First(item => item.Content.GetType() == section).Label;
                    for (var i = 0; i < viewModel.Palette.Results.Count
                        && (viewModel.Palette.SelectedEntry?.Title != label || viewModel.Palette.SelectedEntry.Detail != page); i++)
                    {
                        window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
                    }

                    window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                    MainWindowRenderTests.Settle();

                    var focused = window.FocusManager?.GetFocusedElement() as Control;
                    var setting = window.GetLogicalDescendants().OfType<Control>()
                        .FirstOrDefault(control => (control.Focusable || control is Expander) && AutomationProperties.GetName(control) == label);
                    var usable = setting is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true };
                    // A setting that another one hides or disables leads to that other one instead.
                    // A group is taller than the window once open; its header is what must be seen.
                    var shown = setting is { IsEffectivelyVisible: true } and not Expander ? setting : focused;
                    var position = shown?.TranslatePoint(new Point(0, shown.Bounds.Height / 2), window);
                    if (viewModel.Palette.IsOpen) problems.Add($"{labelKey}: palette stayed open");
                    else if (viewModel.SelectedItem?.Content.GetType() != section) problems.Add($"{labelKey}: wrong page");
                    else if (setting is null) problems.Add($"{labelKey}: not on the page");
                    // A number box hands focus to its inner text field.
                    else if (usable && focused != setting && focused?.GetVisualAncestors().Contains(setting) != true) problems.Add($"{labelKey}: focus is on {focused}");
                    else if (position is not { Y: > 0 and < 780 }) problems.Add($"{labelKey}: not in view");
                }
            }
            finally
            {
                window.Close();
            }

            return problems;
        }, CancellationToken.None);

        Assert.True(missing.Count == 0, string.Join('\n', missing));
    }
}
