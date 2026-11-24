# Validation on this PC

Current update: [transparent typography, automatic imports, layout, and training improvements](IMPORT_AND_TRAINING.md). The prior counts/screenshots below describe the earlier revision.
Validation date: October 14, 2026 (America/Vancouver). Hardware: RTX 4090, 24 GB VRAM; Intel i9-14900KF. Tests used generic synthetic speech fixtures, without recording the physical microphone or playing through a virtual cable. No personal voice was trained during implementation.

## Working integrations

- Larger and smaller Seed-VC models: real GPU conversion, streaming, and studio export. Conversion produces native 22,050 Hz audio; routing resamples to 48 kHz.
- Qwen3-TTS 1.7B Base: reference-based speech generation at native 24,000 Hz.
- 1.7B rank-16 adapters: one-step training, saved-weight reload, and generation succeeded. Measured peak allocated memory was 4.94 GiB. This validates the implementation, not the quality of a trained voice.
- Separate reviewed-dataset training: conversion checkpoints and immutable voice versions; 1.7B adapter and 0.6B supervised exports. The 0.6B export was reloaded and generated speech; its short training smoke test used about 8.85 GiB allocated memory.
- Dataset tools: actual FFmpeg decode, CPU Whisper transcription, source-level splits, retained contextual audio, Demucs separation, and GPU CAMPPlus consistency scores. Music/reverb and suggested nonverbal events still require listening review.
- Research: local Qwen3-8B through the pinned llama.cpp server plus public DDGS search produced a cited report. One search was rate limited and the report marked incomplete research. YouTube metadata extraction was checked against an accessible public tutorial; an unavailable test video returned a failure.
- All eight desktop screens were rendered and visually inspected in the current Cosmic/Ethereal revision. Launcher, setup checks, dependency locks, and self-contained Windows publication are included.

## Regression coverage

Final regression: **66 native checks and 17 Python tests passed**, plus the standalone training-alignment and checkpoint-recovery checks. The Windows application builds and publishes with **zero warnings and zero errors**. The current feature audit passes **104 UI feature checks** covering every main-window button; see [the feature audit and test boundaries](FEATURE_AUDIT.md).

Theme/layout validation: **36 actual UI checks** run in an isolated QA workspace. These cover rail navigation, live preflight and export availability, the header toggle, both Settings choices, saved preference reload, dropdown opening, slider commands, bounded resource dictionaries, at least 4.5:1 body-text contrast in both palettes, live-action/navigation/meter bounds at the minimum window size, fully visible default-size editor actions, and page headings at compact and narrow/tall sizes. All eight screens are rendered in both themes and in the compact layout. Reports and renders are in `artifacts/theme-qa/artifacts`, `artifacts/light-*` / `artifacts/dark-*`, and `artifacts/compact-*`.

The current Cosmic/Ethereal revision follows the supplied dashboard references with chrome frames, an embedded wordmark, a decorative violet orb, a functional audio gallery, and native reference-drop controls. Input-clipping warnings remain in the pinned live transport. The compact banner shrinks so both live meters stay visible above the transport. See [artwork and current UI verification](REFERENCE_UI.md).

Native checks exercise quiet endings, limiter flushing, callback-boundary invariance, finite output, shared-memory wrapping, actual duplex named pipes, FFmpeg jobs, corrupt media recovery, configuration backup, and a killed worker.

Python checks include an independent SciPy oversampled true-peak measurement, quiet/unvoiced audio preservation, overlap continuity, stable source splits, cancellation, corrupt media, provenance/deduplication, and a known routing-delay fixture. Separate tensor checks catch double-shifted TTS targets and current-frame leakage. Checkpoint recovery ignores incomplete writes and selects the highest complete step.

## Live performance

Short tests on an otherwise available GPU sustained the larger model with four diffusion steps and roughly 269–280 ms inference at the default 320 ms processing window. Concurrent heavy GPU load required a larger processing window. Automatic calibration increases that window while retaining the selected model and step count.

The 30-minute cross-process test report is in `artifacts/tests/stream-soak.json`; its progress and calibrated window are in `artifacts/tests/soak.log`. This exercises model inference, shared-memory delivery, bounded queues, and the native limiter. It does not measure microphone-to-game latency.

The completed run used a 780 ms calibrated processing window under concurrent GPU load. Inference P95 was **590.1 ms**. All **86,399,040 captured samples** were delivered, plus **4,800 samples of final model context**. Maximum sample peak was 0.87923; output remained below the limiter ceiling. No physical microphone or virtual cable was used.

After the audit fixes, an additional 8-second real GPU stream passed start/conversion/stop checks at a **320 ms window**, with **278.3 ms inference P95**. It delivered all captured samples and 100 ms final context. This short rerun validates the changed shutdown path; the sustained-run evidence remains the earlier 30-minute report.

## Issues fixed during the audit

- Pipe write errors now fail requests promptly; already-cancelled requests are not dispatched. Repeated worker cleanup is safe.
- Stopping is serialized, startup is blocked during cleanup, device cleanup continues after failures, and repeated failure callbacks are suppressed. Each live session starts with fresh limiter state and clipping counters; input-gain changes are smoothed.
- Active jobs prevent profile/model activation races. Recording/export errors and malformed adapter-validation metadata are reported without terminating the desktop app.
- Rejected training copies are removed from the generated training folder; revoking source approval also excludes its clips during dataset review.
- TTS checkpoints now publish an atomic pointer to a complete multi-file generation, retaining the previous complete checkpoint. Interrupted saves cannot mix new weights and old optimizer state. Prepared acoustic caches are keyed by file content.
- Conversion recovery selects the highest readable checkpoint and exports those selected weights even if the requested step target is already complete. GPU resume was verified from step 2 to 3. Adapter and 0.6B GPU resume, save, reload, and generation were also verified.
- Comparison exports use unique filenames and common true-peak headroom after RMS matching, preserving equal loudness for samples with different crest factors.
- The updated pastel retro UI has working sidebar navigation, an original vector pixel-city banner, and a pixel mascot. Screen renders were checked for contrast and layout.

## Checks requiring your setup and recordings

- Install VB-CABLE separately and choose the physical microphone, CABLE Input output, and headphone monitor. Then measure actual end-to-end routing delay. The app's live latency display is a pipeline estimate.
- Run varied human speech: whispers, breaths, sighs, laughs, plosives, sibilants, quiet endings, loud speech, pauses, and conversation. Verify disconnection/recovery with your actual devices.
- Evaluate long TTS passages for pronunciation, repetition, missing words, expression, and voice consistency.
- Compare loudness-matched Voicemod and Voicemole recordings of the same performance. Score naturalness, similarity, clarity, and retained details separately before promoting a trained voice.

The 400–800 ms realism delay is a target, not a measured hardware guarantee. Heavy gaming load can push estimated latency beyond it. Limiting cannot repair clipping already present in the microphone recording. No automated test establishes superiority over Voicemod.


