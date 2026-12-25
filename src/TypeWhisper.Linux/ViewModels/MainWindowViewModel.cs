using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FluentIcons.Common;
using Microsoft.Extensions.DependencyInjection;
using TypeWhisper.Linux.Services;
using TypeWhisper.Linux.Services.Localization;
using TypeWhisper.Linux.ViewModels.Sections;
using TypeWhisper.Linux.Views;

namespace TypeWhisper.Linux.ViewModels;

public partial class MainWindowViewModel : ObservableObject
{
    private readonly IServiceProvider _services;
    private readonly UpdateCheckService _updateCheck;

    [ObservableProperty]
    private object? _currentSection;

    [ObservableProperty]
    private NavItem? _selectedItem;

    [ObservableProperty]
    private string _updateBannerText = string.Empty;

    [ObservableProperty]
    private bool _updateBannerVisible;

    public MainWindowViewModel(
        IServiceProvider services,
        UpdateCheckService updateCheck,
        UndoBarViewModel undoBar,
        DashboardSectionViewModel dashboard,
        DictationSectionViewModel dictation,
        ShortcutsSectionViewModel shortcuts,
        TextInsertionSectionViewModel textInsertion,
        FileTranscriptionSectionViewModel fileTranscription,
        RecorderSectionViewModel recorder,
        HistorySectionViewModel history,
        DictionarySectionViewModel dictionary,
        SnippetsSectionViewModel snippets,
        ProfilesSectionViewModel profiles,
        PromptsSectionViewModel prompts,
        PluginsSectionViewModel plugins,
        GeneralSectionViewModel general,
        AppearanceSectionViewModel appearance,
        AdvancedSectionViewModel advanced,
        AboutSectionViewModel about
    )
    {
        _services = services;
        _updateCheck = updateCheck;
        UndoBar = undoBar;
        _updateCheck.ResultChanged += OnUpdateResultChanged;
        Loc.Instance.LanguageChanged += (_, _) => RefreshUpdateBannerText();
        ApplyUpdateResult(_updateCheck.LastResult);
        Dashboard = dashboard;
        Dictation = dictation;
        Shortcuts = shortcuts;
        TextInsertion = textInsertion;
        FileTranscription = fileTranscription;
        Recorder = recorder;
        History = history;
        Dictionary = dictionary;
        Snippets = snippets;
        Profiles = profiles;
        Prompts = prompts;
        Plugins = plugins;
        General = general;
        Appearance = appearance;
        Advanced = advanced;
        About = about;

        Groups =
        [
            new NavGroup("Nav.Home", Symbol.Home,
                new NavItem("Nav.Dashboard", Dashboard),
                new NavItem("Nav.History", History)),
            new NavGroup("Nav.Vocabulary", Symbol.Book,
                new NavItem("Nav.Dictionary", Dictionary),
                new NavItem("Nav.Snippets", Snippets)),
            new NavGroup("Nav.Modes", Symbol.Person,
                new NavItem("Nav.Profiles", Profiles),
                new NavItem("Nav.Prompts", Prompts)),
            new NavGroup("Nav.Files", Symbol.DocumentText,
                new NavItem("Nav.FileTranscription", FileTranscription),
                new NavItem("Nav.Recorder", Recorder)),
            new NavGroup("Nav.Settings", Symbol.Settings,
                new NavItem("Nav.Dictation", Dictation),
                new NavItem("Nav.Shortcuts", Shortcuts),
                new NavItem("Nav.TextInsertion", TextInsertion),
                new NavItem("Nav.Plugins", Plugins),
                new NavItem("Nav.Appearance", Appearance),
                new NavItem("Nav.General", General),
                new NavItem("Nav.Advanced", Advanced),
                new NavItem("Nav.About", About)),
        ];
        NavItems = [.. Groups.SelectMany(group => group.Pages)];
        Palette = new CommandPaletteViewModel(ReadPaletteEntries);

        SelectedItem = NavItems.First(i => i.Content is DashboardSectionViewModel);
        CurrentSection = SelectedItem.Content;

        if (Dashboard.Suggestion is { } suggestion)
        {
            suggestion.ProfileCreated += id =>
            {
                Navigate<ProfilesSectionViewModel>();
                Profiles.OpenProfile(id);
            };
        }

        History.StartDictationAction = StartDictation;
        History.NavigateToFileTranscriptionAction = () => Navigate<FileTranscriptionSectionViewModel>();
    }

