# Dictation Pipeline

The dictation pipeline transforms microphone audio into typed text through voice activity detection, speech recognition, speculative text cleanup, and destination input delivery.

The pipeline spans components across [[src/TypeWhisper.Core]] and desktop input injectors in [[src/TypeWhisper.Linux]].

## Audio Capture and VAD

Continuous audio streaming relies on platform capture backends paired with voice activity detection to isolate speech segments from ambient noise.

The capture layer records 16 kHz mono PCM audio buffers. When voice activity begins, buffers accumulate into speech utterances. Silence detection triggers chunk finalization while avoiding mid-word audio clipping.

Speech before the first captured frame is lost, so only the start cue runs before capture. Volume ducking, media pausing, and the active-window lookup follow it.

[[src/TypeWhisper.Linux/Services/SoundFeedbackService.cs|The start cue]] ends in 100 ms of silence so that a built-in or USB output finishes sounding before capture opens. Bluetooth, HDMI, and unidentified outputs play later and get [[src/TypeWhisper.Linux/Services/SoundFeedbackService.cs|a further wait]]. Shortening either lets the cue into the recording.

[[src/TypeWhisper.Linux/Services/AudioRecordingService.cs|Audio capture]] reports the time to open the stream, the time to receive its first frame, and the length of leading silence. The final WAV uses the same session resampler as the preview.

The audio callback only queues frames. [[src/TypeWhisper.Linux/Services/AudioRecordingService.cs|A session timer]] converts queued frames to 16 kHz PCM on the thread pool and releases them, so stop converts only the last moment, whatever the recording length or preview mode. A conversion failure during recording fails the stop instead of returning audio with a gap.

## Speech to Text Routing

Audio segments are routed to the active ASR provider chosen in user configuration or overridden for specific application profiles.

