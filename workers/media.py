from __future__ import annotations
import hashlib
import json
import shutil
import uuid
from pathlib import Path
from urllib.parse import urlparse
import numpy as np
import soundfile as sf
from scipy.signal import stft, istft, correlate, resample_poly
from common import read_audio, save_json, source_split, resolve_dataset, limit_audio


def decode(job, path, destination):
    import imageio_ffmpeg
    job.run([imageio_ffmpeg.get_ffmpeg_exe(), "-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-i", path,
             "-vn", "-ac", "1", "-ar", "48000", "-c:a", "pcm_f32le", destination])


def decode_file(job, args):
    source = Path(args["source"])
    if not source.is_file():
        raise ValueError("Choose an existing audio or video file first.")
    destination = job.root / "data/exports" / ("decoded-" + job.id + ".wav")
    destination.parent.mkdir(parents=True, exist_ok=True)
    decode(job, source, destination)
    return {"output": str(destination), "sample_rate": 48000}


def analyze(path):
    audio, sr = read_audio(path)
    peak = float(np.max(np.abs(audio)))
    frames = [audio[i:i + int(sr*.02)] for i in range(0, len(audio), int(sr*.02))]
    rms = np.array([np.sqrt(np.mean(f*f) + 1e-12) for f in frames])
    floor = float(np.percentile(rms, 10))
    events = []
    for i, frame in enumerate(frames):
        spectrum = np.abs(np.fft.rfft(frame*np.hanning(len(frame)))) + 1e-9
        flatness = float(np.exp(np.mean(np.log(spectrum)))/np.mean(spectrum))
        if floor * 2 < rms[i] < .1 and flatness > .12:
            if events and abs(events[-1]["end"] - i*.02) < .025:
                events[-1]["end"] = min(len(audio)/sr, (i+1)*.02)
            else:
                events.append({"start": i*.02, "end": min(len(audio)/sr, (i+1)*.02),
                    "label": "possible breath/unvoiced detail", "confidence": "heuristic; review required"})
    # An acoustic estimate, not a claim that timbre or identity was established.
    pitches = []
    for position in range(0, len(audio)-int(sr*.05), max(1, int(sr*.1))):
        frame = audio[position:position+int(sr*.05)]
        if np.sqrt(np.mean(frame*frame)) < max(floor*3, .005):
            continue
        frame = resample_poly(frame, 1, max(1, round(sr/8000)))
        rate = sr / max(1, round(sr/8000))
        frame = frame - np.mean(frame)
        correlation = correlate(frame, frame, mode="full", method="fft")[len(frame)-1:]
        low, high = int(rate/500), min(len(correlation)-1, int(rate/60))
        lag = low + int(np.argmax(correlation[low:high]))
        if correlation[lag] / max(correlation[0], 1e-12) > .5:
            pitches.append(rate/lag)
    from voice_analysis import features
    return {"acoustic_measurements":features(audio[:sr*120],sr),"duration_seconds": len(audio)/sr, "native_sample_rate": sr, "peak_dbfs": float(20*np.log10(max(peak, 1e-12))),
        "clipped_samples": int(np.sum(np.abs(audio) >= .9999)), "noise_floor_estimate_dbfs": float(20*np.log10(max(floor,1e-12))),
        "pitch_median_hz": float(np.median(pitches)) if pitches else None,
        "events": [e for e in events if e["end"]-e["start"] >= .06],
        "checks_requiring_listening": ["speaker consistency", "background music", "reverberation", "breath labels"],
        "warnings": (["Source may already be clipped; lower recording gain."] if peak >= .9999 else [])}


