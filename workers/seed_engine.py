from __future__ import annotations
# Streaming integration follows Seed-VC's GPL-3.0 real-time reference implementation.
# See licenses/Seed-VC.txt and the pinned upstream repository in THIRD_PARTY.md.
import contextlib
import importlib.util
import io
import json
import os
import sys
import time
from pathlib import Path
from types import SimpleNamespace
import numpy as np
import soundfile as sf
from common import read_audio, limit_audio, resolve_dataset, save_json
from audio import gentle_denoise, preserve_details, StreamingNoiseReducer, StreamingDetailMixer

LARGE_WEIGHT = "DiT_seed_v2_uvit_whisper_small_wavenet_bigvgan_pruned.pth"
LARGE_CONFIG = "config_dit_mel_seed_uvit_whisper_small_wavenet.yml"


class SeedEngine:
    def __init__(self, root):
        self.root = Path(root)
        self.upstream = self.root/".runtime/upstream/seed-vc"
        self.module = None
        self.models = None
        self.loaded_key = None

    def load(self, job, profile, fast=False):
        import torch
        if not torch.cuda.is_available():
            raise RuntimeError("CUDA is unavailable in the Seed worker. Run scripts/setup.ps1 -Component Seed.")
        os.chdir(self.upstream)
        sys.path.insert(0,str(self.upstream))
        if self.module is None:
            import hf_utils
            from huggingface_hub import hf_hub_download
            # Redirect upstream's private checkpoint cache to the shared pinned model cache.
            def pinned_download(repo_id,model_filename="pytorch_model.bin",config_filename=None):
                lock_path=self.root/".runtime/model-lock.json"
                lock=json.loads(lock_path.read_text("utf-8")) if lock_path.exists() else {}
                weight=hf_hub_download(repo_id,filename=model_filename,revision=lock.get(repo_id),local_files_only=getattr(self,"live_offline",False))
                if config_filename is None:return weight
                return weight,hf_hub_download(repo_id,filename=config_filename,revision=lock.get(repo_id),local_files_only=getattr(self,"live_offline",False))
            hf_utils.load_custom_model_from_hf=pinned_download
            spec = importlib.util.spec_from_file_location("seed_stream", self.upstream/"real-time-gui.py")
            self.module = importlib.util.module_from_spec(spec)
            spec.loader.exec_module(self.module)
            self.module.device = torch.device("cuda:0")
        checkpoint = profile.get("fast_conversion_checkpoint" if fast else "conversion_checkpoint")
        configuration = profile.get("fast_conversion_config" if fast else "conversion_config")
        key = (checkpoint, configuration,fast)
        if self.models is not None and key == self.loaded_key:
            return
        self.stream_models=None
        self.models = None
        torch.cuda.empty_cache()
        if not fast and not checkpoint:
            from hf_utils import load_custom_model_from_hf
            checkpoint, configuration = load_custom_model_from_hf("Plachta/Seed-VC",LARGE_WEIGHT,LARGE_CONFIG)
        job.progress("Loading cached voice conversion model" if getattr(self,"live_offline",False) else "Loading voice conversion model; first use may download weights")
        self.module.prompt_condition = self.module.mel2 = self.module.style2 = None
        self.models = self.module.load_models(SimpleNamespace(fp16=True,checkpoint_path=checkpoint,config_path=configuration))
        self.loaded_key = key

    def convert(self, job, args):
        self.live_offline=False
        import torch
        import torchaudio
        if 'seed' in args:
            torch.manual_seed(int(args['seed']));np.random.seed(int(args['seed']))
        profile = args["profile"]
        from conditioning import reference_for
        reference_path = reference_for(profile)
        self.load(job,profile)
        # Use pinned upstream's full-length inference (including overlapping long-file windows).
        import inference
        inference.device = torch.device("cuda:0")
        inference.fp16 = True # load_models is replaced below, so its usual flag initialization is bypassed.
        original_loader = inference.load_models
        from conditioning import seed_conditioning
        models = seed_conditioning(self.models,profile,48000)
        inference.load_models = lambda _: (models[0],models[1],None,models[2],models[3],models[4],models[5])
        output_dir = job.root/"data/exports"/job.id
        output_dir.mkdir(parents=True,exist_ok=True)
        source = Path(args["source"])
        decoded = output_dir/"input.wav"
        # tools worker normally decodes; Seed also supports common audio through librosa.
        import librosa
        audio, sr = librosa.load(source,sr=48000)
        settings = profile.get("audio",{})
        audio = audio*10**(settings.get("input_gain_db",0)/20)
        sf.write(decoded,gentle_denoise(audio,settings.get("noise_reduction",.08)),48000,subtype="FLOAT")
        job.progress("Converting speech with the studio model")
        try:
            inference.main(SimpleNamespace(fp16=True,f0_condition=False,checkpoint=None,config=None,
                source=str(decoded),target=reference_path,output=str(output_dir),diffusion_steps=25,
                length_adjust=1.,inference_cfg_rate=.7,auto_f0_adjust=False,semi_tone_shift=0))
        finally:
            inference.load_models = original_loader
        job.check()
        produced = list(output_dir.glob("vc_*.wav"))
        if not produced:
            produced = [p for p in output_dir.glob("*.wav") if p.name != "input.wav"]
        if not produced:
            raise RuntimeError("Seed-VC produced no output file.")
        converted, native_rate = read_audio(produced[0],48000)
        original_length = len(audio)
        # Vocoder hop rounding must not truncate the source tail; pad to the original timeline.
        converted = np.pad(converted,(0,max(0,original_length-len(converted))))[:original_length]
        if args.get('capture_stages'):
            sf.write(output_dir/'model-output-resampled.wav',converted,48000,subtype='FLOAT')
        converted = preserve_details(audio,converted,settings.get("source_detail_blend",.25))
        converted = limit_audio(converted*10**(settings.get("output_gain_db",0)/20))
        output = output_dir/"converted.wav"
        sf.write(output,converted,48000,subtype="PCM_24")
        return {"output":str(output),"native_model_rate":self.models[-1]["sampling_rate"],
            "duration_seconds":len(converted)/48000,"reference":reference_path}

    def start_stream(self,job,args):
        import torch
        import librosa
        self.live_offline=True
        self.profile = args["profile"]
        from conditioning import load_conditioning
        load_conditioning(self.profile)
        self.fast = args.get("fast",False)
        self.load(job,self.profile,self.fast)
        from conditioning import seed_conditioning
        self.stream_models=seed_conditioning(self.models,self.profile,48000)
        self.module.prompt_condition=None # Rebuild speaker conditioning after an approved version change.
        from conditioning import reference_for
        self.reference_path = reference_for(self.profile)
        self.reference,_ = librosa.load(self.reference_path,sr=self.models[-1]["sampling_rate"])
        self.block = max(80,min(800,int(args.get("block_ms",self.profile.get("audio",{}).get("live_block_ms",320)))))//20*960
        self.cross = 1920 # 40 ms
        self.search = 960 # 20 ms
        self.right = 1920
        self.left = 120000 # 2.5 s encoder context, .5s diffusion context
        self.window = torch.zeros(self.left+self.cross+self.search+self.block+self.right,device="cuda")
        self.previous = np.zeros(self.cross,dtype=np.float32)
        self.previous_dry = np.zeros(self.cross,dtype=np.float32)
        self.count = 0
        self.total_input = 0
        self.total_output = 0
        self.settings = self.profile.get("audio",{})
        self.denoiser = StreamingNoiseReducer(self.settings.get("noise_reduction",.08))
        self.detail_mixer = StreamingDetailMixer(self.settings.get("source_detail_blend",.25))
        self.last_stages = None
        self.capture_stages = bool(args.get("capture_stages",False)) # Explicit offline diagnostic fixtures only.
        self.steps = max(2,min(12,int(args.get("diffusion_steps",8 if self.fast else 4))))
        from torchaudio.transforms import Resample
        self.input_resampler = Resample(48000,16000).to("cuda")
        self.output_resampler = Resample(self.models[-1]["sampling_rate"],48000).to("cuda")
        self.job = job
        # Warm/calibrate before microphone capture. Keep model/steps unchanged;
        # increase the processing window when current GPU load needs more headroom.
        calibrate=args.get("calibrate",self.profile.get("audio",{}).get("calibrate_live_buffer",True))
        measured=0.
        for attempt in range(5):
            self.window=torch.zeros(self.left+self.cross+self.search+self.block+self.right,device="cuda")
            self.previous.fill(0);self.count=0
            self.process_stream(np.zeros(self.block,dtype=np.float32))
            timings=[self.process_stream(np.zeros(self.block,dtype=np.float32))[1] for _ in range(2)]
            measured=max(timings)
            budget=self.block/48
            if not calibrate or measured<budget*.75:break
            if attempt==4:
                if measured>=budget:raise RuntimeError("Live calibration could not find a sustainable buffer. Choose faster mode or fewer steps.")
                break
            if budget>=800:
                if measured>=budget:raise RuntimeError("The selected model cannot sustain audio at current GPU load. Choose faster mode or fewer steps.")
                break
            proposed=min(800,max(budget+40,np.ceil(measured/.75/20)*20))
            self.block=int(proposed)*48
            job.progress(f"Calibrating live buffer: {proposed:.0f} ms for current GPU load")
        self.window.zero_(); self.previous.fill(0);self.previous_dry.fill(0); self.count=0
        self.denoiser = StreamingNoiseReducer(self.settings.get("noise_reduction",.08))
        self.detail_mixer = StreamingDetailMixer(self.settings.get("source_detail_blend",.25))
        self.total_input=self.total_output=0
        return {"native_model_rate":self.models[-1]["sampling_rate"],"block_ms":self.block/48,
            "calibration_inference_ms":measured,
            "context_delay_ms":(self.cross+self.search+self.right)/48,
            "historical_context_ms":self.left/48,"overlap_ms":self.cross/48,
            "alignment_search_ms":self.search/48,"right_context_ms":self.right/48,
            "signal_delay_range_ms":[(self.cross+self.right)/48,(self.cross+self.search+self.right)/48],
            "context_kind":"100 ms signal alignment budget; SOLA selects 80–100 ms. 2.5 s history is not additional delay.",
            "mode":"faster" if self.fast else "realism"}

    def convert_stream(self,job,args):
        """Identical-file comparison through the actual fast/live path, without devices."""
        import torch
        if 'seed' in args:
            torch.manual_seed(int(args['seed']));np.random.seed(int(args['seed']))
        profile=args["profile"];audio,_=read_audio(args["source"],48000)
        audio=audio*10**(profile.get("audio",{}).get("input_gain_db",0)/20)
        state=self.start_stream(job,{"profile":profile,"fast":args.get("fast",True),"diffusion_steps":profile.get("audio",{}).get("live_diffusion_steps",4),"calibrate":False,"block_ms":profile.get('audio',{}).get('live_block_ms',320)})
        delay=self.cross+self.search+self.right;pending=np.pad(audio,(0,delay+self.block));parts=[]
        for start in range(0,len(pending),self.block):
            job.check();chunk=pending[start:start+self.block];out,_=self.process_stream(np.pad(chunk,(0,self.block-len(chunk))));parts.append(out)
        converted=np.concatenate(parts)[delay:delay+len(audio)]
        converted=limit_audio(converted*10**(profile.get("audio",{}).get("output_gain_db",0)/20))
        output=self.root/"data/exports"/(job.id+"-stream.wav");output.parent.mkdir(parents=True,exist_ok=True);sf.write(output,converted,48000,subtype="PCM_24")
        return {"output":str(output),"native_model_rate":state["native_model_rate"],"duration_seconds":len(converted)/48000,"comparison_path":"offline live streaming; no hardware audio","alignment_trim_ms":delay/48}

    def process_stream(self, audio):
        import torch
        import torch.nn.functional as F
        import torchaudio
        started = time.perf_counter()
        self.window[:-self.block] = self.window[self.block:].clone()
        source = self.denoiser.process(audio)
        self.window[-self.block:] = torch.from_numpy(source).to("cuda")
        preprocess_ms = (time.perf_counter()-started)*1000
        with torch.inference_mode(), contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(io.StringIO()):
            sampled = self.input_resampler(self.window)
            result = self.module.custom_infer(self.stream_models,self.reference,self.reference_path,sampled,
                self.block//3,self.left//960,self.right//960,(self.block+self.cross+self.search)//960,
                self.steps,.7,3.0,2.0)
            native_model=result.float().cpu().numpy().copy() if self.capture_stages else None
            encoder_input=sampled.float().cpu().numpy().copy() if self.capture_stages else None
            result = self.output_resampler(result.float())
            needed = self.block+self.cross+self.search
            if result.numel() < needed:
                result = F.pad(result,(0,needed-result.numel()))
            previous = torch.from_numpy(self.previous).to("cuda")
            part = result[:self.cross+self.search][None,None,:]
            numerator = F.conv1d(part,previous[None,None,:])
            denominator = torch.sqrt(F.conv1d(part**2,torch.ones(1,1,self.cross,device="cuda"))+1e-8)
            offset = int(torch.argmax(numerator/denominator)) if self.count else 0
            result = result[offset:]
            values = result[:self.block+self.cross].float().cpu().numpy()
        raw_model=values[:self.block].copy() if self.capture_stages else None
        fade = np.sin(np.linspace(0,np.pi/2,self.cross))**2
        if self.count:
            values[:self.cross] = values[:self.cross]*fade+self.previous*(1-fade)
        self.previous = values[self.block:self.block+self.cross].copy()
        # SOLA shifts the model output up to 20 ms. Shift the source-detail
        # channel identically; the old unshifted blend produced a double voice.
        dry_span = self.window[self.left+offset:self.left+offset+self.block+self.cross].float().cpu().numpy()
        if self.count:dry_span[:self.cross]=dry_span[:self.cross]*fade+self.previous_dry*(1-fade)
        self.previous_dry=dry_span[self.block:self.block+self.cross].copy()
        dry=dry_span[:self.block]
        model_output = values[:self.block].copy()
        model_done = time.perf_counter()
        values = self.detail_mixer.process(dry,model_output)
        if not np.isfinite(values).all():raise RuntimeError("The model generated invalid samples; output muted.")
        self.stage_metrics={"preprocess_ms":preprocess_ms,"model_and_alignment_ms":(model_done-started)*1000-preprocess_ms,
            "detail_ms":(time.perf_counter()-model_done)*1000,"sola_offset_ms":offset/48,
            "signal_delay_ms":(self.cross+self.search+self.right-offset)/48,
            "detail_weight_mean":float(np.mean(self.detail_mixer.last_weights))}
        if self.capture_stages:
            self.last_stages={"input":np.asarray(audio).copy(),"preprocessed":source.copy(),"aligned_source":dry.copy(),
                "model_output":model_output,"detail_output":values.copy(),"before_crossfade":raw_model,
                "native_model_window":native_model,"encoder_input_window":encoder_input}
        self.count += 1
        return values.astype(np.float32), (time.perf_counter()-started)*1000

    def train(self,job,args):
        self.live_offline=False
        import shutil
        import yaml
        from training_contract import load_training_dataset,training_run,step_target
        steps=step_target(args)
        folder = resolve_dataset(self.root,args["dataset_id"])
        manifest,rows,reference=load_training_dataset(folder,allow_nonverbal=True)
        from training_contract import validate_selection
        validate_selection(args.get("current_profile",args.get("profile",{})),manifest)
        from training_contract import seed_parent,frozen_parent
        preset = "config_dit_mel_seed_uvit_xlsr_tiny.yml" if args.get("fast") else LARGE_CONFIG
        config = yaml.safe_load((self.upstream/"configs/presets"/preset).read_text("utf-8"))
        parent=seed_parent(args.get("profile",{}),{"fast":args.get("fast",False),"config":config})
        from training_contract import file_digest
        frozen_config={'model':config,'trainer_sha256':file_digest(Path(__file__).with_name('train_seed.py'),job),'sampling_sha256':file_digest(Path(__file__).with_name('training_schedule.py'),job),'model_lock':json.loads((self.root/'.runtime/model-lock.json').read_text('utf-8')) if (self.root/'.runtime/model-lock.json').exists() else {}}
        run = training_run(folder,"seed-fast-v2" if args.get("fast") else "seed-realism-v2",rows,job,args,manifest,frozen_config)
        manifest,rows,reference=load_training_dataset(run/"dataset",allow_nonverbal=True)
        parent=frozen_parent(run,parent,job)
        train_dir = run/"audio"
        from common import sync_training_audio
        sync_training_audio(train_dir,manifest["segments"])
        from training_schedule import source_balanced_weights
        save_json(run/"sampling.json",{Path(row["audio"]).name:weight for row,weight in zip(rows["train"],source_balanced_weights(rows["train"]))})
        config["log_dir"] = str(run)
        output_config = run/"config.yml"
        output_config.write_text(yaml.safe_dump(config),"utf-8")
        self.models=None
        self.stream_models=None
        import torch
        torch.cuda.empty_cache()
        # Pinned upstream resets step counters. Maintained launcher repairs resume and Windows loader.
        job.run([sys.executable,self.root/"workers/train_seed.py","--root",self.root,
            "--config",output_config,"--dataset",train_dir,"--steps",steps,*(["--parent",parent] if parent else [])],cwd=self.upstream)
        output = run/"voice/ft_model.pth"
        if not output.exists():
            raise RuntimeError("Training ended without a final model; resume from the saved checkpoints.")
        version=run/"versions"/job.id
        version.mkdir(parents=True,exist_ok=True)
        shutil.copy2(output,version/"conversion.pth")
        shutil.copy2(output_config,version/"config.yml")
        shutil.copy2(reference["audio"],version/"reference.wav")
        result={"checkpoint":str(version/"conversion.pth"),"config":str(version/"config.yml"),"engine":"seed",
            "fast":bool(args.get("fast")),"requires_listening_review":True,
            "reference":str(version/"reference.wav"),"reference_transcript":reference["text"],"parent_checkpoint":parent,"training_contract":str(run/"dataset-contract.json"),"profile_id":args.get("profile",{}).get("id"),"version_manifest":str(version/"voice-version.json"),"version_id":job.id,"run_id":args.get('run_id'),"parent_version_id":args.get('profile',{}).get('active_version_id')}
        from datetime import datetime,timezone
        result['created_utc']=datetime.now(timezone.utc).isoformat()
        save_json(version/"voice-version.json",result)
        return result

    def separate(self,job,args):
        self.models=None
        self.stream_models=None
        import torch
        torch.cuda.empty_cache()
        output=self.root/"data/exports"/("separated-"+job.id)
        job.progress("Separating vocals from background music; inspect the preview for artifacts")
        job.run([sys.executable,"-m","demucs.separate","--two-stems","vocals","-n","htdemucs",
            "--float32","-o",output,args["source"]],cwd=self.root)
        candidates=list(output.rglob("vocals.wav"))
        if not candidates:raise RuntimeError("The separator produced no vocal file.")
        return {"output":str(candidates[0]),"folder":str(output),
            "warning":"Separation can change breaths and introduce artifacts. Listen before using the result for training."}
