"""Transparent preparation heuristics, not claims of voice similarity or perceived quality."""
from __future__ import annotations
import math

def clip_quality(analysis, words, duration):
    confidence = float(sum(float(getattr(w, "probability", 1.)) for w in words) / max(1, len(words)))
    clipped = float(analysis.get("clipped_samples", 0) / max(1, duration * analysis.get("native_sample_rate", 24000)))
    speech = float(sum(max(0., float(w.end) - float(w.start)) for w in words))
    flags = []
    if not words: flags.append("Nonverbal or unrecognized audio; retained for listening, not text-conditioned training.")
    if confidence < .7: flags.append("Uncertain words: listen and correct the AI transcript.")
    if clipped: flags.append("Clipping in the source: consider a cleaner recording.")
    if speech / max(.1, duration) < .15 and words: flags.append("Mostly pauses or quiet detail; keep if useful for expression.")
    # Quiet amplitude is deliberately not a rejection criterion.
    score = round(max(0., min(1., .65 * confidence + .35 * min(1., speech / 4.) - min(.6, clipped * 20))), 4) if words else 0.
    return {"reference_score": score, "asr_confidence": round(confidence, 4), "clipped_fraction": clipped,
            "speech_seconds": round(speech, 3), "flags": flags, "kind": "measured/heuristic; listening review required"}

def select_reference(segments, approved=False):
    choices = [s for s in segments if s.get("split") == "train" and s.get("text", "").strip() and (not approved or s.get("approved"))]
    if not choices: raise ValueError("No training speech reference. Add a clear speech clip and prepare it.")
    return max(choices, key=lambda s: s.get("quality", {}).get("reference_score", 0.))

def training_advice(sources, segments):
    speech = float(sum(s.get("quality", {}).get("speech_seconds", 0.) for s in segments if s.get("split") == "train"))
    confidence_flags = int(sum(s.get("quality", {}).get("asr_confidence", 1.) < .7 for s in segments))
    notes = ["Training and validation use different original recordings.", "Breaths and quiet tails are retained; nonverbal labels are separate from spoken text."]
    if len(sources) < 2: notes.append("Add a second distinct recording before approving training; a single file is enough for a reference preview.")
    if speech < 180: notes.append("Limited speech variety: use reference cloning first and collect more clean, expressive recordings.")
    if confidence_flags: notes.append(f"Review {confidence_flags} clip(s) with uncertain transcription.")
    return {"train_speech_seconds_estimate": round(speech, 2), "uncertain_transcripts": confidence_flags,
            "suggested_steps": max(100, min(2000, int(speech / 60 * 80))), "notes": notes,
            "reference_selection": "Highest confidence, usable speech, and lowest clipping among training clips; quiet clips are retained."}