def import_sources(job, args):
    inputs = [str(source).strip() for source in args.get("sources", []) if str(source).strip()]
    if not inputs:
        raise ValueError("Choose recordings or enter accessible YouTube reference URLs first.")
    permission = str(args.get("permission", "")).strip()
    if not permission:
        raise ValueError("Record source permission/provenance before importing training material.")
    identifier = args.get("dataset_id") or uuid.uuid4().hex
    folder = resolve_dataset(job.root, identifier)
    folder.mkdir(parents=True, exist_ok=True)
    manifest_path = folder / "manifest.json"
    manifest = json.loads(manifest_path.read_text("utf-8")) if manifest_path.exists() else {
        "id": identifier, "reviewed": False, "sources": [], "segments": []}
    added, failures = 0, []
    save_json(manifest_path, manifest)  # Keep a recoverable ID even after a partial/cancelled batch.
    from reference_import import acquire_source
    from common import Cancelled
    for index, source in enumerate(inputs):
        job.check()
        try:
            original, url, title = acquire_source(job, source, folder / "originals" / job.id / str(index))
            digest = hashlib.sha256()
            with original.open("rb") as handle:
                for chunk in iter(lambda: handle.read(1024*1024), b""):
                    job.check(); digest.update(chunk)
            digest = digest.hexdigest()
            if any(s["id"] == digest for s in manifest["sources"]): continue
            stored = folder / "originals" / (digest + original.suffix)
            stored.parent.mkdir(exist_ok=True)
            if stored.resolve() != original.resolve(): shutil.copy2(original, stored)
            decoded = folder / "decoded" / (digest + ".wav")
            decoded.parent.mkdir(exist_ok=True)
            job.progress(f"Decoding {original.name}")
            decode(job, stored, decoded)
            manifest["sources"].append({"id": digest, "original": str(stored), "decoded": str(decoded),
                "url": url, "source_input": source, "title": title, "permission": permission, "analysis": analyze(decoded), "approved": False})
            manifest["reviewed"] = False
            added += 1
            save_json(manifest_path, manifest)
        except Cancelled: raise
        except Exception as exc:
            failures.append({"source": source, "error": str(exc)})
            job.progress(f"Could not import {Path(source).name}: {exc}. Continuing the batch.")
    return {"dataset_id": identifier, "manifest": str(manifest_path), "source_count": len(manifest["sources"]),
        "added_count": added, "failures": failures,
        "voice_name_hint": manifest["sources"][0].get("title", "Imported voice") if manifest["sources"] else "Imported voice",
        "import_status": "partial" if failures and manifest["sources"] else "failed" if failures else "completed"}



