"""Read-only comparison of native WPF renders to the supplied UI references.

Includes editable text, disabled controls, and the real idle waveform in the full-frame
measurement. Decorative-region measurements exclude these runtime differences.
No source or rendered image is modified.
"""
from pathlib import Path
import json
import numpy as np
from PIL import Image

root = Path(__file__).resolve().parents[1]
regions = {
    "brand_and_header_art": (0, 0, 1672, 113),
    "chrome_orb": (895, 113, 1440, 320),
    "sidebar_portrait": (30, 492, 275, 820),
    "outer_bottom_frame": (0, 901, 1672, 941),
}
report = {}
for mode, asset in (("dark", "cosmic"), ("light", "pearl")):
    ref = np.asarray(Image.open(root / f"src/Voicemole.App/Assets/{asset}-reference-v3.png").convert("RGB"), dtype=np.int16)
    render = np.asarray(Image.open(root / f"artifacts/theme-qa/artifacts/{mode}-desktop-screen-3.png").convert("RGB"), dtype=np.int16)
    if ref.shape != render.shape:
        raise AssertionError(f"{mode}: rendered dimensions differ from the reference")
    delta = np.abs(ref-render)
    def metrics(values):
        return {"mean_channel_error_out_of_255": round(float(values.mean()), 4), "pixels_within_8_levels_percent": round(float((values.max(axis=2) <= 8).mean()*100), 3), "pixels_within_16_levels_percent": round(float((values.max(axis=2) <= 16).mean()*100), 3)}
    report[mode] = {"size": list(ref.shape[:2][::-1]), "full_frame_including_runtime_ui": metrics(delta), "decorative_regions": {name: metrics(delta[y0:y1,x0:x1]) for name,(x0,y0,x1,y1) in regions.items()}}
    for name, result in report[mode]["decorative_regions"].items():
        # Native WPF bitmap sampling can differ slightly at high-contrast chrome/star edges.
        # Check both average error and the distribution rather than claiming pixel identity.
        if result["mean_channel_error_out_of_255"] > 3 or result["pixels_within_16_levels_percent"] < 95:
            raise AssertionError(f"{mode}: {name} does not match the supplied artwork")
out = root / "artifacts/theme-qa/artifacts/reference-comparison.json"
out.write_text(json.dumps(report, indent=2), encoding="utf-8")
print(json.dumps(report, indent=2))
