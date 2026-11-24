# VoiceMole engine roadmap and import/training repair

October 14, 2026 · Windows 11 · RTX 4090

The first stage follows the requested priority: reliable import and training before adding engines. The supplied Start Menu shortcut was resolved to C:/Program Files/Voicemod V3/Voicemod.exe. Only shortcut/installation metadata was inspected; no proprietary implementation was copied or reverse-engineered.

## Repairs implemented

- **Real Whisper preparation failure:** NumPy confidence/count values could reach the JSON serializer, which rejected int32 and failed the final manifest save. Convert the measurements to standard Python numbers and regress NumPy scalar inputs.
- **Reference versus training:** Voice Library references were not automatically a full training dataset. Training now has Prepare this voice for training; it resolves the retained original media from reference metadata and prepares it without asking for re-upload or typed transcripts. Legacy references without metadata remain usable as inputs.
- **Batch recovery:** A failed file previously aborted the batch before returning a usable dataset ID. Persist the ID before work, retain each successful source, continue subsequent files, and return per-file failures. The desktop keeps the selected voice associated with that recoverable ID, and retains error details in the report.
- **Preparation recovery:** Never overwrite reviewed clip files in place. Reuse unchanged source preparations and preserve corrected text/approvals; build changed material in a separate generation and commit its manifest only after success. Repeating preparation can work from its cached data without loading ASR. Cancellation/failure leaves the previous generation intact.
- **ASR availability:** Unavailable transcription no longer prevents importing an otherwise decodable reference. Keep its original and a usable reference, mark transcription as failed with the actual cause, and retain speaker-only/reference preview options. Speech-conditioned training still requires recognized/reviewed words; no words are fabricated.
- **Training contract:** The reviewed manifest is authoritative. Reject unreviewed sources, missing/empty clips, source leakage across splits, and identical training/validation audio before GPU allocation. Stale JSONL exports cannot silently reintroduce rejected clips. Optimizer runs are keyed by reviewed audio/text/reference fingerprints; changed material starts a separate run with previous weights retained.
- **Adapter validation:** A requested first 1.7B training run validates a real adapter step/reload automatically before starting training. A failed validation prevents training. The Settings validation action and the 0.6B choice remain available.
- **Profile ownership:** Switching voices clears an unactivated training result belonging to another profile. Training state is visible in the page rather than hidden behind a dataset ID. Subprocess errors include the decoder/trainer reason instead of only an exit code.

The selected voice's dataset restoration already existed and was confirmed; that was not the missing connection. The important missing connection was getting full source recordings from Voice Library into Training.

## Use the repaired workflow

1. Add recordings or supported links to Voice Library, or import/drop full recordings directly in Training.
2. In Training, choose Prepare this voice for training to reuse that voice's retained originals. Confirm the visible source dialog; AI handles transcription and preparation.
3. Review sources and prepared clips, select usable material, and approve the dataset. One recording is enough for reference cloning; training requires independent training and validation recordings.
4. Choose conversion or TTS training, then preview the exported version before activating it. Repeating the same reviewed run resumes it; changing the material preserves the previous run and starts another.

No personal voice was trained by these checks. Synthetic fixtures are explicitly sourced from artifacts/fixtures. The personal voice library is not used as the test corpus.

## Architecture boundaries

| System | Current implementation | Subsequent work |
| --- | --- | --- |
| Audio core | NAudio/WASAPI capture, resampling, shared-memory PCM, managed workers | Physical device/cable latency and disconnect listening checks |
| Voice conversion | Separate Seed-VC streaming/studio integration | Matched quality/latency evaluation of an optional RVC backend |
| Training | Reviewed manifest, immutable preparation, fingerprints, independent validation, separate conversion/TTS trainers | Longer learning curves, similarity/expression scoring, dataset diversity and listening comparisons |
| Speech and singing | Local Qwen3-TTS speech/reference adapters | Singing-specific pitch/note/vibrato tests and separate backend; CosyVoice speech comparison |
| Research | Local Qwen3 assistant and bounded public DDGS research with citations | Better automatic source suitability proposals and measured trait extraction |
| Output and QC | Native limiter/meters, recording/export, VB-CABLE routing | Native driver development as its own tested packaging project |

