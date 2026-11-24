import json
import sys
from pathlib import Path
from types import SimpleNamespace as NS
import numpy as np
import pytest
import soundfile as sf
sys.path.insert(0,str(Path(__file__).parents[1]/"workers"))
from common import Job,Cancelled,save_json
from media import import_sources,prepare_dataset
from reference_import import prepare_reference
from training_contract import load_training_dataset,dataset_fingerprint,training_run

def recording(path,frequency=220):
    sf.write(path,np.sin(np.arange(96000)*2*np.pi*frequency/24000)*.03,24000,subtype="FLOAT")
    return path

def fake_asr(monkeypatch):
    import reference_import
    class Model:
        def transcribe(self,*_,**__):
            return iter([NS(words=[NS(start=.4,end=1.,word="A",probability=.95),NS(start=1.2,end=2.,word="sentence.",probability=.95)],no_speech_prob=0.,avg_logprob=-.1)]),None
    monkeypatch.setattr(reference_import,"whisper_model",lambda _:Model())

def imported(tmp_path,monkeypatch,two=True):
    fake_asr(monkeypatch)
    sources=[str(recording(tmp_path/"one.wav"))]
    if two:sources.append(str(recording(tmp_path/"two.wav",330)))
    job=Job(tmp_path,"import",lambda *_:None)
    result=import_sources(job,{"sources":sources,"permission":"Synthetic test recordings"})
    prepare_dataset(job,{"dataset_id":result["dataset_id"],"include_unreviewed":True})
    return job,Path(result["manifest"])

def reviewed(path):
    data=json.loads(path.read_text())
    data["reviewed"]=True
    for source in data["sources"]:source["approved"]=True
    for segment in data["segments"]:segment["approved"]=True
    data["segments"][0]["text"]="Human corrected words."
    save_json(path,data)
    return data

def test_partial_batch_keeps_successes_and_reports_each_failed_file(tmp_path):
    a=recording(tmp_path/"a.wav");b=recording(tmp_path/"b.wav",330)
    result=import_sources(Job(tmp_path,"batch",lambda *_:None),{"sources":[str(a),str(tmp_path/"missing.wav"),str(b)],"permission":"Synthetic test"})
    assert result["source_count"]==2 and result["added_count"]==2 and result["import_status"]=="partial"
    assert len(result["failures"])==1 and result["failures"][0]["source"].endswith("missing.wav")
    assert len(json.loads(Path(result["manifest"]).read_text())["sources"])==2

def test_failed_batch_returns_a_recoverable_dataset(tmp_path):
    result=import_sources(Job(tmp_path,"bad",lambda *_:None),{"sources":[str(tmp_path/"missing")],"permission":"Test"})
    assert result["import_status"]=="failed" and result["source_count"]==0
    assert Path(result["manifest"]).exists()

def test_asr_failure_does_not_block_reference_import(tmp_path,monkeypatch):
    import reference_import
    def unavailable(_):raise RuntimeError("ASR model unavailable offline")
    monkeypatch.setattr(reference_import,"whisper_model",unavailable)
    source=recording(tmp_path/"voice.wav")
    result=prepare_reference(Job(tmp_path,"reference",lambda *_:None),{"source":str(source)})
    assert result["transcript"]=="" and result["transcription_status"]=="failed"
    assert Path(result["reference"]).exists() and Path(result["original"]).read_bytes()==source.read_bytes()
    assert "offline" in " ".join(result["warnings"])

def test_unchanged_preparation_preserves_review_corrections_and_audio(tmp_path,monkeypatch):
    job,path=imported(tmp_path,monkeypatch)
    data=reviewed(path);original=path.read_bytes()
    audio={s["audio"]:Path(s["audio"]).read_bytes() for s in data["segments"]}
    import reference_import
    def must_not_load(_):raise AssertionError("Cached preparation tried loading ASR")
    monkeypatch.setattr(reference_import,"whisper_model",must_not_load)
    result=prepare_dataset(job,{"dataset_id":data["id"],"include_unreviewed":True})
    assert result["cached"] and path.read_bytes()==original
    assert all(Path(name).read_bytes()==value for name,value in audio.items())

def test_appending_recording_retains_previous_corrections(tmp_path,monkeypatch):
    job,path=imported(tmp_path,monkeypatch,two=False)
    data=reviewed(path);previous=data["segments"][0]
    audio=Path(previous["audio"]).read_bytes()
    source=recording(tmp_path/"new.wav",330)
    import_sources(job,{"sources":[str(source)],"dataset_id":data["id"],"permission":"Synthetic test"})
    prepare_dataset(job,{"dataset_id":data["id"],"include_unreviewed":True})
    updated=json.loads(path.read_text())
    kept=next(s for s in updated["segments"] if s["source_id"]==previous["source_id"])
    assert kept["text"]==previous["text"] and kept["approved"] and kept["audio"]==previous["audio"]
    assert Path(kept["audio"]).read_bytes()==audio and not updated["reviewed"]

