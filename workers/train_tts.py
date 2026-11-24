"""Maintained native-Windows Qwen trainer. LoRA remains disabled until a real GPU smoke pass."""
# Adapted from the Qwen3-TTS fine-tuning example, Copyright 2026 Alibaba Qwen team.
# Apache-2.0; the original license is preserved in licenses/Qwen3-TTS.txt.
from __future__ import annotations
import argparse
import json
import os
import sys
from pathlib import Path
import torch
from common import save_json,configure_hf,read_audio,tts_checkpoint,publish_tts_checkpoint
from training_losses import aligned_acoustic_loss,next_frame_hidden


def attach_adapter(wrapper,rank=16):
    from peft import LoraConfig,inject_adapter_in_model
    wrapper.model.requires_grad_(False)
    configuration=LoraConfig(r=rank,lora_alpha=rank*2,lora_dropout=.05,
        target_modules=["q_proj","k_proj","v_proj","o_proj","gate_proj","up_proj","down_proj"],bias="none")
    # In-place injection keeps Qwen's custom talker methods and attribute layout intact.
    inject_adapter_in_model(configuration,wrapper.model.talker)
    return configuration


def load_adapter(wrapper,folder):
    from safetensors.torch import load_file
    weights=load_file(str(Path(folder)/"adapter.safetensors"),device="cpu")
    loaded=wrapper.model.load_state_dict(weights,strict=False)
    if loaded.unexpected_keys:raise ValueError("Adapter keys do not match this Qwen model version.")


