using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TypeWhisper.Linux.Services.Localization;

namespace TypeWhisper.Linux.ViewModels;

/// <summary>
///     The bar that offers to take back the last deletion. Deleting happens at once; a newer
///     deletion replaces the offer. Call on the UI thread.
/// </summary>
public sealed partial class UndoBarViewModel : ObservableObject
{
    internal static readonly TimeSpan OfferDuration = TimeSpan.FromSeconds(10);

    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private CancellationTokenSource? _expiry;
    private Action? _undo;

    [ObservableProperty]
    private bool _isVisible;

    [ObservableProperty]
    private string _message = "";

    public UndoBarViewModel()
        : this(Task.Delay)
    {
    }

    internal UndoBarViewModel(Func<TimeSpan, CancellationToken, Task> delay) => _delay = delay;

    public void Offer(string message, Action undo)
    {
        _expiry?.Cancel();
        _undo = undo;
        Message = message;
        IsVisible = true;
        _expiry = new CancellationTokenSource();
        _ = ExpireAsync(_expiry.Token);
    }

    /// <summary>Offers to restore one named item, such as a snippet or a profile.</summary>
    public void OfferDeleted(string name, Action undo) =>
        Offer(Loc.Instance.GetString("Common.DeletedItem", name), undo);

    [RelayCommand]
    private void Undo()
    {
        var undo = _undo;
        Dismiss();
        undo?.Invoke();
    }

    [RelayCommand]
    private void Dismiss()
    {
        _expiry?.Cancel();
        _undo = null;
        IsVisible = false;
    }

    private async Task ExpireAsync(CancellationToken ct)
    {
        try
        {
            await _delay(OfferDuration, ct);
            ct.ThrowIfCancellationRequested();
            Dismiss();
        }
        catch (OperationCanceledException)
        {
            // Replaced, used or dismissed.
        }
    }
}
