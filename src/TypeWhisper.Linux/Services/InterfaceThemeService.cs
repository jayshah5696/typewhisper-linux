using Avalonia;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using TypeWhisper.Core.Interfaces;
using TypeWhisper.Core.Models;

namespace TypeWhisper.Linux.Services;

/// <summary>
///     Applies the saved <see cref="AppSettings.InterfaceTheme" />, the text size and the accent to the
///     application, and re-applies them whenever settings or the desktop's colors change, so open
///     windows switch without a restart.
/// </summary>
public sealed class InterfaceThemeService(ISettingsService settings)
{
    // Avalonia reports this Windows blue when the desktop names no accent.
    private static readonly Color s_noDesktopAccent = Color.FromRgb(0x00, 0x78, 0xD7);

    // The type scale in Typography.axaml; the text size setting scales every step.
    private const double SidebarWidth = 204;

    private static readonly (string Key, double Size)[] s_typeScale =
    [
        ("TwFontCaption", 12), ("TwFontBody", 13), ("TwFontTitle", 15), ("TwFontHeading", 20), ("TwFontDisplay", 28),
        ("ControlContentThemeFontSize", 13),
    ];

    private static readonly string[] s_accentKeys =
        ["TwAccentBrush", "TwAccentForegroundBrush", "TwAccentTextBrush", "TwAccentSubtleBrush"];

    private Application? _application;

    /// <summary>Applies the saved look now and follows later changes. Call on the UI thread.</summary>
    public void Start(Application application)
    {
        _application = application;
        Apply(settings.Current);
        settings.SettingsChanged += OnSettingsChanged;
        application.ActualThemeVariantChanged += (_, _) => ApplyAccent(application, settings.Current.InterfaceTheme);
        if (application.PlatformSettings is { } platform)
        {
            platform.ColorValuesChanged += (_, _) =>
                Dispatcher.UIThread.Post(() => ApplyAccent(application, settings.Current.InterfaceTheme));
        }
    }

    public static ThemeVariant ToThemeVariant(InterfaceTheme theme)
    {
        return theme switch
        {
            InterfaceTheme.System => ThemeVariant.Default,
            InterfaceTheme.Light => ThemeVariant.Light,
            InterfaceTheme.Dark or _ => ThemeVariant.Dark,
        };
    }

    private void OnSettingsChanged(AppSettings _)
    {
        // Saves can come from any thread; read Current when the post runs so queued changes
        // coalesce onto the newest commit.
        Dispatcher.UIThread.Post(() => Apply(settings.Current));
    }

    private void Apply(AppSettings current)
    {
        if (_application is null)
        {
            return;
        }

        var variant = ToThemeVariant(current.InterfaceTheme);
        if (_application.RequestedThemeVariant != variant)
        {
            _application.RequestedThemeVariant = variant;
        }

        ApplyTextSize(_application, current.InterfaceTextSizePercent);
        ApplyAccent(_application, current.InterfaceTheme);
    }

    internal static void ApplyTextSize(Application application, int percent)
    {
        var scale = AppSettings.NormalizeInterfaceTextSizePercent(percent) / 100d;
        foreach (var (key, size) in s_typeScale)
        {
            application.Resources[key] = Math.Round(size * scale, 1);
        }

        // Icons and margins do not grow, so the sidebar needs only half of the text's growth.
        application.Resources["TwSidebarWidth"] = SidebarWidth * Math.Max(1, (1 + scale) / 2);
    }

    private static void ApplyAccent(Application application, InterfaceTheme theme)
    {
        // Only "System" follows the desktop; Light and Dark keep the app's own blue.
        var desktop = theme == InterfaceTheme.System
            ? application.PlatformSettings?.GetColorValues().AccentColor1
            : null;
        SetAccent(application, desktop == s_noDesktopAccent ? null : desktop);
    }

    /// <summary>Uses one accent for Fluent's controls and ours; null restores the app's own.</summary>
    internal static void SetAccent(Application application, Color? desktopAccent)
    {
        foreach (var key in s_accentKeys)
        {
            application.Resources.Remove(key);
        }

        // Read after removing our overrides, so this is always the palette's own value.
        var variant = application.ActualThemeVariant;
        var fill = desktopAccent is { } accent
            ? AccentColor.ToFill(accent)
            : ReadColor(application, "TwAccentBrush", variant);
        var fluent = application.Styles.OfType<FluentTheme>().Single();
        foreach (var palette in fluent.Palettes.Values)
        {
            palette.Accent = fill;
        }

        if (desktopAccent is not { } source)
        {
            return;
        }

        // Text sits on raised surfaces too, the hardest background in either theme.
        var surface = ReadColor(application, variant == ThemeVariant.Light ? "TwSurfaceSunkenBrush" : "TwSurfaceRaisedBrush", variant);
        var text = new SolidColorBrush(AccentColor.ToText(source, surface));
        application.Resources["TwAccentBrush"] = new SolidColorBrush(fill);
        application.Resources["TwAccentForegroundBrush"] = text;
        application.Resources["TwAccentTextBrush"] = text;
        application.Resources["TwAccentSubtleBrush"] =
            new SolidColorBrush(AccentColor.ToSubtle(source, ReadColor(application, "TwSurfaceBrush", variant)));
    }

    private static Color ReadColor(Application application, string key, ThemeVariant variant) =>
        application.TryGetResource(key, variant, out var value) && value is ISolidColorBrush brush
            ? brush.Color
            : throw new InvalidOperationException($"The {key} theme color is missing.");
}
