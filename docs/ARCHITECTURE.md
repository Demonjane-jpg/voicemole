# Voicemole architecture

## Processes and GPU ownership

The WPF shell owns the audio endpoints and durable voice library. Each engine has its own Python environment and worker process because Seed-VC and Qwen require different PyTorch/Transformers versions. Only the current user can connect to the control pipe. A serialized desktop job gate prevents live audio from overlapping preparation, setup, studio, or training jobs. Switching GPU engines releases the previous process and stops the owned research server.

The worker uses a one-thread job executor and a separate live-inference thread. Windows synchronous file handles serialize blocking operations, so control input uses `PeekNamedPipe` and bounded `ReadFile` calls rather than a blocking CRT read that would prevent response writes. Job cancellation is a control message; training children are terminated as a process tree when cancelled. Worker disconnection completes pending requests with an error and mutes live output.

## Control and PCM interfaces

Control messages are UTF-8 JSONL: `{id, method, args}` requests, `{id, result}` or `{id, error}` responses, and `{event, data}` notifications. Methods are fixed per worker; research text cannot create arbitrary shell commands.

Live PCM uses two current-session named mappings, each with a single producer and consumer. The mapping header stores signed 64-bit write/read sample counters at offsets 0/8, sample rate at 32, channels at 36, and capacity at 40. PCM begins at offset 64 and contains 192,000 float32 mono samples at 48 kHz. Producers publish their counter after writing samples. Overflow is reported instead of overwriting unread audio; an input queue above one second stops conversion.

The producer captures WASAPI audio, downmixes/resamples, and applies input gain. The worker preserves encoder/diffusion context, performs SOLA overlap alignment, converts at the model's native rate, and resamples to 48 kHz. Source-detail blending is aligned to the converted timeline. The shell applies optional expansion/compression, output gain, and a limiter with 5 ms lookahead and 4x intersample reconstruction. Stop waits for captured input and model context, drains the shared ring, flushes the limiter, and finishes recording/playback.

## Data and review

`VoiceProfile` holds separate conversion, fast-conversion, TTS, and adapter locations; target references/transcript; reviewed breath clips; provenance; dataset ID; favorite state; and audio settings. JSON persistence uses atomic file replacement.

Original imports are copied and identified by SHA-256. Dataset manifests record original/decoded locations, permission, source URL, acoustic observations, approved sources, segments, transcripts, nonverbal annotations, and stable source-level split assignments. Preparation retains context and does not use speech VAD to discard nonverbal audio. References used for TTS training come from the training split; validation recordings stay independent.

Approval is required before training. Resume state lives in a mutable internal training folder, while exported voice versions and their copied reference recordings live in immutable version directories. Activating a result creates a separate preview profile.

TTS LoRA is injected in place to preserve Qwen's custom talker methods. The trainer uses the text projection expected by inference (including the 0.6B model's different hidden width), acoustic tokens, frozen speaker conditioning for adapters, gradient accumulation/checkpointing, and atomic saved weights. It computes acoustic loss against explicitly aligned next-frame targets instead of applying a second causal shift, and subcode prediction uses the preceding frame's hidden state to avoid target leakage. A real training/save/reload/inference smoke check gates 1.7B adapter training.

## Boundaries

Public search and downloads require internet access. Voice processing and the research model run locally. Public search can be incomplete; reports distinguish measured audio facts from text-based inference. Source events are heuristic suggestions requiring listening review. Naturalness and identity similarity are evaluated through reference material and comparisons, not guaranteed by a successful technical smoke test.

VB-CABLE is an external signed driver. The application does not install a custom kernel driver or modify default Windows audio devices. Microphone/device/cable behavior still needs testing on the user's actual routing setup.
