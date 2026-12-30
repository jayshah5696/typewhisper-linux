using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using TypeWhisper.Core.Models;
using TypeWhisper.Linux.Services;
using TypeWhisper.Linux.Services.Localization;

namespace TypeWhisper.Linux.Views;

/// <summary>What the user decided about a finished result.</summary>
public enum PromptResultChoice
{
    Discard,
    Copy,
    Replace,
}

/// <summary>
///     Picks a prompt, or takes a one-off instruction, then streams the result and lets the user
///     review it before it replaces the selected text.
/// </summary>
public partial class PromptPaletteWindow : Window
{
    private IReadOnlyList<PromptAction> _allActions = [];
    private TaskCompletionSource<PromptAction?>? _resultSource;
    private TaskCompletionSource<PromptResultChoice>? _reviewSource;
    private bool _closed;
    private bool _running;
    private CancellationTokenSource? _runCts;

    public PromptPaletteWindow()
    {
        InitializeComponent();
        Opened += OnOpened;
        Deactivated += OnDeactivated;
        Closed += OnClosed;
        KeyDown += OnWindowKeyDown;
    }

    public string SourceText { get; set; } = "";

    public void SetActions(IReadOnlyList<PromptAction> actions)
    {
        _allActions = actions;
        ApplyFilter(string.Empty);
    }

    public Task<PromptAction?> ShowAndWaitAsync()
    {
        _resultSource = new TaskCompletionSource<PromptAction?>();
        Show();
        return _resultSource.Task;
    }

    /// <summary>Swaps the list for the result area, where streamed text appears.</summary>
    private void BeginRunning(string actionName)
    {
        _running = true;
        SearchBox.IsEnabled = false;
        ActionListBox.IsVisible = false;
        ResultScrollViewer.IsVisible = true;
        StatusText.Text = Loc.Instance.GetString("PromptPalette.Running", actionName);
    }

    /// <summary>Shows the finished result and waits until the user replaces, copies or discards it.</summary>
    public Task<PromptResultChoice> ReviewAsync(string result)
    {
        if (_closed)
        {
            return Task.FromResult(PromptResultChoice.Discard);
        }

        _reviewSource = new TaskCompletionSource<PromptResultChoice>();
        ResultText.Text = result;
        StatusText.IsVisible = false;
        ReviewButtons.IsVisible = true;
        ReplaceButton.Focus();
        return _reviewSource.Task;
    }

    /// <summary>
    ///     Attaches the CTS for the running action so Escape/close cancels it.
    ///     If the window was already closed before the service attached, cancels
    ///     immediately to cover the race.
    /// </summary>
    public void AttachRunCancellation(CancellationTokenSource runCts)
    {
        _runCts = runCts;
        if (_closed)
        {
            runCts.Cancel();
        }
    }

    /// <summary>Updates the streamed result text and auto-scrolls.
    ///     Must be called on the UI thread.</summary>
    public void UpdateResult(string text)
    {
        if (_closed)
        {
            return;
        }

        ResultText.Text = text;
        // Post-layout scroll matches the pattern used by the dictation overlay.
        Dispatcher.UIThread.Post(
            () => ResultScrollViewer.ScrollToEnd(),
            DispatcherPriority.Background);
    }

    /// <summary>Closes the palette window (used by the service after the run completes).</summary>
    public void ClosePalette()
    {
        if (_closed)
        {
            return;
        }

        Close();
    }

    private void OnOpened(object? sender, EventArgs e)
    {
        SourcePreviewText.Text = SourceText.ReplaceLineEndings(" ").Trim();
        Activate();
        SearchBox.Focus();
    }

    private void OnDeactivated(object? sender, EventArgs e)
    {
        // Dismiss without a selection when the user clicks away.
        if (_resultSource?.Task.IsCompleted == false)
        {
            Complete(null);
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _closed = true;

        // Cancel the running action so the service doesn't paste into the target
        // window. Harmless on normal close — the insert paths use their own tokens.
        _runCts?.Cancel();

        // Safety net: unblock any awaiting caller if the OS closed the window first.
        _resultSource?.TrySetResult(null);
        _reviewSource?.TrySetResult(PromptResultChoice.Discard);
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        // The search box is disabled while running, so handle Escape at the window
        // level. Before a pick, the search box handles Escape and marks it handled.
        if (!_running || e.Key != Key.Escape)
        {
            return;
        }

        e.Handled = true;
        ClosePalette();
    }

    private void SearchBox_OnTextChanged(object? sender, TextChangedEventArgs e)
    {
        ApplyFilter(SearchBox.Text ?? string.Empty);
    }

    private void SearchBox_OnKeyDown(object? sender, KeyEventArgs e)
    {
        // ReSharper disable once SwitchStatementMissingSomeEnumCasesNoDefault -- only the navigation keys are handled; all other keys are intentionally ignored.
        switch (e.Key)
        {
            case Key.Down:
                if (ActionListBox.SelectedIndex < ActionListBox.ItemCount - 1)
                {
                    ActionListBox.SelectedIndex++;
                }

                if (ActionListBox.SelectedItem is not null)
                {
                    ActionListBox.ScrollIntoView(ActionListBox.SelectedItem);
                }

                e.Handled = true;
                break;
            case Key.Up:
                if (ActionListBox.SelectedIndex > 0)
                {
                    ActionListBox.SelectedIndex--;
                }

                if (ActionListBox.SelectedItem is not null)
                {
                    ActionListBox.ScrollIntoView(ActionListBox.SelectedItem);
                }

                e.Handled = true;
                break;
            case Key.Enter:
                if (ActionListBox.SelectedItem is PromptAction chosen)
                {
                    Complete(chosen);
                }

                e.Handled = true;
                break;
            case Key.Escape:
                Complete(null);
                e.Handled = true;
                break;
        }
    }

    private void ActionListBox_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        // Return focus to the search box so keyboard navigation continues
        // working after the user clicks a list item.
        SearchBox.Focus();
    }

    private void ActionListBox_OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        Complete(ActionListBox.SelectedItem as PromptAction);
    }

    private void ApplyFilter(string query)
    {
        ActionListBox.ItemsSource = PromptPaletteChoices.For(_allActions, query);
        ActionListBox.SelectedIndex = 0;
    }

    private void Replace_Click(object? sender, RoutedEventArgs e) =>
        _reviewSource?.TrySetResult(PromptResultChoice.Replace);

    private void Copy_Click(object? sender, RoutedEventArgs e) =>
        _reviewSource?.TrySetResult(PromptResultChoice.Copy);

    private void Cancel_Click(object? sender, RoutedEventArgs e) => ClosePalette();

    private void Complete(PromptAction? action)
    {
        // TrySetResult is false if already set (e.g. by OnClosed); only act once.
        if (_resultSource?.TrySetResult(action) != true)
        {
            return;
        }

        if (action is null)
        {
            // Cancel / Escape / dismiss — tear the window down as before.
            Close();
            return;
        }

        // Keep the window open and locked so the host can stream the result;
        // the service calls ClosePalette once the run finishes.
        BeginRunning(action.Name);
    }
}
