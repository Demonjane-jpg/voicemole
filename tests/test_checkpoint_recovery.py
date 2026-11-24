import sys
from pathlib import Path
import torch
sys.path.insert(0,str(Path(__file__).parents[1]/"workers"))
from checkpoint_utils import latest_complete_seed

folder=Path(__file__).parents[1]/"artifacts/tests/recovery"
folder.mkdir(parents=True,exist_ok=True)
torch.save({"net":{"a":torch.tensor([1.])},"iters":2},folder/"resume.pth")
torch.save({"net":{"a":torch.tensor([2.])},"iters":5},folder/"DiT_epoch_00001_step_00005.pth")
(folder/"DiT_epoch_00001_step_00009.pth").write_bytes(b"interrupted checkpoint")
path,state=latest_complete_seed(folder)
assert state["iters"]==5 and "00005" in path.name
print("PASS: incomplete newest checkpoint is ignored and progress newer than the last completed run is recovered")
