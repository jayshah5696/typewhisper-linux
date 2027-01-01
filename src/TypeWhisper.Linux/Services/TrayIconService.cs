using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using System.Diagnostics;
using TypeWhisper.Linux.Services.Localization;

namespace TypeWhisper.Linux.Services;

/// <summary>What the tray icon tells the user at a glance.</summary>
public enum TrayActivity
{
    Idle,
    Recording,
    Working,
}

/// <summary>
///     Linux tray icon via Avalonia's built-in TrayIcon (StatusNotifierItem on
///     desktops with libappindicator support — GNOME needs the AppIndicator
///     extension; KDE/XFCE/Budgie/Cinnamon/Unity all support SNI natively).
///     Headless / non-SNI desktops will silently skip — the tray is optional.
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private const string AppIconPng = "typewhisper-32.png";
    private readonly IProcessRunner _runner;
    private readonly Dictionary<TrayActivity, WindowIcon?> _icons = [];
    private TrayActivity _activity;
    private readonly Func<CancellationToken, Task<bool>> _managedProbe;
    private NativeMenuItem? _copyLastMenuItem;
    private NativeMenuItem? _dictationMenuItem;
    private volatile bool _disposed;
    private readonly Lock _availabilityLock = new();
    private CancellationTokenSource? _monitor;
    private long _nextProbe;
    private long _publishedProbe;
    private volatile bool _available;
    private NativeMenuItem? _exitMenuItem;
    private NativeMenuItem? _pasteLastMenuItem;
    private NativeMenuItem? _settingsMenuItem;
    private bool _iconsRegistered;
    private WindowIcon? _recordingIcon;
    private TrayIcon? _trayIcon;
    private TrayIcons? _trayIcons;

    public TrayIconService(IProcessRunner runner)
        : this(runner, TrayHostMonitor.ProbeOnceAsync) { }

    internal TrayIconService(IProcessRunner runner, Func<CancellationToken, Task<bool>> managedProbe)
    {
        _runner = runner;
        _managedProbe = managedProbe;
        Loc.Instance.LanguageChanged += OnLanguageChanged;
    }

    /// <summary>
    ///     Whether the last probe confirmed a usable system tray. Hiding the window
    ///     without a tray strands the user (#18).
    /// </summary>
    public bool IsTrayAvailable => _available;

    /// <summary>
    ///     Re-probes for a tray host that registered after <see cref="Initialize" />.
    ///     Blocks on D-Bus; call off the UI thread.
    /// </summary>
    public bool TryConfirmLateHost()
    {
        return IsTrayAvailable || RecheckAvailability();
    }

    /// <summary>
    ///     Re-probes the tray host, picking up one that appeared or went away.
    ///     Blocks on D-Bus; call off the UI thread.
    /// </summary>
    public bool RecheckAvailability()
    {
        if (!_iconsRegistered || _disposed)
        {
            return IsTrayAvailable;
        }

        var probe = Interlocked.Increment(ref _nextProbe);
        return PublishAvailability(probe, ProbeTrayAvailable());
    }

    private bool PublishAvailability(long probe, bool available)
    {
        lock (_availabilityLock)
        {
            // A slow background reply must not overwrite a newer close-time check.
            if (_disposed || probe < _publishedProbe)
                return IsTrayAvailable;

            _publishedProbe = probe;
            if (available == IsTrayAvailable)
                return available;
            _available = available;
        }

        AvailabilityChanged?.Invoke(this, EventArgs.Empty);
        return available;
    }

    internal void StartMonitoring()
    {
        if (!_iconsRegistered || _disposed || _monitor is not null)
            return;

        _monitor = new CancellationTokenSource();
        var stop = _monitor.Token;
        _ = Task.Run(() => TrayHostMonitor.RunAsync(this, stop), stop);
    }

    internal async Task MonitorHostAsync(Func<CancellationToken, Task<bool>> probe,
        Func<CancellationToken, Task> wait, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested && !_disposed)
        {
            var sequence = Interlocked.Increment(ref _nextProbe);
            var available = await probe(stop).ConfigureAwait(false);
            if (stop.IsCancellationRequested || _disposed)
                return;
            PublishAvailability(sequence, available);
            await wait(stop).ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _monitor?.Cancel();
        _monitor?.Dispose();
        Loc.Instance.LanguageChanged -= OnLanguageChanged;
        if (Application.Current is { } app)
        {
            TrayIcon.SetIcons(app, null);
        }

        _trayIcons?.Clear();
        _trayIcon?.Dispose();
        _dictationMenuItem = null;
        _settingsMenuItem = null;
        _exitMenuItem = null;
        _trayIcon = null;
    }

    public void Initialize()
    {
        // IsTrayAvailable is set true only after SetIcons succeeds and the host
        // probe passes — a probe alone isn't sufficient, since TrayIcon.SetIcons
        // can silently fail. Any failure leaves it false (#18).
        var hostPresent = ProbeTrayAvailable();

        try
        {
            _trayIcon = new TrayIcon
            {
                ToolTipText = "TypeWhisper", IsVisible = true, Menu = BuildMenu(),
                Icon = TrayIconImage(),
            };
            _trayIcon.Clicked += (_, _) => ShowSettingsRequested?.Invoke(this, EventArgs.Empty);

            // ReSharper disable once InvertIf — pattern variable `app` is used in the block;
            // inverting would put it out of scope.
            if (Application.Current is { } app)
            {
                _trayIcons = [_trayIcon];
                TrayIcon.SetIcons(app, _trayIcons);
                _iconsRegistered = true;
                _available = hostPresent;
            }
        }
        catch (Exception ex)
        {
            _available = false;
            Debug.WriteLine($"[TrayIconService] Tray init failed: {ex.Message}");
        }
    }

    /// <summary>The activity a presented overlay state stands for; a result message counts as idle.</summary>
    internal static TrayActivity ActivityOf(DictationOverlayState state) =>
        !state.IsOverlayVisible || state.ShowFeedback ? TrayActivity.Idle
        : state.IsRecording ? TrayActivity.Recording
        : TrayActivity.Working;

    /// <summary>Shows on the icon, tooltip and first menu item what dictation is doing. UI thread only.</summary>
    public void ShowActivity(TrayActivity activity)
    {
        if (_disposed || _activity == activity)
        {
            return;
        }

        _activity = activity;
        if (_trayIcon is null)
        {
            return;
        }

        _trayIcon.Icon = TrayIconImage();
        RefreshActivityText();
    }

    internal string ToolTip => _trayIcon?.ToolTipText ?? "";

    private void RefreshActivityText()
    {
        _trayIcon?.ToolTipText = _activity switch
        {
            TrayActivity.Recording => $"TypeWhisper: {Loc.Instance["Tray.Recording"]}",
            TrayActivity.Working => $"TypeWhisper: {Loc.Instance["Tray.Working"]}",
            TrayActivity.Idle or _ => "TypeWhisper",
        };
        _dictationMenuItem?.Header = DictationLabel;
    }

    private string DictationLabel =>
        Loc.Instance[_activity == TrayActivity.Recording ? "Overlay.StopDictation" : "Tray.StartDictation"];

    /// <summary>Whether the tray shows the Recorder's record button in place of the app icon.</summary>
    internal bool IsRecorderMarkShown { get; private set; }

    /// <summary>Shows a red record button while the Recorder captures audio. UI thread only.</summary>
    public void SetRecorderRecording(bool recording)
    {
        if (_disposed || recording == IsRecorderMarkShown)
        {
            return;
        }

        IsRecorderMarkShown = recording;
        _trayIcon?.Icon = TrayIconImage();
    }

    // The Recorder can run for hours in the background, so its mark outranks a dictation's dot.
    private WindowIcon? TrayIconImage() =>
        IsRecorderMarkShown
            ? _recordingIcon ??= LoadIcon("typewhisper-recording-64.png", null) ?? IconFor(_activity)
            : IconFor(_activity);

    private WindowIcon? IconFor(TrayActivity activity)
    {
        if (!_icons.TryGetValue(activity, out var icon))
        {
            icon = activity switch
            {
                TrayActivity.Recording => LoadDottedIcon(Color.Parse("#E5484D")),
                TrayActivity.Working => LoadDottedIcon(Color.Parse("#F5A524")),
                TrayActivity.Idle or _ => LoadIcon(AppIconPng, "typewhisper.ico"),
            };
            _icons[activity] = icon;
        }

        return icon;
    }

    /// <summary>
    ///     True when a StatusNotifier host is present on the session bus.
    ///     Avalonia's TrayIcon silently no-ops when no host exists, so a
    ///     successful Initialize proves nothing. We read
    ///     <c>IsStatusNotifierHostRegistered</c> from the watcher — true only
    ///     when a host (KDE panel, GNOME AppIndicator, waybar…) has registered.
    ///     Checking mere name ownership would mis-report a stale watcher with no
    ///     host. Any probe error counts as "no tray" (fails safe, #18).
    /// </summary>
    internal bool ProbeTrayAvailable()
    {
        // gdbus prints "(<true>,)" / "(<false>,)". Minimal desktops may
        // have a working StatusNotifier host without the glib2 command.
        var result = _runner
            .RunAsync(
                "gdbus",
                [
                    "call",
                    "--session",
                    "--dest",
                    "org.kde.StatusNotifierWatcher",
                    "--object-path",
                    "/StatusNotifierWatcher",
                    "--method",
                    "org.freedesktop.DBus.Properties.Get",
                    "org.kde.StatusNotifierWatcher",
                    "IsStatusNotifierHostRegistered",
                ],
                timeout: TimeSpan.FromSeconds(2)
            )
            .GetAwaiter()
            .GetResult();

        if (!result.Started)
            return RunManagedProbe(onFailure: false);

        // On Plasma the property alone proves nothing; the managed probe also looks for the host.
        return result.Succeeded && result.StandardOutput.Contains("true", StringComparison.Ordinal)
                                && (!TrayHostMonitor.IsKdeSession || RunManagedProbe(onFailure: true));
    }

    private bool RunManagedProbe(bool onFailure)
    {
        // Never trust a cached positive result at close. Share one deadline
        // across connecting and reading the property, including at UI startup.
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            return _managedProbe(deadline.Token).WaitOrAbandonAsync(deadline.Token).GetAwaiter().GetResult();
        }
        catch (Exception)
        {
            return onFailure;
        }
    }

    /// <summary>Raised on a background thread when a re-probe changes <see cref="IsTrayAvailable" />.</summary>
    public event EventHandler? AvailabilityChanged;

    public event EventHandler? ShowSettingsRequested;
    public event EventHandler? ExitRequested;
    public event EventHandler? DictationToggleRequested;
    public event EventHandler? PasteLastTranscriptionRequested;
    public event EventHandler? CopyLastTranscriptionRequested;

    internal bool IsMenuBuilt =>
        _dictationMenuItem is not null
        && _settingsMenuItem is not null
        && _exitMenuItem is not null;

    internal IReadOnlyList<string> MenuLabels =>
        IsMenuBuilt
            ?
            [
                _dictationMenuItem!.Header ?? string.Empty,
                _settingsMenuItem!.Header ?? string.Empty,
                _exitMenuItem!.Header ?? string.Empty,
            ]
            : [];

    // A dot in the corner marks activity, so the app stays recognizable in both states.
    private static WindowIcon WithDot(Bitmap logo, Color dot)
    {
        var size = logo.PixelSize;
        var radius = size.Width * 0.24;
        var center = new Point(size.Width - radius, size.Height - radius);
        var image = new RenderTargetBitmap(size);
        using (var context = image.CreateDrawingContext())
        {
            context.DrawImage(logo, new Rect(logo.Size), new Rect(0, 0, size.Width, size.Height));
            context.DrawEllipse(new SolidColorBrush(dot), new Pen(Brushes.White, size.Width / 16.0), center,
                radius - size.Width / 32.0, radius - size.Width / 32.0);
        }

        return new WindowIcon(image);
    }

    private static WindowIcon? LoadDottedIcon(Color dot)
    {
        try
        {
            var png = ResourcePath(AppIconPng);
            using var logo = File.Exists(png)
                ? new Bitmap(png)
                : new Bitmap(AssetLoader.Open(new Uri("avares://typewhisper/Resources/" + AppIconPng)));
            return WithDot(logo, dot);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[TrayIconService] Icon load failed: {ex.Message}");
            return null;
        }
    }

    private static string ResourcePath(string name) => Path.Join(AppContext.BaseDirectory, "Resources", name);

    private static WindowIcon? LoadIcon(string pngName, string? icoName)
    {
        // Most SNI hosts downscale cleanly from the PNG. Fall back to the .ico if the PNG is missing.
        var png = ResourcePath(pngName);

        try
        {
            if (File.Exists(png))
            {
                return new WindowIcon(png);
            }

            var ico = icoName is null ? null : ResourcePath(icoName);
            if (File.Exists(ico))
            {
                return new WindowIcon(ico);
            }

            // Last resort: embedded Avalonia asset (single-file publish path).
            return new WindowIcon(
                AssetLoader.Open(new Uri("avares://typewhisper/Resources/" + pngName))
            );
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[TrayIconService] Icon load failed: {ex.Message}");
            return null;
        }
    }

    private NativeMenu BuildMenu()
    {
        var menu = new NativeMenu();

        _dictationMenuItem = new NativeMenuItem(DictationLabel);
        _dictationMenuItem.Click += (_, _) =>
            DictationToggleRequested?.Invoke(this, EventArgs.Empty);

        _pasteLastMenuItem = new NativeMenuItem(Loc.Instance["Tray.PasteLastTranscription"]);
        _pasteLastMenuItem.Click += (_, _) =>
            PasteLastTranscriptionRequested?.Invoke(this, EventArgs.Empty);

        _copyLastMenuItem = new NativeMenuItem(Loc.Instance["Tray.CopyLastTranscription"]);
        _copyLastMenuItem.Click += (_, _) =>
            CopyLastTranscriptionRequested?.Invoke(this, EventArgs.Empty);

        _settingsMenuItem = new NativeMenuItem(Loc.Instance["Tray.Settings"]);
        _settingsMenuItem.Click += (_, _) =>
            ShowSettingsRequested?.Invoke(this, EventArgs.Empty);

        _exitMenuItem = new NativeMenuItem(Loc.Instance["Tray.Exit"]);
        _exitMenuItem.Click += (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty);

        menu.Add(_dictationMenuItem);
        menu.Add(new NativeMenuItemSeparator());
        menu.Add(_pasteLastMenuItem);
        menu.Add(_copyLastMenuItem);
        menu.Add(new NativeMenuItemSeparator());
        menu.Add(_settingsMenuItem);
        menu.Add(new NativeMenuItemSeparator());
        menu.Add(_exitMenuItem);

        return menu;
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (!IsMenuBuilt)
        {
            return;
        }

        RefreshActivityText();
        _pasteLastMenuItem!.Header = Loc.Instance["Tray.PasteLastTranscription"];
        _copyLastMenuItem!.Header = Loc.Instance["Tray.CopyLastTranscription"];
        _settingsMenuItem!.Header = Loc.Instance["Tray.Settings"];
        _exitMenuItem!.Header = Loc.Instance["Tray.Exit"];
    }
}
