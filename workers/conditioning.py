"""Reviewed, immutable multi-reference conditioning; checkpoint training remains separate."""
import hashlib
import json
import math
from pathlib import Path
from common import save_json


def load_conditioning(profile):
    path=profile.get("conditioning_manifest")
    if not path:return []
    state=json.loads(Path(path).read_text("utf-8"))
    if state.get("voice_id")!=profile.get("id"):raise ValueError("Conditioning belongs to a different voice. Review references again.")
    allowed=set(profile.get("references",[]));entries=state.get("references",[])
    reviews={r["path"]:r for r in profile.get("reference_metadata",[])}
    if state.get("schema_version")!=1 or not entries:raise ValueError("Reviewed conditioning has an unsupported schema or reference count.")
    weights=[float(entry.get("weight",0)) for entry in entries]
    if not all(math.isfinite(w) and w>0 for w in weights) or abs(sum(weights)-1)>.001:raise ValueError("Conditioning weights are invalid. Analyze and activate the reviewed references again.")
    for entry in entries:
        if entry["path"] not in allowed or not entry.get("provenance"):raise ValueError("A conditioning reference was removed or its permission is missing. Review or restore conditioning.")
        current=reviews.get(entry["path"],{})
        if current.get("review_status")!="Reviewed" or not current.get("provenance") or not current.get("included",True):raise ValueError("A reference approval was revoked. Review or restore conditioning before inference.")
        if hashlib.sha256(Path(entry["path"]).read_bytes()).hexdigest()!=entry["sha256"]:raise ValueError("Conditioning reference changed. Analyze and review it again.")
    return entries


def build_conditioning(job,args):
    profile=args["profile"];report=args["analysis"]
    approved={e["path"] for e in profile.get("reference_metadata",[]) if e.get("included",True) and e.get("review_status")=="Reviewed" and e.get("provenance")}
    rows=[dict(r) for r in report.get("references",[]) if r.get("path") in approved and r.get("assessment")!="not-usable" and r.get("quality_score",0)>0]
    if not rows:raise ValueError("Review usable references and record provenance before activating conditioning.")
    flagged=any(r.get("speaker_similarity_estimate",1)<.65 for r in rows)
    if flagged and not args.get("allow_flagged",False):raise ValueError("Possible mismatched speakers remain selected. Listen and explicitly confirm flagged references, or remove them before conditioning.")
    total=sum(r["quality_score"] for r in rows)
    entries=[{"path":r["path"],"sha256":r["sha256"],"provenance":r["provenance"],"weight":r["quality_score"]/total} for r in rows]
    result={"schema_version":1,"voice_id":profile["id"],"references":entries,
        "representative_reference":max(rows,key=lambda r:r["quality_score"])["path"],
        "kind":"multi-reference speaker embedding conditioning; not fine-tuning","requires_listening_review":True,"flagged_sources_explicitly_confirmed":flagged}
    # Validate hashes against current files before activation. Never reuse a stale report.
    path=job.root/"data/conditioning"/(job.id+".json");save_json(path,result)
    try:load_conditioning({**profile,"conditioning_manifest":str(path)})
    except Exception:path.unlink(missing_ok=True);raise
    return {"conditioning_manifest":str(path),"references":len(entries),"model_trained":False,"requires_listening_review":True}


def reference_for(profile):
    entries=load_conditioning(profile)
    if entries:return max(entries,key=lambda e:e["weight"])["path"]
    excluded={e['path'] for e in profile.get('reference_metadata',[]) if not e.get('included',True)}
    usable=[p for p in profile.get('references',[]) if p not in excluded]
    if not usable:raise ValueError('Include at least one authorized reference before conversion or cloning.')
    return usable[0]


def seed_conditioning(models,profile,rate):
    entries=load_conditioning(profile)
    if not entries:return models
    import torch,torchaudio
    from common import read_audio
    vectors=[]
    with torch.inference_mode():
        for entry in entries:
            audio,_=read_audio(entry["path"],16000)
            x=torch.from_numpy(audio[:16000*12].copy())[None,:].to("cuda")
            feat=torchaudio.compliance.kaldi.fbank(x,num_mel_bins=80,dither=0,sample_frequency=16000)
            feat-=feat.mean(0,keepdim=True)
            vector=models[3](feat[None,:])
            if not torch.isfinite(vector).all() or float(vector.norm())<1e-8:raise ValueError('A selected conditioning reference has no usable speaker vector. Review another speech recording before activation.')
            vectors.append(vector*entry["weight"])
    target=sum(vectors)
    if float(target.norm())<1e-8:raise ValueError('Combined speaker conditioning is undefined. Review the selected references.')
    class SpeakerCondition:
        def __call__(self,_):return target
    changed=list(models);changed[3]=SpeakerCondition()
    return tuple(changed)


def tts_prompt(model,profile):
    entries=load_conditioning(profile)
    reference=profile.get("references",[])
    if not reference:raise ValueError("Add a reference before voice cloning.")
    transcript=profile.get("reference_transcript","").strip()
    if not entries:
        chosen=reference_for(profile)
        if chosen!=reference[0]:transcript=next((e.get('transcript','') for e in profile.get('reference_metadata',[]) if e.get('path')==chosen),'').strip()
        return model.create_voice_clone_prompt(ref_audio=chosen,ref_text=transcript or None,x_vector_only_mode=not bool(transcript))
    import torch
    # Keep anchor acoustic tokens/transcript coherent. Average only speaker vectors.
    meta={e["path"]:e for e in profile.get("reference_metadata",[])}
    anchor=max(entries,key=lambda e:e["weight"])
    text=meta.get(anchor["path"],{}).get("transcript","").strip()
    prompt=model.create_voice_clone_prompt(ref_audio=anchor["path"],ref_text=text or None,x_vector_only_mode=not bool(text))
    vectors=[]
    for entry in entries:
        item=model.create_voice_clone_prompt(ref_audio=entry["path"],ref_text=None,x_vector_only_mode=True)[0]
        vectors.append(item.ref_spk_embedding*entry["weight"])
    vector=sum(vectors);anchor_norm=prompt[0].ref_spk_embedding.norm()
    prompt[0].ref_spk_embedding=torch.nn.functional.normalize(vector,dim=-1)*anchor_norm
    return prompt
