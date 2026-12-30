# Desktop Linux Integration

The desktop shell integrates Avalonia UI with Linux windowing systems, display protocols, global input monitors, and audio daemons.

The presentation and system interaction logic resides primarily in [[src/TypeWhisper.Linux]].

## Display Server Compatibility

TypeWhisper supports both traditional X11 sessions and modern Wayland compositors through adaptive input injection and windowing backends.

Differences across display environments:
- **X11**: Full support for global shortcut grabbing via X11 hotkey hooks, window focus queries, and clipboard synchronization with `xclip` or native X11 atoms.
- **Wayland**: Global shortcuts use available desktop integration or the Linux evdev backend. Input delivery depends on compositor support and installed tools. Mutter RemoteDesktop input belongs to the isolated verification harness, not the production input backend.

[[src/TypeWhisper.Core/Models/ActiveWindowSnapshot.cs|Active-window snapshots]] carry the owning window `ProcessId` across X11, GNOME, Hyprland, Sway, and KWin, with `ProcessIdUnresolved` failing closed when KWin cannot read a PID. [[src/TypeWhisper.Linux/Services/ActiveWindow/AtSpiUrlExtractor.cs|AT-SPI URL extraction]] and screen-context capture reject mismatched or unresolved browser instances instead of borrowing another instance's URL or context, and [[src/TypeWhisper.Linux/Services/ActiveWindowService.cs|ActiveWindowService]] keeps explicit single-label intranet URLs from Chromium.

[[src/TypeWhisper.Linux/Services/ActiveWindow/BrowserExtensionContextStore.cs|Browser extension reports]] supply active tab URLs for website profiles. The [[src/TypeWhisper.Linux/ViewModels/Sections/ProfilesSectionViewModel.cs|profile editor]] allows website rules without browser accessibility. When a browser has URL profiles, dictation defers reference capture until profile matching can honor the final profile's screen and clipboard settings.

## Global Hotkeys and Short Cuts

System-wide push-to-talk and toggle shortcuts operate independently of active application window focus.

Hotkeys are registered at application launch. Key requirements include:
- Preserving custom user key combinations across application restarts.
- Resolving shortcut collisions gracefully with clear warning messages.
- Supporting push-to-talk (hold to record, release to transcribe) and toggle modes.

[[src/TypeWhisper.Linux/Services/Hotkey/DeSetup/DictationShortcutSpecFactory.cs|Shortcut validation]] rejects Ctrl+Alt+F1 through F12 because Linux reserves those chords for virtual-terminal switching. Dynamic prompt and profile bindings use the same restriction in [[src/TypeWhisper.Linux/Services/HotkeyService.cs|HotkeyService]].

## Overlay and Floating Controls

A lightweight, non-stealing overlay window provides immediate visual feedback on dictation state, audio levels, and live transcription drafts.

[[src/TypeWhisper.Core/Models/OverlaySize.cs|Two overlay sizes]] exist. Full also shows the profile, language, app, and live words, and lets the user switch profile or microphone during a recording. Compact shows state only. After a delivery the Full overlay can offer Undo, Use original, Copy, or Retry.

[[src/TypeWhisper.Linux/Services/DictationOrchestrator.Overlay.cs|Overlay actions]] offer Undo only for a paste that one undo keystroke can take back. Typed text, terminals, and text followed by Enter do not qualify, and the target window must still have focus. A silent microphone produces a warning while recording instead of an empty result later.

The floating widget in [[src/TypeWhisper.Linux/Views/DictationOverlayWindow.axaml.cs|DictationOverlayWindow]] maintains the following behavioral guarantees:
- The control is designed to preserve the target application's focus.
- The quiet control snaps to a display edge via [[src/TypeWhisper.Linux/Services/OverlayDocking.cs|OverlayDocking]]; when floating control docking is disabled, [[src/TypeWhisper.Linux/Views/DictationOverlayWindow.axaml.cs|DictationOverlayWindow]] tracks window-manager moves and persists settled custom coordinates.
- The dock hint stays on the screen it is dragged across.
- Mouse clicks beside the collapsed control or through transparent margins pass directly to underlying windows via [[src/TypeWhisper.Linux/Services/X11InputPassthrough.cs]].

[[src/TypeWhisper.Linux/Services/Hotkey/DeSetup/DesktopDetector.cs|Desktop detection]] selects notification-only mode on known tiling desktops or when `TYPEWHISPER_DISABLE_OVERLAYS=1`. This startup override suppresses overlays even when the saved floating-control setting is enabled. [[src/TypeWhisper.Linux/ViewModels/Sections/AppearanceSectionViewModel.cs|Appearance settings]] also hides overlay controls in that mode. Removing the override requires a restart.

[[src/TypeWhisper.Linux/Services/RecordingNotificationService.cs|Recording notifications]] report recording, processing, and terminal feedback only in notification mode. Overlay mode uses the floating controls instead; it does not also send recording notifications.

## Tray and appearance

The tray icon and its menu show whether a recording runs, and the app follows desktop theme, accent, motion, and text size choices.

[[src/TypeWhisper.Linux/Services/TrayIconService.cs|The tray icon]] adds a red dot and changes its title and its Start or Stop entry with the recording state. While the Recorder captures audio, a record button replaces the icon, and [[src/TypeWhisper.Linux/Services/RecorderIndicatorService.cs|a notification]] announces a recording started through the local API. [[src/TypeWhisper.Linux/Services/AccentColor.cs|The accent color]] is adjusted until text on it stays readable. [[src/TypeWhisper.Linux/Services/MotionPreference.cs|Reduced motion]] turns off animations when the desktop asks for it. A text size setting scales every type size in the main window.

