"""Evidence for scan history, resume contracts, exclusions and parent selection."""
import sys,json
from pathlib import Path
import numpy as np
import soundfile as sf
import pytest
sys.path.insert(0,str(Path(__file__).parents[1]/"workers"))
from common import Job,Cancelled
from voice_analysis import AnalysisEngine
from reference_scan import scan,ANALYZER_VERSION
from training_contract import training_run,validate_selection,seed_parent

def profile(tmp_path,count=1,seconds=.2):
    paths=[];entries=[]
    for i in range(count):
        p=tmp_path/f"{i}.wav";x=.05*np.sin(np.arange(int(16000*seconds))*2*np.pi*(180+i)/16000);sf.write(p,x,16000,subtype="FLOAT")
        paths.append(str(p));entries.append({"id":str(i),"path":str(p),"transcript":"Human corrected words","review_status":"Needs review","provenance":"Generated test signal"})
    return {"id":"test","references":paths,"reference_metadata":entries}

def engine(root):
    value=AnalysisEngine(root);value.embedding=lambda *_:None;return value

def test_scans_every_recording_and_preserves_prior_revision(tmp_path):
    p=profile(tmp_path,33);before=json.dumps(p);job=Job(tmp_path,"scan",lambda *_:None)
    first=scan(engine(tmp_path),job,{"profile":p})
    second=scan(engine(tmp_path),Job(tmp_path,"scan2",lambda *_:None),{"profile":p,"reference_ids":["0"]})
    assert len(first["references"])==33 and len(second["references"])==1
    a,b=first["references"][0],second["references"][0]
    assert a["analysis_revision"]!=b["analysis_revision"] and Path(a["analysis_revision"]).exists()
    assert a["analyzer_version"]==ANALYZER_VERSION and a["recording"]["analyzed_seconds"]==pytest.approx(.2)
    assert json.dumps(p)==before

def test_long_scan_resumes_after_cancel_without_reusing_complete_revision(tmp_path,monkeypatch):
    import reference_scan
    monkeypatch.setattr(reference_scan,"WINDOW_SECONDS",1)
    p=profile(tmp_path,seconds=2.3);job=Job(tmp_path,"cancel",lambda *_:None)
    original=job.check
    def check():
        if list((tmp_path/"data/analysis/revisions").glob("*/*/window-000000.json")):raise Cancelled()
        original()
    job.check=check
    with pytest.raises(Cancelled):scan(engine(tmp_path),job,{"profile":p})
    cached=next((tmp_path/"data/analysis/revisions").glob("*/*/window-000000.json"));stamp=cached.stat().st_mtime_ns
    result=scan(engine(tmp_path),Job(tmp_path,"resume",lambda *_:None),{"profile":p})
    row=result["references"][0]
    assert cached.stat().st_mtime_ns==stamp and len(row["windows"])==3
    assert row["recording"]["analyzed_seconds"]==pytest.approx(2.3)

def test_exclusion_cannot_be_bypassed_by_old_dataset_approval():
    with pytest.raises(ValueError,match="excluded"):
        validate_selection({"reference_metadata":[{"included":False,"sha256":"one"}]},{"sources":[{"id":"one","approved":True}]})

def test_run_identity_freezes_profile_and_dataset(tmp_path):
    p=profile(tmp_path,2);a,b=p["references"]
    rows={"train":[{"audio":a,"ref_audio":a,"text":"one"}],"validation":[{"audio":b,"ref_audio":a,"text":"two"}]}
    job=Job(tmp_path,"train",lambda *_:None);args={"run_id":"abc","profile":{"id":"one"},"steps":2}
    run=training_run(tmp_path,"seed",rows,job,args,{"reviewed":True})
    assert training_run(tmp_path,"seed",rows,job,args)==run and (run/"dataset/manifest.json").exists()
    with pytest.raises(ValueError,match="contract changed"):training_run(tmp_path,"seed",rows,job,{**args,"profile":{"id":"two"}})
    with pytest.raises(ValueError,match="identifier"):training_run(tmp_path,"seed",rows,job,{"run_id":"../escape"})

def test_parent_architecture_is_checked_without_gpu(tmp_path):
    import yaml
    checkpoint=tmp_path/"weights.pth";checkpoint.write_bytes(b"weights");config=tmp_path/"config.yml"
    base={"model_params":{"width":12},"preprocess_params":{"sr":22050}};config.write_text(yaml.safe_dump(base))
    assert seed_parent({"conversion_checkpoint":str(checkpoint),"conversion_config":str(config)},{"config":base})==str(checkpoint)
    with pytest.raises(ValueError,match="architecture"):seed_parent({"conversion_checkpoint":str(checkpoint),"conversion_config":str(config)},{"config":{**base,"model_params":{"width":13}}})