    // All section VMs stay in memory so nav switches are instantaneous.
    private DashboardSectionViewModel Dashboard { get; }
    private DictationSectionViewModel Dictation { get; }
    private ShortcutsSectionViewModel Shortcuts { get; }
    private TextInsertionSectionViewModel TextInsertion { get; }
    private FileTranscriptionSectionViewModel FileTranscription { get; }
    private RecorderSectionViewModel Recorder { get; }
    private HistorySectionViewModel History { get; }
    private DictionarySectionViewModel Dictionary { get; }
    private SnippetsSectionViewModel Snippets { get; }
    private ProfilesSectionViewModel Profiles { get; }
    private PromptsSectionViewModel Prompts { get; }
    private PluginsSectionViewModel Plugins { get; }
    private GeneralSectionViewModel General { get; }
    private AppearanceSectionViewModel Appearance { get; }
    private AdvancedSectionViewModel Advanced { get; }
    private AboutSectionViewModel About { get; }

    /// <summary>The sidebar: five places, each holding one or more pages.</summary>
    public IReadOnlyList<NavGroup> Groups { get; }

    /// <summary>Every page in sidebar order.</summary>
    public IReadOnlyList<NavItem> NavItems { get; }

    public CommandPaletteViewModel Palette { get; }

    public UndoBarViewModel UndoBar { get; }

    /// <summary>Raised after navigation when search picked one setting; the argument is its label.</summary>
    public event Action<string>? RevealSettingRequested;

    // ReSharper disable once MemberCanBeMadeStatic.Global
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "XAML binding surface; ViewModel properties must be instance members for compiled bindings")]
    public string AppTitle => "TypeWhisper";
    public string VersionLabel => About.Version == "dev" ? "dev" : $"v{About.Version}";

    public void Navigate<TSection>()
        where TSection : class
    {
        var target = NavItems.FirstOrDefault(i => i.Content is TSection);
        if (target is not null)
        {
            SelectedItem = target;
        }
    }

    /// <summary>
    ///     Shows the section for a <c>--page</c> destination; a plugin page also opens that
    ///     plugin's settings once plugins have loaded (see <see cref="PluginsSectionViewModel.RevealPluginAsync" />).
    /// </summary>
    internal Task<PluginRevealResult> OpenPageAsync(
        SettingsPage page,
        Task pluginsReady,
        Task pluginsSettled
    )
    {
        var target = NavItems.FirstOrDefault(i => i.Content.GetType() == page.Section);
        if (target is not null)
        {
            SelectedItem = target;
        }

        if (page.PluginId is { } pluginId)
        {
            return Plugins.RevealPluginAsync(pluginId, pluginsReady, pluginsSettled);
        }

        // The section may already be showing, which raises no selection change.
        Plugins.CancelPendingReveal();
        return Task.FromResult(PluginRevealResult.Revealed);
    }

    [RelayCommand]
    public void OpenWizard()
    {
        var wizard = _services.GetRequiredService<WelcomeWizard>();
        wizard.DataContext = _services.GetRequiredService<WelcomeWizardViewModel>();

        if (
            Application.Current?.ApplicationLifetime
            is IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner })
        {
            wizard.ShowDialog(owner);
        }
        else
        {
            wizard.Show();
        }
    }

    partial void OnSelectedItemChanged(NavItem? value)
    {
        foreach (var item in NavItems)
        {
            item.IsSelected = item == value;
        }

        foreach (var group in Groups)
        {
            group.OnPageSelected(value);
        }

        if (value is not null)
        {
            CurrentSection = value.Content;
            if (ReferenceEquals(value.Content, Plugins))
            {
                Plugins.RefreshExpandedSettings();
            }
        }

        // Going anywhere else retires a plugin page still waiting for plugins to load.
        Plugins.CancelPendingReveal();
    }

    [RelayCommand]
    private void NavigateToItem(NavItem? item)
    {
        if (item is not null)
        {
            SelectedItem = item;
        }
    }

    [RelayCommand]
    private void NavigateToGroup(NavGroup? group)
    {
        if (group is { IsSelected: false })
        {
            SelectedItem = group.LastPage;
        }
    }

    [RelayCommand]
    private void StartDictation() => _ = _services.GetRequiredService<DictationOrchestrator>().StartAsync();

    private IEnumerable<PaletteEntry> ReadPaletteEntries()
    {
        yield return new PaletteEntry(Loc.Instance["Palette.StartDictation"], "", Symbol.Mic, StartDictation);
        yield return new PaletteEntry(Loc.Instance["Shortcuts.CopyLastTranscription"], "", Symbol.Copy,
            () => _ = _services.GetRequiredService<RecentTranscriptionsService>().CopyLastTranscriptionToClipboardAsync());
        yield return new PaletteEntry(Loc.Instance["Palette.OpenSetup"], "", Symbol.Wand, OpenWizard);

        foreach (var group in Groups)
        {
            foreach (var page in group.Pages)
            {
                yield return new PaletteEntry(page.Label, group.Label, group.Icon, () => SelectedItem = page);
            }
        }

        foreach (var (labelKey, section) in SettingsCatalog.All)
        {
            var page = NavItems.First(item => item.Content.GetType() == section);
            var label = Loc.Instance[labelKey];
            yield return new PaletteEntry(label, page.Label, Symbol.Settings, () =>
            {
                SelectedItem = page;
                RevealSettingRequested?.Invoke(label);
            });
        }
    }

    [RelayCommand]
    private void OpenHistoryRecord(string? id)
    {
        Navigate<HistorySectionViewModel>();
        if (id is not null)
        {
            History.RevealRecord(id);
        }
    }

    [RelayCommand]
    private void OpenUpdate()
    {
        // Take the user to About, where the full status and a Download button
        // live. Non-destructive — just navigates.
        Navigate<AboutSectionViewModel>();
    }

    [RelayCommand]
    private void OpenReleaseNotes()
    {
        if (_updateReleaseUrl is { } url)
        {
            _services.GetRequiredService<UrlLauncher>().Open(url);
        }
    }

    [RelayCommand]
    private void SnoozeUpdate()
    {
        _updateCheck.SnoozeUpdate();
        UpdateBannerVisible = false;
    }

    [RelayCommand]
    private void DismissUpdate()
    {
        _updateCheck.DismissUpdate(_updateCheck.LastResult.LatestVersion);
        UpdateBannerVisible = false;
    }

    private void OnUpdateResultChanged(UpdateCheckResult result)
    {
        // The startup check raises this off the UI thread.
        if (Dispatcher.UIThread.CheckAccess())
        {
            ApplyUpdateResult(result);
        }
        else
        {
            Dispatcher.UIThread.Post(() => ApplyUpdateResult(result));
        }
    }

    private string? _updateVersion;
    private string? _updateReleaseUrl;

    private void ApplyUpdateResult(UpdateCheckResult result)
    {
        var show =
            result is { Checked: true, UpdateAvailable: true }
            && !_updateCheck.IsSuppressed(result.LatestVersion);

        UpdateBannerVisible = show;
        _updateVersion = show ? result.LatestVersion : null;
        _updateReleaseUrl = show ? result.ReleaseUrl : null;
        RefreshUpdateBannerText();
    }

    private void RefreshUpdateBannerText()
    {
        UpdateBannerText = _updateVersion is null
            ? string.Empty
            : Loc.Instance.GetString("Update.Available", _updateVersion);
    }
}

