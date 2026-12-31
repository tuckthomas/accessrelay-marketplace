# AccessRelay · Hearing-Impaired Live Game Chat Closed-Caption Checklist

**Status (31 December 2026)** — Draft plan focused on **in-game voice chat** (where no per-speaker audio track or party API is exposed). Xbox Party Chat can use simpler party/API-based speaker differentiation separately; keep party-overlay support optional here. No implementation has started yet. Every box stays unchecked until the work is implemented and verified.

**Goal** — Give deaf and hard-of-hearing players real-time, low-latency closed captions formatted as `[username]: <spoken text>` by combining:

1. **Inbound Xbox spoken audio** tapped *before* local volume/mute attenuation so captions still run when speakers are muted,
2. **A local Speech-to-Text (STT) model** reusing Studio's installed `AudioModelCatalog.SpeechToText` families (`moonshine_asr`, `parakeet_tdt`, `qwen3_asr`),
3. **Bottom-left visual active-speaker detection** (volume/speaker icon + gamertag in online **in-game voice chat** — primary target is NBA 2K27 game chat, with an optional user-calibratable ROI for other games or overlays), and
4. **An optional user-chosen speaker recognition model** (defaulting to Studio's bundled `3D-Speaker CAM++` + `pyannote segmentation 3.0` via `AccessRelay.SpeakerHost.exe`, with optional Marketplace/custom ONNX selection) to disambiguate overlapping speakers, bridge indicator lag or HUD fades, and identify speakers in games without an indicator.

> **Visual evidence note (31 December 2026).** Sampled `ball-detector-data` review frames (`open-run-8ee843-main`, `open-run-410f25-final`, `theater-a85fb9-g1`, `theater-a85fb9-g2`) confirm the online HUD layout (e.g., Theater scoreboard and player nameplates), but no player was actively transmitting in-game voice chat in those frames. Stage 1 starts by capturing active-voice online game-chat clips (plus optional Xbox Party Overlay samples if needed) to record exact bottom-left coordinates, animated vs. muted icon states, and OCR legibility.

## Non-negotiable rules

- [ ] **Mute-safe audio tap.** Tap inbound Xbox audio *before* `playerVolume` / `muted` attenuation in both `GStreamerPeer.cs` (`decodedAudio` before `volume name=playerVolume`) and `MediaEngine/src/audio.rs` (`AudioEngine::decode_opus` before `volume_percent` / `muted`) so players who mute speakers still get full-scale audio into captions.
- [ ] **Zero blocking on real-time paths.** Use bounded drop-oldest audio ring buffers and frame-crop queues. Never block WebRTC audio/video decode, WASAPI render, RTMO pose, shot-release timing, or controller polling threads. Visual OCR yields whenever a shot is armed (mirroring `VisionHudOcrWorker.cs`).
- [ ] **Game-neutral Studio core vs. Marketplace ownership.** Studio owns generic audio tapping, resident STT and speaker-recognition workers, generic caption overlay rendering, and plugin contract interfaces. Marketplace owns the Studio sidebar workspace plugin (`plugins/studio/live-captions/`), transcript/voiceprint UI, and game-specific indicator profiles (e.g., NBA 2K27 online modes).
- [ ] **Graceful degradation at every layer.** Work with visual indicator only (no speaker recognition model), speaker recognition only (no visual indicator / unsupported game, labeling `[Speaker 1]: ` until named or auto-enrolled), or STT-only fallback (`[Unknown]: ` or unprefixed when disabled).
- [ ] **Privacy by default.** Captions, raw OCR text, and auto-enrolled session voiceprints stay in memory only unless the user explicitly opts into persistent voiceprint profiles or transcript export. Provide a one-click clear control.
- [ ] **Accessible output format.** Always render the `[username]: ` text prefix (never rely on color alone to distinguish speakers). Clearly distinguish interim (updating) from finalized captions, support configurable font size, contrast, opacity, and safe placement, and render on a non-activating click-through overlay so controller focus is never stolen.

## Ownership boundary

| Concern | Owner | Target files / notes |
| --- | --- | --- |
| Pre-mute inbound Xbox audio tap + optional WASAPI loopback | Studio (`AccessRelayStudio-Source`) | `RemotePlay/GStreamerPeer.cs`, `RemotePlay/MediaEngine/src/audio.rs`, `RemotePlay/RustMediaPeer.cs`; reuse `NAudio` capture patterns from `Audio/VoiceCommandSession.cs` |
| Self-speech / outbound voice correlation | Studio (`AccessRelayStudio-Source`) | `RemotePlay/GStreamerPeer.Voice.cs`, `Audio/VoiceSession.cs`, `Audio/SpeechPlayback.cs` |
| Persistent local STT worker (interim + final) | Studio (`AccessRelayStudio-Source`) | `tools/desktop/VoiceHost/Transcriber.cs`, `Audio/SpeechTranscriber.cs`, following `Audio/NeuralVoiceWorker.cs` `READY` handshake |
| Speaker-recognition model catalog | Studio (`AccessRelayStudio-Source`) | `Core/AudioModelCatalog.cs`, `Core/InstalledAudioModels.cs` (add `SpeakerRecognition` purpose alongside `SpeechToText`) |
| Persistent live speaker-embedding worker | Studio (`AccessRelayStudio-Source`) | `tools/desktop/SpeakerHost/Program.cs`, `Audio/SpeakerDetection.cs` (`--studio-speaker-embed-v1` alongside offline `--studio-speakers-v1`) |
| Low-priority bottom-left visual indicator & OCR | Studio (`AccessRelayStudio-Source`) | Reuse `Vision/VisionHudOcrWorker.cs` atomic crop slicing + `Windows.Media.Ocr`, yielding while a shot is armed |
| Click-through, non-activating caption overlay | Studio (`AccessRelayStudio-Source`) | `Desktop/DesktopGameNoticeWindow.xaml.cs`, `Desktop/DesktopXboxPlayer.cs`, `Desktop/DesktopXboxPlayer.Statistics.cs`, `Desktop/DesktopGameOverlay.cs` |
| Host contracts (runtime contract 39+) | Studio (`AccessRelayStudio-Source`) | `Core/GamePackManifest.cs` (currently `MaximumRuntimeContract = 38`), `Core/WorkspacePlugin.cs` |
| Live Captions sidebar workspace plugin & UI | Marketplace (`AccessRelayMarketplace-Source`) | `plugins/studio/live-captions/` (`IWorkspacePlugin`, sidebar page per `plugins/studio/README.md`) |
| Audio-visual fusion, voiceprint/alias manager & game presets | Marketplace (`AccessRelayMarketplace-Source`) | `plugins/studio/live-captions/` + optional title indicator profiles (e.g., NBA 2K27 bottom-left voice HUD & roster hints) |

> **Review · Verify audio mixing on Xbox Remote Play early.** Remote Play delivers one mixed stereo 48 kHz Opus stream containing game audio, commentary/crowd SFX, and voice chat together. Stage 1 must measure how often game commentary triggers false captions so we know whether VAD + hallucination guards suffice or whether optional dialogue isolation (`Assets/DialogueSeparation/mrx.int8.onnx` or a separate PC chat loopback source) should be enabled by default.

---

## Stage 1 — Evidence capture, audio reality check & held-out benchmark

- [ ] Capture ground-truth online **in-game voice chat** clips (primary target, plus optional overlay fallback):
  - [ ] **NBA 2K27 in-game voice chat** (Theater, Rec, Park/City, Pro-Am).
  - [ ] *(Optional)* **Xbox Party Chat Overlay** positioned in the bottom-left corner (party chat can otherwise use a simpler party/API path separately).
- [ ] Ensure captured clips include all hard cases:
  - [ ] Single speaker talking continuously and short callouts ("cut", "switch", "dot").
  - [ ] Rapid back-and-forth between 2+ teammates.
  - [ ] 2–3 overlapping speakers talking simultaneously.
  - [ ] Muted / static icon vs. active / animated / lit speaking icon.
  - [ ] Bright and dark court/menu backgrounds behind the bottom-left HUD.
  - [ ] Loud game commentary, PA announcer, and crowd SFX mixed with voice chat (and pure game-audio segments with zero chat).
- [ ] Document exact normalized bottom-left ROI bounds across `1080p` and `1440p` (including multi-row stacking when 2+ players speak at once) and verify icon pixel geometry / animation cadence.
- [ ] Measure **visual-to-audio onset and offset skew** (expected ~100–350 ms between badge lighting up and acoustic speech arriving on the Remote Play stream).
- [ ] Audit the **mixed-audio challenge** on Xbox Remote Play (single mixed stereo 48 kHz Opus track):
  - [ ] Measure false-caption rate on pure game commentary/arena audio without voice chat.
  - [ ] Benchmark whether lightweight VAD + hallucination filters are sufficient, or whether optional voice/dialogue isolation (`Assets/DialogueSeparation/mrx.int8.onnx` / RNNoise-style speech gate) or separate PC chat capture (WASAPI loopback for Discord / Xbox Game Bar) is needed.
- [ ] Build a private replay benchmark (outside git) with ground-truth timestamps, speaker gamertags, and verbatim transcripts to score:
  - [ ] Word Error Rate (WER).
  - [ ] Speaker Attribution Accuracy (SAA) — split by single-speaker visual present vs. overlap / no-indicator.
  - [ ] End-to-end caption latency (`p50` / `p95`, speech end → finalized `[username]: ...` on screen).
  - [ ] False captions per minute on pure game commentary / crowd noise.

> **Review · Keep benchmark media private.** Store recorded clips, extracted HUD crops, and transcripts outside both git repositories (matching `ball-detector-data/`).

---

## Stage 2 — Inbound audio capture & speech segmentation (`AccessRelayStudio-Source`)

- [ ] Add a non-blocking, **pre-volume / pre-mute** 16 kHz mono PCM tap in `src/AccessRelayStudio/RemotePlay/GStreamerPeer.cs`:
  - [ ] Branch off `decodedAudio` *before* `volume name=playerVolume` using `tee ! queue leaky=downstream ! audioconvert ! audioresample ! audio/x-raw,format=S16LE,rate=16000,channels=1 ! appsink drop=true max-buffers=...`.
  - [ ] Attach monotonic `CaptureTicks` aligned to `XboxFrameClock` / video `CaptureTicks`.
  - [ ] Verify identical PCM amplitude when Studio player volume is set to `0%` or muted.
- [ ] Mirror the exact same pre-volume / pre-mute 16 kHz mono PCM tap in `src/AccessRelayStudio/RemotePlay/MediaEngine/src/audio.rs` (`AudioEngine::decode_opus`) and `RustMediaPeer.cs` so GStreamer and Rust MediaEngine behave identically.
- [ ] Support an **optional secondary audio source** for players using external Xbox app / PC Xbox Party / Discord (WASAPI loopback or user-selected render/capture device, reusing `NAudio` patterns from `Audio/VoiceCommandSession.cs`).
- [ ] Add **self-speech gating / tagging**:
  - [ ] Correlate against Studio's active outbound voice, TTS, and soundboard streams (`RemotePlay/GStreamerPeer.Voice.cs`, `Audio/VoiceSession.cs`, `Audio/SpeechPlayback.cs`).
  - [ ] Let the user choose whether their own speech is **suppressed** or labeled **`[You]: `**, preventing misattribution to a teammate.
- [ ] Implement low-latency **Voice Activity Detection (VAD) & speech chunking**:
  - [ ] Use Silero VAD ONNX or `pyannote` streaming segmentation combined with energy/hangover hysteresis.
  - [ ] Maintain ~200 ms pre-roll so initial consonants/words are not clipped.
  - [ ] Emit interim partial chunk ticks every ~500–800 ms for live partial captions.
  - [ ] Close utterances on ~350–600 ms silence hangover, with a max segment cap of ~8–10 s to bound latency.
  - [ ] Add optional acoustic/MRX noise-vs-voice gating hook if Stage 1 shows game commentary causes frequent false triggers.
- [ ] Ensure bounded drop-oldest ring buffers so a stalled or slow STT/speaker worker never blocks audio decode or WASAPI playback.

---

## Stage 3 — Persistent local Speech-to-Text (STT) worker (`AccessRelayStudio-Source`)

- [ ] Extend `tools/desktop/VoiceHost/Transcriber.cs` (currently one-shot per WAV clip and exits) with a **persistent request-loop mode**:
  - [ ] Follow `Audio/NeuralVoiceWorker.cs` (`READY` handshake + length-prefixed binary/UTF-8 stdin/stdout protocol).
  - [ ] Keep the `audiocpp` ASR session resident in memory across utterances (zero cold-start penalty per line).
  - [ ] Handle clean cancellation, timeout recovery, automatic restart on crash, and idle unload (e.g., after 5 minutes when captions stop).
- [ ] Support all installed `AudioModelCatalog.SpeechToText` families:
  - [ ] `moonshine_asr` (Tiny 60 MB / Medium 316 MB, MIT) — lowest CPU latency, English.
  - [ ] `parakeet_tdt` (Parakeet v3 916 MB, CC BY 4.0) — high accuracy across English and 24 European languages.
  - [ ] `qwen3_asr` (Qwen3-ASR 0.6B 1.2 GB, Apache-2.0) — multilingual including CJK.
  - [ ] Expose user model selection and language setting (defaulting to the fastest installed model for live captions, distinct from `SpeechTranscriber.Installed()` which picks the largest for offline clips).
- [ ] Emit structured **interim partial** and **finalized** utterance events containing:
  - [ ] Utterance ID (so partial text updates in place without duplicating lines),
  - [ ] `StartCaptureTicks` / `EndCaptureTicks`,
  - [ ] Recognized text and confidence (when reported by the model),
  - [ ] Inference latency telemetry (`ms`).
- [ ] Benchmark **CPU vs. Vulkan/GPU** execution with Xbox Remote Play decode and RTMO pose active concurrently. Default to **CPU** (matching `Transcriber.cs` design of leaving the GPU to the game and RTMO) unless GPU headroom is proven safe.
- [ ] Add **hallucination & noise suppression guards**:
  - [ ] Drop empty/whitespace outputs and silence-triggered filler hallucinations.
  - [ ] Suppress repeated token/phrase loops and low-energy arena/crowd gibberish.

> **Review · Separate live STT model choice from offline clip transcription.** `SpeechTranscriber.Installed()` currently chooses `MaxBy(model => model.TotalBytes)`. Live captions should respect the user's explicit picker (favoring low latency like Moonshine or Parakeet v3 over the largest offline model).

---

## Stage 4 — Bottom-left visual active-speaker detector & OCR

- [ ] Add a low-priority background **visual speaker-indicator worker** (reusing `Vision/VisionHudOcrWorker.cs` atomic crop slicing + `Windows.Media.Ocr`):
  - [ ] Run at ~3–5 Hz only while live captions are enabled (and skip/slow down when audio VAD reports prolonged silence or use a cheap icon-change pre-check).
  - [ ] Yield immediately whenever a shot is armed or shot-release timing is active (never contend with Auto-Green).
- [ ] Implement the **configurable bottom-left ROI & presets**:
  - [ ] `NBA 2K27 Bottom-Left` preset (calibrated from Stage 1 active-voice captures).
  - [ ] `Xbox Party Overlay` preset (default bottom-left position, adjustable if user moved it).
  - [ ] `Custom ROI` mode with live box preview so users can support other games or repositioned overlays.
  - [ ] `Off (Audio only)` mode for games with no visual indicator.
- [ ] Build the **icon + gamertag parser**:
  - [ ] Detect active **volume/speaker icon** state per row (distinguish animated/lit talking icon from static/muted/crossed-out icon and non-chat HUD elements).
  - [ ] Run OCR on the gamertag text to the right of each active icon, handling **multi-row stacks** when 2+ players talk simultaneously.
- [ ] Add **gamertag stabilization & OCR cleanup**:
  - [ ] Temporal voting window (2–3 frames) before switching/dropping an active speaker label.
  - [ ] Edit-distance / homoglyph deduplication (`0`/`O`, `1`/`I`/`l`, `5`/`S`) so `[Im Tuck Da Duck]:` never flickers into `[Im Tuck Da Duek]:` mid-utterance.
  - [ ] Optional game-plugin roster boost (e.g., NBA 2K27 seeds known gamertags from scoreboard/lobby/nameplates to snap noisy OCR reads to exact gamertags).
- [ ] Emit timestamped `VisualSpeakerSnapshot(CaptureTicks, ActiveSpeakers[], SourceKind, Confidence)` records into a bounded **~10-second ring buffer** so utterances can query who was lit across `[UtteranceStart - LeadSkewMs, UtteranceEnd + LagSkewMs]`.

---

## Stage 5 — Optional user-chosen speaker recognition model & audio-visual fusion

### Speaker recognition model catalog & persistent worker

- [ ] Extend `Core/AudioModelCatalog.cs` and `Core/InstalledAudioModels.cs` with a new **`SpeakerRecognition`** model purpose (alongside `LiveVoice`, `TextToSpeech`, `SpeechToText`, `LanguageModel`):
  - [ ] Register Studio's bundled **3D-Speaker CAM++** (`embedding.onnx`, Apache-2.0, SHA-256 `98daf9bcf1c8abf3db374fec4c27a5eda7c58705bb3f180d057b085a72a88bb5`) as the zero-download built-in default (paired with bundled `pyannote segmentation 3.0` `segmentation.onnx`, MIT, for optional turn splitting during overlap).
  - [ ] Support optional downloadable, SHA-256-pinned ONNX alternatives (e.g., WeSpeaker ResNet34 / ECAPA-TDNN, NeMo TitaNet) with explicit license metadata, plus an optional custom verified ONNX slot.
  - [ ] Provide a clear user toggle to **enable or disable** acoustic speaker recognition.
- [ ] Add a persistent live embedding mode (`--studio-speaker-embed-v1`) to `tools/desktop/SpeakerHost/Program.cs` alongside the existing offline `--studio-speakers-v1` mode:
  - [ ] Keep `embedding.onnx` (and optional `segmentation.onnx`) resident in memory across requests.
  - [ ] Return an L2-normalized embedding vector per speech segment (minimum ~0.6–0.8 s voiced audio) in milliseconds, plus clean error/restart handling and idle unload.

### Audio-visual fusion & automatic voiceprint enrollment

- [ ] **Case A — Single visual speaker active during utterance:**
  - [ ] Attribute immediately to `[Gamertag]: `.
  - [ ] If speaker recognition is enabled and segment duration/SNR pass quality checks, update that gamertag's session voiceprint centroid (exponential moving average with outlier rejection so game commentary or brief crosstalk doesn't poison the voiceprint).
