# Live preview implementation and verification

Completed 2026-10-14. Windows x64 executable: `Voicemole.exe` (100,327,412 bytes). Keep the workspace's `workers`, `.runtime`, and `data` folders with it. Previous executable: `artifacts/backups/Voicemole-before-live-preview.exe`.

SHA-256: `54A5E2EAD8113F39118760DB1E72D4870A4B8C7C426FC1437D1306D1C1E1A8DC`

## Completed functionality

- Genuine continuous microphone conversion into headphones, independent of recording and optional virtual output. Test Voice selects a compatible profile and starts private preview directly from the library.
- Confirmation before Test Voice interrupts an active recording or broadcast. Cancel preserves the session; confirm silences broadcasting, finalizes recording, then starts private preview. No automatic broadcast restart.
- Separate Voice Changer On/Off, Hear Myself, Original monitoring, headphone volume, mute, recording, and optional virtual-output controls. Original monitoring and recovery are local-only unless original broadcasting is explicitly enabled through bypass.
- Actual capture, converted-block, headphone-consumption, and virtual-output indicators. Errors, clipping, queues, native capture rate, inference percentiles, underruns, and diagnostic export are based on pipeline observations.
- Independent recording stop, aligned paired original/converted comparison files, optional loudness matching, peak-protected headphone-only comparison playback, and complete captured-tail flushing.
- Voice collection, favorites and persisted sorting, stable-ID rename, context menus, file locations, working profile settings, and confirmed deletion retaining recordings/datasets/checkpoints.
- Existing purple chrome artwork, both themes, and sharp native typography retained. Library and transport spacing use measured grids/scrolling. Existing import, training, research, studio conversion, TTS, and export controls remain available.

## Root causes addressed

Monitoring previously required a primary output device and could not toggle while running. Recording stop stopped the whole session. Headphone failures were not independently observed. Those paths now have separate destinations, recording boundaries, and recovery states.

