# Architecture

TypeWhisper Linux is structured into distinct .NET 10 assemblies and standalone plugins, separating domain abstractions, desktop presentation, plugin contracts, and automation.

The solution codebase is rooted in `src/` and tested across unit, integration, and UI test suites in `tests/`.

## System Overview

The application coordinates speech capture, transcription routing, text post-processing, and desktop input delivery across isolated functional layers.

```
+-------------------------------------------------------------+
|                      TypeWhisper.Linux                      |
|      (Avalonia Desktop UI, Linux Display & Input Host)      |
+------------------------------+------------------------------+
                               |
                               v
+-------------------------------------------------------------+
|                      TypeWhisper.Core                       |
|   (Audio Capture, Dictation Workflow, History, State)       |
+------------------------------+------------------------------+
                               |
                               v
+-------------------------------------------------------------+
|                   TypeWhisper.PluginSDK                     |
|         (ASR, LLM, TTS, Memory Provider Contracts)          |
+------------------------------+------------------------------+
                               |
                               v
+-------------------------------------------------------------+
|                          plugins/                           |
|   (Local Whisper, Sherpa, Cloud STT, LLM Cleanup, Memory)   |
+-------------------------------------------------------------+
```

## Core Subsystems

The [[src/TypeWhisper.Core]] library provides domain models, audio capture abstractions, transcription workflows, text transformation pipelines, and persistent storage.

Key responsibilities within [[src/TypeWhisper.Core]] include:
- Managing audio capture devices and buffer feeds.
- Orchestrating multi-stage dictation via [[dictation-pipeline]].
- Storing and querying dictation history and vocabulary overrides.
- Executing text replacement, formatting rules, and dictionary expansion.

## Plugin Architecture

External capabilities interface with the host application strictly through the shared [[src/TypeWhisper.PluginSDK]] contracts.

Plugins reside in the [[plugins]] directory and are packaged as standalone bundles containing their required dependencies. The host loads plugins dynamically at runtime, verifying binary compatibility against [[src/TypeWhisper.PluginSDK]] without permitting circular host dependencies or undocumented state sharing. See [[plugin-system]] for detailed lifecycle invariants.

## Desktop Integration

The [[src/TypeWhisper.Linux]] project hosts the desktop application using Avalonia UI and provides Linux display server integration.

It manages native windowing, floating control overlays, system tray integration, global hotkey registration, and clipboard manipulation across X11 and Wayland sessions. Detailed platform mechanisms are documented in [[desktop-linux]].

## CLI Interface

The [[src/TypeWhisper.Cli]] executable provides file transcription, control commands, and diagnostic inspection.

File transcription can run headlessly. Control commands communicate with the running desktop host; they do not replace that host's dictation lifecycle.

The app executable also accepts `record`, `status` and `--help`. [[src/TypeWhisper.Linux/Program.cs|`Program`]] answers these before any app startup work, so a desktop shortcut starts recording sooner, stdout holds only the reply, and the running app keeps its boot log.

## Navigation and search

The main window groups its pages under Home, Vocabulary, Modes, Files, and Settings, and one search box reaches every page and setting.

[[src/TypeWhisper.Linux/ViewModels/MainWindowViewModel.cs|The main window]] shows the pages of the open group only. Page names accepted by `--page` stay stable when a page moves to another group. Ctrl+K opens [[src/TypeWhisper.Linux/ViewModels/CommandPaletteViewModel.cs|the search palette]], which lists pages, actions, and the settings in [[src/TypeWhisper.Linux/Services/SettingsCatalog.cs|the settings catalog]]. Choosing a setting opens its page and section, scrolls to the control, and focuses it. [[tests/TypeWhisper.Linux.Tests/SettingsCatalogTests.cs|Catalog tests]] fail when a page has a setting that search cannot find.

Settings save when they change; there are no Apply buttons. [[src/TypeWhisper.Linux/Controls/ShortcutBox.cs|Shortcut boxes]] record pressed keys or accept typed text. Deleting one item takes effect at once and offers Undo through [[src/TypeWhisper.Linux/ViewModels/UndoBarViewModel.cs|the undo bar]]. Bulk deletes still ask first.

## Overview and settings

The Overview page says whether dictation is ready, names the one thing that blocks it, and lists recent activity.

Readiness is based on runtime services and required setup checks. Failed required checks prevent a ready indication; optional checks appear as a quiet row. While plugins load, the page says it is getting ready. Stale asynchronous refreshes cannot replace newer state. History, Profiles, and Plugins distinguish empty states, while Shortcuts and Dictionary put frequent controls first. Render tests cover six languages, two window sizes, and Light and Dark themes.

[[src/TypeWhisper.Linux/ViewModels/HomeSuggestionViewModel.cs|Home suggestions]] offer at most one card at a time, from local history only: add a correction the user keeps making, or create a profile for an app the user often dictates in. [[src/TypeWhisper.Core/Services/UsageSuggestions.cs|The suggestion rules]] skip what the user dismissed or already has.

Recent rows open the corresponding History entry and offer a Copy action. [[src/TypeWhisper.Linux/Controls/SearchableComboBox.cs|Searchable dropdowns]] let users filter long option lists by typing. [[src/TypeWhisper.Core/Models/AppSettings.cs|Settings saves]] retain unknown properties written by a newer build.

[[src/TypeWhisper.Linux/Services/UpdateCheckService.cs|Update checks]] run while the app is open. The window header grows when the update banner wraps its actions to keep the version readable. The setup guide stays available from Overview.

The Dictionary page can hold thousands of entries, so [[src/TypeWhisper.Linux/Controls/LongList.cs|its list control]] builds only the rows near the visible ones. It numbers its rows and keeps the focused one, because the panel reuses rows and Tab would otherwise skip or reorder them. [[src/TypeWhisper.Linux/ViewModels/Sections/DictionarySectionViewModel.cs|The page model]] changes only the entries that differ, which keeps the scroll position and the focus. Screen readers see the rows that exist, as in every other virtualized list.

Profile selection is painted by the rounded profile tile. The list item's theme presenter stays transparent so the desktop accent does not leak into square corners or the spacing below the tile.
