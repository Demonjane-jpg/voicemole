"""Pinned Seed trainer bridge with reliable step resume and an explicit training-only directory."""
import argparse
import json
import os
import sys
from pathlib import Path
import torch
from checkpoint_utils import latest_complete_seed
from common import configure_hf


def main():
    parser=argparse.ArgumentParser()
    parser.add_argument("--root",required=True)
    parser.add_argument("--config",required=True)
    parser.add_argument("--dataset",required=True)
    parser.add_argument("--steps",type=int,default=1000)
    parser.add_argument("--parent")
    args=parser.parse_args()
    root=Path(args.root)
    os.environ["HF_HUB_OFFLINE"]="1"
    os.environ["TRANSFORMERS_OFFLINE"]="1"
    configure_hf(root)
    upstream=root/".runtime/upstream/seed-vc"
    os.chdir(upstream);sys.path.insert(0,str(upstream))
    import hf_utils
    from model_sources import cached_file
    def cached_download(repo_id,model_filename="pytorch_model.bin",config_filename=None):
        weight=cached_file(root,repo_id,model_filename)
        if config_filename is None:return weight
        return weight,cached_file(root,repo_id,config_filename)
    hf_utils.load_custom_model_from_hf=cached_download
    from train import Trainer
    # Upstream's tiny-dataset loader may request too many workers; use zero on Windows.
    resume=Path(args.config).parent/"voice/resume.pth"
    checkpoint,state=latest_complete_seed(resume.parent)
    if checkpoint is None:
        import yaml
        configuration=yaml.safe_load(Path(args.config).read_text("utf-8"))
        checkpoint=Path(args.parent) if args.parent else Path(cached_file(root,"Plachta/Seed-VC",configuration["pretrained_model"]))
    trainer=Trainer(args.config,str(checkpoint),args.dataset,"voice",batch_size=1,num_workers=0,
        steps=args.steps,save_interval=25,max_epochs=1000,device="cuda:0")
    original_step=trainer.optimizer.step
    def finite_step(*arguments,**keywords):
        gradients=[p.grad for key in trainer.model for p in trainer.model[key].parameters() if p.grad is not None]
        if gradients and not bool(torch.stack([torch.isfinite(g).all() for g in gradients]).all()):
            raise RuntimeError("Non-finite conversion gradients. No candidate checkpoint was published; restore the last complete run.")
        return original_step(*arguments,**keywords)
    trainer.optimizer.step=finite_step
    sampling=Path(args.config).parent/"sampling.json"
    if sampling.exists():
        from torch.utils.data import DataLoader,WeightedRandomSampler
        weights=json.loads(sampling.read_text("utf-8"));loader=trainer.train_dataloader
        probabilities=[weights[Path(path).name] for path in loader.dataset.data]
        trainer.train_dataloader=DataLoader(loader.dataset,batch_size=1,sampler=WeightedRandomSampler(probabilities,len(probabilities),replacement=True),num_workers=0,collate_fn=loader.collate_fn)
    if state:
        trainer.iters=int(state.get("iters",0))
        if "optimizer" in state:
            try:trainer.optimizer.load_state_dict(state["optimizer"])
            except (ValueError,KeyError):print("Resuming weights and step count; optimizer format differs.",flush=True)
        if "scheduler" in state:trainer.optimizer.load_scheduler_state_dict(state["scheduler"])
        print(f"Resuming conversion training at step {trainer.iters}",flush=True)
    if trainer.iters<args.steps:trainer.train()
    else:print("Requested total optimizer step count is already complete.",flush=True)
    state={"net":{key:trainer.model[key].state_dict() for key in trainer.model},
        "optimizer":trainer.optimizer.state_dict(),"scheduler":trainer.optimizer.scheduler_state_dict(),
        "epoch":trainer.epoch,"iters":trainer.iters}
    temporary=resume.with_suffix(".tmp")
    torch.save(state,temporary);temporary.replace(resume)
    final=resume.parent/"ft_model.pth"
    # A recovered periodic checkpoint can be newer than the last final export.
    # Always publish the selected/trained weights, even when the target is done.
    temporary=final.with_suffix(".tmp")
    torch.save({"net":state["net"]},temporary);temporary.replace(final)


if __name__=="__main__":main()