def test_failed_scan_keeps_immutable_evidence_and_reports_remaining(tmp_path):
    p=profile(tmp_path);Path(p['references'][0]).unlink()
    result=scan(engine(tmp_path),Job(tmp_path,'missing',lambda *_:None),{'profile':p})
    row=result['references'][0]
    assert row['assessment']=='not-usable' and Path(row['analysis_revision']).is_file()
    assert result['coverage']['complete_recordings']==0 and result['coverage']['remaining_recordings']==1


def test_speaker_checks_cover_every_six_second_interval(tmp_path):
    p=profile(tmp_path,seconds=19);rate=16000
    audio=np.full(rate*19,.03,np.float32);audio[6*rate:12*rate]=-.03
    sf.write(p['references'][0],audio,rate,subtype='FLOAT')
    analyzer=engine(tmp_path);analyzer.embedding=lambda x,_:np.array([1.,0.]) if x.mean()>0 else np.array([0.,1.])
    row=scan(analyzer,Job(tmp_path,'speaker',lambda *_:None),{'profile':p})['references'][0]
    windows=row['windows'][0]['speaker_windows']
    assert len(windows)==4 and windows[-1]['end']==19
    assert any('speaker/style change' in reason for reason in row['reasons'])


def test_scan_progress_counts_all_recordings_and_changed_audio_has_new_revision(tmp_path):
    p=profile(tmp_path,3,seconds=1.2);progress=[]
    first=scan(engine(tmp_path),Job(tmp_path,'all',lambda _,d:progress.append(d)),{'profile':p})
    fractions=[d['fraction'] for d in progress if 'fraction' in d]
    assert fractions==sorted(fractions) and fractions[-1]==1
    sf.write(p['references'][0],np.full(16000,.02,np.float32),16000,subtype='FLOAT')
    second=scan(engine(tmp_path),Job(tmp_path,'changed',lambda *_:None),{'profile':p,'reference_ids':['0']})
    assert first['references'][0]['source_sha256']!=second['references'][0]['source_sha256']
    assert Path(first['references'][0]['analysis_revision']).is_file()


def test_asr_resumes_windows_and_preserves_corrected_text(tmp_path,monkeypatch):
    import reference_scan
    from types import SimpleNamespace
    monkeypatch.setattr(reference_scan,'WINDOW_SECONDS',1)
    calls=[]
    class Whisper:
        def __init__(self,*_,**__):pass
        def transcribe(self,audio,**_):
            calls.append(len(audio))
            return iter([SimpleNamespace(words=[SimpleNamespace(word=' machine',start=0,end=.2,probability=.8)])]),None
    monkeypatch.setitem(sys.modules,'faster_whisper',SimpleNamespace(WhisperModel=Whisper))
    p=profile(tmp_path,seconds=2.3)
    acoustic=scan(engine(tmp_path),Job(tmp_path,'acoustic',lambda *_:None),{'profile':p})
    job=Job(tmp_path,'cancel-asr',lambda *_:None)
    def cancel():
        if list((tmp_path/'data/analysis/asr-revisions').glob('*/*/window-000000.json')):raise Cancelled()
    job.check=cancel
    with pytest.raises(Cancelled):reference_scan.transcribe(job,{'references':acoustic['references']})
    saved=next((tmp_path/'data/analysis/asr-revisions').glob('*/*/window-000000.json'));stamp=saved.stat().st_mtime_ns
    result=reference_scan.transcribe(Job(tmp_path,'resume-asr',lambda *_:None),{'references':acoustic['references']})['references'][0]
    assert saved.stat().st_mtime_ns==stamp and len(calls)==3
    assert result['analyzed_seconds']==pytest.approx(2.3) and result['review_required']
    assert result['corrected_transcript']=='Human corrected words' and Path(result['asr_revision']).is_file()
    assert p['reference_metadata'][0]['transcript']=='Human corrected words'


def test_new_or_revoked_findings_cannot_use_old_dataset_approval():
    with pytest.raises(ValueError,match='findings'):
        validate_selection({'reference_metadata':[{'dataset_source_id':'one','included':True,'analysis_review_required':True}]},{'sources':[{'id':'one','approved':True}]})


