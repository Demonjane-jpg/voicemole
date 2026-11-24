"""Acoustic targets are already aligned by the dataset; never shift them a second time."""
import torch
import torch.nn.functional as F


def aligned_acoustic_loss(logits, targets):
    if logits.shape[:-1] != targets.shape:
        raise ValueError("Acoustic prediction and target timelines differ.")
    return F.cross_entropy(logits.float().reshape(-1,logits.shape[-1]),targets.reshape(-1),ignore_index=-100)


def next_frame_hidden(hidden, codec_mask):
    # h[t-1] predicts frame t. Selecting h[t] would leak frame t's ground-truth codes.
    return hidden[codec_mask[:,1:]]