## Audio device changes

The microphone preview follows changes to the system default input without restarting the app or interrupting a recording.

[[src/TypeWhisper.Linux/Services/AudioRecordingService.cs|AudioRecordingService]] releases a preview stream before refreshing PortAudio's device table and then reopens it on the current default. Changes during recording wait until capture ends. [[src/TypeWhisper.Linux/Services/AudioPlaybackService.cs|AudioPlaybackService]] holds its native audio reference only while a stream exists, so idle playback does not prevent device discovery. [[src/TypeWhisper.Linux/Services/PortAudioLifetime.cs|PortAudioLifetime]] shares PortAudio between both services, bounds native calls that can hang, and reports whether a refresh actually rescanned the devices.

A dictation that follows the default input refreshes the table before opening the microphone only when [[src/TypeWhisper.Linux/Services/DefaultDeviceWatcher.cs|the watcher's device list version]] moved or is unknown, because the refresh delays capture. If opening on an unrefreshed table fails, capture refreshes it and tries once more.

[[src/TypeWhisper.Linux/Services/DefaultDeviceWatcher.cs|Default-device monitoring]] excludes changes caused by opening the app's own preview stream, preventing an Automatic microphone preview from repeatedly reopening itself, and synchronizes teardown on shutdown so `pactl subscribe` is not orphaned.

[[src/TypeWhisper.Linux/Services/SigtermShutdown.cs|SIGTERM shutdown]] routes termination through normal teardown while [[src/TypeWhisper.Linux/Services/AudioDuckingService.cs|AudioDuckingService]] and [[src/TypeWhisper.Linux/Services/MediaPauseService.cs|MediaPauseService]] restore ducked volumes and paused media and refuse late changes, with a forced exit fallback if the UI thread is blocked.

[[src/TypeWhisper.Linux/Services/AudioDuckingService.cs|Audio ducking]] watches for playback streams that start during a recording and respects manual volume changes. It saves the original volume before lowering a stream so the next launch can restore volumes left low after a crash.

## Watch folder

The watch folder transcribes audio files that appear in one folder. Subfolders are not watched, and each file version is processed once.

[[src/TypeWhisper.Linux/Services/WatchFolderService.cs|The watch folder service]] queues only the file that a create, change, or rename event names, so the cost of an event does not grow with the folder. Files are processed in the order they arrive.

The watcher clears a denied path when the file is deleted or renamed, so a replacement can be considered on a subsequent event. A periodic scan also retries a denial whose history write failed. The watcher rescans the folder if it loses events.

## Desktop startup

A GUI instance holds an advisory lock for its profile through shutdown. Other launchers forward their requests over the control socket.

[[src/TypeWhisper.Linux/Services/Ipc/GuiInstance.cs|The instance guard]] coordinates socket startup with the lock. [[src/TypeWhisper.Linux/Services/MisplacedProfile.cs|Profile migration]] checks for a legacy data folder and coordinates with the instance using it before moving it.

Help, status, and recording commands bypass desktop startup. Opening the desktop app creates missing data folders and reports a creation error before trying to open a window.

A full scan in name order runs at start, after a watcher error such as an event overflow, and every 5 seconds. The periodic scan also finds files that changed while they were being transcribed, and files in a folder that was removed and created again.

## Interface language changes

Changing the interface language refreshes displayed labels and status messages while preserving current operations and unsaved plugin settings.

[[src/TypeWhisper.Core/Services/DefaultItemNames.cs|Default item names]] retain a stable identity so translated built-in profile and prompt names can follow the interface language without replacing user names. [[src/TypeWhisper.Linux/ViewModels/Sections/AboutSectionViewModel.cs|About status messages]] retain their localization keys and arguments for redraws. [[tests/TypeWhisper.UiTests/PluginDraftLocalizationTests.cs|Plugin draft tests]] verify that language changes preserve edited settings and their saved baseline.

[[src/TypeWhisper.Linux/ViewModels/Sections/ProfilesSectionViewModel.cs|The profile editor]] preserves drafts while built-in names change language and clears selection when the selected profile no longer exists. [[tests/TypeWhisper.UiTests/ProfilesSmallWindowTests.cs|Profile layout tests]] exercise setup controls across all six languages after shared profile changes.

[[tests/TypeWhisper.UiTests/SettingsLayoutTests.cs|Settings layout checks]] expand the acceleration section and exercise the model picker, dictionary fields, diagnostics, and snippets at narrow window widths. Shortcut feedback appears beside the affected shortcut field. Messages for the whole page appear below the scroll area.

## Native Dependencies and Packaging

The Linux application packages required platform runtimes and desktop utilities for standard distributions.

Scripts in `scripts/` provide installation, packaging, and upgrade orchestration:
- `scripts/install-linux-app.sh` publishes precompiled (ReadyToRun) binaries and installs them for the current user.
- `scripts/lib/prune-foreign-runtimes.sh` removes native libraries for other platforms from both local installs and release packages. The target platform's own libraries always survive.
- `scripts/upgrade-local-app.sh` builds and verifies the payload, then installs and restarts the app while preserving user profiles, models, and history.
- `scripts/lib/managed-artifacts.sh` records a fingerprint of each installed folder and refuses to replace one that was changed by hand. Fingerprints do not depend on the shell's locale. Those recorded in a locale's order by older installers remain valid.
- Packaging bundles shared dependencies, desktop launcher files, and icon assets.
