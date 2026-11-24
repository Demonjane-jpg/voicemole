# Cosmic and ethereal dashboard

Historical asset study. The current dashboard was rebuilt from the latest intact supplied references; see [the current implementation and verification](REFERENCE_UI.md). The generated backgrounds and orb described below have been superseded for the main dashboard.

Implemented October 14, 2026 from the two supplied Voicemole dashboard references. Dark mode uses the cosmic black/violet image direction; light mode uses pearlescent white/lilac. Navigation, forms, mode tabs, audio gallery, reference browsing/drop, window commands, and the playback strip are native WPF controls.

The supplied wordmark is displayed from the embedded reference image with a native bitmap viewport. The original PNGs remain intact. Decorative chrome and the large orb do not intercept input. The frame uses cached nine-slice artwork plus native reflective rails so corners survive resizing. The banner orb sits in a decorative canvas and cannot consume form layout space.

The playback strip reads the actual selected/generated audio for its waveform and duration. Without audio it shows an idle baseline; it does not simulate a recording. Gallery enumerates local WAV exports and recordings and supports preview/export selection. Browsing and dropping references share the same managed import workflow.

## Artwork and provenance

Three new assets were made with **built-in image generation**, using the supplied images as references/edit targets. The generated originals remain under the Codex generated-images directory; the copies below are embedded in the application. The existing original violet orb is reused. No runtime artwork request or external file path is required.

- [Cosmic wallpaper](../src/Voicemole.App/Assets/cosmic-background-v2.png)
- [Pearl wallpaper](../src/Voicemole.App/Assets/pearl-background-v2.png)
- [Transparent chrome bezel](../src/Voicemole.App/Assets/chrome-bezel-v2.png)
- Existing orb: `src/Voicemole.App/Assets/violet-orbit-v1.png`.
- Supplied reference copies for the wordmark: `cosmic-reference-v2.png` and `pearl-reference-v2.png` in the same assets folder.

## Final generation prompts

### cosmic-background-v2

> Use case: background-extraction. Edit target: the attached dark Voicemole dashboard. Produce ONLY its decorative wallpaper as a wide 16:9 background asset for the actual Windows app. Remove ALL UI windows, panels, frames, buttons, fields, text, logos, menu, mascot, and the large foreground chrome violet orb. Reconstruct the galaxy behind them. Preserve the reference's deep near-black space, violet nebula wisps, small crisp stars, electric violet horizon and reflective extraterrestrial terrain along the bottom. Keep the broad central and left areas dark enough for glass UI overlays. The bright cosmic details belong mainly at the right and bottom edges. No text or controls anywhere. High quality cosmic 3D wallpaper, consistent with this exact reference. Do not produce a UI screenshot.

### pearl-background-v2

> Use case: background-extraction. Edit target: the attached light Voicemole dashboard. Produce ONLY its decorative wallpaper as a wide 16:9 background asset for the actual Windows app. Remove ALL UI windows, panels, frames, buttons, fields, text, logos, menu, mascot, and the large foreground chrome violet orb. Reconstruct the ethereal background behind them. Preserve the reference's pearlescent white silver lilac world, translucent lavender nebula ribbons, faint violet and icy blue stars, softly iridescent horizon and reflective crystalline terrain along the bottom. Keep broad central and left areas pale and calm for readable native glass UI overlays. Bright subtle lavender shimmer belongs at the right and bottom edges. No text or controls anywhere. High quality celestial 3D wallpaper, consistent with this exact reference. Do not produce a UI screenshot.

### chrome-bezel-v2

> Use case: background-extraction. Reference image: dark Voicemole dashboard; use only the reflective liquid chrome panel frame material and its curved pointed corner details. Create a single isolated front-facing rounded rectangular chrome UI bezel, horizontal 2:1 ratio, fully visible with comfortable padding on a genuinely transparent canvas. Both the INSIDE hole and OUTSIDE area must be transparent. Thin sculpted flowing mirror silver rails reflecting violet lavender and pearl white highlights, subtle sharp elongated branching flares at the four rounded corners, polished three-dimensional material like the actual frames in this reference. Keep the central straight rails uniform and thin so a native app can stretch them with nine-slice rendering. The center is completely empty and transparent. No background, no galaxy, no glass filling, no text, no logos, no buttons, no controls, no orb, no shadows in the hole. This is a reusable frame asset, not a mockup.

## Verification

Published build: zero warnings and zero errors. The isolated audit passes 97 feature checks across 78 action paths, including all 69 main-window buttons. Caption commands, dialogs, installers, worker handoffs, browser/folder launching, and audible playback remain test boundaries; the native caption handlers themselves ran with a substituted window-action sink. The separate existing backend suites cover real workers and models.

The 22 theme/layout checks include saved themes, contrast, navigation, minimum-size live transport/meters, fully visible default-size reference-editor actions, and all eight page headings at compact and narrow/tall sizes. All eight screens were rendered in both themes, including the compact layout. 66 native checks and 17 Python tests also passed. Voice processing behavior and personal voice data were not changed for the skin.

Preview files: `artifacts/dark-desktop-screen-3.png`, `artifacts/light-desktop-screen-3.png`, and `artifacts/compact-*`. The initial screen is Voice Library, matching the references. Home and the three mode tabs open their actual workspaces; Gallery opens the added audio gallery.

