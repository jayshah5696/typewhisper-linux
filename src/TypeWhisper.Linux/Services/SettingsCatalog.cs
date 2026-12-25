using TypeWhisper.Linux.ViewModels.Sections;

namespace TypeWhisper.Linux.Services;

/// <summary>
///     Every setting that search can find: the localization key that names the control, and the page
///     it is on. The control's accessible name is the same key, which is how the main window finds it.
///     SettingsCatalogTests fails when a page gains a setting that is not listed here.
/// </summary>
internal static class SettingsCatalog
{
    public static readonly IReadOnlyList<(string LabelKey, Type Section)> All =
    [
        .. For<DictationSectionViewModel>(
            "Dictation.DefaultModel", "Dictation.LocalModels", "Dictation.LocalModelAcceleration", "Dictation.HardwareDevice",
            "Dictation.InputDevice", "Dictation.SpokenLanguage", "Dictation.AdditionalLanguages",
            "Dictation.TargetLanguage", "Dictation.EnglishOutputVariant", "Dictation.GermanOutputVariant",
            "Dictation.SpokenFormatting", "Dictation.AutoPaste", "Dictation.LockPasteToFocusedField",
            "Dictation.PreserveClipboard", "Dictation.AutoLearnCorrections",
            "Dictation.TargetAppCorrectionLearning", "Dictation.FitDictationToCursorContext",
            "Dictation.StripFinalPeriodFromStandaloneValues", "Dictation.AutoCleanup",
            "Dictation.CleanupWaitLimit", "Dictation.LiveCleanup", "Common.WhisperMode",
            "Dictation.SoundFeedback", "Dictation.TranscribeShortQuietClips", "Dictation.AutoStopOnSilence",
            "Dictation.SilenceTimeoutSeconds", "Dictation.LiveTranscriptionPreview",
            "Dictation.OnlineBatchLivePreview", "Dictation.RealtimeStreamingLivePreview",
            "Dictation.NormalizeNumbers", "Dictation.ShortUtterancePunctuation", "Dictation.ReduceOtherAudio",
            "Dictation.DuckingLevel", "Dictation.PauseMediaPlayback", "Dictation.RecoveryRetention"),
        .. For<ShortcutsSectionViewModel>(
            "Shortcuts.MainHotkey", "Shortcuts.PromptPalette", "Shortcuts.TransformSelection",
            "Shortcuts.RecentTranscriptions", "Shortcuts.CopyLastTranscription",
            "Shortcuts.ReadLastTranscription", "Shortcuts.PasteLastTranscription", "Shortcuts.WaylandEvdev"),
        .. For<GeneralSectionViewModel>(
            "General.UiLanguage", "General.Autostart", "General.CloseToTray", "General.LocalApi",
            "General.Port", "General.BearerToken"),
        .. For<AppearanceSectionViewModel>(
            "Appearance.Theme", "Appearance.TextSize", "Appearance.ShowFloatingControl", "Appearance.Position",
            "Appearance.OverlaySize", "Appearance.AutoHideDelay",
            "Appearance.LiveTextPlacement", "Appearance.LiveTextWidth", "Appearance.LiveTextHeight"),
        .. For<AdvancedSectionViewModel>(
            "Advanced.EnableMemory", "Advanced.UseScreenContext", "Advanced.UseClipboardContext",
            "Advanced.AutoUnloadModel", "Advanced.SpokenFeedback", "Advanced.SpokenFeedbackProvider",
            "Advanced.Voice", "Advanced.SaveToHistory", "Advanced.CaptureProvenance", "Advanced.CrashReporting",
            "Advanced.DiagnosticLog", "Advanced.HistoryRetention"),
    ];

    private static IEnumerable<(string, Type)> For<TSection>(params string[] labelKeys) =>
        labelKeys.Select(key => (key, typeof(TSection)));
}