def main():
    parser=argparse.ArgumentParser()
    parser.add_argument("--root",required=True)
    parser.add_argument("--dataset")
    parser.add_argument("--output",required=True)
    parser.add_argument("--steps",type=int,default=200)
    parser.add_argument("--parent")
    parser.add_argument("--small",action="store_true")
    parser.add_argument("--smoke-audio")
    parser.add_argument("--smoke-text")
    args=parser.parse_args()
    root=Path(args.root).resolve()
    output=Path(args.output);output.mkdir(parents=True,exist_ok=True)
    configure_hf(root)
    sys.path.insert(0,str(root/".runtime/upstream/qwen-tts/finetuning"))
    from dataset import TTSDataset
    from qwen_tts import Qwen3TTSModel
    from safetensors.torch import save_file
    from torch.utils.data import DataLoader,WeightedRandomSampler
    from model_sources import snapshot
    base="Qwen/Qwen3-TTS-12Hz-0.6B-Base" if args.small else "Qwen/Qwen3-TTS-12Hz-1.7B-Base"
    validation_rows=[]
    if args.smoke_audio:
        rows=[{"audio":args.smoke_audio,"text":args.smoke_text,"ref_audio":args.smoke_audio}]
    else:
        folder=Path(args.dataset)
        from training_contract import load_training_dataset,dataset_fingerprint
        manifest,selected,_=load_training_dataset(folder)
        rows=selected["train"]
        validation_rows=selected["validation"][:4]
    from training_contract import step_target,dataset_fingerprint
    step_target({"steps":args.steps})
    fingerprint=None if args.smoke_audio else dataset_fingerprint(selected)
    location=snapshot(root,base)
    wrapper=Qwen3TTSModel.from_pretrained(location,device_map="cuda:0",dtype=torch.bfloat16,attn_implementation="sdpa")
    if args.parent and args.small:
        from safetensors.torch import load_file
        weights=load_file(str(Path(args.parent)/"model.safetensors"),device="cpu")
        loaded=wrapper.model.load_state_dict(weights,strict=False)
        if loaded.unexpected_keys or any(not k.startswith("speaker_encoder") for k in loaded.missing_keys):raise ValueError("Parent TTS weights do not match the selected architecture.")
    # Qwen's training speaker encoder requires exactly 24 kHz references.
    # Keep source originals and write separate, bounded training inputs.
    import hashlib
    import soundfile as sf
    prepared=output/"acoustic-inputs";prepared.mkdir(exist_ok=True)
    for row in rows+validation_rows:
        for key in ["audio","ref_audio"]:
            source=row[key]
            audio,sr=read_audio(source,24000)
            if key=="ref_audio":audio=audio[:24000*10]
            digest=hashlib.sha256(key.encode())
            with open(source,"rb") as original:
                for chunk in iter(lambda:original.read(1024*1024),b""):digest.update(chunk)
            target=prepared/(digest.hexdigest()+".wav")
            if not target.exists():sf.write(target,audio,sr,subtype="FLOAT")
            row[key]=str(target)
    # Reuse the model's tokenizer instead of introducing a second GPU model.
    tokenizer=wrapper.model.speech_tokenizer
    for index,row in enumerate(rows+validation_rows):
        if "audio_codes" not in row:
            encoded=tokenizer.encode(row["audio"])
            codes=encoded.audio_codes[0] if hasattr(encoded,"audio_codes") else encoded["audio_codes"][0]
            row["audio_codes"]=codes.cpu().tolist() if hasattr(codes,"cpu") else codes.tolist()
        print(f"Prepared acoustic tokens {index+1}/{len(rows)+len(validation_rows)}",flush=True)
    if args.small:
        wrapper.model.requires_grad_(True)
        wrapper.model.speaker_encoder.requires_grad_(False)
    else:
        attach_adapter(wrapper)
        if args.parent:load_adapter(wrapper,Path(args.parent))
    wrapper.model.talker.model.gradient_checkpointing_enable(gradient_checkpointing_kwargs={"use_reentrant":False})
    wrapper.model.train()
    dataset=TTSDataset(rows,wrapper.processor,wrapper.model.config)
    from training_schedule import source_balanced_weights
    sampler=WeightedRandomSampler(source_balanced_weights(rows),len(rows),replacement=True)
    loader=DataLoader(dataset,batch_size=1,sampler=sampler,collate_fn=dataset.collate_fn,num_workers=0)
    validation_loader=DataLoader(TTSDataset(validation_rows,wrapper.processor,wrapper.model.config),batch_size=1,shuffle=False,collate_fn=dataset.collate_fn,num_workers=0) if validation_rows else None
    parameters=[p for p in wrapper.model.parameters() if p.requires_grad]
    optimizer=torch.optim.AdamW(parameters,lr=2e-5 if args.small else 1e-4,weight_decay=.01)
    last=tts_checkpoint(output)
    step=0
    if not args.smoke_audio and (last/"training.pt").exists():
        state=torch.load(last/"training.pt",map_location="cpu",weights_only=False)
        if state.get("dataset_fingerprint")!=fingerprint:raise ValueError("The reviewed training material differs from this checkpoint. Start a separate output/run; existing weights are retained.")
        if state["base"]!=base:raise ValueError("Checkpoint base model differs from selected training mode.")
        if args.small:
            wrapper.model.load_state_dict(torch.load(last/"resume-model.pt",map_location="cpu",weights_only=True))
        else:load_adapter(wrapper,last)
        optimizer.load_state_dict(state["optimizer"]);step=state["step"]
        print(f"Resuming at optimizer step {step}",flush=True)
    torch.cuda.reset_peak_memory_stats()
    accumulation=4
    speaker_embedding=None
    batches=0
    optimizer.zero_grad(set_to_none=True)
    def batch_loss(batch):
        model=wrapper.model
        with torch.autocast("cuda",dtype=torch.bfloat16):
            speaker=model.speaker_encoder(batch["ref_mels"].to(dtype=model.dtype)).detach()
            ids=batch["input_ids"]
            embeddings=model.talker.text_projection(model.talker.model.text_embedding(ids[:,:,0]))*batch["text_embedding_mask"]
            embeddings=embeddings+model.talker.model.codec_embedding(ids[:,:,1])*batch["codec_embedding_mask"]
            embeddings[:,6,:]=speaker
            for index in range(1,16):
                embeddings=embeddings+model.talker.code_predictor.get_input_embeddings()[index-1](batch["codec_ids"][:,:,index])*batch["codec_mask"].unsqueeze(-1)
            result=model.talker(inputs_embeds=embeddings[:,:-1,:],attention_mask=batch["attention_mask"][:,:-1],
                labels=None,output_hidden_states=True,use_cache=False)
            main_loss=aligned_acoustic_loss(result.logits,batch["codec_0_labels"][:,1:])
            hidden=next_frame_hidden(result.hidden_states[0][-1],batch["codec_mask"])
            targets=batch["codec_ids"][batch["codec_mask"]]
            sub_logits,_=model.talker.forward_sub_talker_finetune(targets,hidden)
            sub_loss=aligned_acoustic_loss(sub_logits,targets[:,1:])
            return main_loss+.3*sub_loss, speaker
    metrics=[]
    metrics_path=output/"metrics.json"
    if metrics_path.exists():metrics=json.loads(metrics_path.read_text("utf-8")).get("history",[])
    def evaluate():
        if validation_loader is None:return None
        wrapper.model.eval()
        values=[]
        try:
            with torch.no_grad():
                for batch in validation_loader:
                    batch={k:v.to("cuda") if isinstance(v,torch.Tensor) else v for k,v in batch.items()}
                    value,_=batch_loss(batch)
                    if not torch.isfinite(value):raise RuntimeError("Non-finite validation loss; model was not promoted.")
                    values.append(value.item())
        finally:wrapper.model.train()
        return sum(values)/len(values)
    def checkpoint():
        nonlocal last
        import uuid
        last=output/"checkpoints"/(f"step-{step:06d}-"+uuid.uuid4().hex)
        last.mkdir(parents=True,exist_ok=True)
        if args.small:
            # Write deployable CustomVoice checkpoint using Qwen's documented speaker slot.
            import shutil
            for source in Path(location).iterdir():
                if source.is_file() and source.suffix not in {".safetensors",".bin"}:shutil.copy2(source,last/source.name)
                elif source.is_dir() and source.name=="speech_tokenizer":shutil.copytree(source,last/source.name,dirs_exist_ok=True)
            config=json.loads((Path(location)/"config.json").read_text("utf-8"))
            config["tts_model_type"]="custom_voice"
            config["talker_config"]["spk_id"]={"voicemole":3000}
            config["talker_config"]["spk_is_dialect"]={"voicemole":False}
            save_json(last/"config.json",config)
            state={k:v.detach().cpu().contiguous() for k,v in wrapper.model.state_dict().items() if not k.startswith("speaker_encoder")}
            state["talker.model.codec_embedding.weight"][3000]=speaker_embedding[0].detach().cpu()
            temporary=last/"model.safetensors.tmp"
            save_file(state,str(temporary));temporary.replace(last/"model.safetensors")
            torch.save(wrapper.model.state_dict(),last/"resume-model.pt.tmp")
            (last/"resume-model.pt.tmp").replace(last/"resume-model.pt")
        else:
            state={k:p.detach().cpu().contiguous() for k,p in wrapper.model.named_parameters() if p.requires_grad}
            temporary=last/"adapter.safetensors.tmp"
            save_file(state,str(temporary));temporary.replace(last/"adapter.safetensors")
            save_json(last/"adapter.json",{"base":base,"rank":16,"steps":step,"source_dataset":args.dataset})
        torch.save({"optimizer":optimizer.state_dict(),"step":step,"base":base,"dataset_fingerprint":fingerprint},last/"training.pt.tmp")
        (last/"training.pt.tmp").replace(last/"training.pt")
        publish_tts_checkpoint(output,last)
    while step<args.steps:
        for batch in loader:
            batch={k:v.to("cuda") if isinstance(v,torch.Tensor) else v for k,v in batch.items()}
            loss,speaker=batch_loss(batch)
            if speaker_embedding is None:speaker_embedding=speaker
            if not torch.isfinite(loss):raise RuntimeError("Non-finite training loss; checkpoint was not promoted.")
            (loss/accumulation).backward();batches+=1
            if batches%accumulation:continue
            torch.nn.utils.clip_grad_norm_(parameters,1.)
            from training_schedule import learning_rate_scale
            for group in optimizer.param_groups:group["lr"]=(2e-5 if args.small else 1e-4)*learning_rate_scale(step,args.steps)
            optimizer.step();optimizer.zero_grad(set_to_none=True);step+=1
            peak=torch.cuda.max_memory_allocated()/1024**3
            print(f"step {step}/{args.steps} loss {loss.item():.5f} peak_gpu_gib {peak:.2f}",flush=True)
            if step%25==0 or step==args.steps:
                validation_loss=evaluate()
                metrics.append({"step":step,"train_loss":loss.item(),"validation_loss":validation_loss,"learning_rate":optimizer.param_groups[0]["lr"]})
                save_json(metrics_path,{"history":metrics,"validation_clips":len(validation_rows),"note":"Independent validation acoustic loss; human similarity and naturalness review is still required."})
                print(f"validation loss {validation_loss} on {len(validation_rows)} held-out clips",flush=True)
                checkpoint()
            if step>=args.steps:break
    wrapper.model.eval()
    if args.smoke_audio:
        # Validate save/load identity, gradients, finite generation, and actual GPU memory.
        adapter_values={k:p.detach().clone() for k,p in wrapper.model.named_parameters() if p.requires_grad}
        load_adapter(wrapper,last)
        if not all(torch.equal(v,dict(wrapper.model.named_parameters())[k]) for k,v in adapter_values.items()):
            raise RuntimeError("Adapter round-trip did not preserve trained weights.")
        with torch.inference_mode():
            waves,sr=wrapper.generate_voice_clone(text="This is a local adapter validation.",language="English",
                ref_audio=args.smoke_audio,ref_text=args.smoke_text,max_new_tokens=512)
        import soundfile as sf
        import numpy as np
        if not len(waves[0]) or not np.isfinite(waves[0]).all():raise RuntimeError("Adapter inference failed.")
        sf.write(output/"validation.wav",waves[0],sr)
        save_json(root/".runtime/adapter-validation.json",{"passed":True,"gpu":torch.cuda.get_device_name(),
            "peak_gib":torch.cuda.max_memory_allocated()/1024**3,"base":base,"rank":16,"training_steps":step})


if __name__=="__main__":main()
