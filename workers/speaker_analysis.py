"""Sparse, local speaker-consistency checks. Scores are review cues, not identity claims."""
import json
import sys
from pathlib import Path
import numpy as np
from common import read_audio,resolve_dataset,save_json


def analyze_dataset(job,args):
    import torch
    import torchaudio
    from huggingface_hub import hf_hub_download
    sys.path.insert(0,str(job.root/".runtime/upstream/seed-vc"))
    from modules.campplus.DTDNN import CAMPPlus
    folder=resolve_dataset(job.root,args["dataset_id"])
    path=folder/"manifest.json"
    manifest=json.loads(path.read_text("utf-8"))
    chosen=[source for source in manifest["sources"] if source.get("approved") or args.get("include_unreviewed")]
    if not chosen:raise ValueError("Approve source recordings before speaker analysis.")
    locks=job.root/".runtime/model-lock.json"
    revisions=json.loads(locks.read_text("utf-8")) if locks.exists() else {}
    weight=hf_hub_download("funasr/campplus","campplus_cn_common.bin",revision=revisions.get("funasr/campplus"))
    model=CAMPPlus(feat_dim=80,embedding_size=192)
    if not torch.cuda.is_available():raise RuntimeError("Speaker analysis needs the configured NVIDIA runtime.")
    model.load_state_dict(torch.load(weight,map_location="cpu",weights_only=True));model.eval().to("cuda")
    torch.set_num_threads(4)
    def vector(audio):
        if len(audio)<16000 or np.sqrt(np.mean(audio**2))<1e-5:return None
        feature=torchaudio.compliance.kaldi.fbank(torch.from_numpy(audio.copy())[None,:].to("cuda"),num_mel_bins=80,dither=0,sample_frequency=16000)
        feature=feature-feature.mean(0,keepdim=True)
        with torch.inference_mode():
            embedding=model(feature[None,:]).squeeze().cpu().numpy().copy()
        from voice_analysis import normalized_embedding
        return normalized_embedding(embedding)
    from dataset_quality import select_reference
    candidates=[s for s in manifest.get("segments",[]) if s.get("split")=="train" and s.get("text","").strip()]
    reference_path=args.get("reference") or (select_reference(candidates)["audio"] if candidates else chosen[0]["decoded"])
    reference,_=read_audio(reference_path,16000)
    target=vector(reference[:16000*6])
    if target is None:raise ValueError("Choose a reference with at least one second of audible speech.")
    results=[]
    from voice_analysis import features
    for number,source in enumerate(chosen):
        job.progress(f"Checking speaker consistency {number+1}/{len(chosen)}",number/len(chosen))
        audio,_=read_audio(source["decoded"],16000)
        offsets=np.linspace(0,max(0,len(audio)-96000),min(6,max(1,int(len(audio)/96000)))).astype(int)
        samples=[]
        for offset in offsets:
            job.check()
            embedding=vector(audio[offset:offset+96000])
            if embedding is not None:samples.append({"start_seconds":offset/16000,"cosine_similarity":float(np.clip(np.dot(target,embedding),-1,1))})
        observation={"reference":reference_path,"samples":samples,
            "possible_changes":[sample for sample in samples if sample["cosine_similarity"]<.65],
        "method":"CAMPPlus sparse cosine similarity; noise, style, and recording conditions affect scores. Listen to flagged regions."}
        source["analysis"]["speaker_consistency"]=observation
        source["analysis"]["acoustic_measurements"]=features(audio[:16000*120],16000)
        source["analysis_review_required"]=bool(source.get('analysis_review_required') or observation["possible_changes"] or len(samples)<len(offsets))
        observation['unavailable_windows']=len(offsets)-len(samples)
        if source["analysis_review_required"]:source["analysis_reviewed"]=False
        for segment in manifest.get("segments",[]):
            if segment.get("source_id")!=source["id"]:continue
            job.check();clip,_=read_audio(segment["audio"],16000)
            embedding=vector(clip[:16000*6]);score=float(np.clip(np.dot(target,embedding),-1,1)) if embedding is not None else None
            segment["acoustic_analysis"]={"measurements":features(clip[:16000*30],16000),"speaker_similarity_estimate":score,
                "review_required":score is None or score<.65,"method":"CAMPPlus estimate, not identity verification; preserve quiet clips for review."}
            if score is None or score<.65:
                source["analysis_review_required"]=True;source["analysis_reviewed"]=False
        if source['analysis_review_required']:manifest['reviewed']=False
        results.append({"source_id":source["id"],**observation})
    save_json(path,manifest)
    return {"manifest":str(path),"speaker_checks":results,"review_required":True}
