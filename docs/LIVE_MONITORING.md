# Live headphone monitoring and private voice tests

Launch `Voicemole.exe` from the project folder. Keep `workers`, `.runtime`, and `data` alongside it. The executable contains the desktop UI; local Python environments and model weights remain separate.

## Try your converted voice

1. Connect headphones and enable your microphone in Windows. Check Windows output volume and the headset's physical mute controls.
2. Open **Voice Library**. Select a profile with an imported reference and conversion capability, then click **Test Voice** (also available by right-clicking the voice).
3. VoiceMole opens **Voice Changer**, loads the model, and starts a private headphone session. Wait for **Private Test ready** before speaking. If needed, choose the physical microphone and headphone endpoints at the top.
4. Speak continuously. **Hear Myself** is live streaming, independent of recording. Leave **Original** unchecked to hear conversion. Check it to compare original microphone monitoring locally.
5. Adjust the nearby headphone volume slider. This does not change recording or broadcast gain. **Mute** silences all live destinations.
6. Turn **Hear Myself** off: conversion keeps running. Turn it back on to resume local playback. **End Test** stops the private session.

If a broadcast or recording is active, Test Voice asks before interrupting it. Cancel preserves the session. Confirm silences broadcasting first, finalizes the recording, and starts private preview. Broadcasting stays off afterward.

Turning **Voice Changer** off while Hear Myself is enabled leaves original microphone monitoring running locally. Turn Hear Myself off too to close capture. Original audio is never broadcast automatically.

Microphone capture and the Hear Myself toggle start off when the app launches. Device, volume, and source-mode preferences remain saved; restarting the app never opens the microphone automatically.

## Optional Discord / OBS / game routing

Local testing requires no virtual audio driver. To broadcast, install VB-CABLE separately, then expand **Audio Settings**, choose **CABLE Input**, and explicitly enable **Send to Virtual Microphone**. Select **CABLE Output** as the microphone in the receiving application. Headphones and the virtual output must be different endpoints.

Disabling Hear Myself does not disable broadcasting. Disabling broadcasting does not disable headphones. Windows default devices and external applications are not changed by VoiceMole. A broadcasting indicator reports delivery to the selected endpoint, not whether Discord is receiving it.

## Record and compare

**Record / Stop Recording** captures converted audio. Stop waits for the already-captured interval to pass through the model and limiter, then closes the file while conversion continues.

**Record comparison / Finish comparison** writes separate original and converted tracks for the same captured interval. Speak a short phrase and finish after the final word and breath. In Audio Settings, use **Listen original** and **Listen converted**. Playback uses the selected headphones only; the live headphone monitor is temporarily suspended during playback and restored afterward. **Match listening loudness** attenuates the louder recording; it never boosts quiet audio into clipping. Stop playback from the existing playback menu.

Files are under `data/recordings` and `data/comparisons`. Comparison metadata flags interrupted sessions and documents the nominal alignment; model/SOLA timing can vary. Comparison recordings are not acoustic latency measurements.

## Indicators and diagnostics

- **Microphone**: measured captured samples, peak level, silence, or missing callbacks.
- **AI**: converted-block arrival, inference duration, waiting, or failed processing.
- **Headphones / Virtual microphone**: samples consumed by each WASAPI provider, peak level, and route state. These indicate software delivery, not verified acoustic sound.
- **Input clipping**: full-scale microphone samples before processing. Output limiting cannot restore clipped source information.

**Audio Settings → Save audio diagnostics** saves sample counts, inference percentiles, queue durations, endpoint frames, underruns, and errors to `data/diagnostics`. Headphone and virtual-output queues are separate. Device failures are reported without silently substituting another destination.

If AI fails, virtual output is silenced. Retry conversion, or explicitly choose **Monitor Original Locally**. That recovery never enables broadcasting. Refresh disconnected devices while audio is stopped, then select the endpoint and restart. If a meter shows audio but you hear nothing, check Windows volume, the headset's output channel, hardware mute, and the selected device.

## What the latency numbers mean

The retained **2.5 seconds of left context** is past audio, not 2.5 seconds of additional waiting. The current **100 ms alignment/lookahead budget** comprises 40 ms overlap, up to 20 ms SOLA alignment search, and 40 ms right context. The source-detail window and output cropping place that region behind the newest captured input; it is separate from historical context. SOLA offsets vary, so this is a configured budget rather than a measured fixed delay.

Processing blocks accumulate input; inference and endpoint playback add scheduling and buffering costs. The UI labels their combined budget as an **estimate**, and reports capture callback CPU time, inference, and queues separately. Requested WASAPI periods are not measurements of physical device latency.

Output starts with a 40 ms jitter cushion, including after source/route transitions. Complete AI blocks are handed off atomically so a reattached monitor cannot begin from a short block suffix. Capture uses the input-driven [NAudio WDL resampler contract](https://github.com/naudio/NAudio/blob/v2.2.1/NAudio.Core/Dsp/WdlResampler.cs), retaining filter state between packets and flushing only when capture actually ends. Queue measurements already include buffered audio; they are not added again as a second jitter allowance.

The existing implementation uses blocks of at least 240 ms. Sub-100 ms converted headphone latency has **not** been achieved or claimed. A first-output arrival timestamp is also not end-to-end voice latency. Use **Voice Covers → Measure routing delay** with suitable recordings; correlation can be unreliable after voice conversion. Human listening and calibrated acoustic/loopback measurements remain separate checks.

## Manual listening and recovery checks

Test normal speech, whispers, breaths, sighs, quiet consonants, laughter, plosives, and a sentence ending softly after a pause. Listen for seams, pumping, missing syllables, and clipped endings. Compare original and converted recordings at matched levels. No automated sample or endpoint test establishes subjective naturalness or target similarity.

The tested JBL microphone endpoint reports 16 kHz stereo capture; its headphone output reports 48 kHz stereo. Routing at 48 kHz cannot restore detail absent from the microphone. If quiet sounds are already missing in the original comparison, check the microphone and Windows/device processing before judging conversion.

Verify Hear Myself, Original/Converted, monitor volume, Mute, recording stop, and optional virtual output independently. Unplug/reconnect the microphone and headphones and verify an actionable error and deliberate recovery. Confirm that a failed conversion or canceled Test Voice confirmation never starts original broadcasting. A physical unplug test and human listening cannot be replaced by injected errors.

## Verification commands

`scripts/test.ps1` runs core/media integration, sample-routing/recording tests, Python import/training regressions, and worker lifecycle race tests. `scripts/test-features.ps1` exercises native UI handlers with documented picker/model/playback boundaries. `scripts/test-themes.ps1` checks both themes and compact layouts.

`scripts/test-live-workflow.ps1` uses an isolated library and the real microphone, cached faster model, headphone WASAPI route, recordings, and an owned worker crash. It creates a runtime junction inside its QA folder; it does not edit the personal library.

The audio test executable supports `--gpu --hardware`, `--gpu --fast --hardware`, and `--soak`. These validate real conversion, endpoint loopback, timeline duration, and a 30-minute stream. Reports explicitly identify unverified human listening and end-to-end latency. Run GPU tests sequentially to avoid contaminating their performance measurements.
