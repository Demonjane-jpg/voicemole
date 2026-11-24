from __future__ import annotations
import argparse
import json
import os
from pathlib import Path
from common import Job,save_json,configure_hf


def download(job,engine):
    from huggingface_hub import HfApi,snapshot_download
    if engine=="seed":
        entries=[("Plachta/Seed-VC",["DiT_seed_v2_uvit_whisper_small_wavenet_bigvgan_pruned.pth",
            "config_dit_mel_seed_uvit_whisper_small_wavenet.yml","DiT_uvit_tat_xlsr_ema.pth",
            "config_dit_mel_seed_uvit_xlsr_tiny.yml","se_db.pt"]),
            ("myshell-ai/OpenVoiceV2",["converter/checkpoint.pth","converter/config.json"]),
            ("funasr/campplus",["campplus_cn_common.bin"]),
            ("openai/whisper-small",["*.json","*.safetensors","preprocessor_config.json"]),
            ("nvidia/bigvgan_v2_22khz_80band_256x",["*.json","*.bin","*.pt","*.safetensors"]),
            ("facebook/wav2vec2-xls-r-300m",["*.json","*.safetensors","pytorch_model.bin"]),
            ("FunAudioLLM/CosyVoice-300M",["hift.pt"])]
    elif engine=="tts":
        entries=[("Qwen/Qwen3-TTS-12Hz-1.7B-Base",None),("Qwen/Qwen3-TTS-Tokenizer-12Hz",None)]
    else:
        entries=[("Systran/faster-whisper-small.en",None)]
    lock_file=job.root/".runtime/model-lock.json"
    downloaded=[]
    for repo,patterns in entries:
        job.progress(f"Downloading {repo}")
        from filelock import FileLock
        with FileLock(str(lock_file)+".lock"):
            lock=json.loads(lock_file.read_text("utf-8")) if lock_file.exists() else {}
            revision=lock.get(repo) or HfApi().model_info(repo).sha
            lock[repo]=revision
            save_json(lock_file,lock)
        location=snapshot_download(repo,revision=revision,allow_patterns=patterns)
        downloaded.append({"repo":repo,"revision":revision,"path":location})
    return {"downloaded":downloaded}


if __name__=="__main__":
    parser=argparse.ArgumentParser()
    parser.add_argument("--engine",required=True)
    parser.add_argument("--root",required=True)
    args=parser.parse_args()
    configure_hf(args.root)
    result=download(Job(args.root,"download",lambda e,d:print(d.get("text",""),flush=True)),args.engine)
    print(json.dumps(result,indent=2))
