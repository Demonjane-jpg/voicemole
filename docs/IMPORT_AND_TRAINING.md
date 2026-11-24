# Transparent UI, automatic imports, and smarter training
October 14, 2026 · America/Vancouver

Current import/training recovery and corrected validation: [ENGINE_ROADMAP.md](ENGINE_ROADMAP.md). The checks below describe the prior revision.

## UI and layout
Normal text is native WPF glyphs over text-free artwork. Flat label/button backings were removed; editable fields retain their original glass texture. SharpTypography still renders glyphs at their final size, with native selection/caret, Display metrics, layout rounding, and PerMonitorV2 awareness. Artistic VOICEMOLE wordmarks remain artwork.
The voice selector no longer layers an extra chevron or baked placeholder under a name. Long names trim. Job status, progress, and cancellation share a bounded strip beside the mode tabs, above the editor. They do not cover playback; full status text is available in its tooltip. Training's optional IDs, source notes, and batch links are tucked into an expander. Scrolling page contents are clipped to the workspace. Review tables have bounded column widths and wrapping actions.

## Import workflow
- Drop one or more audio/video files or public links in Voice Library, browse files, or choose Import from link. A first file creates a profile automatically. Tools retain the original media, choose a short speech excerpt with contextual padding, save local Whisper transcription and analysis, and keep source metadata in reference.json. Ordinary imports do not require typing a transcript.
- Public YouTube clips use yt-dlp; direct HTTP/HTTPS media files use a bounded downloader. Webpages requiring an embedded-player extractor return a useful error. Online media is capped at 512 MB and local media at 2 GB. Access restrictions and site changes can still prevent acquisition.
- Training imports show an owned, centered app dialog with origin choices, optional details, confirmation, and cancellation. There is no Windows permission to approve for research/source provenance. Unknown permission may remain pending while the app prepares material for review. It does not infer permission from a URL or automatically approve training.
- Training imports prepare transcripts and clips immediately, and run CAMPPlus consistency checks if the conversion runtime is installed and the checkbox is enabled. Failure of an optional check leaves the prepared dataset available. Prepare can retry transcription.
- One recording can produce a reference/preview dataset. Training approval still needs two distinct recordings, reviewed sources, and reviewed speech in independent train/validation splits. Existing split assignments remain stable.
- Existing reference profiles with missing transcripts receive automatic preparation before reference-based TTS or adapter validation. No recognized words means speaker-only TTS cloning remains possible; speech-conditioned adapter validation asks for a speech clip rather than demanding manual transcription.

## Training changes
Preparation prefers nearby pauses while retaining every source sample in padded clips. Breaths/nonverbal annotations remain separate from spoken transcripts. Word confidence, clipping, speech coverage, and review flags inform reference selection; quiet amplitude is not a rejection rule. A preparation report recommends collecting varied clean recordings and an optimizer budget. Approved references are selected from the training split, excluding validation and rejected clips.
The maintained Qwen trainer uses gentle warmup and cosine learning-rate decay, evaluates up to four independent validation clips at checkpoint intervals/final steps, and saves train/validation loss and learning rate in metrics.json. Validation does not update model weights. Resume retains optimizer progress. Native reviewed-dataset approval and checkpoint-version activation remain explicit.
These changes improve preparation and make overfitting visible; finite loss is not proof of voice similarity, natural breathing, or perceptual superiority. Listening comparisons still determine which voice version to use.

## Verification
- Packaged executable: root Voicemole.exe, Windows x64, self-contained compressed single file. Keep it in the workspace with workers, models, and data.
- 26 Python tests: source originals, automatic transcripts, retained tail context, nonverbal/no-word behavior, corrupt media, direct-URL bounds/HTML rejection, cancellation, automatic unreviewed preview, stable independent splits, approved reference selection, quiet-material retention, schedule behavior, and existing audio/recovery regressions.
- 68 native checks with --integration --reference-import: actual named-pipe worker dispatch, FFmpeg, local automatic Whisper transcription, original/excerpt persistence, audio/ring tests, and worker-failure recovery.
- Real RTX 4090 adapter training on generic synthetic recordings: step 1 and resume to step 2 completed with finite held-out validation losses (1.85087 and 1.89520); peak allocated GPU memory approximately 4.50 and 4.57 GiB. The second step's rising validation loss illustrates why training loss alone is insufficient. Test outputs are under artifacts/smart-training-qa, and no personal voice was trained.
- Separate acoustic-target alignment and checkpoint-recovery regression scripts passed. Real training used PyTorch SDPA; optional flash-attn and SoX availability warnings did not prevent the checks.
- 114 isolated feature checks cover 86 action paths and all 74 main-window buttons, including the owned dialog, cancellation, first-file profile creation, automatic speaker-analysis handoff, and job-strip placement. 39 theme/layout checks include transparent caption backgrounds, correct artwork dimensions, and unclipped compact device-header glyphs. Build and publication completed with zero warnings and zero errors.
- UI audit/render reports are under artifacts/feature-qa/artifacts and artifacts/theme-qa/artifacts. QA uses separate libraries and marker-guarded test paths. Button audits substitute worker calls, file pickers, playback, and external launch boundaries; backend/GPU tests above are separate.
- New YouTube downloads were not performed against arbitrary public videos in this revision. Mocked acquisition/handoff tests and direct-media handling do not guarantee every site/video is accessible. Physical microphone/cable listening and multi-monitor dragging remain separate hardware checks.