Providers defined in [[plugin-system#ASR and Transcription Providers]] process the audio:
- Local offline engines (such as Needle Whistle or Sherpa-ONNX) perform immediate on-device inference without external network calls.
- Cloud providers (such as Deepgram, AssemblyAI, or Gladia) stream or upload audio over authenticated HTTPS endpoints.

[[src/TypeWhisper.Linux/Services/TranscriptionRequestRetry.cs|Cloud request retries]] handle brief provider outages. [[src/TypeWhisper.Linux/Services/TranscriptionUploadSplitter.cs|Upload splitting]] handles requests rejected for their size. Both file transcription and dictation use these policies.

[[src/TypeWhisper.Core/Services/VocabularyBoostingService.cs|Dictionary matching]] indexes candidates by token count and other properties before scoring. Spoken aliases for code and filenames can support the same replacement. Ambiguity is measured against the next distinct output.

[[src/TypeWhisper.Linux/Services/TargetAppCorrectionLearningService.cs|Correction learning]] checks focus and edits in the target field before learning a replacement. [[src/TypeWhisper.Core/Services/DictionaryService.Csv.cs|Dictionary CSV import]] reports skipped rows by reason and rejects invalid file headers before writing entries.

The browser profile lookup verifies the window and tab before using an address. When the website cannot be confirmed, a matching website rule that could disable screen or clipboard context blocks capture of that source.

## Streaming preview snapshots

Streaming previews replace the previous hypothesis. Polling previews retain their separate stabilization policy.

[[src/TypeWhisper.Linux/Services/StreamingTranscriptionCoordinator.cs|The coordinator]] joins completed segments with a space via [[src/TypeWhisper.Core/Services/TranscriptSegmentJoiner.cs|TranscriptSegmentJoiner]] (or newlines for speaker-labeled engines) plus the current hypothesis. [[src/TypeWhisper.Linux/Services/StreamingTranscriptState.cs|The transcript state]] accepts that complete snapshot without splicing an obsolete prefix into a correction; empty snapshots clear a retracted preview while ignoring an initial blank event when nothing has been shown. Session versions and commit revisions reject stale correction work in both modes. [[tests/TypeWhisper.Linux.Tests/StreamingTranscriptStateTests.cs|Focused tests]] cover corrections, retractions and concurrent callbacks.

## Streaming completion and close

Streamed text is delivered as soon as the provider confirms its last segment. The session then closes in the background.

[[src/TypeWhisper.PluginSDK/IStreamingSessionHealth.cs|A session]] reports a complete transcript once no further segment can arrive. [[src/TypeWhisper.PluginSDK/WebSockets/WebSocketSessionPump.cs|The WebSocket pump]] does so when it stops reading at the provider's terminal signal, and a worker stream when its finalize reply arrived. [[src/TypeWhisper.Linux/Services/StreamingTranscriptionCoordinator.cs|Finalization]] keeps its grace wait for late segments when a session does not report this, as with plugins built against an older SDK.

[[src/TypeWhisper.Linux/Services/DictationOrchestrator.cs|Teardown]] does not wait for the close handshake when the streamed text is usable. A faulted, empty, canceled, or incomplete stream closes first, because a batch request to the same provider can follow. The close is bounded and then aborts. The next dictation connects only after it, even when the earlier one was canceled, so a provider never serves two of these sessions at once. Audio spoken meanwhile waits in a bounded queue. When that queue fills, the stream is abandoned instead of losing audio, and the full recording is transcribed after the stop. A dictation that ends during the wait sends its recording after the close. App shutdown waits briefly and then drops the socket. [[tests/TypeWhisper.Integration.Tests/DictationStreamingCloseTests.cs|Close tests]] cover these orders with a provider that never answers.

## Speculative and Final Cleanup

Live text refinement runs speculatively during speech, while final cleanup applies authoritative prompt templates and LLM formatting on dictation end.

- **Speculative live cleanup**: Produces real-time draft suggestions for responsive visual feedback in the floating overlay. Discarded live drafts never record snippet statistics, increment dictionary counters, or pollute error logs.
- **Final cleanup**: When the user releases the dictation hotkey, [[src/TypeWhisper.Linux/Services/DictationOrchestrator.Recovery.cs]] passes the authoritative transcript and any opt-in screen or clipboard reference context to [[src/TypeWhisper.Linux/Services/LlmCleanupService.cs]], applying punctuation restoration, custom vocabulary substitutions, and LLM formatting rules before delivery. [[src/TypeWhisper.Linux/Services/ReferenceContextUse.cs|Reference-context tracking]] marks screen and clipboard references applied only after a cleanup request actually reaches the provider.

## Text Delivery and Clipboard Handling

Completed text is delivered to target applications using synthetic keypress simulation or clipboard paste operations.

Dictations are inserted in the order they were recorded. [[src/TypeWhisper.Linux/Services/DictationOrchestrator.Cancellation.cs|The orchestrator]] frees the insertion slot as soon as a text is delivered or never will be, so a slow History save or a failed dictation does not hold up the next one. A finished dictation that waits in the queue says so, and keeps its text in History if the user cancels it. Failures that plugins report while the text is kept are added to the result message.

On Linux desktops, input delivery interacts with the active display server:
- On X11, the app places text onto the system clipboard and dispatches paste shortcuts via tools such as `xdotool` or `xclip`.
- In [[src/TypeWhisper.Linux/Services/TextInsertionService.cs]], non-ASCII text falls back to clipboard paste when no Unicode-capable typing backend (`xdotool` or `wtype`) is available, avoiding dropped glyphs in `ydotool`.
- The Preserve clipboard content setting controls whether paste restores the prior clipboard payload or leaves the dictated text on the clipboard.

A clipboard write returns as soon as `wl-copy` or `xclip` exits, and retries `wl-copy` once if the first attempt times out. The daemon each tool leaves behind keeps the output pipes open, so [[src/TypeWhisper.Linux/Services/ProcessRunner.cs|the process runner]] does not wait for them after a successful exit. A failed exit still gets the normal drain, which keeps the tool's whole error message. Paste reads the clipboard back before it sends the shortcut, so the write itself needs no settling delay.

When accessibility confirms that the text arrived, the old clipboard is restored at once. Otherwise the dictated text stays for 750 ms after the paste shortcut, or 850 ms on KDE, because a busy target can read the clipboard late and would then paste the old content. For auto-Enter into an app that has never confirmed a paste, Enter waits only that floor delay while clipboard restoration still waits the full 2 s confirmation window.

[[src/TypeWhisper.Linux/Services/Insertion/RichClipboardWriter.cs|Rich clipboard restoration]] republishes captured X11 MIME payloads after Auto or Clipboard paste. On Wayland, [[src/TypeWhisper.Linux/Services/Insertion/WaylandDataControlClipboard.cs|clipboard restoration]] uses the compositor's data control protocol when available and checks that the app still owns the clipboard before restoring it. [[src/TypeWhisper.Linux/Services/Insertion/CompoundTextDecoder.cs|COMPOUND_TEXT decoding]] preserves clipboards whose X11 or Xwayland owner offers text only as `COMPOUND_TEXT`.

[[src/TypeWhisper.Linux/Services/TextInsertionService.cs|Text insertion]] avoids `wtype` for XWayland targets and for GTK3 or unverifiable paste targets on Sway. When it types with `wtype`, it splits the text into runs that avoid keycodes Chromium interprets as Escape or Backspace. The app reports clipboard fallback when safe direct Unicode typing is unavailable.

The orchestrator uses text around the caret when AT-SPI can read the target field. [[src/TypeWhisper.Core/Services/ProfileAutoEnterPolicy.cs|Profile auto Enter]] suppresses automatic submission after a processing or cleanup failure. A spoken Enter command is explicit and still applies.

At dictation start, [[src/TypeWhisper.Linux/Services/DictationOrchestrator.cs|the orchestrator]] checks that the tracked editable field still has focus before locking it. When paste lock captured only the start window, [[src/TypeWhisper.Linux/Services/TextInsertionService.cs|text insertion]] checks that window's focus before pasting. X11 can restore focus to the window. On Wayland the window must still have focus.

## Prompt palette

The prompt palette runs a saved prompt or a typed one-off instruction on the selected text and shows the result before it replaces anything.

[[src/TypeWhisper.Linux/Services/PromptPaletteService.cs|The palette service]] captures the selection, streams the reply into the preview, and inserts it only when the user accepts. Escape leaves the original text. Prompts that hand their result to a plugin action skip the preview. [[src/TypeWhisper.Linux/Services/PaletteTargetFocus.cs|Target focus restoration]] activates the originating window when the user accepts from an active palette; if the user switched away, the palette skips focus theft and copies the answer to the clipboard instead, keeping failed deliveries in [[src/TypeWhisper.Core/Services/RecentTranscriptionStore.cs|recent transcriptions]]. [[src/TypeWhisper.Linux/Services/PromptPaletteChoices.cs|The choices]] put the prompt used last on top and add the typed words as a one-off instruction.

## Dictation Recovery and History

History and recovery retain completed transcripts when delivery fails, subject to the user's retention and recording settings. They do not guarantee recovery of every interrupted capture or failed recognition.

History shows the list beside a reading pane. [[src/TypeWhisper.Linux/Views/Sections/HistorySection.axaml.cs|The search box]] filters after a short pause in typing, and never while the user edits an entry. An entry can be cleaned up again, or processed again with another profile; [[src/TypeWhisper.Linux/Services/DictationOrchestrator.Recovery.cs|both previews]] leave the saved entry, statistics, and learning data unchanged until the user copies the result.

If delivery fails, the recovery overlay opens the History entry where the user can copy the original or run cleanup again. History also summarizes transcription time and the provider, model, and time of recorded LLM calls. Detailed prompts and replies follow the separate provenance setting. See [[verification#Virtual Audio and Needle Smoke]].

When a transcription retry fails after producing new raw text, its transcription time follows that text. If the previous final text is kept, its model and processing summary stay attached to it, and Inspect adds the retry calls when provenance capture is enabled.

[[src/TypeWhisper.Linux/Services/SessionAudioFileService.cs|Capture retention]] uses zero to keep all captures forever, including unreferenced files. Positive day counts remove expired audio on startup and shutdown, even when History retains the transcript, and remove unreferenced captures when History is readable. Minus one deletes captures at shutdown. [[src/TypeWhisper.Core/Services/SettingsService.cs|Settings normalization]] and [[src/TypeWhisper.Linux/ViewModels/Sections/DictationSectionViewModel.cs|Dictation settings]] preserve these sentinel values.

[[src/TypeWhisper.Linux/Services/HistoryRetentionCoordinator.cs|History retention]] applies a separate policy to transcript records. Deleting a History record can also delete its recording, while [[src/TypeWhisper.Core/Services/HistoryService.cs|HistoryService]] keeps audio files still referenced by retained records during retention purges. Keeping both policies set to forever prevents automatic expiry; explicit History deletion can still remove audio.

Saving a dictation rewrites the whole history file and syncs it to disk. [[src/TypeWhisper.Core/Services/HistoryService.cs|History readers]] do not wait for that write, because Home and History read on the UI thread: until the write commits they get [[src/TypeWhisper.Core/Services/AtomicJsonStore.cs|the last committed snapshot]], never a pending or failed one. Reads that lead to cleanup still wait: finding orphaned recordings, and purging old records. [[src/TypeWhisper.Linux/Services/HistoryRetentionCoordinator.cs|Shutdown]] waits too, in every retention mode, so a dictation that is being saved is kept. Other stores keep waiting reads, because the plugin store contract lets an update mutate its snapshot in place.