/// <summary>One page: its label and the view model the main window shows for it.</summary>
public partial class NavItem : ObservableObject
{
    // ReSharper disable once ReplaceWithFieldKeyword -- set in the constructor (where `field` is inaccessible); Label must stay a computed property to re-resolve localization on language change.
    private readonly string _labelKey;

    [ObservableProperty]
    private bool _isSelected;

    public NavItem(string labelKey, object content)
    {
        _labelKey = labelKey;
        Content = content;
        // Refresh the label whenever the interface language changes. NavItems
        // live for the app's lifetime, so this handler is never orphaned.
        Loc.Instance.PropertyChanged += (_, _) => OnPropertyChanged(nameof(Label));
    }

    public string Label => Loc.Instance[_labelKey];
    public object Content { get; }
}

/// <summary>A place in the sidebar. Selecting it returns to the page last used there.</summary>
public partial class NavGroup : ObservableObject
{
    private readonly string _labelKey;

    [ObservableProperty]
    private bool _isSelected;

    public NavGroup(string labelKey, Symbol icon, params NavItem[] pages)
    {
        _labelKey = labelKey;
        Icon = icon;
        Pages = pages;
        LastPage = pages[0];
        Loc.Instance.PropertyChanged += (_, _) => OnPropertyChanged(nameof(Label));
    }

    public string Label => Loc.Instance[_labelKey];
    public Symbol Icon { get; }
    public IReadOnlyList<NavItem> Pages { get; }
    public NavItem LastPage { get; private set; }

    internal void OnPageSelected(NavItem? page)
    {
        IsSelected = page is not null && Pages.Contains(page);
        if (IsSelected)
        {
            LastPage = page!;
        }
    }
}
