# TypeWhisper for Linux

[![License: GPL v3](https://img.shields.io/badge/License-GPLv3-blue.svg)](https://www.gnu.org/licenses/gpl-3.0)
[![Linux](https://img.shields.io/badge/Linux-Desktop-FCC624.svg)](https://kernel.org)
[![.NET](https://img.shields.io/badge/.NET-10-512BD4.svg)](https://dotnet.microsoft.com)

Press a key, talk, and get clean, punctuated text in the app you are using. TypeWhisper can also transcribe audio files, record longer sessions, and rewrite selected text with an AI prompt. Local speech models keep your audio on your computer.

![The Overview page shows that dictation is ready, and lists recent dictations](docs/images/overview.png)

This is a fork of [csmashe/typewhisper-linux](https://github.com/csmashe/typewhisper-linux), the Linux port of the TypeWhisper project for macOS and Windows. It follows that repository and adds the changes below. The fork has no packaged releases, so you [build it from source](#install).

## What this fork adds

### An overlay you can act on

![While you speak, the overlay shows the sound level, time, language, target app and your words](docs/images/recording.png)

The Full overlay shows your words while you speak and lets you switch the profile or microphone during a recording. It warns you when the microphone is silent.

![After a dictation, the overlay offers Undo and Copy text](docs/images/delivered.png)

After a paste, you can undo it, swap in your original words, or copy the text. Undo is not offered in terminals, for typed text, or after an automatic Enter. If a transcription fails, **Try again** uses the saved recording. For a smaller overlay, select **Settings → Appearance → Size → Compact**, which shows only the state and has no Undo or copy buttons.

**Show floating control**, on the same page, keeps a small bar on screen. Hover over it for dictation, recorder and settings, or drag it to a screen edge.

### One-off instructions for selected text

![The prompt palette shows the rewritten text, with buttons to cancel, copy or replace](docs/images/prompt-palette.png)

Select text in any app and open the prompt palette. Pick a saved prompt, or type what you want done. You see the result before it replaces your text. Set the shortcut under **Settings → Shortcuts → Prompt Palette**, and choose an AI provider under **Modes → Prompts**.

### Search for any page or setting

![Search results for the word paste](docs/images/search.png)

Press Ctrl+K in the main window. Pages are grouped under Home, Vocabulary, Modes, Files and Settings, and settings save when you change them.

### A History page for fixing results

![History lists dictations beside a reading pane](docs/images/history.png)

Read an entry beside the list, compare it with your original words, clean it up again, or run it with another profile. The saved entry stays the same. See [Recover a dictation](docs/dictation-recovery.md).

### More models and hardware

- **Needle Whistle**: a small local engine for seven languages. It runs on the CPU.
- **transcribe.cpp**: a local GGUF engine with a model catalog, links to your own model files, and Vulkan support.
- **AMD MIGraphX and WebGPU** for sherpa-onnx, next to NVIDIA CUDA. The app reports the backend that is running, and why it fell back to the CPU.
- **Cleanup wait limit**: Medium and High cleanup fall back to local Light cleanup after five seconds by default.

### Light and dark themes

![The Appearance page in the light theme](docs/images/appearance-light.png)

The app follows the desktop theme, or you can choose one. You can also change the text size.

## What it does

- **Dictation**: toggle, push-to-talk, or both on one shortcut. Text is pasted, typed or copied, and you can choose the method per app.
- **Transcription engines**: local engines such as whisper.cpp, sherpa-onnx and GigaAM, and cloud engines through plugins. See [Transcription Engines](https://github.com/csmashe/typewhisper-linux/wiki/Transcription-Engines).
- **Graphics cards**: CUDA, Vulkan, MIGraphX and WebGPU, depending on the engine and your card. See [GPU and CUDA](https://github.com/csmashe/typewhisper-linux/wiki/GPU-and-CUDA).
- **AI cleanup**: removes filler words and fixes punctuation with the model you choose. With a cloud provider, your text leaves your computer. See [Text Cleanup](https://github.com/csmashe/typewhisper-linux/wiki/Text-Cleanup).
- **Spoken commands**: say a keyphrase, then an instruction, to edit the selected text. This is off by default.
- **Vocabulary**: a dictionary, term packs and snippets. The app can also learn from your corrections, which is off by default because it reads the focused field.
- **Profiles**: different settings per app or website.
- **Files**: batch transcription, watch folders, SRT and VTT export, and a recorder.
- **Automation**: a local [HTTP API](https://github.com/csmashe/typewhisper-linux/wiki/HTTP-API) and the `typewhisper-cli` [command-line tool](https://github.com/csmashe/typewhisper-linux/wiki/CLI).
- **Languages**: the interface is available in English, German, Spanish, Russian, Japanese and Simplified Chinese.
- **Your data**: export everything to one archive without API keys, or delete it all. See [Backup and Restore](https://github.com/csmashe/typewhisper-linux/wiki/Backup-and-Restore).

The current base version is 0.20.0. See its [release notes](docs/releases/v0.20.0.md).

## Install

You need the **.NET 10 SDK** and `python3`:

```bash
sudo dnf install dotnet-sdk-10.0      # Fedora / RHEL
sudo apt install dotnet-sdk-10.0      # Debian / Ubuntu
```

Clone this fork, then install the app for your user. The script adds a launcher and an icon, and bundles the plugins:

```bash
git clone https://github.com/jayshah5696/typewhisper-linux.git
cd typewhisper-linux
./scripts/install-linux-app.sh
```

On first start, a setup guide helps you choose a model and a shortcut, installs missing desktop tools, and lets you try a dictation. See [Requirements](https://github.com/csmashe/typewhisper-linux/wiki/Requirements) for the system libraries and optional tools.

The AppImage, `.deb`, `.rpm` and tarball on the [upstream releases page](https://github.com/csmashe/typewhisper-linux/releases) do not contain this fork's changes.

### Upgrade

```bash
git pull
just upgrade
```

`just upgrade` builds the app and plugins, tests the upgrade on a scratch copy, then installs it and restarts the app. Your settings, history and models stay in place. The test needs the downloaded Whistle model and a few desktop tools, including `mutter` and `xclip`. See [upgrade verification](scripts/verification/README.md). Without them, run `./scripts/install-linux-app.sh` again.

### Remove

`./scripts/uninstall-linux-app.sh` removes the app and keeps your data. Add `--purge` to delete your data too.

## Documentation

The [upstream wiki](https://github.com/csmashe/typewhisper-linux/wiki) has setup guides and troubleshooting. It describes the upstream app, so page names and screenshots can differ from this fork.

- **Start**: [Quick Start](https://github.com/csmashe/typewhisper-linux/wiki/Quick-Start), [Requirements](https://github.com/csmashe/typewhisper-linux/wiki/Requirements), [Wayland Notes](https://github.com/csmashe/typewhisper-linux/wiki/Wayland-Notes), [Troubleshooting](https://github.com/csmashe/typewhisper-linux/wiki/Troubleshooting)
- **Use**: [Dictation](https://github.com/csmashe/typewhisper-linux/wiki/Dictation), [Global Hotkeys](https://github.com/csmashe/typewhisper-linux/wiki/Global-Hotkeys), [Text Insertion](https://github.com/csmashe/typewhisper-linux/wiki/Text-Insertion), [Profiles](https://github.com/csmashe/typewhisper-linux/wiki/Profiles)
- **Plugins**: [Plugins](https://github.com/csmashe/typewhisper-linux/wiki/Plugins), [LLM Providers](https://github.com/csmashe/typewhisper-linux/wiki/LLM-Providers), [Plugin SDK](https://github.com/csmashe/typewhisper-linux/wiki/Plugin-SDK)

## Develop

```bash
just build        # Debug build with bundled plugins
just restart      # stop the idle app, build, and start the Debug build
just pre-push     # the checks to run before a push
just --list       # everything else
```

`just restart` keeps development plugins in `artifacts/local-dev/Plugins`. It uses your existing models and settings. The project's design notes are in [`lat.md/`](lat.md/lat.md).

## Project Layout

```text
typewhisper-linux/
├── src/
│   ├── TypeWhisper.Core/        # Shared core logic, data models, persistence, services
│   ├── TypeWhisper.PluginSDK/   # Plugin SDK for transcription, LLM, actions, and events
│   ├── TypeWhisper.Linux/       # Avalonia-based Linux desktop application
│   └── TypeWhisper.Cli/         # CLI client for talking to the local API
├── plugins/                     # Plugin source projects
├── scripts/                     # Linux build, deploy, and install scripts
├── docs/                        # Release notes, guides, prompts and README images
└── tests/                       # Automated tests
```

## Disable floating overlays

Launch with `TYPEWHISPER_DISABLE_OVERLAYS=1` to use desktop notifications instead of the recording overlay and floating Live Text window. Dictation and hotkeys remain available. This avoids invisible overlay windows blocking clicks on GNOME. Restart the app after setting or removing this environment variable.

## Optional crash and performance reporting

**Sending reports to Sentry is off by default.** If you turn on **Settings → Advanced → Send anonymous crash and performance reports**, the app sends diagnostic data to the upstream maintainer's Excel on the Web Sentry project: app version, OS and hardware details, engine and model names, error types and stack traces, and startup and dictation timings. Reports also include audio duration and transcript character count, but **never audio, transcript or prompt text, clipboard contents, window titles, or API keys**. Exception message text and persistent user or install identifiers are excluded.

You can turn reporting off at any time. It stops immediately, and queued reports are discarded. See the [Privacy Policy](docs/PRIVACY.md). Cloud transcription and AI providers have their own data flows, independent of this switch.

Two local options help with a support request instead. **Keep a local diagnostic log**, also on the Advanced page, records dictation steps, timings and error types in a file on your computer. **Settings → About → Export Report** saves a JSON description of the app's state. Neither contains audio, transcripts, prompts, names, file paths, API keys or error messages, and neither is sent anywhere.

## Contributing and support

For a problem with a change listed under [What this fork adds](#what-this-fork-adds), open a [pull request in this repository](https://github.com/jayshah5696/typewhisper-linux/pulls). Issues are turned off here. For anything that also happens in the upstream app, use the [upstream issue tracker](https://github.com/csmashe/typewhisper-linux/issues). Include your distribution, desktop, display server and the steps to reproduce the problem.

## License

GPLv3: see [LICENSE](LICENSE) for details. Trademark policy: see [TRADEMARK.md](TRADEMARK.md).

Copyright and attribution: see [NOTICE](NOTICE). TypeWhisper for Linux is © 2026 Excel on the Web and incorporates code from the upstream TypeWhisper project (© 2026 TypeWhisper).