@pytest.mark.parametrize("failure",[Cancelled("Cancelled"),RuntimeError("ASR failed")])
def test_cancelled_or_failed_preparation_cannot_overwrite_review(tmp_path,monkeypatch,failure):
    job,path=imported(tmp_path,monkeypatch,two=False)
    data=reviewed(path);clip=data["segments"][0]["audio"];audio=Path(clip).read_bytes()
    import_sources(job,{"sources":[str(recording(tmp_path/"new.wav",330))],"dataset_id":data["id"],"permission":"Test"})
    original=path.read_bytes()
    import reference_import
    class Model:
        def transcribe(self,*_,**__):raise failure
    monkeypatch.setattr(reference_import,"whisper_model",lambda _:Model())
    with pytest.raises(type(failure)):prepare_dataset(job,{"dataset_id":data["id"],"include_unreviewed":True})
    assert path.read_bytes()==original and Path(clip).read_bytes()==audio

def test_training_ignores_stale_jsonl_and_names_runs_by_reviewed_material(tmp_path,monkeypatch):
    job,path=imported(tmp_path,monkeypatch);data=reviewed(path)
    (path.parent/"train.jsonl").write_text('{"audio":"stale", "text":"rejected"}')
    _,rows,_=load_training_dataset(path.parent)
    assert all(s["audio"]!="stale" for s in rows["train"])
    first=training_run(path.parent,"tts",rows,job)
    assert training_run(path.parent,"tts",rows,job)==first
    rows["train"][0]["text"]="Different reviewed words."
    assert training_run(path.parent,"tts",rows,job)!=first and first.exists()

@pytest.mark.parametrize("fault",["unreviewed","source","leak","missing","empty","speakerflag"])
def test_invalid_training_is_rejected_before_gpu_allocation(tmp_path,monkeypatch,fault):
    _,path=imported(tmp_path,monkeypatch);data=reviewed(path)
    if fault=="unreviewed":data["reviewed"]=False
    if fault=="source":data["sources"][0]["approved"]=False
    if fault=="leak":data["segments"][1]["source_id"]=data["segments"][0]["source_id"]
    if fault=="missing":data["segments"][0]["audio"]=str(tmp_path/"missing.wav")
    if fault=="empty":data["segments"][0]["text"]=""
    if fault=="speakerflag":data["sources"][0]["analysis_review_required"]=True;data["sources"][0]["analysis_reviewed"]=False
    save_json(path,data)
    from tts_engine import TtsEngine
    with pytest.raises(ValueError):TtsEngine(tmp_path).train(Job(tmp_path,"train",lambda *_:None),{"dataset_id":data["id"],"steps":1})
    # The tools test environment does not even have PyTorch installed.

def test_duplicate_audio_across_splits_is_rejected(tmp_path):
    a=recording(tmp_path/"a.wav")
    rows={"train":[{"audio":str(a),"text":"One.","ref_audio":str(a)}],"validation":[{"audio":str(a),"text":"One.","ref_audio":str(a)}]}
    with pytest.raises(ValueError,match="Identical audio"):dataset_fingerprint(rows)

def test_failed_automatic_adapter_validation_never_starts_training(tmp_path,monkeypatch):
    _,path=imported(tmp_path,monkeypatch);data=reviewed(path)
    from tts_engine import TtsEngine
    engine=TtsEngine(tmp_path);attempts=[]
    def validate(job,args):attempts.append(args);raise RuntimeError("Injected GPU validation failure")
    monkeypatch.setattr(engine,"adapter_smoke",validate)
    with pytest.raises(RuntimeError,match="GPU validation failure"):
        engine.train(Job(tmp_path,"train",lambda *_:None),{"dataset_id":data["id"],"steps":1})
    assert len(attempts)==1 and attempts[0]["text"].strip()
    assert not list(path.parent.rglob("voice-version.json"))

def test_real_asr_numpy_values_are_json_serializable(tmp_path):
    from dataset_quality import clip_quality,training_advice
    words=[NS(start=np.float32(.2),end=np.float32(1.4),probability=np.float32(.65))]
    quality=clip_quality({"clipped_samples":np.int32(0)},words,2.)
    report=training_advice([{}],[{"split":"train","quality":quality}])
    save_json(tmp_path/"report.json",{"quality":quality,"report":report})
    assert json.loads((tmp_path/"report.json").read_text())["report"]["uncertain_transcripts"]==1

def test_subprocess_failure_includes_decoder_reason(tmp_path):
    with pytest.raises(RuntimeError,match="invalid container"):
        Job(tmp_path,"bad",lambda *_:None).run([sys.executable,"-c","import sys; print('decoder: invalid container',flush=True); sys.exit(7)"])