def frozen_dataset(tmp_path):
    p=profile(tmp_path,2);a,b=p['references'];segments=[{'audio':a,'text':'one','source_id':'a','approved':True,'split':'train'},{'audio':b,'text':'two','source_id':'b','approved':True,'split':'validation'}]
    manifest={'reviewed':True,'sources':[{'id':s,'approved':True,'permission':'Synthetic QA'} for s in ('a','b')],'segments':segments}
    rows={split:[{'audio':s['audio'],'ref_audio':a,'text':s['text'],'source_id':s['source_id']} for s in segments if s['split']==split] for split in ('train','validation')}
    return p,manifest,rows


def test_training_freezes_audio_and_rejects_tampering_or_changed_target(tmp_path):
    from training_contract import load_training_dataset,file_digest
    p,manifest,rows=frozen_dataset(tmp_path);job=Job(tmp_path,'freeze',lambda *_:None);args={'run_id':'abc','profile':{'id':'one'},'steps':2}
    run=training_run(tmp_path,'seed',rows,job,args,manifest)
    _,frozen,_=load_training_dataset(run/'dataset')
    original=Path(rows['train'][0]['audio']);copy=Path(frozen['train'][0]['audio']);before=copy.read_bytes()
    assert original!=copy and file_digest(original)==file_digest(copy)
    with pytest.raises(ValueError,match='contract changed'):training_run(tmp_path,'seed',rows,job,{**args,'steps':3},manifest)
    copy.write_bytes(b'broken frozen audio')
    with pytest.raises(ValueError,match='Frozen training audio changed'):training_run(tmp_path,'seed',rows,job,args,manifest)
    copy.write_bytes(before);original.write_bytes(b'changed live file')
    assert copy.read_bytes()==before


def test_parent_weights_are_copied_and_resume_rejects_changed_parent(tmp_path):
    from training_contract import frozen_parent
    _,manifest,rows=frozen_dataset(tmp_path);parent=tmp_path/'parent.pth';parent.write_bytes(b'original weights')
    args={'run_id':'abc','profile':{'id':'one','conversion_checkpoint':str(parent)},'steps':2};job=Job(tmp_path,'parent',lambda *_:None)
    run=training_run(tmp_path,'seed',rows,job,args,manifest);copy=Path(frozen_parent(run,str(parent),job))
    assert copy!=parent and copy.read_bytes()==parent.read_bytes()
    parent.write_bytes(b'changed weights')
    assert copy.read_bytes()==b'original weights'
    with pytest.raises(ValueError,match='contract changed'):training_run(tmp_path,'seed',rows,job,args,manifest)


def test_changed_approved_audio_requires_new_review(tmp_path):
    from training_contract import load_training_dataset,file_digest
    _,manifest,_=frozen_dataset(tmp_path)
    for segment in manifest['segments']:segment['approved_sha256']=file_digest(segment['audio'])
    folder=tmp_path/'dataset';folder.mkdir();(folder/'manifest.json').write_text(json.dumps(manifest))
    load_training_dataset(folder)
    Path(manifest['segments'][0]['audio']).write_bytes(b'edited audio')
    with pytest.raises(ValueError,match='changed after review'):load_training_dataset(folder)


def test_excluded_default_reference_is_never_used_for_conversion_or_cloning(tmp_path):
    from conditioning import reference_for,tts_prompt
    p=profile(tmp_path,2);p['reference_metadata'][0]['included']=False
    assert reference_for(p)==p['references'][1]
    class Cloner:
        def create_voice_clone_prompt(self,**args):return args
    prompt=tts_prompt(Cloner(),p)
    assert prompt['ref_audio']==p['references'][1] and prompt['ref_text']=='Human corrected words'
    p['reference_metadata'][1]['included']=False
    with pytest.raises(ValueError,match='Include at least'):reference_for(p)


def test_cpu_worker_rejects_excess_work_instead_of_building_an_unbounded_queue(tmp_path):
    from worker import Worker
    from types import SimpleNamespace
    replies=[];worker=Worker(tmp_path,'analysis',replies.append);worker.executor.shutdown(wait=True)
    submitted=[];worker.executor=SimpleNamespace(submit=lambda *args:submitted.append(args))
    for i in range(10):worker.dispatch({'id':str(i),'method':'live_accuracy','args':{}})
    assert len(submitted)==2 and len(worker.jobs)==2 and len(replies)==8
    assert all('skipped' in row['error'] for row in replies)