- [ ] **Case B — Multiple visual speakers active simultaneously (overlap):**
  - [ ] Score the segment embedding only against the enrolled voiceprints of the **currently lit** gamertags (narrow candidate set improves accuracy).
  - [ ] When `segmentation.onnx` detects a speaker turn inside the utterance, split and attribute each turn separately.
  - [ ] If the lit players don't have reliable voiceprints yet, label `[UserA / UserB]: ` transparently instead of guessing.
- [ ] **Case C — No visual speaker active (indicator lag, cutscene/loading screen, HUD off, or unsupported game):**
  - [ ] Match against enrolled session (and optional saved friend) voiceprints using cosine similarity with tunable threshold + second-best margin.
  - [ ] If matched, emit `[Gamertag]: `.
  - [ ] If unmatched, assign a stable session cluster ID (`[Speaker 1]: `, `[Speaker 2]: `) and **retroactively re-label** if that voice later speaks while a visual gamertag indicator is lit.
- [ ] **Case D — Speaker recognition disabled by user:**
  - [ ] Rely purely on the visual indicator timeline with a configurable holdover window (~500–800 ms) for brief icon flicker, falling back to `[Speaker]: ` when no indicator is visible.
- [ ] Support optional **persistent named voiceprints** (opt-in only for regular squadmates/friends), with display-name/alias override and one-click delete.

