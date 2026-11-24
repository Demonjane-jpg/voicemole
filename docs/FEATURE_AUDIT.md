# Feature and button audit

Current update: [transparent typography, automatic imports, layout, and training improvements](IMPORT_AND_TRAINING.md). The prior counts/screenshots below describe the earlier revision.
October 14, 2026 (America/Vancouver). Tested on the RTX 4090 using synthetic speech. Personal voice library and preferences were not used for the UI audit.

## Results and boundaries

- **104 UI feature checks**, **85 button action paths**, including coverage of all **73 main-window buttons** and the four dataset-review actions. Actual WPF handlers ran in an isolated library. File-picker answers, model-worker replies, installers, browser/folder launches and playback were substituted for deterministic UI tests. Native caption commands used a substituted window-action sink. Research server Start/Stop also ran with the real installed local model during the backend audit.
- **36 theme/layout checks**: navigation, palette persistence, dropdowns, sliders, text contrast, visible live controls/meters, editor bounds, headings, native text-input hosts and hit targets, editable text, voice dropdowns, and minimum-size input bounds. All eight screens rendered in both themes and compact layouts. See [the reference dashboard revision](REFERENCE_UI.md) for artwork and current UI boundaries.
- **66 native checks**, **17 Python tests**, plus training-loss alignment and checkpoint recovery checks passed. Tests include a real worker crash, named pipes/shared memory, cancellation, corrupt media, independent oversampled peak measurement, source splits and retained tails.
- Published Windows build: **zero warnings and zero errors**.

UI command dispatch tests are not proof that an installer, driver or model works. The separate real backend checks below provide that evidence where available. Disabled buttons were also invoked directly to exercise their defensive guards.

| Screen | Verified in this audit | Remaining checks |
|---|---|---|
| Live Voice | Start/record preflight, stop cleanup, mute/bypass/favorite hotkey messages, settings persistence, model/monitor locks during jobs. Actual synthetic PCM recording writer preserves the final quiet sample. Real larger-model cross-process conversion and faster-model inference run on the GPU. | Physical microphone, headphone monitoring, CABLE routing, device unplugging, actual end-to-end latency and human delivery. |
| Speech Studio | Real media decode/analysis, full-length conversion, cleanup, Demucs separation, waveform final-sample coverage, loudness comparison and a known latency fixture. File-picking, preview/export and comparison-folder UI handoffs. | Matched human recordings against Voicemod; subjective naturalness and similarity. |
| Text-to-Speech | Real reference generation, 1.7B adapter validation, reload/generation from adapter and 0.6B test checkpoints. Three-paragraph generation: 110 words, 43.86 seconds; local Whisper recovered all words and lantern/silver/willow endings. Tests preserve paragraph pauses and keep breath markers out of speech-model input. | Listening for pronunciation, repetition, expression and target-voice consistency across longer passages. ASR is a diagnostic, not a quality rating. |
| Voice Library | Create/rename/save, favorites, reference/breath import, primary-reference removal, checkpoint/adapter selection and independent trained preview profiles. Fresh-library reads verify persistence. | Preview through the user's actual playback device and listening review of trained versions. |
| Training | Real synthetic import, preserved originals, Whisper preparation, source-separated padded clips, CAMPPlus analysis, editable source permission, review approval and transcript exports. Real adapter training validation and checkpoint reload; trainer resume/recovery regression checks. | New personal training runs, human dataset review and model-quality comparisons. Actual acquisition of user-approved YouTube clips is still pending; UI import handoff and prior metadata extraction were checked. |
| Research | Real Qwen3-8B server health/start/stop, public DDGS search and local interpretation. Partial search failures remain visible. Corrupt-cache/model-response recovery and a draft-source handoff to Training. | Reviewing candidate permissions and acoustic suitability. Public search is best-effort; one query failed during this run and the report marked it incomplete. |
| Settings / global actions | Device/setup refresh, themes, saved device/monitor/model preferences, adapter-training availability guard, installer/download command routing, local research startup, hotkey conflict reporting, export failures and cancellation. | Reinstalling runtimes or VB-CABLE was not performed; setup/download buttons were checked at their command boundaries. Native file-picker, Explorer/browser launching and audible playback were substituted in the UI suite. |

