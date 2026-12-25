namespace TypeWhisper.Linux.Services;

/// <summary>What a finished dictation put into the target app, for the overlay's follow-up buttons.</summary>
/// <param name="Text">The inserted text.</param>
/// <param name="OriginalText">The words as heard, or null when they are the same.</param>
/// <param name="CanUndo">Whether the target's own undo takes the text back in one step.</param>
public sealed record OverlayDelivery(string Text, string? OriginalText, bool CanUndo)
{
    /// <summary>The dictation this belongs to; undo needs its target window.</summary>
    internal RecordingContext? Context { get; init; }

    public bool CanUseOriginal => CanUndo && OriginalText is not null;
}
