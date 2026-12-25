using System.Globalization;
using TypeWhisper.Linux.Services.Hotkey.DeSetup;

namespace TypeWhisper.Linux.Services;

/// <summary>
///     Whether the desktop allows interface animations. GNOME and KDE each store the user's
///     "reduce motion" choice in their own settings; any other desktop allows animations.
/// </summary>
public sealed class MotionPreference(IProcessRunner processes)
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(2);

    public async Task<bool> AllowsMotionAsync()
    {
        return DesktopDetector.DetectId() switch
        {
            "gnome" => await ReadGnomeAsync(),
            "kde" => ReadKde(Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "kdeglobals")),
            _ => true,
        };
    }

    internal async Task<bool> ReadGnomeAsync()
    {
        var result = await processes.RunAsync(
            "gsettings",
            ["get", "org.gnome.desktop.interface", "enable-animations"],
            timeout: s_timeout);
        return result.StandardOutput.Trim() != "false";
    }

    /// <summary>KDE stores animation speed as a factor; "Instant" is 0.</summary>
    internal static bool ReadKde(string path)
    {
        if (!File.Exists(path))
        {
            return true;
        }

        const string Key = "AnimationDurationFactor=";
        var line = File.ReadLines(path).FirstOrDefault(entry => entry.StartsWith(Key, StringComparison.Ordinal));
        return line is null
               || !double.TryParse(line.AsSpan(Key.Length), CultureInfo.InvariantCulture, out var factor)
               || factor > 0;
    }
}
