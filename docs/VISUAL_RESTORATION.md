# VoiceMole visual restoration

## Baseline and cause

The original artwork was never deleted. Both complete reference skins (`cosmic-reference-v3.png`, `pearl-reference-v3.png`), both text-free skins (`cosmic-clean-v4.png`, `pearl-clean-v4.png`), backgrounds, the chrome bezel, orbit artwork, and the native skin controls remain available. There is no Git repository in this checkout.

The preceding responsive-shell change stopped displaying the complete skin and replaced its artwork-backed controls with standard templates. That removed the surrounding chrome, sidebar portrait, integrated hero art, material layers, and much of the original identity even though the PNG resources remained embedded.

The original `Voicemole-Stage2.exe` was rendered again in an isolated QA workspace. Its fresh light/dark screenshots are under `artifacts/restoration-original/artifacts/`. Existing `artifacts/reference-dark.png` and `artifacts/reference-light.png` were also inspected.

## Restored presentation

- The existing galactic/pearl backgrounds, original wordmark, outer chrome, navigation panels/glyphs, sidebar portrait, mascot, hero orb, selected-voice rail, tabs, panel rims, and playback frame are visible again.
- The header is one continuous region of the original artwork. The complete orb/galaxy/selected-voice scene is another continuous region with its original proportions. `ArtworkOverlay` positions native header and voice controls over those scenes without scaling text.
- `ReferenceFrame` preserves the original chrome corners and metallic edges on the outer, sidebar, workspace, and playback rims. Inner device cards use quieter borders to avoid repeating and distorting the large chrome rims. Decorations do not participate in input hit testing.
- `RestoredChrome.xaml` restores original skin materials to buttons, selectors and text inputs, with native text, carets, focus indication, and dropdowns. Original source regions supply the window controls, favorite control, new-voice control, and glowing playback icon.
- Improve Voice and Advanced Settings use the restored presentation. Their handlers and backend operations were retained.
- The compact layout preserves artwork proportions and hides redundant explanatory copy. Microphone/headphone selectors, meters, and routing labels fit inside the workspace at 1000×680. Longer pages retain one main scroll region, and interactive text stays unscaled.
- Light mode uses its original pearl/chrome skin; dark mode uses its original cosmic purple/black skin. No new raster artwork was generated and no existing PNG was edited.

## Preservation

The functional source was backed up before restoration to `artifacts/implementation/functional-before-visual-restoration.zip`, with file hashes in the adjacent JSON file. The first restoration is also backed up in `artifacts/implementation/before-visual-correction-v2.zip`. The earlier source baseline is retained in `artifacts/implementation/source-before.zip`.

Hash comparison verifies that all 35 protected audio, routing, model, training, analysis, improvement-workflow, and core files are unchanged from the functional backup. Personal `data/voices.json` and `data/settings.json` also remain byte-identical to their initial backups. Previous root executables remain available.

## Verification and delivery

Current output: `Voicemole-Corrected.exe`, a self-contained Windows single-file build. Keep it in the project folder with the existing workers, runtimes and data. `Voicemole-Restored.exe` preserves the preceding visual version.

Validation includes isolated native feature tests, both theme/layout checks, minimum-size controls, original resource references, decorative hit-test exclusion, and visual review against the original Stage2 screenshots. Test reports are under `artifacts/feature-qa/artifacts/feature-checks.json` and `artifacts/theme-qa/artifacts/theme-checks.json`. Populated renders use synthetic UI content and do not represent live conversion or listening tests.

Compilation/publishing succeeds with zero errors. NuGet emits `NU1900` warnings because its vulnerability-feed endpoint is unavailable. This restoration makes no new audio-quality or hardware-routing claims.

Current published-executable results: **161 feature checks / 118 button actions and 86 theme/layout checks passed.** Final reviewed dark/light screenshots and the executable hash are in `artifacts/visual-correction/validation.json`. The prior visual screenshots remain in `artifacts/visual-restoration/` for comparison.

The second correction removes the first restoration's stitched header strips, small pasted-in orb, repeated inner chrome frames, and compressed sidebar portrait. Native populated renders cover both themes and default/minimum windows; additional renders cover 96, 120, 144, and 192 DPI. These raster renders do not establish acceptance on physical displays at every Windows scaling setting.