The latest 8-second larger-model stream delivered **383,040 input samples plus 4,800 samples of final context**, with **282.3 ms inference P95** and a calibrated **440 ms** processing window. These are synthetic pipeline measurements, not microphone-to-game delay. The earlier 30-minute run remains documented in `VALIDATION.md`; it was not repeated for these UI fixes. Physical GPU exhaustion/driver failure and a new 30-minute hardware session remain manual checks.

## Fixes and small additions

- Lock monitoring/model controls while audio starts/runs or a job is busy; save device, monitoring and model selections before a live session is started.
- Report hotkey registration conflicts instead of silently losing shortcuts.
- Preserve the final waveform bucket and bound its read buffer; recordings use unique filenames and retain the previous result if recording setup fails.
- Catch voice/settings/reference/folder/export failures. Windows export paths are compared without case sensitivity. Stop Preview and Open Comparison Folder are available directly.
- Correct missing source permission in dataset review; closing review without saving no longer reports a successful save.
- Reject empty imports before creating datasets; reject malformed/missing breath markers and oversized TTS paragraphs before loading the model.
- Recover damaged research caches and malformed model responses without losing usable citations. Cache keys include the requested search limit; manual links are bounded.
- Stop/cancel research startup cleanly. Adapter training is actually disabled in the UI until validation passes; the 0.6B alternative remains available.
- Review Sources for Training copies only candidate YouTube URLs, clears old permission text, and opens Training. It downloads nothing and cannot bypass source/dataset review.

## Voicemod comparison

The supplied Start Menu shortcut resolves to `C:\Program Files\Voicemod V3\Voicemod.exe`; its ProductVersion metadata reports `1.6.6`. The installation includes Voicemod audio-driver INF/SYS/CAT files and endpoint/setup utilities. No Voicemod settings or drivers were changed. Those files expose installation details, not model architecture or source code; this audit did not operate Voicemod's account/UI or record its output.

Voicemod's current official guide documents microphone/headphone setup, Hear Myself, voice/effect customization, Voicelab modules, soundboards and its virtual microphone. [Voicemod complete guide](https://www.voicemod.net/en/how-to-use-voicemod-complete-guide/)

My next convenience priorities from this comparison are a guided routing/microphone check, separate headphone-monitor volume, and editable hotkey assignments. Instant voice switching would require a deliberately managed transition and warm-up so it cannot interrupt words. These are recommendations, not implemented claims. Soundboards, singing and a dedicated virtual driver remain deferred under the accepted scope. Voicemole already adds local reference TTS, reviewed dataset training, explicit detail preservation and cited research, but listening comparisons are still required before claiming better audio quality.

## Reproduce

```powershell
./scripts/test.ps1
./scripts/test-features.ps1 -RealResearch
./scripts/test-themes.ps1
.runtime/seed/Scripts/python.exe tests/gpu_smoke.py --engine seed
.runtime/tts/Scripts/python.exe tests/gpu_smoke.py --engine tts
.runtime/tts/Scripts/python.exe tests/gpu_smoke.py --engine adapter
.runtime/tts/Scripts/python.exe tests/trained_tts_smoke.py
.runtime/tts/Scripts/python.exe tests/trained_tts_smoke.py --small
.runtime/tools/Scripts/python.exe tests/research_smoke.py
.runtime/tts/Scripts/python.exe tests/audit_tts.py
.runtime/tools/Scripts/python.exe tests/audit_tts.py --transcribe
.runtime/tools/Scripts/python.exe tests/audit_media.py --tools
.runtime/seed/Scripts/python.exe tests/audit_media.py --seed
```

`audit_media.py` requires `artifacts/fixtures/reference.wav` and `second.wav`, the generic SAPI fixtures created during this audit. Run GPU suites sequentially to avoid competing for VRAM. UI evidence: `artifacts/feature-qa/artifacts/feature-checks.json`. Backend reports/logs: `artifacts/tests/audit-*`. No synthetic test provides a subjective listening comparison.