def prepare_dataset(job, args):
    folder = resolve_dataset(job.root, args["dataset_id"])
    manifest = json.loads((folder/"manifest.json").read_text("utf-8"))
    preview = bool(args.get("include_unreviewed"))
    sources = [s for s in manifest["sources"] if preview or s.get("approved")]
    if not sources:
        raise ValueError("Import a recording first, or approve sources in dataset review.")
    split = manifest.get("source_split_map") or (source_split([s["id"] for s in sources]) if len(sources) > 1 else {sources[0]["id"]: "train"})
    for source in sources:
        if source["id"] not in split:
            split[source["id"]] = "validation" if "validation" not in split.values() or int(source["id"][:8],16)/0xffffffff < .1 else "train"
    if not preview and {split[s["id"]] for s in sources} != {"train","validation"}:
        raise ValueError("Approved sources must include both training and validation recordings. Existing split assignments are preserved.")
    manifest["source_split_map"] = split
    reference_source = next(s["decoded"] for s in sources if split[s["id"]] == "train")
    model = None
    # Generated clips are immutable. A failed preparation cannot overwrite reviewed audio.
    settings_key="whisper-small.en-v2-paused-9.3-pad.35"
    def audio_key(source):
        digest=hashlib.sha256(settings_key.encode())
        with open(source["decoded"],"rb") as handle:
            for chunk in iter(lambda:handle.read(1024*1024),b""):
                job.check();digest.update(chunk)
        return digest.hexdigest()
    keys={s["id"]:audio_key(s) for s in sources}
    previous=manifest.get("segments",[])
    def reusable(source):
        clips=[s for s in previous if s["source_id"]==source["id"]]
        return clips if clips and source.get("preparation_key")==keys[source["id"]] and all(Path(s["audio"]).is_file() for s in clips) else None
    if all(reusable(s) is not None for s in sources) and {s["source_id"] for s in previous}=={s["id"] for s in sources}:
        reference=next((s for s in previous if s.get("split")=="train" and s.get("text","").strip()),previous[0])
        return {"dataset_id":manifest["id"],"manifest":str(folder/"manifest.json"),"segments":len(previous),
            "reference":reference["audio"],"reference_transcript":reference.get("text",""),
            "cached":True,"preparation_report":manifest.get("preparation_report",{}),"message":"Existing preparation reused; transcript corrections and review are retained."}
    output = folder / "segments" / ("prepared-"+uuid.uuid4().hex)
    output.mkdir(parents=True,exist_ok=True)
    segments = []
    for number, source in enumerate(sources):
        cached=reusable(source)
        if cached is not None:
            segments.extend(dict(s) for s in cached)
            job.progress(f"Keeping reviewed clips and words for source {number+1}/{len(sources)}",number/len(sources))
            continue
        if model is None:
            from reference_import import whisper_model
            model=whisper_model(job)
        job.progress(f"Transcribing source {number+1}/{len(sources)}", number/len(sources))
        audio, sr = read_audio(source["decoded"], 24000)
        asr_audio, _ = read_audio(source["decoded"], 16000)
        text_segments, info = model.transcribe(asr_audio, language="en", vad_filter=False,
            word_timestamps=True, condition_on_previous_text=False)
        utterances = []
        for utterance in text_segments:
            job.check()
            utterances.append(utterance)
        words = sorted([w for u in utterances if getattr(u, "no_speech_prob", 0) <= .8 and getattr(u, "avg_logprob", 0) >= -1 for w in (u.words or [])], key=lambda w: w.start)
        # Fixed contiguous windows keep all samples, including leading/trailing breaths.
        # At least .35s contextual overlap; text is selected by actual word timestamps.
        step = 9.3
        position = 0.0
        index = 0
        while position < len(audio)/sr:
            job.check()
            boundary = min(len(audio)/sr, position+step)
            # Prefer a nearby natural pause without removing the pause or breath samples.
            gaps = [(a.end + b.start) / 2 for a, b in zip(words, words[1:]) if b.start - a.end >= .15 and position + 6 <= (a.end + b.start) / 2 <= position + step]
            if boundary < len(audio)/sr and gaps: boundary = gaps[-1]
            for word in words:
                if word.start < boundary < word.end:
                    boundary = word.end
            start, end = max(0, position-.35), min(len(audio)/sr, boundary+.35)
            for word in words:
                if word.start < start < word.end: start = word.start
                if word.start < end < word.end: end = min(len(audio)/sr, word.end)
            included = [w for w in words if start <= (w.start+w.end)/2 <= end]
            start,end=float(start),float(end)
            text = " ".join(w.word.strip() for w in included)
            path = output / f"{source['id'][:12]}-{index:04d}.wav"
            sf.write(path, audio[int(start*sr):int(end*sr)], sr, subtype="FLOAT")
            events = [{**e, "start": max(0,e["start"]-start), "end": min(end-start,e["end"]-start)}
                for e in source["analysis"]["events"] if e["start"] < end and e["end"] > start]
            segments.append({"audio": str(path), "source_id": source["id"], "split": split[source["id"]],
                "start": start, "end": end, "text": text, "ref_audio": reference_source,
                "nonverbal_events": events, "approved": False})
            from dataset_quality import clip_quality
            segments[-1]["quality"] = clip_quality(analyze(path), included, end-start)
            position = boundary; index += 1
    for source in sources: source["preparation_key"]=keys[source["id"]]
    manifest["segments"] = segments
    from dataset_quality import select_reference, training_advice
    speech = [s for s in segments if s["split"] == "train" and s["text"].strip()]
    reference = select_reference(segments)["audio"] if speech else next(s["audio"] for s in segments if s["split"] == "train")
    for segment in segments:
        segment["ref_audio"] = reference
    manifest["reviewed"] = False
    manifest["preparation_report"] = training_advice(sources, segments)
    save_json(folder/"manifest.json", manifest)
    return {"dataset_id": manifest["id"], "manifest": str(folder/"manifest.json"), "segments": len(segments), "cached":False, "preparation_report": manifest["preparation_report"],
        "reference":reference,"reference_transcript":next(s["text"] for s in segments if s["audio"]==reference),
        "message": "Review transcripts and clips, then approve the dataset before training. Nonverbal-only clips are retained for reference; they are excluded from text-conditioned training."}


