using Avalonia;
using Avalonia.Animation;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TypeWhisper.Linux.ViewModels;

namespace TypeWhisper.Linux;

public partial class MainWindow : Window
{
    // Where focus was when the palette opened, so closing it does not lose the user's place.
    private IInputElement? _focusBeforePalette;

    // Parameterless ctor for the Avalonia previewer / runtime XAML loader.
    public MainWindow()
    {
        InitializeComponent();
        PaletteLayer.PropertyChanged += OnPaletteLayerChanged;
    }

    public MainWindow(MainWindowViewModel viewModel)
        : this()
    {
        DataContext = viewModel;
        Opened += (_, _) => viewModel.RevealSettingRequested += OnRevealSetting;
        Closed += (_, _) => viewModel.RevealSettingRequested -= OnRevealSetting;
    }

    /// <summary>Turns on the short transitions. The caller has checked that the desktop allows them.</summary>
    internal void EnableMotion()
    {
        Classes.Add("motion");
        PageHost.PageTransition = new CrossFade(TimeSpan.FromMilliseconds(140));
    }

    private void OnPaletteLayerChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != IsVisibleProperty)
        {
            return;
        }

        if (PaletteLayer.IsVisible)
        {
            _focusBeforePalette = FocusManager?.GetFocusedElement();
            // The query box cannot take focus until it is laid out.
            Dispatcher.UIThread.Post(() => PaletteQuery.Focus(), DispatcherPriority.Loaded);
        }
        else
        {
            _focusBeforePalette?.Focus();
            _focusBeforePalette = null;
        }
    }

    private void OnPaletteKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel { Palette: var palette })
        {
            return;
        }

        var handled = true;
        // ReSharper disable once SwitchStatementMissingSomeEnumCasesNoDefault -- only navigation keys are handled.
        switch (e.Key)
        {
            case Key.Down:
                palette.MoveSelection(1);
                break;
            case Key.Up:
                palette.MoveSelection(-1);
                break;
            case Key.Enter:
                palette.Run(null);
                break;
            case Key.Escape:
                palette.Close();
                break;
            default:
                handled = false;
                break;
        }

        if (handled && palette.SelectedEntry is { } selected)
        {
            PaletteResults.ScrollIntoView(selected);
        }

        e.Handled = handled;
    }

    private void OnPaletteResultTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel && e.Source is StyledElement { DataContext: PaletteEntry entry })
        {
            viewModel.Palette.Run(entry);
        }
    }

    private void OnPaletteBackdropPressed(object? sender, PointerPressedEventArgs e) =>
        (DataContext as MainWindowViewModel)?.Palette.Close();

    // The page may only just have been selected, so wait for its controls to exist.
    private void OnRevealSetting(string label) =>
        Dispatcher.UIThread.Post(() => RevealSetting(label), DispatcherPriority.Loaded);

    private void RevealSetting(string label)
    {
        var controls = PageHost.GetLogicalDescendants().OfType<Control>()
            .Where(candidate => candidate.Focusable || candidate is Expander).ToList();
        var index = controls.FindIndex(candidate => AutomationProperties.GetName(candidate) == label);
        if (index < 0)
        {
            return;
        }

        var control = controls[index];

        foreach (var expander in control.GetSelfAndLogicalAncestors().OfType<Expander>())
        {
            expander.IsExpanded = true;
        }

        Dispatcher.UIThread.Post(
            () =>
            {
                // A group of settings is entered through its header.
                if (control is Expander && control.GetVisualDescendants().OfType<ToggleButton>().FirstOrDefault() is { } header)
                {
                    header.Focus(NavigationMethod.Tab);
                    header.BringIntoView(new Rect(header.Bounds.Size).Inflate(new Thickness(0, 120)));
                    return;
                }

                // A setting that is off limits right now is governed by a control just before it.
                var target = controls.Take(index + 1).LastOrDefault(candidate =>
                    candidate is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } and not Expander) ?? control;
                // Tab navigation shows the focus ring, which marks the setting on the page.
                target.Focus(NavigationMethod.Tab);
                // The margin keeps the setting's label and its neighbors in view with it.
                var shown = control.IsEffectivelyVisible ? control : target;
                shown.BringIntoView(new Rect(shown.Bounds.Size).Inflate(new Thickness(0, 120)));
            },
            DispatcherPriority.Loaded);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        // The window manager can restore the window from the tray without the app's own show path.
        if (change.Property == WindowStateProperty && change.GetOldValue<WindowState>() == WindowState.Minimized)
        {
            ShowInTaskbar = true;
        }
    }
}
