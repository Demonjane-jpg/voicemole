"""Resolve default model names to locally recorded immutable revisions."""
import json
from pathlib import Path
from common import save_json


def revision(root,repo,local_only=False):
    from filelock import FileLock
    from huggingface_hub import HfApi
    root=Path(root)
    path=root/".runtime/model-lock.json"
    path.parent.mkdir(parents=True,exist_ok=True)
    with FileLock(str(path)+".lock"):
        locked=json.loads(path.read_text("utf-8")) if path.exists() else {}
        if repo not in locked:
            caches=[root/".runtime/hf/hub",root/".runtime/upstream/seed-vc/checkpoints"]
            cached=next((p for cache in caches if (p:=cache/("models--"+repo.replace("/","--"))/"refs/main").is_file()),None)
            if cached is None and local_only:raise ValueError(f"Cached revision for {repo} is missing. Run Setup conversion/model downloads first.")
            locked[repo]=cached.read_text("utf-8").strip() if cached else HfApi().model_info(repo).sha
            save_json(path,locked)
        return locked[repo]


def cached_file(root,repo,filename):
    root=Path(root);pinned=revision(root,repo,local_only=True)
    for cache in [root/".runtime/hf/hub",root/".runtime/upstream/seed-vc/checkpoints"]:
        path=cache/("models--"+repo.replace("/","--"))/"snapshots"/pinned/filename
        if path.is_file():return str(path)
    raise ValueError(f"Cached {repo}/{filename} is missing. Run Setup conversion/model downloads first; training does not download weights.")


def snapshot(root,repo):
    from huggingface_hub import snapshot_download
    pinned=revision(root,repo)
    try:return snapshot_download(repo,revision=pinned,local_files_only=True)
    except Exception:return snapshot_download(repo,revision=pinned)