def approve_dataset(job, args):
    folder = resolve_dataset(job.root, args["dataset_id"])
    path = folder/"manifest.json"
    manifest = json.loads(path.read_text("utf-8"))
    if args.get("sources_only"):
        for source in manifest["sources"]:
            source["approved"] = bool(source.get("permission"))
        manifest["reviewed"] = False
    else:
        if not manifest["segments"]:
            raise ValueError("Prepare and inspect the clips first.")
        allowed={s["id"] for s in manifest["sources"] if s.get("approved") and str(s.get("permission","")).strip()}
        for segment in manifest["segments"]:
            segment["approved"] = bool(segment.get("text", "").strip()) and segment["source_id"] in allowed
        manifest["reviewed"] = True
        for split in ["train", "validation"]:
            lines = [{"audio": s["audio"], "text": s["text"], "ref_audio": s["ref_audio"]}
                for s in manifest["segments"] if s["split"] == split and s["approved"]]
            if not lines:
                raise ValueError(f"No approved speech in the {split} split. Add another source recording.")
            (folder/f"{split}.jsonl").write_text("\n".join(json.dumps(x, ensure_ascii=False) for x in lines)+"\n", "utf-8")
    save_json(path, manifest)
    return {"manifest": str(path), "reviewed": manifest["reviewed"]}


def cleanup_preview(job, args):
    source, sr = read_audio(args["source"])
    strength = float(np.clip(args.get("strength", .08), 0, .5))
    _, _, bins = stft(source, sr, nperseg=1024, noverlap=768)
    magnitude = np.abs(bins)
    noise = np.percentile(magnitude, 10, axis=1, keepdims=True)
    gain = np.maximum(1-strength, 1-strength*noise/(magnitude+1e-9))
    _, cleaned = istft(bins*gain, sr, nperseg=1024, noverlap=768)
    destination = job.root/"data/exports"/f"cleanup-{job.id}.wav"
    destination.parent.mkdir(exist_ok=True)
    sf.write(destination, limit_audio(cleaned[:len(source)]), sr, subtype="PCM_24")
    return {"output": str(destination), "analysis": analyze(destination), "original": args["source"]}


def compare(job, args):
    destination = job.root/"data/comparisons"/job.id
    destination.mkdir(parents=True, exist_ok=True)
    results, matched = [], []
    from scipy.signal import resample_poly
    largest_peak = 0.
    for path in args["sources"]:
        job.check()
        audio, sr = read_audio(path, 48000)
        rms = float(np.sqrt(np.mean(audio**2)+1e-12))
        normalized = audio * (.10/max(rms, 1e-6))
        largest_peak = max(largest_peak,float(np.max(np.abs(resample_poly(normalized,4,1)))))
        matched.append((path,normalized,sr))
    # Individual limiting would undo the loudness match for high-crest-factor speech.
    common_gain = min(1.,10**(-1/20)*.995/max(largest_peak,1e-9))
    for index,(path,normalized,sr) in enumerate(matched):
        output = destination/ (f"{index+1:02d}-"+Path(path).stem + ".wav")
        normalized = normalized * common_gain
        sf.write(output, normalized, sr, subtype="PCM_24")
        results.append({"original": path, "matched": str(output), "analysis": analyze(output)})
    report = {"samples": results, "method": "Matched RMS with a shared gain for 4x true-peak headroom; listen at the same playback level.",
        "common_gain":common_gain,
        "scores": {"naturalness": None, "voice_similarity": None, "clarity": None, "breaths_and_endings": None}}
    save_json(destination/"comparison.json", report)
    return {"report": str(destination/"comparison.json"), "samples": results}


def measure_latency(job, args):
    reference, sr = read_audio(args["source"], 16000)
    captured, _ = read_audio(args["captured"], 16000)
    correlation = correlate(captured, reference, mode="full", method="fft")
    lag = int(np.argmax(np.abs(correlation))) - len(reference) + 1
    score = float(np.max(np.abs(correlation)) / max(np.linalg.norm(reference)*np.linalg.norm(captured), 1e-9))
    return {"measured_delay_ms": lag/sr*1000, "correlation": score,
        "warning": "Use a recorded bypass impulse/loopback for reliable routing latency. Converted speech can change alignment."}
