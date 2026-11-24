"""Bounded CPU acoustic evidence. No identity, accent or intelligibility claims from spectra.

Live samples exist in memory only. CAMPPlus, when cached, runs on CPU; never CUDA.
"""
from __future__ import annotations
import base64
import hashlib
import json
import math
from pathlib import Path
import numpy as np
import soundfile as sf
from scipy.signal import resample_poly, find_peaks
from common import save_json,Cancelled


def normalized_embedding(value):
    if value is None:return None
    vector=np.asarray(value,dtype=np.float64).reshape(-1)
    norm=float(np.linalg.norm(vector))
    return vector/norm if np.isfinite(vector).all() and math.isfinite(norm) and norm>1e-8 else None


def stable_cpu_embedding(value):
    vector=np.asarray(value)
    with np.errstate(over='ignore',invalid='ignore'):norm=np.linalg.norm(vector.astype(np.float32))
    return bool(np.isfinite(vector).all() and np.isfinite(norm) and norm>1e-8)


def features(audio, rate=48000):
    x=np.asarray(audio,dtype=np.float32).reshape(-1)
    if not np.isfinite(x).all():raise ValueError("Nonfinite samples cannot be analyzed.")
    if rate!=16000:
        divisor=math.gcd(int(rate),16000);x=resample_poly(x,16000//divisor,int(rate)//divisor).astype(np.float32)
    frame,hop=640,320
    if len(x)<frame:x=np.pad(x,(0,frame-len(x)))
    frames=np.lib.stride_tricks.sliding_window_view(x,frame)[::hop][:9000].copy()
    rms=np.sqrt(np.mean(frames**2,axis=1)+1e-12)
    active=rms>max(1e-4,float(np.percentile(rms,10))*1.5)
    if not np.any(active) and np.max(rms)>.002:active=rms>.002
    spec=np.abs(np.fft.rfft((frames-frames.mean(1,keepdims=True))*np.hanning(frame),n=1024))
    power=spec**2
    flat=np.exp(np.mean(np.log(spec+1e-10),axis=1))/np.maximum(spec.mean(1),1e-10)
    corr=np.fft.irfft(np.abs(np.fft.rfft(frames-frames.mean(1,keepdims=True),n=2048))**2,axis=1)[:,:frame]
    pitch=[];periodic=[]
    for i in np.flatnonzero(active):
        lo,hi=32,267
        peaks,_=find_peaks(corr[i,lo:hi])
        if not len(peaks):continue
        lag=lo+int(peaks[np.argmax(corr[i,lo+peaks])]);strength=float(corr[i,lag]/max(corr[i,0],1e-12))
        if strength>.55:pitch.append(16000/lag);periodic.append(strength)
    bands=np.array([np.mean(power[:,a:b],axis=1) for a,b in zip([2,5,10,20,40,80,120,180,250,350],[5,10,20,40,80,120,180,250,350,500])]).T
    envelope=np.mean(np.log(bands[active]+1e-10),axis=0) if np.any(active) else np.zeros(10)
    envelope-=envelope.mean()
    # Frication/breath candidates are deliberately not called verified breaths.
    unvoiced=(flat>.18)&(rms>1e-4)
    histogram,edges=np.histogram(pitch,bins=[50,80,120,180,260,380,550,800])
    dynamics=np.percentile(20*np.log10(np.maximum(rms,1e-12)),[10,50,90])
    centroid=np.sum(spec*np.fft.rfftfreq(1024,1/16000),axis=1)/np.maximum(spec.sum(axis=1),1e-12)
    crest=float(20*np.log10(max(float(np.max(np.abs(x))),1e-12)/max(float(np.sqrt(np.mean(x*x))),1e-12)))
    return {"duration_seconds":round(len(audio)/rate,3),"active_seconds":round(float(active.sum())*.02,3),
        "rms_dbfs":float(20*np.log10(max(np.sqrt(np.mean(x*x)),1e-12))),
        "peak_dbfs":float(20*np.log10(max(float(np.max(np.abs(x))),1e-12))),
        "clipped_fraction":float(np.mean(np.abs(np.asarray(audio))>=.9999)),
        "pitch_median_hz":float(np.median(pitch)) if pitch else None,
        "pitch_p10_hz":float(np.percentile(pitch,10)) if pitch else None,"pitch_p90_hz":float(np.percentile(pitch,90)) if pitch else None,
        "pitch_confident_frames":len(pitch),"pitch_histogram":{"edges_hz":edges.tolist(),"counts":histogram.tolist()},
        "dynamics_db":{"p10":float(dynamics[0]),"median":float(dynamics[1]),"p90":float(dynamics[2]),"range":float(dynamics[2]-dynamics[0])},
        "noise_floor_estimate_dbfs":float(dynamics[0]),"crest_factor_db":crest,
        "spectral_centroid_hz":float(np.mean(centroid[active])) if np.any(active) else None,
        "possible_limited_dynamics":bool(active.sum()*.02>1 and crest<6 and dynamics[2]-dynamics[0]<4),
        "limited_dynamics_uncertainty":"Low crest factor and a narrow measured level range can reflect delivery or processing; this does not establish compression history.",
        "pause_fraction":float(np.mean(rms<1e-4)),
        "noise_like_detail_fraction":float(np.mean(unvoiced)),"spectral_flatness":float(np.mean(flat[active])) if np.any(active) else None,
        "spectral_envelope":envelope.tolist(),"method":"40 ms acoustic frames, 20 ms hop; pitch and nonverbal cues are uncertain heuristics"}


def read_bounded(path, seconds=120):
    with sf.SoundFile(path) as handle:
        rate=handle.samplerate;channels=handle.channels;total=len(handle)
        audio=handle.read(min(total,rate*seconds),dtype="float32",always_2d=True).mean(1)
    if not len(audio):raise ValueError("The reference has no audio samples.")
    return audio,rate,{"native_sample_rate":rate,"channels":channels,"total_duration_seconds":total/rate,"analyzed_seconds":len(audio)/rate}


def decode_snapshot(value):
    if not isinstance(value,str) or len(value)>1100000:raise ValueError("Live analysis snapshot exceeds the bounded four-second budget.")
    raw=base64.b64decode(value,validate=True)
    if len(raw)%4 or len(raw)>48000*4*4:raise ValueError("Invalid live analysis sample buffer.")
    x=np.frombuffer(raw,dtype="<f4").copy()
    if not np.isfinite(x).all():raise ValueError("Live snapshot contains invalid audio.")
    return x


class AnalysisEngine:
    def __init__(self,root):
        self.root=Path(root);self.speaker=None;self.speaker_attempted=False;self.target=None;self.target_embedding=None;self.speaker_numeric_failure=False
        self.embedding_note="Speaker embedding not available; acoustic comparison only."

    def embedding(self,audio,rate):
        if not self.speaker_attempted:
            self.speaker_attempted=True
            try:
                import torch,sys
                from huggingface_hub import hf_hub_download
                sys.path.insert(0,str(self.root/".runtime/upstream/seed-vc"))
                from modules.campplus.DTDNN import CAMPPlus
                # This installed Windows runtime corrupts parallel CPU reductions
                # (including filterbank centering). One thread is deterministic,
                # also leaving the conversion process its CPU headroom.
                torch.set_num_threads(1)
                lock_path=self.root/".runtime/model-lock.json"
                locks=json.loads(lock_path.read_text("utf-8")) if lock_path.exists() else {}
                weight=hf_hub_download("funasr/campplus","campplus_cn_common.bin",revision=locks.get("funasr/campplus"),local_files_only=True)
                model=CAMPPlus(feat_dim=80,embedding_size=192)
                model.load_state_dict(torch.load(weight,map_location="cpu",weights_only=True));model.eval()
                self.speaker=model;self.embedding_note="CAMPPlus CPU cosine estimate; single-thread numeric validation; not identity verification."
            except (ImportError,OSError,RuntimeError,ValueError) as exc:self.embedding_note="Acoustic comparison only; cached CPU speaker model unavailable: "+str(exc)[:160]
        if self.speaker is None:return None
        if rate!=16000:
            divisor=math.gcd(rate,16000);audio=resample_poly(audio,16000//divisor,rate//divisor)
        if len(audio)<16000 or np.sqrt(np.mean(audio**2))<.001:return None
        import torch,torchaudio
        x=torch.from_numpy(np.asarray(audio[:16000*6],dtype=np.float32).copy())[None,:]
        feature=torchaudio.compliance.kaldi.fbank(x,num_mel_bins=80,dither=0,sample_frequency=16000)
        mean=feature.mean(0,keepdim=True)
        expected=feature.numpy().astype(np.float64).mean(0,keepdims=True)
        if not np.allclose(mean.numpy(),expected,rtol=2e-5,atol=2e-5):
            self.speaker_numeric_failure=True;self.speaker=None
            self.embedding_note='CPU speaker comparison unavailable: filterbank reduction failed numeric validation. Acoustic evidence remains available; no identity score is reported.'
            return None
        feature-=mean
        with torch.inference_mode():v=self.speaker(feature[None,:]).squeeze().numpy().copy()
        if not stable_cpu_embedding(v):
            self.speaker_numeric_failure=True;self.speaker=None
            self.embedding_note='CPU speaker comparison unavailable: model activations exceeded the validated numeric range. Acoustic evidence remains available; no identity score is reported.'
            return None
        return normalized_embedding(v)

    def references(self,job,args):
        profile=args["profile"];entries=profile.get("reference_metadata",[]);rows=[];embeddings=[]
        paths=profile.get("references",[])[:32]
        if not paths:raise ValueError("Add voice references before analysis.")
        for number,path in enumerate(paths):
            job.check();job.progress(f"Measuring reference {number+1}/{len(paths)} on CPU",number/len(paths))
            meta=next((e for e in entries if e.get("path")==path),{})
            try:
                # Prepared WAVs are always supported; native originals are preferred when readable.
                original=meta.get("original_path")
                chosen=original if original and sf.info(original) else path
            except (OSError,RuntimeError):
                chosen=path
                # Decode target reference media only, never a live snapshot.
                binaries=list((self.root/".runtime/tools/Lib/site-packages/imageio_ffmpeg/binaries").glob("ffmpeg*.exe"))
                if original and Path(original).is_file() and binaries:
                    stat=Path(original).stat();key=hashlib.sha256(f"{original}|{stat.st_size}|{stat.st_mtime_ns}".encode()).hexdigest()
                    decoded=self.root/"data/analysis-cache"/(key+".wav");decoded.parent.mkdir(parents=True,exist_ok=True)
                    if not decoded.exists():
                        temporary=decoded.with_suffix(".tmp.wav")
                        try:
                            job.run([binaries[0],"-hide_banner","-loglevel","error","-nostdin","-y","-i",original,"-t","120","-vn","-ac","1","-ar","24000","-c:a","pcm_f32le",temporary])
                            temporary.replace(decoded)
                        except (RuntimeError,Cancelled):
                            temporary.unlink(missing_ok=True)
                            job.check()
                    if decoded.exists():chosen=str(decoded)
            try:
                audio,rate,info=read_bounded(chosen)
                if "analysis-cache" in str(chosen):
                    info["decoded_sample_rate"]=rate;info["native_sample_rate"]=None;info["total_duration_seconds"]=None
                    info["note"]="First 120 seconds decoded from original media; source native rate/full duration not measured."
                measured=features(audio,rate)
                # Sparse windows expose speaker changes without GPU inference.
                offsets=np.linspace(0,max(0,len(audio)-6*rate),min(4,max(1,len(audio)//(6*rate)))).astype(int)
                vectors=[v for offset in offsets if (v:=self.embedding(audio[offset:offset+6*rate],rate)) is not None]
                vector=normalized_embedding(np.mean(vectors,axis=0)) if vectors else None
                reasons=[]
                if measured["clipped_fraction"]>.001:reasons.append("Source clipping; review a cleaner recording.")
                if measured["active_seconds"]<1:reasons.append("Too little audible speech for reliable comparison; retain quiet/nonverbal content for review.")
                if vector is not None and any(float(np.dot(v,vector))<.65 for v in vectors):reasons.append("Possible speaker/style change within this recording; review sparse windows.")
                quality=float(np.clip(1-measured["clipped_fraction"]*30-(.5 if measured["active_seconds"]<1 else 0),0,1))
                rows.append({"id":meta.get("id") or hashlib.sha256(str(path).encode()).hexdigest(),"path":path,"analyzed_path":chosen,
                    "sha256":hashlib.sha256(Path(path).read_bytes()).hexdigest(),"provenance":meta.get("provenance") or profile.get("provenance",""),
                    "reviewed":meta.get("review_status")=="Reviewed","quality_score":quality,"assessment":"needs-review" if reasons else "candidate",
                    "reasons":reasons,"recording":info,"measurements":measured,"sparse_speaker_windows":len(vectors)})
                embeddings.append(vector)
            except (OSError,RuntimeError,ValueError) as exc:
                rows.append({"id":meta.get("id",str(number)),"path":path,"assessment":"not-usable","reasons":[str(exc)],"quality_score":0});embeddings.append(None)
        valid=[i for i,row in enumerate(rows) if row["quality_score"]>0]
        if not valid:raise ValueError("No readable reference recordings. Inspect reference paths and formats.")
        if self.speaker_numeric_failure:
            embeddings=[None]*len(embeddings)
            for row in rows:
                row['speaker_numeric_warning']=self.embedding_note
                row['reasons']=[reason for reason in row['reasons'] if 'speaker/style change' not in reason]
                if row['assessment']!='not-usable':row['assessment']='needs-review' if row['reasons'] else 'candidate'
        vectors=[embeddings[i] for i in valid if embeddings[i] is not None]
        medoid=max(vectors,key=lambda v:float(np.mean([np.dot(v,w) for w in vectors]))) if vectors else None
        for i,row in enumerate(rows):
            if medoid is not None and embeddings[i] is not None:
                row["speaker_similarity_estimate"]=float(np.clip(np.dot(medoid,embeddings[i]),-1,1))
                if row["speaker_similarity_estimate"]<.65:
                    row["assessment"]="needs-review";row["reasons"].append("Possible mismatch with the reference group; confirm by listening.")
        reviewed=[i for i in valid if rows[i].get("reviewed") and rows[i].get("provenance")]
        selected=reviewed or valid
        from conditioning import load_conditioning
        conditioning=load_conditioning(profile)
        target_weights={e["path"]:e["weight"] for e in conditioning} if conditioning else {paths[0]:1.}
        anchor=max(target_weights,key=target_weights.get)
        chosen=next((i for i in valid if rows[i]["path"]==anchor),max(selected,key=lambda i:rows[i]["quality_score"]))
        self.target=rows[chosen]["measurements"]
        usable=[embeddings[i]*target_weights[rows[i]["path"]] for i in valid if embeddings[i] is not None and rows[i]["path"] in target_weights]
        self.target_embedding=normalized_embedding(np.sum(usable,axis=0)) if usable else None
        report={"references":rows,"representative_reference":rows[chosen]["path"],"target_measurements":self.target,
            "coverage":{"recordings":len(rows),"reviewed_recordings":len(reviewed),"measured_active_seconds":round(sum(rows[i]["measurements"]["active_seconds"] for i in valid),2),
                "gaps":["Phoneme coverage, accent, emotion, music, reverberation, and verified breath labels require listening/ASR review; not inferred from these measurements."]},
            "embedding_method":self.embedding_note,"conditioning_basis":"approved multi-reference weights" if conditioning else "current first reference; group analysis alone does not change conditioning","model_updated":False,"review_required":True}
        if args.get("save_report",True):
            output=self.root/"data/analysis"/(job.id+"-references.json");save_json(output,report);report["report"]=str(output)
        return report

    def live(self,job,args):
        source,converted=decode_snapshot(args["source"]),decode_snapshot(args["converted"])
        if len(source)!=len(converted) or not len(source):raise ValueError("Source and converted snapshots must have the same duration.")
        a,b=features(source),features(converted);warnings=[]
        uncertain=b["active_seconds"]<.6 or b["pitch_confident_frames"]<5
        similarity=None;pitch_delta=None
        if self.target is None:raise ValueError("Analyze target references before enabling live accuracy.")
        if not uncertain:
            v=self.embedding(converted,48000)
            if v is not None and self.target_embedding is not None:similarity=float(np.clip(np.dot(v,self.target_embedding),-1,1))
            if self.target.get("pitch_median_hz") and b.get("pitch_median_hz"):pitch_delta=float(12*np.log2(b["pitch_median_hz"]/self.target["pitch_median_hz"]))
        if b["clipped_fraction"]>0:warnings.append("Converted signal is clipping; lower gain.")
        if a["clipped_fraction"]>0:warnings.append("Microphone is already clipped; lower microphone/interface gain.")
        if similarity is not None and similarity<.65:warnings.append("Target timbre estimate differs; compare matched phrases before changing settings.")
        if a["noise_like_detail_fraction"]>.1 and b["noise_like_detail_fraction"]<a["noise_like_detail_fraction"]*.3:warnings.append("Possible missing unvoiced detail; compare breaths and consonants by listening.")
        envelope_a=np.asarray(self.target["spectral_envelope"]);envelope_b=np.asarray(b["spectral_envelope"])
        shape=float(np.dot(envelope_a,envelope_b)/max(np.linalg.norm(envelope_a)*np.linalg.norm(envelope_b),1e-12)) if not uncertain else None
        return {"speaker_similarity_estimate":similarity,"spectral_shape_cosine":shape,"pitch_difference_semitones":pitch_delta,
            "uncertain":uncertain,"source":a,"converted":b,"warnings":warnings,"feedback_only":True,"audio_saved":False,
            "unavailable_assessments":["verified breath/laughter/sigh labels","pronunciation and intelligibility","complete sentence-ending preservation from rolling snapshots","physical output or receiving-app routing"],
            "limitations":"Silence, whispers, short/unmatched phrases and recording conditions reduce confidence. No identity verification or pronunciation/accent score. No automatic adjustment or training."}