def test_reviewed_nonverbal_audio_is_used_only_by_supported_engine(tmp_path):
    from training_contract import load_training_dataset
    p,manifest,_=frozen_dataset(tmp_path)
    event=tmp_path/'breath.wav';sf.write(event,np.random.default_rng(7).normal(0,.01,16000),16000)
    candidate={'audio':str(event),'source_id':'a','split':'train','approved':True,'text':'','nonverbal_reviewed':True,'nonverbal_events':[{'label':'breath','verified':True}]}
    manifest['segments'].append(candidate);folder=tmp_path/'dataset';folder.mkdir();(folder/'manifest.json').write_text(json.dumps(manifest))
    _,seed,_=load_training_dataset(folder,allow_nonverbal=True);_,tts,_=load_training_dataset(folder)
    assert len(seed['train'])==2 and len(tts['train'])==1
    run=training_run(folder,'tts',tts,Job(tmp_path,'nonverbal',lambda *_:None),{'run_id':'abc'},manifest)
    retained=json.loads((run/'dataset/manifest.json').read_text())['segments'][-1]
    assert retained['approved'] is False and retained['text']=='' and retained['nonverbal_events']==candidate['nonverbal_events']
    assert event.exists() and manifest['segments'][-1]['approved'] is True


def test_blank_unreviewed_transcript_is_never_invented_or_admitted(tmp_path):
    from training_contract import load_training_dataset
    _,manifest,_=frozen_dataset(tmp_path);manifest['segments'][0]['text']=''
    folder=tmp_path/'dataset';folder.mkdir();(folder/'manifest.json').write_text(json.dumps(manifest))
    for supported in (True,False):
        with pytest.raises(ValueError,match='reviewed nonverbal'):load_training_dataset(folder,allow_nonverbal=supported)


def test_invalid_speaker_vectors_are_unavailable_not_mismatches(tmp_path):
    from voice_analysis import normalized_embedding,stable_cpu_embedding
    assert normalized_embedding(np.zeros(192)) is None
    assert normalized_embedding([float('nan'),1]) is None
    np.testing.assert_allclose(normalized_embedding([3,4]),[.6,.8])
    np.testing.assert_allclose(normalized_embedding(np.array([1e30,1e30],np.float32)),[2**-.5,2**-.5])
    assert not stable_cpu_embedding(np.array([1e30,1e30],np.float32))
    assert stable_cpu_embedding([3,4])
    p=profile(tmp_path,2,seconds=1.2);analyzer=engine(tmp_path);analyzer.embedding=lambda *_:np.zeros(192)
    rows=scan(analyzer,Job(tmp_path,'zero-vectors',lambda *_:None),{'profile':p})['references']
    assert all('speaker_similarity_estimate' not in row and row['speaker_coverage']['measurable_windows']==0 for row in rows)
    assert not any('mismatch' in reason or 'speaker/style change' in reason for row in rows for reason in row['reasons'])


def test_optimizer_resume_rejects_changed_training_configuration(tmp_path):
    _,manifest,rows=frozen_dataset(tmp_path);job=Job(tmp_path,'config',lambda *_:None);args={'run_id':'abc','steps':2}
    training_run(tmp_path,'seed',rows,job,args,manifest,{'learning_rate':.0001})
    with pytest.raises(ValueError,match='contract changed'):training_run(tmp_path,'seed',rows,job,args,manifest,{'learning_rate':.001})


def test_changed_recording_cannot_reuse_old_analysis_approval(tmp_path):
    from training_contract import file_digest
    p=profile(tmp_path);entry=p['reference_metadata'][0];entry['dataset_source_id']='one';entry['review_status']='Reviewed'
    evidence=tmp_path/'analysis.json';evidence.write_text(json.dumps({'sha256':file_digest(entry['path'])}));entry['latest_analysis']=str(evidence)
    manifest={'sources':[{'id':'one','approved':True}]}
    validate_selection(p,manifest)
    Path(entry['path']).write_bytes(b'changed audio')
    with pytest.raises(ValueError,match='changed after analysis'):validate_selection(p,manifest)


def test_numeric_model_failure_withholds_partial_group_scores(tmp_path):
    p=profile(tmp_path,2,seconds=1.2);analyzer=engine(tmp_path);calls=[]
    def embedding(*_):
        calls.append(1)
        if len(calls)>1:analyzer.speaker_numeric_failure=True;analyzer.embedding_note='CPU model numeric validation failed'
        return np.array([1.,0.])
    analyzer.embedding=embedding
    rows=scan(analyzer,Job(tmp_path,'numeric-failure',lambda *_:None),{'profile':p})['references']
    assert all('speaker_similarity_estimate' not in row and row['speaker_coverage']['measurable_windows']==0 for row in rows)
    assert all('unavailable' in row['speaker_coverage']['status'] for row in rows)
