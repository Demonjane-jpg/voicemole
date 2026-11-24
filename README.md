# Voicemole

A personal Windows speech studio with local voice conversion, text-to-speech, voice training, and a research assistant. The desktop app is C#/.NET 10 + WPF; isolated Python workers run the voice engines on an NVIDIA GPU.

## Start on this PC

Double-click **Voicemole.exe** in this folder, or **Start-Voicemole.cmd**. The executable includes the Windows .NET runtime. Keep it in the Voicemole folder so it can find the voice workers, local models, and your library. The conversion, TTS, media tools, and research runtimes have been installed in this workspace. Model files stay under `.runtime/` and your library stays under `data/`.

1. Open **Voice Library**, enter a target voice name, and click **Create voice**.
2. Add a short, clear recording of the **target voice**. Your own microphone/recording is the input you will convert. Drop the file into Voice Library (a voice is created if needed), or use **Import from link** for public YouTube/direct media URLs. Voicemole preserves the original, selects a padded speech excerpt, and fills in the transcript locally. Correct words only if needed.
3. Use **Speech Studio** to convert recordings or **Text-to-Speech** to generate speech. Play the result and export a WAV.
4. For Discord, OBS, or games, install [VB-CABLE](https://vb-audio.com/Cable/) separately. Select **CABLE Input** as Voicemole's processed output and **CABLE Output** as the microphone in the receiving app. Use headphones for monitoring.
5. Select your physical microphone and target voice in **Live Voice**, then start conversion.

The reference is the voice you want to sound like. Training and inference run locally; recordings are not uploaded to cloud voice services. Online research sends text search queries to public search engines.

## Appearance

Use the **moon/sun button** at the top right, or **Settings → Appearance**. Your selection is saved and restored at launch. Cosmic dark mode uses black/violet space and reflective chrome; Ethereal light mode uses pearlescent white/lilac glass. Menus, sliders, scrolling, dataset review, and waveform inspection use the same theme.

The studio uses a labeled navigation rail, compact instrument windows, a pinned live transport bar, and collapsible monitoring/performance and sound controls. The banner and rail adapt to shorter windows. Live controls show what is needed before starting; preview/export actions become available after a result is generated. Device, monitoring and faster-model preferences persist before starting audio. Stop Preview and Open Comparison Folder provide direct playback/comparison controls; Settings reports unavailable global hotkeys.

The dashboard uses text-free edits of the supplied Cosmic/Ethereal artwork and reference proportions, including its chrome, violet orb, wordmark, and sidebar. Native controls handle navigation, reference browsing/drop, editable fields, and audio playback. Gallery lists local WAV recordings/exports. The playback strip shows the waveform and duration of actual selected audio; its export arrow and three-dot menu work. Input/output meters live inside their device panels; input-clipping warnings stay in the pinned live controls.

Artwork is embedded in the app. See [the current reference dashboard and verification](docs/REFERENCE_UI.md). Earlier generated assets and prompts are retained in [the historical artwork record](docs/COSMIC_UI.md). No remote artwork is loaded at runtime.

UI labels and editable text render as native glyphs with pixel alignment and per-monitor DPI awareness. Compact windows retain readable text rather than stretching raster lettering; long action labels have full-text tooltips. See [typography verification](docs/TYPOGRAPHY.md).

## Natural sound controls

- The hard noise gate is disabled. Gentle noise reduction defaults to 8%; expansion and compression default to off.
- Source-detail blending preserves aligned breaths/unvoiced details when conversion loses them. More blending can retain more of your original voice. Set it to zero for model-only conversion.
- Gain, expansion hold/release, and the output limiter control levels without trimming words or silences. Lower microphone/interface gain if the source is already clipped.
- Live realism uses the larger Seed-VC model and four diffusion steps. The default 320 ms processing window is calibrated upward when current GPU load needs more headroom; you can set it manually from 240–800 ms. Calibration preserves the chosen model and diffusion steps. More steps may improve conversion but cost processing time. Studio conversion uses 25 steps.
- The displayed live latency is a **pipeline estimate**, not a measured microphone-to-game delay. **Speech Studio → Measure routing delay** compares an impulse recording with its captured loopback.
- Recordings are finalized by flushing model context and limiter lookahead. **Finish recording + stop live** preserves the final tail.
- A GPU under heavy gaming load may require faster mode or fewer diffusion steps. The app mutes output and reports overload rather than accumulating an unlimited delay.

Conversion's native output is **22,050 Hz**, routed/exported at 48 kHz. TTS output is **24,000 Hz**. Resampling does not create additional recorded detail.

## Train a voice

1. Select the target voice profile. In **Training**, drop files/links or use Import. The app opens its own centered source-confirmation dialog; this is not a Windows permission request. Source details can be pending during preparation.
2. Open **Review sources + clips**. Listen for a consistent speaker, music, clipping, and room echo. Check the sources you want, then **Save review**.
3. Imports automatically **prepare transcripts + clips** and, when the conversion runtime is installed, run speaker-consistency checks. Use Prepare to retry. Original recordings remain intact; clips retain contextual audio, quiet endings, and nonverbal events. Speech transcription uses local Whisper and does not use a speech gate to discard audio.
   **Check speaker consistency** adds local CAMPPlus reference-similarity scores and flags possible changes for listening review. Scores are affected by delivery, noise, and recording conditions.
4. Review the prepared clips, correct transcripts, and check usable speech clips. Keep nonverbal annotations out of the transcript. Approve material in both the training and validation splits, then **Approve dataset for training**.
5. Start conversion or TTS training. A second original recording is required for independent validation; segments from one source cannot land in both splits. Split assignments remain stable when additional recordings are imported.
6. Use **Preview / activate trained version** to create a separate voice profile. Compare it against the previous voice before selecting your preferred version. Saved version files are immutable; later training does not replace an approved voice.

The step count is the total optimizer-step target when resuming. For example, raise a completed 200-step run to 300 to continue another 100 steps. Cancellation retains original files and the last complete checkpoint; work since that checkpoint may need repeating.

TTS checkpoints publish only after all generation files are complete and retain the preceding complete generation for recovery. Incomplete save folders are never selected for resume.

**1.7B TTS adapters** require a real GPU validation in Settings. The validation includes training, saved-weight reload, and inference. **0.6B supervised TTS** is the alternate training mode. Conversion and TTS use separate checkpoints because they perform different tasks.

Start with reference cloning, then collect clean, varied speech when similarity or expression is weak. Dataset preparation and training can preserve breaths, but model naturalness still needs listening checks. Pure nonverbal clips are retained as references rather than assigned fake spoken transcripts.

For TTS, add a reviewed breath clip in Voice Library and insert `{{breath:0}}` at the desired position in your text. Paragraph breaks preserve pauses; the app does not insert repetitive breaths automatically.

**Speech Studio** can preview gentle cleanup or separate vocals from background music locally. Inspect and listen to separation results before training; separation can introduce artifacts. Waveform inspection helps locate breaths and check complete endings.

## Research

In **Settings**, start the local research model. In **Research**, describe a target voice and optionally supply URLs. The assistant performs bounded public searches, analyzes imported local references acoustically, and creates a report with source links, inferred vocal traits, measured observations, and a dataset proposal.

Public search is best-effort and may return partial results or be rate limited. The report states gaps and accepts manual links. Written descriptions are not presented as audio listening results. **Review sources for training** copies candidate YouTube links into Training and opens a source-confirmation dialog when you import; research itself requires no Windows permission. It does not train automatically. Review and approve the dataset first. Paid services are disabled.

## Setup / build / install

Prerequisites for development: Windows x64, .NET SDK 10.0.401, Git, [uv](https://docs.astral.sh/uv/), and an NVIDIA driver compatible with the pinned CUDA wheels. Node.js 22+ supports public YouTube imports. Python is installed into the workspace automatically.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/setup.ps1 -Component All -DownloadModels
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/build.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/install.ps1 -DesktopShortcut
```

The installer publishes a self-contained Windows app into `artifacts/app` and optionally creates a desktop shortcut. Keep the workspace's `workers`, `scripts`, `.runtime`, and `data` alongside it; this is a personal installation, not a standalone EXE containing all model weights.

Setup can also run component-by-component from Settings. NuGet and Python packages are pinned; generated dependency locks are committed as source. Model revisions are recorded locally in `.runtime/model-lock.json`. The research server is pinned to llama.cpp build b11609.

## Verify

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/test.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/test-themes.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/test-features.ps1 -RealResearch
.runtime/seed/Scripts/python.exe tests/gpu_smoke.py --engine seed
.runtime/tts/Scripts/python.exe tests/gpu_smoke.py --engine tts
.runtime/tts/Scripts/python.exe tests/gpu_smoke.py --engine adapter
.runtime/tools/Scripts/python.exe tests/research_smoke.py
```

GPU tests use a generic synthetic test recording under `artifacts/fixtures`, not the physical microphone. The native cross-process streaming test supports `--stream-smoke` and `--soak` (30 minutes). Stop other GPU jobs before running it:

```powershell
dotnet run --project tests/Voicemole.SelfTest -c Release -- --soak
```

Reports and previews are under `artifacts/tests`. Automated checks cover audio continuity, quiet tails, independent true-peak measurements, source splitting, cancellation, corrupted media, named pipes, shared-memory integrity, and worker crashes. Hardware microphone/cable tests and subjective comparisons against Voicemod require your configured devices and matched recordings.

See [validation on this PC](docs/VALIDATION.md) and [the feature/button audit](docs/FEATURE_AUDIT.md) for tested integrations, test substitutions, Voicemod comparisons, and remaining hardware/listening checks.

Better-than-Voicemod quality is **not assumed**: use the comparison tool to level-match the same performance and score naturalness, voice similarity, clarity, and breaths/endings separately. Long-form TTS and diverse human performances need additional listening evaluation with your own references.

## Layout

- `src/Voicemole.App`: desktop UI, WASAPI routing, recording, monitoring, waveform inspection, dataset review, hotkeys, and GPU scheduling.
- `src/Voicemole.Core`: persistence, profiles/settings, audio DSP, named-pipe protocol, and shared-memory rings.
- `workers`: media preparation, Seed-VC/Qwen integrations, maintained trainers, public research, and downloads.
- `scripts`: reproducible setup, build, test, and personal installation.
- `data`: private references, original clips, datasets, immutable trained versions, exports, reports, and logs.

Speech is the first-release scope. Singing, soundboards, a dedicated virtual microphone driver, and public/commercial distribution are deferred.

The current layout, automatic import, and training improvements are documented in [IMPORT_AND_TRAINING.md](docs/IMPORT_AND_TRAINING.md).

Current engine roadmap and import/training recovery: [ENGINE_ROADMAP.md](docs/ENGINE_ROADMAP.md). Use **Training → Prepare this voice for training** to prepare retained full recordings already in Voice Library.
