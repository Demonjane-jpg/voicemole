# Native, sharp UI text

Current update: [transparent typography, automatic imports, layout, and training improvements](IMPORT_AND_TRAINING.md). The prior counts/screenshots below describe the earlier revision.
October 14, 2026. The supplied chrome and logo artwork remains embedded, while normal interface lettering is now rendered as native WPF text. Raster lettering is covered in the display layer; button captions, navigation, headings, descriptions, field labels, helper text, and the footer render independently of the artwork. No new image generation was used.

The window uses layout rounding, device-pixel snapping, Display text metrics, and Auto text rendering. The manifest explicitly enables PerMonitorV2 awareness. These settings use WPF's native text facilities; see [Microsoft TextOptions documentation](https://learn.microsoft.com/en-us/dotnet/api/system.windows.media.textoptions?view=windowsdesktop-10.0) and [Microsoft's DPI sample guidance](https://github.com/microsoft/WPF-Samples/blob/main/PerMonitorDPI/readme.md).

`SharpTypography` cancels the skin Viewbox's scaling for the glyph layer and lays out text at its final size. Compact windows retain at least 10-DIP labels and 11-DIP input text. Long button labels trim with an ellipsis and expose the complete action in a tooltip. Text-input hosts retain native caret, selection, scrolling, focus, and hit testing. Native text has no bitmap cache. The artistic chrome wordmarks remain artwork.

Validation: 36 isolated native UI checks pass, including actual glyph-transform scale, minimum compact text sizes, native Segoe UI captions, Display metrics, absent bitmap caching, all page headings, native text entry, dropdowns, and click targets. The 104 feature checks also pass, covering 85 action paths and all 73 main-window buttons. Build and publish finish with zero warnings and zero errors.

Both themes were rendered at 96, 120, 144, and 192 output DPI, corresponding to 100%, 125%, 150%, and 200% output resolution, and inspected with compact and populated states. These are native render checks; physical dragging between monitors with different DPI was not performed. Voice data and model behavior were unchanged.

Previews: `artifacts/sharp-dark.png`, `artifacts/sharp-light.png`, and `artifacts/theme-qa/artifacts/dpi-*`, `compact-*`, and `filled-*`. The earlier bitmap-skin screenshot comparison is historical; native glyph shapes intentionally differ from embedded raster lettering.

