namespace TypeWhisper.Core.Models;

/// <summary>How much the recording overlay shows.</summary>
public enum OverlaySize
{
    /// <summary>Sound level, time, stop and cancel.</summary>
    Compact,

    /// <summary>Also the mode, language and app, and the text as it is spoken.</summary>
    Full,
}