---

## Stage 6 — Closed-caption overlay, Studio sidebar plugin & UX

### Studio contracts & Marketplace sidebar plugin

- [ ] Bump host runtime contract (`Core/GamePackManifest.cs`, currently `MaximumRuntimeContract = 38` → **39+**) with game-neutral contracts for:
  - [ ] Live inbound audio / caption pipeline control and event streaming,
  - [ ] Visual speaker indicator providers (allowing game add-ons like NBA 2K27 to contribute title-specific ROIs and roster gamertags),
  - [ ] Caption overlay state push.
- [ ] Create `AccessRelayMarketplace-Source/plugins/studio/live-captions/` (`IWorkspacePlugin`, sidebar page per `plugins/studio/README.md`) with:
  - [ ] Master enable/disable toggle + quick toggle in Xbox player controls / optional hotkey.
  - [ ] **STT model picker** (linked to Marketplace Speech-to-Text downloads) and language selector.
  - [ ] **Speaker recognition** enable toggle + model picker (`Built-in 3D-Speaker CAM++` / downloaded ONNX / `Off`).
  - [ ] **Visual indicator source** selector (`NBA 2K27 Bottom-Left`, `Xbox Party Overlay`, `Custom ROI` with live preview box, `Off / Audio only`).
  - [ ] **Self-speech mode** (`Suppress`, `Label as [You]:`, `Ignore`).
  - [ ] Live scrolling **Transcript** panel (`[username]: ...` with timestamps, search, copy, opt-in save/export).
  - [ ] **Session Speakers** panel (rename/merge speakers, pin friend voiceprint persistently, hide/mute noisy speaker from captions, one-click clear session).
  - [ ] **Caption appearance controls:** font size, font family, bold/outline, text & background color/opacity, max visible lines (2–4), fade timeout, placement preset (top-center, bottom-center above scoreboard, custom safe zone — avoiding the bottom-left speaker HUD and top/center shot meter), and optional per-speaker name color accents (always keeping `[username]: ` text prefix).

