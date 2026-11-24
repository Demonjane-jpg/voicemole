"""Versioned offline scans. Bounded windows; resumable immutable evidence, never approval."""
from pathlib import Path
from datetime import datetime,timezone
import hashlib,json,uuid,math,importlib.metadata,re
from difflib import SequenceMatcher
import numpy as np
import soundfile as sf
from common import save_json
from voice_analysis import features,normalized_embedding

ANALYZER_VERSION="voicemole-acoustic-7"
WINDOW_SECONDS=30

def dependencies(names=("numpy","scipy","soundfile")):
    result={}
    for name in names:
        try:result[name]=importlib.metadata.version(name)
        except importlib.metadata.PackageNotFoundError:result[name]="unavailable"
    return result

def digest(path,job=None):
    value=hashlib.sha256()
    with open(path,"rb") as handle:
        for chunk in iter(lambda:handle.read(1024*1024),b""):
            if job:job.check()
            value.update(chunk)
    return value.hexdigest()

def readable(job,entry,path,runtime_root=None):
    original=entry.get("original_path")
    chosen=original if original and Path(original).is_file() else path
    try:sf.info(chosen);return str(chosen),False
    except (RuntimeError,OSError):
        binaries=list((Path(runtime_root or job.root)/".runtime/tools/Lib/site-packages/imageio_ffmpeg/binaries").glob("ffmpeg*.exe"))
        if not binaries:raise ValueError("Original media requires the installed FFmpeg tools; prepared reference retained.")
        key=digest(chosen,job);target=job.root/"data/analysis-cache"/(key+"-full.wav")
        target.parent.mkdir(parents=True,exist_ok=True)
        if not target.exists():
            temporary=target.with_suffix(".tmp.wav")
            try:
                job.run([binaries[0],"-hide_banner","-loglevel","error","-nostdin","-y","-i",chosen,"-vn","-ac","1","-ar","24000","-c:a","pcm_f32le",temporary]);temporary.replace(target)
            finally:temporary.unlink(missing_ok=True)
        return str(target),True

def aggregate(windows):
    total=sum(w["measurements"]["duration_seconds"] for w in windows)
    result={}
    keys=("rms_dbfs","clipped_fraction","pause_fraction","noise_like_detail_fraction","spectral_flatness","spectral_envelope","noise_floor_estimate_dbfs","crest_factor_db")
    for key in keys:
        values=[(w["measurements"].get(key),w["measurements"]["duration_seconds"]) for w in windows if w["measurements"].get(key) is not None]
        result[key]=np.average([v for v,_ in values],axis=0,weights=[d for _,d in values]).tolist() if values else None
    result.update(duration_seconds=total,active_seconds=sum(w["measurements"]["active_seconds"] for w in windows),peak_dbfs=max(w["measurements"]["peak_dbfs"] for w in windows),pitch_confident_frames=sum(w["measurements"]["pitch_confident_frames"] for w in windows))
    for key in ("pitch_median_hz","pitch_p10_hz","pitch_p90_hz"):
        values=[(w["measurements"][key],w["measurements"]["pitch_confident_frames"]) for w in windows if w["measurements"][key] is not None]
        result[key]=float(np.average([v for v,_ in values],weights=[d for _,d in values])) if values else None
    result["pitch_summary_method"]="voiced-frame-weighted window percentiles; full window histograms retained"
    result['pitch_histogram']={'edges_hz':windows[0]['measurements']['pitch_histogram']['edges_hz'],'counts':np.sum([w['measurements']['pitch_histogram']['counts'] for w in windows],axis=0).tolist()}
    result['dynamics_db']={'p10':min(w['measurements']['dynamics_db']['p10'] for w in windows),'p90':max(w['measurements']['dynamics_db']['p90'] for w in windows),'method':'range of measured window percentiles; quiet details retained'}
    result['dynamics_db']['range']=result['dynamics_db']['p90']-result['dynamics_db']['p10']
    return result

