"""Authoritative reviewed training inputs. Reject stale exports before allocating GPU memory."""
from __future__ import annotations
import hashlib
import json
import copy
from pathlib import Path
from common import save_json,filesystem_path
from dataset_quality import select_reference

def load_training_dataset(folder,allow_nonverbal=False):
    folder=Path(folder)
    path=folder/"manifest.json"
    if not path.is_file(): raise ValueError("No training dataset yet. Use 'Prepare this voice for training' or import recordings in Training.")
    manifest=json.loads(path.read_text("utf-8"))
    if not manifest.get("reviewed"): raise ValueError("Open Review sources + clips, select usable sources and speech clips, then approve the dataset before training.")
    allowed={s["id"] for s in manifest.get("sources",[]) if s.get("approved") and str(s.get("permission","")).strip()}
    if any(s["id"] in allowed and s.get("analysis_review_required") and not s.get("analysis_reviewed") for s in manifest.get("sources",[])):
        raise ValueError("Speaker analysis flagged a selected source. Listen to flagged sources/clips and approve the dataset again before training.")
    selected=[s for s in manifest.get("segments",[]) if s.get("approved")]
    if any(not s.get('text','').strip() and not s.get('nonverbal_reviewed') for s in selected):raise ValueError('An approved clip has no words or reviewed nonverbal classification. Review it without inventing a transcript.')
    segments=[s for s in selected if s.get('text','').strip() or allow_nonverbal]
    if not segments: raise ValueError("No approved speech clips. Prepare recordings and review the dataset first.")
    assigned={}
    for segment in segments:
        source=segment.get("source_id")
        if source not in allowed: raise ValueError("An approved clip belongs to an unapproved source. Review sources + clips again.")
        split=segment.get("split")
        if split not in {"train","validation"}: raise ValueError("Invalid dataset split. Prepare and review the recordings again.")
        if source in assigned and assigned[source]!=split: raise ValueError("One original recording appears in both splits. Use distinct recordings for independent validation.")
        assigned[source]=split
        if not segment.get("text","").strip() and not allow_nonverbal: raise ValueError("An approved speech clip has no words. Exclude nonverbal-only clips from speech training.")
        if not filesystem_path(segment["audio"]).is_file(): raise ValueError("An approved audio clip is missing. Re-run preparation, then review the dataset.")
        if segment.get('approved_sha256') and file_digest(segment['audio'])!=segment['approved_sha256']:raise ValueError('An approved audio clip changed after review. Review sources and clips again.')
    if set(assigned.values())!={"train","validation"}: raise ValueError("Add a second distinct recording and approve speech in both train and validation splits.")
    reference=select_reference(segments,approved=True)
    rows={split:[{"audio":s["audio"],"text":s["text"],"ref_audio":reference["audio"],"source_id":s["source_id"],"quality_weight":max(.2,min(1.,s.get("quality",{}).get("reference_score",1.)))} for s in segments if s["split"]==split] for split in ("train","validation")}
    # Never trust leftover JSONL after clips are removed or permissions/review change.
    return manifest,rows,reference

def validate_selection(profile,manifest):
    excluded={e.get("dataset_source_id") or e.get("sha256") for e in profile.get("reference_metadata",[]) if not e.get("included",True)}
    if any(s["id"] in excluded and s.get("approved") for s in manifest.get("sources",[])):
        raise ValueError("An excluded recording is still approved in the dataset. Review sources and clips again.")
    for entry in profile.get("reference_metadata",[]):
        source_id=entry.get("dataset_source_id") or entry.get("sha256")
        if not any(s["id"]==source_id and s.get("approved") for s in manifest.get("sources",[])):continue
        # Legacy references need source/clip review, but an explicitly revoked or
        # invalidated analysis must never be bypassed by an older dataset approval.
        if entry.get('analysis_review_required') or entry.get("latest_analysis") and entry.get("review_status")=="Needs review":
            raise ValueError("A selected recording has new or revoked analysis findings. Review that reference and its dataset again.")
        revision=entry.get('latest_analysis')
        if revision and Path(revision).is_file():
            evidence=json.loads(Path(revision).read_text('utf-8'))
            checks=[(entry.get('path'),evidence.get('sha256')),(entry.get('original_path'),evidence.get('source_sha256'))]
            if any(path and expected and Path(path).is_file() and file_digest(path)!=expected for path,expected in checks):raise ValueError('A reviewed recording changed after analysis. Rescan and review the recording before training.')