### Overlay rendering & accessibility (`AccessRelayStudio-Source`)

- [ ] Render live captions on a dedicated **click-through, non-activating transparent layer** in:
  - [ ] `DesktopXboxPlayer` — working identically on both the XAML composed path and the HWND video path (mirroring `DesktopGameNoticeWindow.xaml.cs` / `DesktopXboxPlayer.Statistics.cs`).
  - [ ] `DesktopGameOverlay` — for external Xbox app / browser windows.
- [ ] Update interim captions in place smoothly without layout jitter or stealing focus; finalize cleanly with `[username]: <text>` formatting and auto-fade after the configured timeout.
- [ ] Add polite **ARIA live-region** announcements in the Studio UI transcript view for finalized lines only (opt-in, never spamming screen readers during rapid partial updates).

---

## Stage 7 — Verification, acceptance gates & rollout

### Automated tests (Studio + Marketplace)

- [ ] **Audio tap:** Confirm full-scale 16 kHz mono PCM arrives when `muted = true` / `volume = 0` on both GStreamer (`GStreamerPeer.cs`) and Rust MediaEngine (`MediaEngine/src/audio.rs` / `RustMediaPeer.cs`). Verify zero audio callback blocking when the STT worker is stalled (drop-oldest).
- [ ] **Resident workers:** Test persistent `VoiceHost` STT loop and `SpeakerHost` `--studio-speaker-embed-v1` loop for `READY` handshake, partial + final framing, crash/timeout recovery, idle unload, and clean shutdown with zero orphaned processes.
- [ ] **Visual indicator & OCR parser:** Test against synthetic and captured bottom-left crops covering single speaker, 2-speaker stack, muted/static icon ignored, bright/dark backgrounds, and fuzzy gamertag deduplication.
- [ ] **Fusion state machine:** Cover Cases A/B/C/D, visual-to-audio skew alignment, overlap disambiguation, retroactive cluster-to-gamertag binding, self-speech suppression/`[You]: `, and voiceprint outlier/poisoning rejection.
- [ ] **Overlay & UI:** Verify non-activation, click-through focus preservation, safe-area layout, and appearance settings (`GameOverlayChecks.cs` + Marketplace Vitest suite).

