import io
import json
import sys
from pathlib import Path
from types import SimpleNamespace as NS
import numpy as np
import pytest
import soundfile as sf
sys.path.insert(0, str(Path(__file__).parents[1]/"workers"))
from common import Job, Cancelled
from reference_import import prepare_reference, acquire_source
from media import import_sources, prepare_dataset
from dataset_quality import clip_quality, select_reference
from training_schedule import learning_rate_scale

def words():
    return [NS(start=.5,end=.9,word="Hello",probability=.98), NS(start=1.1,end=1.5,word="quiet",probability=.96), NS(start=1.6,end=2.,word="world.",probability=.93)]

def speech_model(monkeypatch, recognized=True):
    import reference_import
    class Model:
        def transcribe(self, audio, **args):
            assert args["vad_filter"] is False and args["word_timestamps"]
            return iter([NS(words=words() if recognized else [],no_speech_prob=0.,avg_logprob=-.2)]), None
    monkeypatch.setattr(reference_import,"whisper_model",lambda _:Model())

def fixture(path, scale=.01):
    audio=np.sin(np.arange(48000*4)*.04).astype(np.float32)*scale
    audio[int(2.2*48000):int(2.35*48000)]=.006 # A quiet tail must survive.
    sf.write(path,audio,48000,subtype="FLOAT")
    return audio

def test_automatic_reference_has_transcript_original_and_quiet_tail(tmp_path,monkeypatch):
    speech_model(monkeypatch)
    original=tmp_path/"clip.wav";fixture(original)
    result=prepare_reference(Job(tmp_path,"reference",lambda *_:None),{"source":str(original)})
    assert result["transcript"]=="Hello quiet world."
    assert Path(result["original"]).read_bytes()==original.read_bytes()
    pcm,sr=sf.read(result["reference"])
    assert sr==24000 and abs(len(pcm)/sr-2.4)<.001
    assert result["excerpt_start_seconds"] < .5 and result["excerpt_end_seconds"] > 2.35
    assert result["transcript_origin"].startswith("local")
    assert json.loads((Path(result["reference"]).parent/"reference.json").read_text())["decoded"]==result["decoded"]

def test_nonverbal_reference_has_no_invented_words(tmp_path,monkeypatch):
    speech_model(monkeypatch,False)
    source=tmp_path/"nonverbal.wav";fixture(source)
    result=prepare_reference(Job(tmp_path,"nonverbal",lambda *_:None),{"source":str(source)})
    assert result["transcript"]=="" and result["warnings"]
    assert sf.info(result["reference"]).duration==4

def test_reference_cancel_precedes_acquisition(tmp_path):
    job=Job(tmp_path,"cancel",lambda *_:None);job.cancel.set()
    with pytest.raises(Cancelled):prepare_reference(job,{"source":"https://example.test/audio.wav"})

def test_reference_corrupt_media_is_actionable(tmp_path):
    source=tmp_path/"corrupt.mp3";source.write_bytes(b"not media")
    with pytest.raises(Exception):prepare_reference(Job(tmp_path,"corrupt",lambda *_:None),{"source":str(source)})
    assert not (tmp_path/"data/references/prepared/corrupt/reference.wav").exists()

def test_direct_url_download_and_html_rejection(tmp_path,monkeypatch):
    import reference_import
    class Response(io.BytesIO):
        headers={"Content-Type":"audio/wav","Content-Length":"4"}
    monkeypatch.setattr(reference_import,"urlopen",lambda *_,**__:Response(b"wave"))
    path,url,title=acquire_source(Job(tmp_path,"url",lambda *_:None),"https://example.test/voice.wav",tmp_path/"download")
    assert path.read_bytes()==b"wave" and url.endswith("voice.wav")
    Response.headers={"Content-Type":"text/html"}
    with pytest.raises(ValueError,match="webpage"):
        acquire_source(Job(tmp_path,"url",lambda *_:None),"https://example.test/page",tmp_path/"html")
    assert not list((tmp_path/"html").glob("online-source*"))

def test_direct_url_size_limit_and_cancel_remove_partial_download(tmp_path,monkeypatch):
    import reference_import
    class Response(io.BytesIO):headers={"Content-Type":"audio/wav"}
    monkeypatch.setattr(reference_import,"urlopen",lambda *_,**__:Response(b"too large"))
    monkeypatch.setattr(reference_import,"MAX_DOWNLOAD",4)
    with pytest.raises(ValueError,match="512 MB"):
        acquire_source(Job(tmp_path,"url",lambda *_:None),"https://example.test/voice.wav",tmp_path/"download")
    assert not list((tmp_path/"download").glob("online-source*"))
    job=Job(tmp_path,"url",lambda *_:None);job.cancel.set()
    with pytest.raises(Cancelled):acquire_source(job,"https://example.test/voice.wav",tmp_path/"cancel")

def test_single_file_prepares_automatically_without_approving_training(tmp_path,monkeypatch):
    speech_model(monkeypatch)
    original=tmp_path/"clip.wav";fixture(original)
    job=Job(tmp_path,"import",lambda *_:None)
    result=import_sources(job,{"sources":[str(original)],"permission":"Import for review; permission pending"})
    prepared=prepare_dataset(job,{"dataset_id":result["dataset_id"],"include_unreviewed":True})
    manifest=json.loads(Path(prepared["manifest"]).read_text())
    assert not manifest["reviewed"] and not manifest["sources"][0]["approved"]
    assert all(not s["approved"] for s in manifest["segments"])
    assert manifest["segments"][0]["text"]=="Hello quiet world."
    assert "second distinct" in " ".join(manifest["preparation_report"]["notes"])
    manifest["sources"][0]["approved"]=True;Path(prepared["manifest"]).write_text(json.dumps(manifest))
    with pytest.raises(ValueError,match="validation"):
        prepare_dataset(job,{"dataset_id":result["dataset_id"]})
    # A later independent recording becomes validation without reassigning the first.
    second=tmp_path/"second.wav";fixture(second,.02)
    old=manifest["source_split_map"].copy()
    import_sources(job,{"sources":[str(second)],"permission":"Synthetic QA","dataset_id":result["dataset_id"]})
    prepare_dataset(job,{"dataset_id":result["dataset_id"],"include_unreviewed":True})
    updated=json.loads(Path(prepared["manifest"]).read_text())
    assert all(updated["source_split_map"][key]==value for key,value in old.items())
    assert set(updated["source_split_map"].values())=={"train","validation"}
    assert not updated["reviewed"]

def test_reference_selection_excludes_validation_and_rejected_clips():
    segments=[{"audio":"train-good","split":"train","text":"Good.","approved":True,"quality":{"reference_score":.8}},
              {"audio":"validation","split":"validation","text":"Held out.","approved":True,"quality":{"reference_score":1}},
              {"audio":"rejected","split":"train","text":"Rejected.","approved":False,"quality":{"reference_score":1}}]
    assert select_reference(segments,approved=True)["audio"]=="train-good"
    quiet=clip_quality({"clipped_samples":0,"native_sample_rate":24000,"peak_dbfs":-60},words(),4)
    loud=clip_quality({"clipped_samples":24000,"native_sample_rate":24000,"peak_dbfs":0},words(),4)
    assert quiet["reference_score"]>loud["reference_score"] and not quiet["flags"]

def test_training_schedule_is_finite_warms_up_and_decays():
    values=[learning_rate_scale(i,200) for i in range(201)]
    assert all(.0 < value <= 1 for value in values)
    assert values[0]<values[19] and values[200]<values[100]<values[20]
    assert learning_rate_scale(0,1)==1