def scan(engine,job,args):
    profile=args["profile"];metadata={e["path"]:e for e in profile.get("reference_metadata",[])}
    requested=set(args.get("reference_ids") or []);rows=[];vectors=[];deps=dependencies(('numpy','scipy','soundfile','torch','torchaudio'))
    selected=[p for p in profile.get('references',[]) if not requested or metadata.get(p,{}).get('id') in requested]
    for path in profile.get("references",[]):
        meta=metadata.get(path,{})
        if requested and meta.get("id") not in requested:continue
        identity=meta.get("id") or hashlib.sha256(path.encode()).hexdigest()
        row={"id":identity,"path":path,"included":meta.get("included",True),"reviewed":meta.get("review_status")=="Reviewed","provenance":meta.get("provenance") or profile.get("provenance",""),"corrected_transcript":meta.get('transcript',''),"reasons":[]}
        try:
            chosen,decoded=readable(job,meta,path,engine.root)
            original=meta.get("original_path");source_hash=digest(original if original and Path(original).is_file() else chosen,job)
            prepared_hash=digest(path,job)
            key=hashlib.sha256(json.dumps([identity,source_hash,prepared_hash,ANALYZER_VERSION,deps],sort_keys=True).encode()).hexdigest()
            base=job.root/"data/analysis/revisions"/key;base.mkdir(parents=True,exist_ok=True)
            pending=base/"pending.json"
            state=json.loads(pending.read_text("utf-8")) if pending.exists() else {"revision":uuid.uuid4().hex}
            revision=base/state["revision"];revision.mkdir(exist_ok=True);save_json(pending,state)
            windows=[];embeddings=[]
            with sf.SoundFile(chosen) as handle:
                rate=handle.samplerate;duration=len(handle)/rate
                for index,start in enumerate(range(0,len(handle),rate*WINDOW_SECONDS)):
                    job.check();part=revision/f"window-{index:06d}.json"
                    if part.exists():record=json.loads(part.read_text("utf-8"))
                    else:
                        handle.seek(start);audio=handle.read(min(rate*WINDOW_SECONDS,len(handle)-start),dtype="float32",always_2d=True).mean(1)
                        measured=features(audio,rate);speaker_windows=[]
                        for speaker_start in range(0,len(audio),rate*6):
                            job.check();sample=audio[speaker_start:speaker_start+rate*6];embedding=normalized_embedding(engine.embedding(sample,rate))
                            speaker_windows.append({'start':(start+speaker_start)/rate,'end':(start+speaker_start+len(sample))/rate,'embedding':embedding.tolist() if embedding is not None else None})
                        valid=[np.asarray(s['embedding']) for s in speaker_windows if s['embedding'] is not None]
                        embedding=normalized_embedding(np.mean(valid,axis=0)) if valid else None
                        # Events remain acoustic candidates until reviewed by a person.
                        frame=max(1,rate//50);events=[]
                        for offset in range(0,len(audio),frame):
                            x=audio[offset:offset+frame];rms=float(np.sqrt(np.mean(x*x)))
                            spectrum=np.abs(np.fft.rfft(x*np.hanning(len(x))))+1e-12
                            flat=float(np.exp(np.mean(np.log(spectrum)))/np.mean(spectrum))
                            label="pause" if rms<1e-4 else "possible breath / whisper / unvoiced consonant" if flat>.18 else None
                            if label:
                                position=(start+offset)/rate;end=min(duration,position+len(x)/rate)
                                if events and events[-1]["label"]==label and abs(events[-1]["end"]-position)<.001:events[-1]["end"]=end
                                else:events.append({"start":position,"end":end,"label":label,"verified":False})
                        record={"start":start/rate,"end":min(duration,(start+len(audio))/rate),"measurements":measured,"embedding":embedding.tolist() if embedding is not None else None,"speaker_windows":speaker_windows,"event_candidates":[e for e in events if e["end"]-e["start"]>=.06]}
                        save_json(part,record)
                    windows.append(record)
                    embeddings.extend(np.asarray(s['embedding']) for s in record.get('speaker_windows',[]) if s['embedding'] is not None)
                    fraction=(len(rows)+record['end']/max(duration,.001))/max(len(selected),1)
                    job.progress(f"Rescanning recording {len(rows)+1}/{len(selected)}: {record['end']:.1f}/{duration:.1f} seconds; {len(selected)-len(rows)-1} recordings remaining",fraction)
            if not windows:raise ValueError("Recording contains no audio.")
            measured=aggregate(windows);vector=normalized_embedding(np.mean(embeddings,axis=0)) if embeddings else None
            if measured["clipped_fraction"]>.001:row["reasons"].append("Source clipping: review a cleaner recording.")
            if measured["active_seconds"]<1:row["reasons"].append("Too little active audio for reliable speaker comparison; keep nonverbal material for review.")
            if any(w['measurements'].get('possible_limited_dynamics') for w in windows):row['reasons'].append('Possible limited dynamics from delivery or processing; compression history is unverified. Listen before review.')
            if vector is not None and any(float(np.dot(v,vector))<.65 for v in embeddings):row["reasons"].append("Possible speaker/style change across sampled windows; listen before approval.")
            row.update(sha256=prepared_hash,source_sha256=source_hash,analyzed_path=chosen,measurements=measured,windows=windows,recording={"total_duration_seconds":duration,"analyzed_seconds":duration,"native_sample_rate":None if decoded else rate,"decoded_sample_rate":rate if decoded else None},quality_score=max(0.,1-measured["clipped_fraction"]*30-(.5 if measured["active_seconds"]<1 else 0)),analysis_revision=str(revision/"analysis.json"))
            row["assessment"]="needs-review" if row["reasons"] else "candidate"
            row["analyzer_version"]=ANALYZER_VERSION;row["created_utc"]=datetime.now(timezone.utc).isoformat();row["dependencies"]=deps
            row["unsupported_assessments"]=["verified laughter/sigh labels","phoneme pronunciation diagnosis","verified compression history"]
            attempted=sum(len(w.get('speaker_windows',[])) for w in windows)
            row['speaker_coverage']={'attempted_windows':attempted,'measurable_windows':len(embeddings),'unavailable_windows':attempted-len(embeddings),'status':'partial estimate' if embeddings else 'unavailable; no valid speaker vector'}
            vectors.append(vector)
        except (OSError,RuntimeError,ValueError) as exc:
            failure=job.root/'data/analysis/revisions'/('unavailable-'+uuid.uuid4().hex)/'analysis.json'
            row.update(assessment="not-usable",quality_score=0,analyzer_version=ANALYZER_VERSION,dependencies=deps,created_utc=datetime.now(timezone.utc).isoformat(),analysis_revision=str(failure));row["reasons"].append(str(exc));vectors.append(None)
        rows.append(row)
    if not rows:raise ValueError("Select at least one existing recording to rescan.")
    available=[v for v in vectors if v is not None]
    if getattr(engine,'speaker_numeric_failure',False):
        vectors=[None]*len(rows);available=[]
        for row in rows:
            if row.get('speaker_coverage'):
                row['speaker_coverage']['status']='unavailable: CPU model numeric validation failed'
                row['speaker_coverage']['unavailable_windows']=row['speaker_coverage']['attempted_windows']
                row['speaker_coverage']['measurable_windows']=0
            row['speaker_numeric_warning']=engine.embedding_note
            # Preserve raw window observations in the revision, but withhold
            # decisions from numerically unvalidated model output.
            row['reasons']=[reason for reason in row['reasons'] if 'speaker/style change' not in reason]
            if row['assessment']!='not-usable':row['assessment']='needs-review' if row['reasons'] else 'candidate'
    center=max(available,key=lambda v:sum(float(np.dot(v,w)) for w in available)) if len(available)>=2 else None
    for row,vector in zip(rows,vectors):
        if center is not None and vector is not None:
            row["speaker_similarity_estimate"]=float(np.clip(np.dot(center,vector),-1,1))
            if row["speaker_similarity_estimate"]<.65:row["assessment"]="needs-review";row["reasons"].append("Possible mismatch with the reference group; confirm by listening.")
        if row.get("analysis_revision"):
            target=Path(row["analysis_revision"]);save_json(target,row);(target.parent.parent/"pending.json").unlink(missing_ok=True)
    report={"analyzer_version":ANALYZER_VERSION,"references":rows,"embedding_method":engine.embedding_note,"review_required":True,"model_updated":False,"coverage":{"recordings":len(rows),"complete_recordings":sum(r["assessment"]!="not-usable" for r in rows),"remaining_recordings":sum(r["assessment"]=="not-usable" for r in rows),"measured_active_seconds":sum(r.get("measurements",{}).get("active_seconds",0) for r in rows),"gaps":["Pronunciation, event labels, music and reverberation require review; estimates are not identity verification."]}}
    output=job.root/"data/analysis"/(job.id+"-scan.json");save_json(output,report);report["report"]=str(output);return report


def transcribe(job,args):
    """Resumable bounded ASR revisions, never replacements for corrected words."""
    from faster_whisper import WhisperModel
    runtime=Path(args.get('runtime_root') or job.root)
    model=WhisperModel('small.en',device='cpu',compute_type='int8',download_root=str(runtime/'.runtime/models/whisper'),local_files_only=True,cpu_threads=2)
    deps=dependencies(('faster-whisper','ctranslate2','numpy','scipy','soundfile'))
    model_weights={str(p.relative_to(runtime)):digest(p,job) for p in (runtime/'.runtime/models/whisper').rglob('model.bin')}
    results=[];references=args['references']
    for number,row in enumerate(references):
        job.check()
        if not row.get('analyzed_path') or row.get('assessment')=='not-usable':continue
        path=Path(row['analyzed_path']);audio_hash=digest(path,job)
        key=hashlib.sha256(json.dumps([row['id'],audio_hash,deps,model_weights],sort_keys=True).encode()).hexdigest()
        base=job.root/'data/analysis/asr-revisions'/key;pending=base/'pending.json'
        state=json.loads(pending.read_text('utf-8')) if pending.exists() else {'revision':uuid.uuid4().hex}
        revision=base/state['revision'];revision.mkdir(parents=True,exist_ok=True);save_json(pending,state)
        windows=[];words=[]
        with sf.SoundFile(path) as handle:
            rate=handle.samplerate;duration=len(handle)/rate
            for index,start in enumerate(range(0,len(handle),rate*WINDOW_SECONDS)):
                job.check();part=revision/f'window-{index:06d}.json'
                if part.exists():record=json.loads(part.read_text('utf-8'))
                else:
                    handle.seek(start);audio=handle.read(rate*WINDOW_SECONDS,dtype='float32',always_2d=True).mean(1)
                    from scipy.signal import resample_poly
                    g=math.gcd(rate,16000);audio=resample_poly(audio,16000//g,rate//g)
                    segments,_=model.transcribe(audio,word_timestamps=True,vad_filter=False,condition_on_previous_text=False)
                    measured=[]
                    for segment in segments:
                        job.check()
                        for word in segment.words or []:
                            measured.append({'word':word.word,'start':start/rate+word.start,'end':start/rate+word.end,'probability':float(word.probability)})
                    record={'start':start/rate,'end':min(duration,start/rate+len(audio)/16000),'words':measured};save_json(part,record)
                windows.append(record);words.extend(record['words'])
                job.progress(f'Transcribing recording {number+1}/{len(references)}: {record["end"]:.1f}/{duration:.1f} seconds',(number+record['end']/max(duration,.001))/max(len(references),1))
        if digest(path,job)!=audio_hash:raise ValueError('Audio changed during transcription; prior corrected transcript retained. Rescan this recording again.')
        transcript=' '.join(w['word'].strip() for w in words)
        corrected=row.get('corrected_transcript') or row.get('transcript') or ''
        tokens=lambda text:re.findall(r"[\w']+",text.casefold())
        disagreement=1-SequenceMatcher(a=tokens(corrected),b=tokens(transcript),autojunk=False).ratio() if corrected.strip() else None
        confident=[w['probability'] for w in words if math.isfinite(w['probability'])]
        result={'id':row['id'],'words':words,'transcript':transcript,'mean_word_probability':float(np.mean(confident)) if confident else None,'words_per_minute':len(words)*60/max(duration,.001),'corrected_transcript':corrected,'transcript_disagreement_fraction':disagreement,'review_required':disagreement is not None and disagreement>.15,'source_sha256':row.get('source_sha256'),'decoded_sha256':audio_hash,'analysis_revision':row.get('analysis_revision'),'asr_revision':str(revision/'analysis.json'),'analyzer_version':'voicemole-asr-2','dependencies':deps,'model_hashes':model_weights,'created_utc':datetime.now(timezone.utc).isoformat(),'windows':windows,'analyzed_seconds':sum(w['end']-w['start'] for w in windows),'total_duration_seconds':duration,'method':'cached Whisper small.en; disagreement is a review cue, not pronunciation verification'}
        save_json(revision/'analysis.json',result);pending.unlink(missing_ok=True);results.append(result)
    output=job.root/'data/analysis'/(job.id+'-asr.json');save_json(output,{'references':results});return {'report':str(output),'references':results}

