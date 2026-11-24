import math

def source_balanced_weights(rows):
    """Each reviewed recording gets equal total probability; retain quiet clips."""
    totals={}
    for row in rows:
        key=row.get("source_id","single");weight=max(.2,min(1.,float(row.get("quality_weight",1.))))
        totals[key]=totals.get(key,0)+weight
    return [max(.2,min(1.,float(row.get("quality_weight",1.))))/totals[row.get("source_id","single")] for row in rows]

def learning_rate_scale(step, total):
    """Gentle warmup, then cosine decay; optimizer progress is resumable."""
    total = max(1, total)
    warmup = max(1, min(50, total // 10))
    if step < warmup: return (step + 1) / warmup
    progress = min(1., (step - warmup) / max(1, total - warmup))
    return .1 + .9 * .5 * (1. + math.cos(math.pi * progress))