### Live acceptance gates on Windows (Xbox Remote Play + RTMO pose active)

- [ ] **Latency:** Speech end → finalized `[username]: ...` on screen **≤1.2 s p95** with Moonshine/Parakeet on CPU (interim partial **≤0.8 s**).
- [ ] **Speaker attribution accuracy (held-out online clips):** **≥95%** single-speaker with visual indicator present; **≥80%** indicator-absent / overlap with speaker recognition enabled.
- [ ] **No gameplay/timing regression:** Zero measurable increase in Xbox video frame drops, audio underruns, RTMO p95 frame time, or Auto-Green shot-release deadlines.
- [ ] **Mute-safe end-to-end test:** Play an actual online match with Studio output muted (`0%` volume) and confirm captions still attribute and display `[username]: ...` accurately.

---

## Evidence record

Fill in real measured values from the held-out online benchmark. Leave unknown cells empty or `Pending` — never fill unknowns with zero.

| Configuration (STT + Speaker + Visual + Isolation) | WER | Single-speaker SAA (visual) | Overlap / No-HUD SAA | False captions / min (game audio) | p95 latency (ms) | CPU / VRAM delta | Decision |
| --- | --- | --- | --- | --- | --- | --- | --- |
| Moonshine Tiny + Off + Visual only + None | Pending | Pending | Pending | Pending | Pending | Pending | Pending |
| Moonshine Medium + Off + Visual only + None | Pending | Pending | Pending | Pending | Pending | Pending | Pending |
| Moonshine Medium + 3D-Speaker CAM++ + Visual + None | Pending | Pending | Pending | Pending | Pending | Pending | Pending |
| Parakeet v3 + 3D-Speaker CAM++ + Visual + None | Pending | Pending | Pending | Pending | Pending | Pending | Pending |
| Parakeet v3 + 3D-Speaker CAM++ + Visual + MRX / gate | Pending | Pending | Pending | Pending | Pending | Pending | Pending |
| Qwen3-ASR 0.6B + 3D-Speaker CAM++ + Visual + None | Pending | Pending | Pending | Pending | Pending | Pending | Pending |

