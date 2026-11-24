# Reference dashboard rebuild

Current update: [transparent typography, automatic imports, layout, and training improvements](IMPORT_AND_TRAINING.md). The prior counts/screenshots below describe the earlier revision.
October 14, 2026. This revision replaces the earlier interpreted Cosmic/Ethereal dashboard with a bitmap skin made directly from the latest two supplied references. No new artwork was generated for this revision.

The subsequent [typography refinement](TYPOGRAPHY.md) replaces normal raster UI lettering with native glyphs and verifies compact text at its actual final scale. The artwork remains in the skin; current validation includes 36 UI checks.

The original images are embedded intact as `cosmic-reference-v3.png` and `pearl-reference-v3.png`. Native WPF bitmap viewports preserve the exact chrome, orb, galaxy/pearl background, wordmarks, sidebar portrait, and control artwork. Real WPF controls use the reference's 1672 × 941 design coordinates. A Viewbox preserves the composition on resize; the minimum size follows its proportions and any spare area uses the current theme's background.

## Functional UI

The skin is backed by the existing application handlers. Text entry, selection, file drop, profile creation, checkpoint activation, navigation, window commands, and theme persistence remain native controls. Editable field interiors cover the reference's placeholder pixels, and real text and caret rendering replace them. Imported references show their actual filenames. Runtime state controls hover, keyboard focus, selection feedback, disabled actions, and live voice hints.

Both listen buttons play the selected result. The export arrow opens a native WAV menu. The three-dot menu contains Stop Preview, model details, and activity. Jobs show progress, cancellation, and temporary status notifications. The eight workspaces retain their existing audio, TTS, training, research, gallery, and setup features.

The reference's illustrated waveform and timer are covered at display time. The actual waveform and duration replace them when an audio file is selected; an empty library shows a baseline and disabled playback/export controls. The populated-state screenshots use a labeled, locally generated two-second synthetic fixture without playback or a personal voice. They verify dynamic content rather than suggesting model quality.

## Verification

- Published application builds with zero warnings and zero errors.
- 104 isolated feature checks pass across 85 action paths, covering all 73 main-window buttons. Native handler logic is exercised; file pickers, workers, audible playback, external launching, and caption side effects use the documented test boundaries.
- 36 native UI checks pass, including theme persistence, body-text contrast, all page headings, device meters, editor bounds, actual input hit targets, native content hosts, editable text, dropdowns, minimum-size controls, native glyphs, and compact glyph scale/readability.
- All eight workspaces were rendered in both themes at the full and compact sizes, plus populated-state renders in both themes.
- 66 native/audio integration checks and 17 Python tests pass, with training-alignment and checkpoint-recovery checks. Physical microphone/cable listening was not part of this UI revision.
- Source/render dimensions and decorative regions are compared by `scripts/compare-reference-ui.py`. The JSON report retains full-frame differences, including real text, disabled controls, and the idle playback state. WPF raster sampling produces small edge differences; this is not a claim of pixel identity under every DPI/window size.

Saved native previews are `artifacts/reference-dark.png` and `artifacts/reference-light.png`. Additional renders and comparison metrics are under `artifacts/theme-qa/artifacts/`. Personal `data/voices.json` was not changed.

## Provenance

SHA-256 of the intact current source copies:

- Dark: `69A7D1696B4E3F6BDAE008ABF7889BA58F85EE22A2DA1EDE78A7A7FDB1F6C22E`
- Light: `7D169F204F04B500485FB3703E5E9A2B31D64E8BE235D77862DF9BDA85DBFC1C`

Earlier generated artwork and prompts are retained in `COSMIC_UI.md` and `UI_ARTWORK.md` as historical asset records; those approximated wallpapers/orb are not used by this dashboard skin.
