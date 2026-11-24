"""Recover the highest complete optimizer step, including after interrupted writes."""
from pathlib import Path


def latest_complete_seed(folder):
    import torch
    folder=Path(folder)
    candidates=list(folder.glob("DiT_epoch_*_step_*.pth"))
    if (folder/"resume.pth").exists():candidates.append(folder/"resume.pth")
    best=None;best_state=None;highest=-1
    for path in candidates:
        try:
            state=torch.load(path,map_location="cpu",weights_only=False)
            if not isinstance(state.get("net"),dict) or "iters" not in state:continue
            if int(state["iters"])>highest:
                best=path;best_state=state;highest=int(state["iters"])
        except (OSError,EOFError,RuntimeError,ValueError,KeyError):
            print(f"Ignoring incomplete conversion checkpoint: {path.name}",flush=True)
        except Exception:
            print(f"Ignoring unreadable conversion checkpoint: {path.name}",flush=True)
    return best,best_state
