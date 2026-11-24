"""Shared job, file, and audio utilities. No model imports at worker startup."""
from __future__ import annotations
import hashlib
import contextlib
import json
import os
import subprocess
import threading
import time
import sys
from pathlib import Path
import numpy as np
import soundfile as sf
from scipy.signal import resample_poly


class Cancelled(Exception):
    pass


@contextlib.contextmanager
def cached_models_only():
    """Live startup may load cached weights, never initiate model downloads."""
    from huggingface_hub import constants
    previous=constants.HF_HUB_OFFLINE
    previous_env={key:os.environ.get(key) for key in ("HF_HUB_OFFLINE","TRANSFORMERS_OFFLINE")}
    hub=sys.modules.get("transformers.utils.hub")
    previous_transformers=getattr(hub,"_is_offline_mode",previous)
    constants.HF_HUB_OFFLINE=True
    if hub is not None:hub._is_offline_mode=True
    for key in previous_env:os.environ[key]="1"
    try:
        yield
    finally:
        constants.HF_HUB_OFFLINE=previous
        hub=sys.modules.get("transformers.utils.hub")
        if hub is not None:hub._is_offline_mode=previous_transformers
        for key,value in previous_env.items():
            if value is None:os.environ.pop(key,None)
            else:os.environ[key]=value


def configure_hf(root):
    os.environ["HF_HOME"] = str(Path(root)/".runtime/hf")
    os.environ["TORCH_HOME"] = str(Path(root)/".runtime/torchhub")
    os.environ["HF_HUB_DISABLE_SYMLINKS_WARNING"] = "1"
    if os.name == "nt":
        import huggingface_hub.file_download as download
        # Windows cache must work without developer mode or elevated symlink privileges.
        download.are_symlinks_supported = lambda cache_dir=None: False


class Job:
    def __init__(self, root, identifier, emit, cancel=None):
        self.root = Path(root)
        self.id = identifier
        self.emit = emit
        self.cancel = cancel or threading.Event()
        self.child = None

    def check(self):
        if self.cancel.is_set():
            raise Cancelled("Job cancelled. Saved checkpoints and originals were retained.")

    def progress(self, text, fraction=None):
        self.check()
        self.emit("progress", {"job_id": self.id, "text": text, "fraction": fraction})

    def run(self, arguments, cwd=None, env=None):
        self.check()
        self.child = subprocess.Popen([str(x) for x in arguments], cwd=cwd, env=env,
            stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, encoding="utf-8",
            errors="replace", creationflags=subprocess.CREATE_NO_WINDOW if os.name == "nt" else 0)
        # Drain output independently so cancellation works even when subprocess is silent.
        from collections import deque
        tail=deque(maxlen=8)
        def drain():
            for line in self.child.stdout:
                tail.append(line.rstrip())
                self.emit("progress", {"job_id": self.id, "text": line.rstrip(), "fraction": None})
        reader = threading.Thread(target=drain, daemon=True)
        reader.start()
        try:
            while self.child.poll() is None:
                self.check()
                time.sleep(0.1)
            reader.join(timeout=2)
            if self.child.returncode:
                detail="\n".join(tail)[-1800:]
                raise RuntimeError(f"Subprocess exited with code {self.child.returncode}. "+(detail or "See the job log."))
        finally:
            if self.child.poll() is None:
                if os.name == "nt":
                    subprocess.run(["taskkill", "/PID", str(self.child.pid), "/T", "/F"], capture_output=True,
                        creationflags=subprocess.CREATE_NO_WINDOW)
                else:
                    self.child.kill()
                self.child.wait()
            self.child = None


def filesystem_path(path):
    """Use Windows extended paths for file I/O, retaining ordinary paths in metadata."""
    value=os.path.abspath(os.fspath(path))
    if os.name=='nt' and len(value)>=240 and not value.startswith('\\\\?\\'):
        value=('\\\\?\\UNC\\'+value[2:]) if value.startswith('\\\\') else ('\\\\?\\'+value)
    return Path(value)


def save_json(path, value):
    path=filesystem_path(path)
    path = Path(path)
    path.parent.mkdir(parents=True, exist_ok=True)
    temporary = path.with_suffix(path.suffix + ".tmp")
    temporary.write_text(json.dumps(value, indent=2, ensure_ascii=False, allow_nan=False), encoding="utf-8")
    temporary.replace(path)


