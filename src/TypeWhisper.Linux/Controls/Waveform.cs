using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace TypeWhisper.Linux.Controls;

/// <summary>Draws recent sound levels (0 to 1, oldest first) as bars; the newest is on the right.</summary>
public sealed class Waveform : Control
{
    private const double BarWidth = 3;
    private const double BarStep = 5;
    private const double SilentBarHeight = 3;

    public static readonly StyledProperty<IReadOnlyList<float>?> LevelsProperty =
        AvaloniaProperty.Register<Waveform, IReadOnlyList<float>?>(nameof(Levels));

    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        AvaloniaProperty.Register<Waveform, IBrush?>(nameof(Foreground));

    static Waveform()
    {
        AffectsRender<Waveform>(LevelsProperty, ForegroundProperty);
    }

    public IReadOnlyList<float>? Levels
    {
        get => GetValue(LevelsProperty);
        set => SetValue(LevelsProperty, value);
    }

    public IBrush? Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        var levels = Levels ?? [];
        var bars = (int)((Bounds.Width + BarStep - BarWidth) / BarStep);
        var left = (Bounds.Width - (bars * BarStep - (BarStep - BarWidth))) / 2;
        for (var bar = 0; bar < bars; bar++)
        {
            var index = levels.Count - bars + bar;
            var level = index >= 0 ? Math.Clamp(levels[index], 0f, 1f) : 0f;
            // The square root lifts quiet speech, so the bars react without shouting.
            var height = SilentBarHeight + Math.Sqrt(level) * Math.Max(0, Bounds.Height - SilentBarHeight);
            context.DrawRectangle(Foreground, null,
                new Rect(left + bar * BarStep, (Bounds.Height - height) / 2, BarWidth, height), 1.5, 1.5);
        }
    }
}