def dataset_fingerprint(rows,job=None):
    digest=hashlib.sha256(b"voicemole-reviewed-data-v2-source-balanced")
    contents={}
    splits={}
    for split in ("train","validation"):
        for row in sorted(rows[split],key=lambda s:(s["audio"],s["text"])):
            for key in ("audio","ref_audio"):
                path=row[key]
                if path not in contents:
                    audio=hashlib.sha256()
                    with open(path,"rb") as handle:
                        for chunk in iter(lambda:handle.read(1024*1024),b""):
                            if job:job.check()
                            audio.update(chunk)
                    contents[path]=audio.hexdigest()
            audio_hash=contents[row["audio"]]
            if audio_hash in splits and splits[audio_hash]!=split:
                raise ValueError("Identical audio appears in training and validation. Use another independent recording.")
            splits[audio_hash]=split
            digest.update(json.dumps([split,row["text"],contents[row["audio"]],contents[row["ref_audio"]],row.get("source_id"),row.get("quality_weight")],ensure_ascii=False).encode())
    return digest.hexdigest()

def write_training_rows(folder,rows):
    for split,items in rows.items():
        target=Path(folder)/(split+".jsonl")
        temporary=target.with_suffix(".jsonl.tmp")
        temporary.write_text("".join(json.dumps(row,ensure_ascii=False)+"\n" for row in items),"utf-8")
        filesystem_path(temporary).replace(filesystem_path(target))

def training_run(folder,engine,rows,job,args=None,manifest=None,configuration=None):
    fingerprint=dataset_fingerprint(rows,job)
    args=args or {};profile=args.get("profile",{})
    run_id=args.get("run_id")
    if run_id and (not isinstance(run_id,str) or len(run_id)>64 or not all(c in "0123456789abcdef-" for c in run_id)):raise ValueError("Invalid training run identifier.")
    run=Path(folder)/"training"/engine/(run_id or fingerprint[:20])
    run.mkdir(parents=True,exist_ok=True)
    parent_hashes={}
    for key in ("conversion_checkpoint","conversion_config","fast_conversion_checkpoint","fast_conversion_config","tts_checkpoint","tts_adapter"):
        if not profile.get(key):continue
        path=Path(profile[key]);files=sorted(path.rglob('*')) if path.is_dir() else [path]
        for item in files:
            if not item.is_file():continue
            parent_hashes[str(item.resolve())]=file_digest(item,job)
    contract={"schema_version":2,"fingerprint":fingerprint,"train_clips":len(rows["train"]),"validation_clips":len(rows["validation"]),"profile":profile,"steps":step_target(args),"engine":engine,"parent_hashes":parent_hashes,"sampling":"source-balanced-v1","training_configuration":configuration or {k:args.get(k) for k in ('fast','small')}}
    contract_path=run/"dataset-contract.json"
    if contract_path.exists():
        prior=json.loads(contract_path.read_text("utf-8"))
        if prior["fingerprint"]!=fingerprint or (run_id and (prior.get("profile")!=profile or prior.get("steps")!=step_target(args))) or ("parent_hashes" in prior and prior["parent_hashes"]!=parent_hashes) or ('training_configuration' in prior and prior['training_configuration']!=contract['training_configuration']):raise ValueError("Resume contract changed. Start a new run; saved checkpoints remain intact.")
    else:save_json(contract_path,contract)
    if manifest is not None:
        frozen=run/"dataset/manifest.json"
        if not frozen.exists():
            snapshot=copy.deepcopy(manifest);locations={}
            for row in rows['train']+rows['validation']:
                for key in ('audio','ref_audio'):
                    source=Path(row[key])
                    if str(source) in locations:continue
                    expected=file_digest(source,job);target=run/'dataset/audio'/(expected+source.suffix)
                    filesystem_path(target.parent).mkdir(parents=True,exist_ok=True)
                    if not filesystem_path(target).exists():
                        temporary=target.with_suffix(target.suffix+'.tmp')
                        try:
                            with filesystem_path(source).open('rb') as incoming,filesystem_path(temporary).open('wb') as outgoing:
                                for chunk in iter(lambda:incoming.read(1024*1024),b''):
                                    job.check();outgoing.write(chunk)
                            if file_digest(temporary,job)!=expected:raise ValueError('Training audio changed while freezing the run. Review it again.')
                            filesystem_path(temporary).replace(filesystem_path(target))
                        finally:filesystem_path(temporary).unlink(missing_ok=True)
                    locations[str(source)]=str(target.resolve())
            for segment in snapshot.get('segments',[]):
                if segment.get('approved'):
                    if segment['audio'] not in locations:
                        segment['approved']=False;segment['engine_exclusion_reason']='Reviewed nonverbal candidate retained; this engine requires spoken transcripts.'
                        continue
                    segment['original_audio']=segment['audio'];segment['audio']=locations[segment['audio']]
                    if segment.get('ref_audio') in locations:segment['ref_audio']=locations[segment['ref_audio']]
            save_json(frozen,snapshot)
        # A resumed run must also reject tampering with its own frozen copies.
        snapshot=json.loads(frozen.read_text('utf-8'))
        for segment in snapshot.get('segments',[]):
            if segment.get('approved') and segment.get('original_audio'):
                path=Path(segment['audio'])
                if not filesystem_path(path).is_file() or file_digest(path,job)!=path.stem:raise ValueError('Frozen training audio changed. Start a new reviewed run.')
        if dataset_fingerprint(rows,job)!=fingerprint:raise ValueError('Training audio changed while freezing the run. Review it again.')
    return run


