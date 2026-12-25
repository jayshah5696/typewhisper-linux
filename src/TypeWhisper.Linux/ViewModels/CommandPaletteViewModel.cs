using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FluentIcons.Common;
using TypeWhisper.Linux.Controls;

namespace TypeWhisper.Linux.ViewModels;

/// <summary>One thing the palette can do: open a page, show a setting, or run an action.</summary>
public sealed record PaletteEntry(string Title, string Detail, Symbol Icon, Action Run) : ISearchableChoice
{
    public string SearchLabel => Title;
    public string? SearchCode => null;

    // Naming the page finds all of its settings.
    public IEnumerable<string> SearchAliases => [Detail];

    public override string ToString() => Detail.Length == 0 ? Title : $"{Title}, {Detail}";
}

/// <summary>
///     The Ctrl+K search over pages, settings and actions. Entries are read each time it opens, so
///     labels follow the interface language.
/// </summary>
public sealed partial class CommandPaletteViewModel(Func<IEnumerable<PaletteEntry>> readEntries) : ObservableObject
{
    private List<PaletteEntry> _entries = [];

    [ObservableProperty]
    private bool _isOpen;

    [ObservableProperty]
    private string _query = "";

    [ObservableProperty]
    private PaletteEntry? _selectedEntry;

    public ObservableCollection<PaletteEntry> Results { get; } = [];

    public bool HasNoResults => IsOpen && Results.Count == 0;

    [RelayCommand]
    public void Open()
    {
        _entries = [.. readEntries()];
        Query = "";
        IsOpen = true;
        Refresh();
    }

    [RelayCommand]
    public void Close() => IsOpen = false;

    [RelayCommand]
    public void Run(PaletteEntry? entry)
    {
        var chosen = entry ?? SelectedEntry;
        if (chosen is null)
        {
            return;
        }

        IsOpen = false;
        chosen.Run();
    }

    public void MoveSelection(int offset)
    {
        if (Results.Count == 0)
        {
            return;
        }

        var index = SelectedEntry is null ? -1 : Results.IndexOf(SelectedEntry);
        SelectedEntry = Results[Math.Clamp(index + offset, 0, Results.Count - 1)];
    }

    partial void OnQueryChanged(string value) => Refresh();

    partial void OnIsOpenChanged(bool value) => OnPropertyChanged(nameof(HasNoResults));

    private void Refresh()
    {
        Results.Clear();
        foreach (var match in ChoiceSearch.Filter(_entries, Query))
        {
            Results.Add((PaletteEntry)match);
        }

        SelectedEntry = Results.FirstOrDefault();
        OnPropertyChanged(nameof(HasNoResults));
    }
}
