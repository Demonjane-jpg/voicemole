from __future__ import annotations
import json
import sys
import re
from pathlib import Path
import numpy as np
import soundfile as sf
from common import limit_audio,read_audio,resolve_dataset,save_json


def speech_chunks(text, maximum=600):
    """Bound long contexts at sentence/word boundaries without dropping any words."""
    result=[];pending=""
    for sentence in re.split(r"(?<=[.!?])\s+",text.strip()):
        while len(sentence)>maximum:
            cut=sentence.rfind(" ",0,maximum+1)
            if cut<1:cut=maximum
            if pending:result.append(pending);pending=""
            result.append(sentence[:cut]);sentence=sentence[cut:].lstrip()
        if pending and len(pending)+len(sentence)+1>maximum:result.append(pending);pending=""
        pending=(pending+" "+sentence).strip()
    if pending:result.append(pending)
    return result


class TtsEngine:
    def __init__(self,root):
        self.root=Path(root)
        self.model=None
        self.loaded=None

    def load(self,job,profile):
        import torch
        from qwen_tts import Qwen3TTSModel
        if not torch.cuda.is_available():
            raise RuntimeError("CUDA is unavailable in the TTS worker. Run scripts/setup.ps1 -Component Tts.")
        checkpoint=profile.get("tts_checkpoint") or "Qwen/Qwen3-TTS-12Hz-1.7B-Base"
        adapter=profile.get("tts_adapter")
        key=(checkpoint,adapter)
        if self.model is not None and key==self.loaded:return
        self.model=None
        torch.cuda.empty_cache()
        job.progress("Loading local text-to-speech model")
        from model_sources import snapshot
        location=checkpoint if Path(checkpoint).is_dir() else snapshot(self.root,checkpoint)
        self.model=Qwen3TTSModel.from_pretrained(location,device_map="cuda:0",dtype=torch.bfloat16,
            attn_implementation="sdpa") # Native Windows; no FlashAttention compiler requirement.
        if adapter:
            from train_tts import attach_adapter,load_adapter
            metadata=json.loads((Path(adapter)/"adapter.json").read_text("utf-8"))
            attach_adapter(self.model,metadata["rank"])
            load_adapter(self.model,Path(adapter))
        self.loaded=key

    def generate(self,job,args):
        if 'seed' in args:
            import torch
            torch.manual_seed(int(args['seed']));np.random.seed(int(args['seed']))
        profile=args["profile"]
        text=args.get("text","").strip()
        if not text:raise ValueError("Enter text to generate.")
        parts=re.split(r"(\{\{breath:\d+\}\})",text)
        for part in parts:
            if re.fullmatch(r"\{\{breath:\d+\}\}",part):
                index=int(part[9:-2])
                if index>=len(profile.get("breath_clips",[])):
                    raise ValueError("The requested reviewed breath clip is missing.")
            else:
                if "{{breath:" in part:
                    raise ValueError("Use reviewed breath markers in the form {{breath:0}}.")
        self.load(job,profile)
        model_kind=getattr(getattr(self.model,"model",None),"tts_model_type",None)
        # A checkpoint path alone does not imply CustomVoice; Base checkpoints
        # still require the cloning API. Explicitly inspect the loaded model.
        if model_kind=="custom_voice":
            prompt=None
            supported=self.model.get_supported_speakers() or []
            speaker=next((s for s in supported if s.lower()=="voicemole"),supported[0] if len(supported)==1 else None)
            if speaker is None:raise ValueError("This CustomVoice checkpoint has no unambiguous VoiceMole speaker. Select a compatible single-speaker checkpoint.")
        else:
            if model_kind not in {None,"base"}:raise ValueError("Select a Base/cloning or compatible CustomVoice model; VoiceDesign is not supported by this voice profile.")
            from conditioning import tts_prompt
            prompt=tts_prompt(self.model,profile)
        # Explicit breath markers are interpreted here, never passed to the speech model.
        # Use {{breath:0}} to insert a reviewed voice-library breath clip at that exact position.
        chunks=[]
        native_rate=None
        generated_chunks=0
        for part in parts:
            job.check()
            if not part.strip():continue
            if part.startswith("{{breath:"):
                index=int(part[9:-2])
                clips=profile.get("breath_clips",[])
                if index>=len(clips):raise ValueError("The requested reviewed breath clip is missing.")
                # Qwen tokenizer generation outputs 24 kHz. Validate and resample inserted clips.
                breath,_=read_audio(clips[index],24000)
                fade=min(240,len(breath)//2)
                if fade:
                    breath[:fade]*=np.linspace(0,1,fade);breath[-fade:]*=np.linspace(1,0,fade)
                chunks.append(breath);continue
            # Paragraph boundaries prevent runaway long-context generation; no silence trimming.
            paragraphs=[paragraph.strip() for paragraph in re.split(r"\n\s*\n",part) if paragraph.strip()]
            sections=[]
            for i,paragraph in enumerate(paragraphs):
                paragraph_chunks=speech_chunks(paragraph)
                sections.extend((chunk,n==len(paragraph_chunks)-1 and i<len(paragraphs)-1) for n,chunk in enumerate(paragraph_chunks))
            for number,(paragraph,paragraph_end) in enumerate(sections):
                job.check();job.progress(f"Generating speech section {number+1}/{len(sections)}")
                if prompt is None:
                    waves,sr=self.model.generate_custom_voice(text=paragraph,language="English",speaker=speaker,
                        max_new_tokens=4096,repetition_penalty=1.05)
                else:
                    waves,sr=self.model.generate_voice_clone(text=paragraph,language="English",voice_clone_prompt=prompt,
                        max_new_tokens=4096,repetition_penalty=1.05)
                native_rate=sr
                if not waves:raise RuntimeError("TTS generated no audio. Check the model/speaker selection and retry; no export was created.")
                audio=np.asarray(waves[0],dtype=np.float32)
                if audio.ndim!=1 or not len(audio) or not np.isfinite(audio).all() or sr<=0:raise RuntimeError("TTS returned empty or invalid samples. No export was created.")
                if sr!=24000:
                    from scipy.signal import resample_poly
                    import math
                    divisor=math.gcd(sr,24000)
                    audio=resample_poly(audio,24000//divisor,sr//divisor)
                chunks.append(audio)
                generated_chunks+=1
                if paragraph_end:chunks.append(np.zeros(6000,dtype=np.float32))
        output=self.root/"data/exports"/("tts-"+job.id+".wav")
        output.parent.mkdir(parents=True,exist_ok=True)
        if not chunks:raise ValueError("Enter spoken text or a valid reviewed breath marker.")
        audio=np.concatenate(chunks)
        audio=limit_audio(audio*10**(profile.get("audio",{}).get("output_gain_db",0)/20))
        sf.write(output,audio,24000,subtype="PCM_24")
        return {"output":str(output),"native_model_rate":native_rate or 24000,
            "duration_seconds":len(audio)/24000,"reference_transcript_used":prompt is not None and bool(profile.get("reference_transcript")),
            "generated_sections":generated_chunks,"conditioning":bool(profile.get("conditioning_manifest")),
            "word_verification":"Not verified by ASR; listen for omissions/repetitions. Chunking preserves the complete requested text."}

    def train(self,job,args):
        from training_contract import load_training_dataset,training_run,step_target,adapter_validated
        steps=step_target(args)
        folder=resolve_dataset(self.root,args["dataset_id"])
        manifest,rows,reference=load_training_dataset(folder)
        excluded_nonverbal=sum(bool(s.get('approved')) and not s.get('text','').strip() for s in manifest.get('segments',[]))
        if excluded_nonverbal:job.progress(f'{excluded_nonverbal} reviewed nonverbal clips retained outside TTS speech training; no transcripts invented.')
        from training_contract import validate_selection
        validate_selection(args.get("current_profile",args.get("profile",{})),manifest)
        use_small=args.get("small",False)
        validation=self.root/".runtime/adapter-validation.json"
        profile=args.get("profile",{});parent=profile.get("tts_checkpoint") if use_small else profile.get("tts_adapter")
        if parent:
            path=Path(parent)
            if use_small:
                config=json.loads((path/"config.json").read_text("utf-8"))
                if config.get("talker_config",{}).get("hidden_size")!=1024:raise ValueError("Selected TTS parent is incompatible with 0.6B training.")
            else:
                config=json.loads((path/"adapter.json").read_text("utf-8"))
                if config.get("base")!="Qwen/Qwen3-TTS-12Hz-1.7B-Base" or config.get("rank")!=16:raise ValueError("Selected adapter is incompatible with 1.7B training.")
        elif profile.get("tts_checkpoint") or profile.get("tts_adapter"):
            raise ValueError("Selected TTS checkpoint differs from this training mode. Select its matching mode or explicitly choose base-model training.")
        from training_contract import file_digest
        frozen_config={'small':use_small,'rank':None if use_small else 16,'trainer_sha256':file_digest(Path(__file__).with_name('train_tts.py'),job),'sampling_sha256':file_digest(Path(__file__).with_name('training_schedule.py'),job),'model_lock':json.loads((self.root/'.runtime/model-lock.json').read_text('utf-8')) if (self.root/'.runtime/model-lock.json').exists() else {}}
        output=training_run(folder,"tts-small-v4" if use_small else "tts-adapter-v4",rows,job,args,manifest,frozen_config)
        manifest,rows,reference=load_training_dataset(output/"dataset")
        from training_contract import frozen_parent
        parent=frozen_parent(output,parent,job)
        if not use_small and not adapter_validated(validation):
            job.progress("Validating a real 1.7B adapter step and reload on this GPU before training")
            self.adapter_smoke(job,{"source":reference["audio"],"text":reference["text"]})
            if not adapter_validated(validation):
                raise ValueError("Adapter GPU validation did not pass. See the job log, or use the 0.6B option.")
        import torch
        self.model=None;torch.cuda.empty_cache()
        job.run([sys.executable,self.root/"workers/train_tts.py","--root",self.root,"--dataset",output/"dataset",
            "--output",output,"--steps",steps,*( ["--small"] if use_small else []),*(["--parent",parent] if parent else [])],cwd=self.root)
        import shutil
        version=output/"versions"/job.id
        version.mkdir(parents=True,exist_ok=True)
        from common import tts_checkpoint
        for item in tts_checkpoint(output).iterdir():
            if item.name in {"training.pt","resume-model.pt"}:continue
            target=version/item.name
            if item.is_dir():shutil.copytree(item,target,dirs_exist_ok=True)
            else:shutil.copy2(item,target)
        shutil.copy2(reference["audio"],version/"reference.wav")
        result={"engine":"tts","adapter":None if use_small else str(version),
            "checkpoint":str(version) if use_small else None,"requires_listening_review":True,
            "reference":str(version/"reference.wav"),"reference_transcript":reference["text"],
            "training_metrics":json.loads((output/"metrics.json").read_text("utf-8")) if (output/"metrics.json").exists() else None,
            "parent_checkpoint":parent,"training_contract":str(output/"dataset-contract.json"),"profile_id":profile.get("id"),"version_manifest":str(version/"voice-version.json"),"version_id":job.id,"run_id":args.get('run_id'),"parent_version_id":profile.get('active_version_id')}
        from datetime import datetime,timezone
        result['created_utc']=datetime.now(timezone.utc).isoformat()
        result['reviewed_nonverbal_clips_retained_outside_tts']=excluded_nonverbal
        save_json(version/"voice-version.json",result)
        return result

    def adapter_smoke(self,job,args):
        import torch
        self.model=None;torch.cuda.empty_cache()
        output=self.root/".runtime/adapter-smoke"
        save_json(self.root/".runtime/adapter-validation.json",{"passed":False,"status":"validating"})
        job.run([sys.executable,self.root/"workers/train_tts.py","--root",self.root,"--smoke-audio",args["source"],
            "--smoke-text",args["text"],"--output",output,"--steps","1"],cwd=self.root)
        return json.loads((self.root/".runtime/adapter-validation.json").read_text("utf-8"))
