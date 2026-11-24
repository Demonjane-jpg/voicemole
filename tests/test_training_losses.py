import sys
from pathlib import Path
import torch
sys.path.insert(0,str(Path(__file__).parents[1]/"workers"))
from training_losses import aligned_acoustic_loss,next_frame_hidden

# Perfect next-frame predictions must have near-zero loss. A second causal shift
# would incorrectly compare each prediction against the following frame instead.
labels=torch.tensor([[-100,1,2,0]])
logits=torch.tensor([[[0.,0.,0.],[-20.,20.,-20.],[-20.,-20.,20.],[20.,-20.,-20.]]],requires_grad=True)
loss=aligned_acoustic_loss(logits,labels)
assert loss.item()<1e-6
loss.backward()
assert torch.isfinite(logits.grad).all()

# Acoustic frames at t=2,3 must use context from t=1,2, never their own embeddings.
hidden=torch.tensor([[[100.],[101.],[102.],[103.]]])
mask=torch.tensor([[False,False,True,True,False]])
assert torch.equal(next_frame_hidden(hidden,mask),torch.tensor([[101.],[102.]]))
print("PASS: acoustic targets are not shifted twice; subcode context has no current-frame leakage")