def file_digest(path,job=None):
    value=hashlib.sha256()
    with filesystem_path(path).open('rb') as handle:
        for chunk in iter(lambda:handle.read(1024*1024),b''):
            if job:job.check()
            value.update(chunk)
    return value.hexdigest()


def frozen_parent(run,parent,job):
    """Read parent weights from a verified run-local copy, never a mutable path."""
    if not parent:return None
    path=Path(parent).resolve()
    if path.is_dir() and Path(run).resolve().is_relative_to(path):raise ValueError('Choose an immutable parent version, not an ancestor of this training run.')
    contract=json.loads((Path(run)/'dataset-contract.json').read_text('utf-8'))
    hashes=contract.get('parent_hashes',{})
    files=sorted(p for p in path.rglob('*') if p.is_file()) if path.is_dir() else [path]
    destination=Path(run)/'parent'/('model' if path.is_dir() else path.name)
    for source in files:
        expected=hashes.get(str(source.resolve()))
        if expected is None:raise ValueError('Parent checkpoint is outside the frozen run contract.')
        target=destination/source.relative_to(path) if path.is_dir() else destination
        filesystem_path(target.parent).mkdir(parents=True,exist_ok=True)
        if not filesystem_path(target).exists():
            temporary=target.with_suffix(target.suffix+'.tmp')
            try:
                with filesystem_path(source).open('rb') as incoming,filesystem_path(temporary).open('wb') as outgoing:
                    for chunk in iter(lambda:incoming.read(1024*1024),b''):
                        job.check();outgoing.write(chunk)
                if file_digest(temporary,job)!=expected:raise ValueError('Parent checkpoint changed while freezing this run.')
                filesystem_path(temporary).replace(filesystem_path(target))
            finally:filesystem_path(temporary).unlink(missing_ok=True)
        if file_digest(target,job)!=expected:raise ValueError('Frozen parent weights changed. Start a new reviewed run.')
    return str(destination.resolve())

def seed_parent(profile,configuration):
    fast=configuration.get("fast",False)
    checkpoint=profile.get("fast_conversion_checkpoint" if fast else "conversion_checkpoint")
    config=profile.get("fast_conversion_config" if fast else "conversion_config")
    if not checkpoint:return None
    if not config or not Path(checkpoint).is_file() or not Path(config).is_file():raise ValueError("Selected parent checkpoint/configuration is missing; choose a compatible model before training.")
    import yaml
    parent=yaml.safe_load(Path(config).read_text("utf-8"));target=configuration["config"]
    if parent.get("model_params")!=target.get("model_params") or parent.get("preprocess_params")!=target.get("preprocess_params"):
        raise ValueError("Parent architecture differs from this training mode. Select the matching mode or explicitly select base-model training in Advanced Settings.")
    return str(Path(checkpoint).resolve())

def step_target(args):
    value=args.get("steps",200)
    if isinstance(value,bool) or not isinstance(value,int) or not 1<=value<=100000:
        raise ValueError("Choose an optimizer step target between 1 and 100,000.")
    return value

def adapter_validated(path):
    try:return bool(json.loads(Path(path).read_text("utf-8")).get("passed"))
    except (OSError,ValueError,AttributeError):return False