## Artwork provenance
Built-in image generation mode: **edit**, precise object removal. References: src/Voicemole.App/Assets/cosmic-reference-v3.png and pearl-reference-v3.png. The original references remain intact. Clean plates were inspected, copied into Assets, and embedded as cosmic-clean-v4.png and pearl-clean-v4.png (1672 × 941). No Python raster editing was used. The edit targets the ordinary lettering and waveform, keeping the original design; this is not a claim of pixel identity in every decorative region.
Generated originals:
- C:/Users/user/.codex/generated_images/01a13895-1876-7ec2-9b6c-4e830ca084e4/exec-b5732952-e2de-483d-9b74-361fbfe49896.png
- C:/Users/user/.codex/generated_images/01a13895-1876-7ec2-9b6c-4e830ca084e4/exec-ba92862a-7190-4e9d-ae32-63e03917d9d5.png

Saved assets:
- [Dark clean plate](../src/Voicemole.App/Assets/cosmic-clean-v4.png)
- [Light clean plate](../src/Voicemole.App/Assets/pearl-clean-v4.png)

Exact prompts:

### cosmic

Use case: precise-object-edit. Edit target: attached dark cosmic Voicemole dashboard. Create a CLEAN TEXT-FREE UI SKIN for a native Windows app by removing ONLY all ordinary interface lettering and numbers. Remove navigation words, page heading/subheading/body copy, system status labels, mode-tab words, button captions, input placeholders, field labels, helper captions, footer slogans, time display, audio waveform. Preserve the TWO stylized VOICEMOLE wordmarks exactly. Preserve ALL nontext icons (home, gallery, star, plus, waveform icon, link, gear, search, file, trash, play, chevrons, window buttons), the pixel mascot, violet chrome orb, small reflective orbs, chrome rails, all panel and button borders, gradients, glass materials, galaxy or pearl textures, colors, lighting, proportions and placement EXACTLY. Where lettering is removed, seamlessly reconstruct the original local surface or galaxy texture. No solid painted rectangles, no blank cards, no bands or added shapes behind where labels were. The now-empty buttons retain their existing glow and curvature. Do not redesign, move, simplify, or replace ANY artwork. Match the edit target camera/layout edge to edge, same wide 16:9 composition. This is an image edit, not a new interpretation. No new text, no replacement letters, no watermark.

### pearl

Use case: precise-object-edit. Edit target: attached light pearlescent Voicemole dashboard. Create a CLEAN TEXT-FREE UI SKIN for a native Windows app by removing ONLY all ordinary interface lettering and numbers. Remove navigation words, page heading/subheading/body copy, system status labels, mode-tab words, button captions, input placeholders, field labels, helper captions, footer slogans, time display, audio waveform. Preserve the TWO stylized VOICEMOLE wordmarks exactly. Preserve ALL nontext icons (home, gallery, star, plus, waveform icon, link, gear, search, file, trash, play, chevrons, window buttons), the pixel mascot, violet chrome orb, small reflective orbs, chrome rails, all panel and button borders, gradients, glass materials, galaxy or pearl textures, colors, lighting, proportions and placement EXACTLY. Where lettering is removed, seamlessly reconstruct the original local surface or galaxy texture. No solid painted rectangles, no blank cards, no bands or added shapes behind where labels were. The now-empty buttons retain their existing glow and curvature. Do not redesign, move, simplify, or replace ANY artwork. Match the edit target camera/layout edge to edge, same wide 16:9 composition. This is an image edit, not a new interpretation. No new text, no replacement letters, no watermark.

