"""Local automatic reference preparation. Original media and source URLs are retained."""
from __future__ import annotations
import json
import shutil
from pathlib import Path
from urllib.parse import urlparse
from urllib.request import Request, urlopen
import numpy as np
import soundfile as sf
from scipy.signal import resample_poly
from common import save_json

MAX_DOWNLOAD = 512 * 1024 * 1024
_model = None
_model_root = None

def acquire_source(job, source, folder):
    source = str(source).strip()
    folder = Path(folder)
    folder.mkdir(parents=True, exist_ok=True)
    uri = urlparse(source)
    if uri.scheme in {"https", "http"}:
        host = (uri.hostname or "").lower()
        if host in {"youtube.com", "www.youtube.com", "youtu.be", "m.youtube.com"}:
            from yt_dlp import YoutubeDL
            job.progress("Downloading the selected public YouTube clip")
            with YoutubeDL({"format": "bestaudio/best", "noplaylist": True, "quiet": True,
                "outtmpl": str(folder / "%(id)s.%(ext)s"), "max_filesize": MAX_DOWNLOAD,
                "socket_timeout": 15, "retries": 2,
                "js_runtimes": {"node": {"path": shutil.which("node") or "node"}},
                "progress_hooks": [lambda _: job.check()]}) as downloader:
                info = downloader.extract_info(source, download=True)
                path = Path(downloader.prepare_filename(info))
            if not path.is_file():
                raise ValueError("The video did not provide a downloadable public audio stream.")
            if path.stat().st_size > MAX_DOWNLOAD:
                path.unlink()
                raise ValueError("Online clips must be smaller than 512 MB.")
            return path, source, str(info.get("title") or "Online voice")
        job.progress("Downloading the selected audio/video URL")
        suffix = Path(uri.path).suffix.lower()
        if suffix not in {".wav", ".flac", ".mp3", ".m4a", ".ogg", ".opus", ".mp4", ".mkv", ".webm", ".aac"}:
            suffix = ".media"
        path = folder / ("online-source" + suffix)
        try:
            with urlopen(Request(source, headers={"User-Agent": "Voicemole/1.0"}), timeout=20) as response:
                if "text/html" in response.headers.get("Content-Type", "").lower():
                    raise ValueError("Paste a public YouTube link or a direct audio/video file URL, rather than a webpage.")
                if int(response.headers.get("Content-Length") or 0) > MAX_DOWNLOAD:
                    raise ValueError("Online clips must be smaller than 512 MB.")
                total = 0
                with path.open("wb") as output:
                    while True:
                        job.check()
                        data = response.read(1024 * 1024)
                        if not data: break
                        total += len(data)
                        if total > MAX_DOWNLOAD: raise ValueError("Online clips must be smaller than 512 MB.")
                        output.write(data)
        except BaseException:
            path.unlink(missing_ok=True)
            raise
        return path, source, Path(uri.path).stem or "Online voice"
    path = Path(source)
    if not path.is_file(): raise ValueError("Choose an existing audio or video file first.")
    if path.stat().st_size > 2 * 1024**3: raise ValueError("Local clips must be smaller than 2 GB.")
    return path, None, path.stem

def whisper_model(job):
    global _model, _model_root
    root = str(job.root)
    if _model is None or _model_root != root:
        from faster_whisper import WhisperModel
        job.progress("Loading local automatic transcription")
        _model = WhisperModel("small.en", device="cpu", compute_type="int8",
            download_root=str(job.root / ".runtime/models/whisper"))
        _model_root = root
    return _model

def prepare_reference(job, args):
    from media import decode, analyze
    folder = job.root / "data/references/prepared" / job.id
    folder.mkdir(parents=True, exist_ok=True)
    original, url, title = acquire_source(job, args["source"], folder / "originals")
    stored = folder / "originals" / ("original" + original.suffix)
    if original.resolve() != stored.resolve(): shutil.copy2(original, stored)
    decoded = folder / "decoded.wav"
    job.progress("Decoding audio; retaining the original media")
    decode(job, stored, decoded)
    job.check()
    # Bound memory and first-preview work even when the source is a long video.
    with sf.SoundFile(decoded) as reader:
        rate = reader.samplerate
        duration = reader.frames / rate
        audio = reader.read(min(reader.frames, 90 * rate), dtype="float32", always_2d=True).mean(axis=1)
    if not len(audio): raise ValueError("The clip contains no audio samples.")
    asr_audio = resample_poly(audio, 1, 3) if rate == 48000 else resample_poly(audio, 16000, rate)
    words = []
    warnings = []
    transcription_error = None
    from common import Cancelled
    try:
        job.progress("Listening and transcribing a reference automatically")
        segments, _ = whisper_model(job).transcribe(asr_audio, language="en", vad_filter=False,
            word_timestamps=True, condition_on_previous_text=False)
        for segment in segments:
            job.check()
            if getattr(segment, "no_speech_prob", 0) > .8 or getattr(segment, "avg_logprob", 0) < -1: continue
            words.extend(segment.words or [])
            if words and words[-1].end - words[0].start >= 12: break
    except Cancelled: raise
    except Exception as exc:
        words=[]; transcription_error=str(exc)
        warnings.append("Audio imported, but automatic transcription is unavailable: "+str(exc)+". Reference conversion and speaker-only TTS remain available. Retry transcription when the tools/model are ready.")
    words = sorted(words, key=lambda word: word.start)
    if words:
        start = max(0., words[0].start - .45)
        chosen = [word for word in words if word.end <= start + 14.1]
        if not chosen: chosen = [words[0]]
        end = min(len(audio) / rate, chosen[-1].end + .45)
        transcript = " ".join(word.word.strip() for word in chosen).strip()
    else:
        start = 0.; end = min(15., len(audio) / rate); transcript = ""
        if not transcription_error: warnings.append("No clear spoken words were detected. Conversion can still use the reference; choose a speech clip for transcript-based TTS training.")
    reference = folder / "reference.wav"
    pcm = audio[int(start * rate):int(end * rate)]
    pcm = resample_poly(pcm, 1, 2) if rate == 48000 else resample_poly(pcm, 24000, rate)
    sf.write(reference, pcm, 24000, subtype="FLOAT")
    job.check()
    analysis = analyze(reference)
    result = {"reference": str(reference), "transcript": transcript, "title": title, "source_input": str(args["source"]),
        "original": str(stored), "decoded": str(decoded), "source_url": url,
        "provenance": str(args.get("provenance") or (f"User-selected online reference: {url}" if url else f"User-selected local file: {original}")),
        "excerpt_start_seconds": start, "excerpt_end_seconds": end,
        "original_duration_seconds": duration, "analysis": analysis,
        "warnings": warnings + analysis.get("warnings", []), "transcript_origin": "local automatic speech recognition"}
    result["transcription_status"] = "failed" if transcription_error else "complete" if transcript else "no-speech"
    save_json(folder / "reference.json", result)
    job.progress("Reference ready; breaths and surrounding audio retained")
    return result
