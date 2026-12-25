using Avalonia.Media;

namespace TypeWhisper.Linux.Services;

/// <summary>
///     Turns any accent color, including one the desktop supplies, into shades that meet WCAG AA:
///     a fill that carries white text, and a text color for a given surface.
/// </summary>
internal static class AccentColor
{
    private const double MinimumContrast = 4.5;
    private const double Step = 0.02;

    /// <summary>The nearest darker shade that white text is readable on.</summary>
    public static Color ToFill(Color accent) => MoveUntilReadable(accent, Colors.White, Colors.Black);

    /// <summary>The nearest shade readable as text on <paramref name="surface" />.</summary>
    public static Color ToText(Color accent, Color surface) =>
        MoveUntilReadable(accent, surface, Luminance(surface) < 0.18 ? Colors.White : Colors.Black);

    /// <summary>The accent mixed into a surface, for selected rows and quiet highlights.</summary>
    public static Color ToSubtle(Color accent, Color surface) => Mix(surface, accent, 0.16);

    public static double Contrast(Color first, Color second)
    {
        var (a, b) = (Luminance(first), Luminance(second));
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    private static Color MoveUntilReadable(Color color, Color against, Color towards)
    {
        var opaque = Color.FromRgb(color.R, color.G, color.B);
        for (var amount = 0.0; amount < 1; amount += Step)
        {
            var candidate = Mix(opaque, towards, amount);
            if (Contrast(candidate, against) >= MinimumContrast)
            {
                return candidate;
            }
        }

        return towards;
    }

    private static Color Mix(Color from, Color to, double amount) =>
        Color.FromRgb(Mix(from.R, to.R, amount), Mix(from.G, to.G, amount), Mix(from.B, to.B, amount));

    private static byte Mix(byte from, byte to, double amount) => (byte)Math.Round(from + ((to - from) * amount));

    private static double Luminance(Color color) =>
        (0.2126 * Linear(color.R)) + (0.7152 * Linear(color.G)) + (0.0722 * Linear(color.B));

    private static double Linear(byte channel)
    {
        var value = channel / 255.0;
        return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
    }
}