Training remains serialized against live capture. These repairs retain the existing background/model worker separation; replacing every engine is not necessary to fix broken imports. Engine identity is part of run/profile selection rather than pretending one checkpoint is interchangeable across speech, singing and conversion.

## Verified upstream candidates and limits

- RVC's own repository reports approximately 170 ms end-to-end and about 90 ms with suitable ASIO support. Those are its reported configurations, not measured VoiceMole microphone latency. Benchmark with matched source audio and the actual routing on this PC. [Official RVC repository](https://github.com/RVC-Project/Retrieval-based-Voice-Conversion-WebUI).
- w-okada's repository documents RVC support in particular Windows editions and exposes buffer/chunk controls. Evaluate it as a streaming reference; do not assume every release/edition is the same engine. [Official voice-changer repository](https://github.com/w-okada/voice-changer).
- CosyVoice documents streaming speech synthesis and controllability features. Its repository redirects to QwenAudio/CosyVoice. It is a candidate for comparison against the current Qwen speech engine, with separately pinned dependencies and measured memory/latency before activation. [Official CosyVoice repository](https://github.com/QwenAudio/CosyVoice).
- WASAPI buffer ranges depend on the device/driver. Measure capture, queue, model, and output delay separately, plus microphone-to-receiver loopback; model inference time alone is not complete latency. [Microsoft low-latency audio documentation](https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/low-latency-audio).
- SysVAD is a driver sample requiring the Windows driver toolchain and dedicated deployment/testing. VB-CABLE remains the current routing option; this build does not install a VoiceMole kernel driver or alter Windows driver-signing settings. [Microsoft SysVAD sample](https://github.com/microsoft/Windows-driver-samples/tree/main/audio/sysvad).

RVC, CosyVoice and a singing engine were researched, not installed or exposed as placeholder features. Promotion requires measured throughput, stable tails/breaths, fault recovery, and loudness-matched listening comparisons. Superiority to Voicemod cannot be inferred from a successful build or a short training step.

## Validation artifacts

- tests/test_import_training_recovery.py: partial batches, recoverable IDs, ASR fallback, cached corrections/approval, append/cancel/failure immutability, NumPy serialization, manifest authority, independent splits, resume identity, failed adapter-validation gate, and readable decoder errors.
- tests/import_training_e2e.py: real decode/import, Whisper preparation, explicit synthetic review, cached-review preservation, 4090 adapter training/resume, version export/reload and generated finite audio. Report: artifacts/import-training-e2e/report.json.
- Existing native audio/worker, acoustic target alignment, checkpoint recovery, UI feature and theme checks are retained. Tests substitute picker/playback/worker boundaries in the UI; the synthetic pipeline separately tests actual backends.
- The earlier 30-minute live-conversion report remains historical evidence for the unchanged audio core. Physical microphone/VB-CABLE and perceptual superiority need listening tests; the current repair did not record the microphone.

## Completed checks in this revision

- Published Windows executable builds with zero warnings and zero errors.
- 66 native audio/worker checks, 43 Python regressions, acoustic-alignment checks, and checkpoint-recovery checks passed.
- 117 isolated feature checks exercise 87 action paths and all 75 main-window buttons; 39 theme/layout checks passed on the packaged executable.
- Real synthetic import and Whisper preparation succeeded after the NumPy serialization repair. Re-preparation retained the approved manifest byte for byte.
- The RTX 4090 completed optimizer step 1, resumed to step 2, exported a new adapter version, and reloaded it for finite 24 kHz speech generation. Validation losses were approximately 1.78756 and 1.72790. Peak allocated GPU memory was about 4.91 and 4.98 GiB. This short run verifies the pipeline, not a perceptual quality advantage.
- The direct integration harness was corrected to configure the same Hugging Face cache as the real worker before its reload check. Without that bootstrap the harness looked in the wrong cache and attempted network access; the application worker already configures it.
- First-time automatic adapter-validation failure is regression-tested with an injected failure. The actual trained/reloaded adapter and the existing GPU smoke implementation were tested separately.
- Missing optional SoX/flash-attn warnings were emitted by the model libraries but did not prevent training/resume/generation; this Windows path uses PyTorch SDPA and FFmpeg/soundfile decoding.