The output-driven resampler wrapper treated short live packets as EOF. Capture now uses input-driven stateful resampling, flushes once at actual capture stop, sanitizes invalid samples before filtering, and detects clipping before stereo downmix. The [pinned NAudio resampler contract](https://github.com/naudio/NAudio/blob/v2.2.1/NAudio.Core/Dsp/WdlResampler.cs) specifies this distinction between complete input packets and EOF flushing.

A monitor could rejoin the short suffix of a split model block and starve at source/playback transitions. Complete model blocks are now handed off atomically, with a 40 ms startup jitter cushion. The final real workflow explicitly checks that restored monitoring has zero underruns.

Startup/stop races could create a late stream after cancellation. Session IDs, serialized UI transitions, worker start/stop locking, and synchronous failure silencing prevent stale output and automatic raw fallback. Live model startup uses cached components only. A WPF shutdown reentry and stale reference details after imports were also fixed.

## Verified behavior

| Check | Result | Evidence/boundary |
| --- | --- | --- |
| Real microphone/headphone UI workflow on final EXE | 30 passed; exit code 0 | `artifacts/live-workflow-qa/artifacts/live-workflow.json`; actual microphone, Seed-VC, WASAPI, recordings, playback device position, worker crash, confirmation/cancel, native-rate flush, and zero-underrun monitor restoration |
| Native UI feature checks | 134 passed; 96 action paths | `artifacts/feature-qa/artifacts/feature-checks.json`; real handlers, with documented picker/model/playback boundaries |
| Both themes / compact layout | 39 passed | `artifacts/theme-qa/artifacts/theme-checks.json`; native text, contrast, controls, hit testing, scaling; additional 96/120/144/192 DPI captures were inspected |
| Audio sample behavior | 27 passed | `artifacts/audio-tests/unit.json`; independent routes, failure silence, mute, paired durations, tails, invalid samples, and resampling packet invariance at 16/44.1/48/96 kHz |
| Core/media integration | 66 passed | Real named-pipe media worker, decoding, cancellation, corrupt-input recovery, worker crash, ring integrity, limiter, and tail tests |
| Python regressions | 47 passed | Import, reference preparation, training recovery, and live worker lifecycle/cache guards |
| Existing training regression checks | Passed | Acoustic-target alignment and checkpoint recovery; no new voice training was performed |
| Real GPU stream soak | 30 minutes passed | `artifacts/audio-tests/soak.json`; 86,400,000 captured samples, 86,404,800 delivered including nominal model context, complete paired recordings; this long run used a software sink rather than a physical headphone endpoint |
| Short real GPU/WASAPI loopback | Passed | Realism and faster eight-second tests consumed endpoint audio; nonzero loopback verified, zero reported steady-run headphone underruns; subjective listening not performed |

The final cached realism-model rerun also passed 34 audio checks, including nonzero WASAPI loopback, physical microphone capture, native resampling, full-duration paired files, and zero reported steady headphone underruns. Evidence: `artifacts/audio-tests/realism.json`.

## Measured performance and context

| Configuration | Calibrated block | Inference median | Inference p95 | Measurement |
| --- | ---: | ---: | ---: | --- |
| Realism, 30-minute stream | 460 ms | 266.9 ms | 287.7 ms | Per-block worker inference; not total monitored latency |
| Faster, dedicated short test | 240 ms | 126.5 ms | 143.7 ms | Per-block worker inference; not total monitored latency |
| Realism, final cached short rerun | 440 ms | 267.3 ms | 355.2 ms | Eight-second run including startup; not total monitored latency |

The final real UI workflow sampled capture/resampling callback CPU p95 at 0.370 ms; this is CPU work, not microphone/device latency. Calibration varies with current load. The headset microphone reported 16,000 Hz stereo; headphone endpoints reported 48,000 Hz stereo. Upsampling cannot restore absent microphone detail.

The retained 2.5 seconds of left context is historical audio. The separate 100 ms configured alignment/lookahead budget comprises 40 ms overlap, up to 20 ms alignment search, and 40 ms right context. Window placement and output cropping make it distinct from retained history, but SOLA alignment varies: it is not a measured fixed extra delay. The output jitter cushion and current queues must also be considered without counting buffered audio twice.

**Sub-100 ms converted monitoring has not been achieved. Acoustic end-to-end latency has not been measured.** First-output arrival, inference time, requested WASAPI periods, and queue estimates are not substitutes for it.

## Known limitations and manual verification

No human listening assessment of naturalness, target similarity, breaths, whispers, or sentence endings was performed. Programmatic finite/sample-count/loopback tests cannot establish those qualities. No claim is made that this version sounds better than Voicemod.

VB-CABLE was not installed on the tested system. Local monitoring without it was verified. Virtual-output isolation, failure silence, and raw-audio exclusion were tested at the sample-router boundary; actual Discord/game/OBS reception still requires the optional driver and receiving-app setup.

Physical unplug/reconnect, forced GPU exhaustion, and a 30-minute acoustic/headphone listening session remain manual checks. An owned AI worker was actually terminated and safe recovery verified. The long GPU soak verifies streaming continuity and duration, not physical device clock drift or audible quality.

Build/publish succeeded. NuGet's vulnerability feed was unreachable during restore (NU1900); cached pinned dependencies were used. No dependency versions were changed.

1. Launch the rebuilt executable; open Voice Library and select a profile with a local conversion reference.
2. Click Test Voice. Confirm interruption only if you intend to stop an existing broadcast/recording. Choose your physical mic and headphones if needed; no virtual driver is required.
3. Wait for Private Test ready. Speak with Hear Myself on and Original off. Try breaths, whispers, sighs, quiet consonants, and a softly finished sentence.
4. Toggle Hear Myself off/on, compare Original, and adjust headphone volume. Record and stop recording while conversion continues.
5. Record a short comparison; finish after the trailing breath. In Audio Settings, listen to both tracks with level matching. Check clipping and diagnostic counters.
6. End Test to close capture. For optional broadcasting, install VB-CABLE separately, select CABLE Input in VoiceMole, explicitly enable virtual output, and select CABLE Output in the receiving app.

Full operation and recovery instructions: `docs/LIVE_MONITORING.md`.

## Files changed

Audio/settings: `src/Voicemole.App/AudioService.cs`, `LiveAudioRouter.cs`, `StreamingCaptureResampler.cs`; `src/Voicemole.Core/Models.cs`, `AudioProcessor.cs`.

Desktop: `src/Voicemole.App/MainWindow.xaml`, `MainWindow.xaml.cs`, `MainWindow.Live.cs`, `MainWindow.Dashboard.cs`, `App.xaml`, `App.xaml.cs`.

Workers: `workers/worker.py`, `common.py`, `seed_engine.py`.

Verification/build: `src/Voicemole.App/MainWindow.FeatureAudit.cs`, `MainWindow.LiveAudit.cs`; `tests/Voicemole.AudioTests/Voicemole.AudioTests.csproj`, `Program.cs`; `tests/test_live_session.py`; `scripts/build.ps1`, `test.ps1`, `test-live-workflow.ps1`; the two live-monitoring documentation files.

Personal library and settings SHA-256 remained unchanged throughout the work: `voices.json` = `DF26766AA47FCFBC6071D88F4548C8AE52DEE6F603849CD5665492522C5BAEB4`; `settings.json` = `182CB62B2828F42B206FFF150F2791CE78C85532B5D488E7F61953F997AB0833`.