def sync_training_audio(train_dir, segments):
    """Replace only generated training copies; never mutate original recordings."""
    import shutil
    train_dir = Path(train_dir)
    train_dir.mkdir(parents=True, exist_ok=True)
    selected = {Path(item["audio"]).name: Path(item["audio"]) for item in segments
        if item["split"] == "train" and item.get("approved")}
    if not selected:
        raise ValueError("Approve training speech clips before starting conversion training.")
    for copied in train_dir.iterdir():
        if copied.is_file() and copied.name not in selected: copied.unlink()
    for name, source in selected.items(): shutil.copy2(source, train_dir/name)


def tts_checkpoint(output):
    """Select a complete generation; a interrupted multi-file save is never resumed."""
    output = Path(output)
    pointer = output/"latest.json"
    if pointer.exists():
        name = json.loads(pointer.read_text("utf-8"))["generation"]
        candidate = (output/"checkpoints"/name).resolve()
        if candidate.parent != (output/"checkpoints").resolve() or not (candidate/"complete.json").exists():
            raise ValueError("The TTS checkpoint pointer does not identify a complete local checkpoint.")
        return candidate
    return output/"latest"  # Read older personal installations without changing their weights.


def publish_tts_checkpoint(output, generation):
    """Atomically switch after every checkpoint file is written; retain one backup."""
    import shutil
    output, generation = Path(output), Path(generation)
    parent = (output/"checkpoints").resolve()
    if generation.resolve().parent != parent:
        raise ValueError("Checkpoint generation must stay inside its managed output directory.")
    previous = tts_checkpoint(output)
    save_json(generation/"complete.json", {"managed_tts_checkpoint":True})
    save_json(output/"latest.json", {"generation":generation.name})
    for candidate in parent.iterdir():
        # Only prune app-generated, complete generations under this exact parent.
        # Legacy exports and the previous complete checkpoint are always retained.
        resolved = candidate.resolve()
        if resolved.parent != parent or resolved in {generation.resolve(),previous.resolve()}:continue
        marker = candidate/"complete.json"
        if not candidate.is_dir() or not marker.exists():continue
        if json.loads(marker.read_text("utf-8")).get("managed_tts_checkpoint"):
            shutil.rmtree(resolved)


def read_audio(path, rate=None):
    audio, sr = sf.read(str(path), dtype="float32", always_2d=True)
    if not len(audio):
        raise ValueError("The audio file is empty.")
    audio = np.mean(audio, axis=1)
    if not np.isfinite(audio).all():
        raise ValueError("The audio contains invalid samples.")
    if rate and rate != sr:
        import math
        divisor = math.gcd(sr, rate)
        audio = resample_poly(audio, rate // divisor, sr // divisor).astype(np.float32)
        sr = rate
    return audio, sr


def limit_audio(audio, ceiling_db=-1):
    """Offline 4x reconstruction check, constant gain: never pumps or clips source tails."""
    audio = np.asarray(audio, dtype=np.float32)
    if not np.isfinite(audio).all():
        raise ValueError("Model generated invalid audio samples.")
    peak = float(np.max(np.abs(resample_poly(audio, 4, 1)))) if len(audio) else 0
    ceiling = 10 ** (ceiling_db / 20)
    return audio * min(1.0, ceiling * 0.995 / max(peak, 1e-9))


def source_split(sources):
    """Entire original recordings stay on one side of the train/validation split."""
    unique = sorted(set(sources))
    if len(unique) < 2:
        raise ValueError("Add at least two distinct source recordings for an independent validation split.")
    ordered = sorted(unique, key=lambda x: hashlib.sha256(x.encode()).hexdigest())
    validation = set(ordered[:max(1, round(len(ordered) * .1))])
    return {item: "validation" if item in validation else "train" for item in unique}


def resolve_dataset(root, dataset_id):
    if not dataset_id or any(c not in "0123456789abcdef-" for c in dataset_id):
        raise ValueError("Invalid dataset ID.")
    return Path(root) / "data" / "datasets" / dataset_id