---

## Key architectural decisions & open questions

| Decision / Question | Choice / Status | Reason / Trade-off |
| --- | --- | --- |
| Tap audio pre-volume / pre-mute | Decided | Deaf/HoH players often mute game speakers; tapping post-volume would silence captions. |
| Persistent resident `VoiceHost` & `SpeakerHost` | Decided | Spawning a process per utterance adds cold-start lag and kills real-time caption responsiveness. |
| Default STT compute backend | CPU (pending GPU benchmark) | Matches `Transcriber.cs`; preserves GPU budget for RTMO pose, Xbox decode, and Auto-Green timing. |
| Caption speaker prefix format | Always `[username]: ` | Ensures clarity without relying on color alone; speaker colors are optional secondary accents. |
| Plugin placement | Studio workspace plugin (`plugins/studio/live-captions/`) | Works across all games; game add-ons optionally contribute title-specific indicator ROIs and rosters. |
| Voiceprint & transcript retention | Ephemeral in-memory by default | Protects player privacy; persistent friend voiceprints and transcript export are strictly opt-in. |
| Does mixed NBA 2K arena commentary require MRX / voice isolation? | **Open (Stage 1)** | Needs real mixed-audio capture measurement before paying extra CPU for dialogue separation. |
| Priority when both NBA 2K game chat and Xbox Party Overlay appear | **Open (Stage 1)** | Xbox Party Chat may move to a dedicated party/API path; if both overlays appear here, decide whether to prefer game chat, ignore party overlay, or merge rows. |
| Default safe caption placement across 2K modes | **Open (Stage 1)** | Must avoid bottom-left speaker HUD, bottom-right scoreboard, and top/center shot meter & feedback banner. |

## Related docs

- [voice-models.md](file:///m:/Elite_Script_Padforge_Instructions/AccessRelayStudio-Source/docs/voice/voice-models.md) — Studio STT models (`moonshine_asr`, `parakeet_tdt`, `qwen3_asr`), `audiocpp`, and MRX dialogue separation.
- [SpeakerDetection/README.md](file:///m:/Elite_Script_Padforge_Instructions/AccessRelayStudio-Source/src/AccessRelayStudio/Audio/SpeakerDetection/README.md) — Bundled `pyannote segmentation 3.0` and `3D-Speaker CAM++` ONNX models and SHA-256 pins.
- [accessibility-platform-roadmap.md](file:///m:/Elite_Script_Padforge_Instructions/AccessRelayStudio-Source/.agents/plans/completed/accessibility-platform-roadmap.md) — Studio's accessibility roadmap and conventions.
- [plugins/studio/README.md](file:///m:/Elite_Script_Padforge_Instructions/AccessRelayMarketplace-Source/plugins/studio/README.md) — Studio workspace plugin conventions.
