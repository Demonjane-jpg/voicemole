import json
import sys
from pathlib import Path
import numpy as np
import pytest
import soundfile as sf
from scipy.signal import resample_poly
sys.path.insert(0,str(Path(__file__).parents[1]/"workers"))
from common import source_split,limit_audio,Job,Cancelled,sync_training_audio,tts_checkpoint,publish_tts_checkpoint
from audio import TimelineOverlap,preserve_details
from media import analyze,import_sources,prepare_dataset,measure_latency,compare


def test_split_never_leaks_a_source():
    split=source_split(["recording-a","recording-b","recording-a","recording-c"])
    assert set(split.values())=={"train","validation"}
    assert len(split)==3
    with pytest.raises(ValueError):source_split(["one-recording"])


def test_overlap_flush_keeps_the_last_sound():
    assembler=TimelineOverlap(20)
    first=np.arange(100,dtype=np.float32)
    second=np.arange(80,180,dtype=np.float32)
    output=np.concatenate([assembler.push(first),assembler.push(second),assembler.flush()])
    np.testing.assert_allclose(output,np.arange(180,dtype=np.float32),atol=1e-5)
    assert len(assembler.flush())==0


def test_breath_details_survive_a_missing_conversion():
    rng=np.random.default_rng(7)
    breath=rng.normal(0,.01,4800).astype(np.float32)
    result=preserve_details(breath,np.zeros_like(breath),.6)
    assert np.sqrt(np.mean(result**2))>.003
    assert np.all(np.isfinite(result))
    np.testing.assert_array_equal(preserve_details(breath,np.zeros_like(breath),0),np.zeros_like(breath))


def test_offline_limiter_checks_intersample_peaks():
    audio=(2*np.sin(np.arange(10000)*2.39)).astype(np.float32)
    result=limit_audio(audio)
    assert np.max(np.abs(resample_poly(result,4,1)))<=10**(-1/20)
    assert len(result)==len(audio)


def test_native_limiter_against_independent_oversampling():
    path=Path(__file__).parents[1]/"artifacts/tests/limiter.f32"
    if not path.exists():pytest.skip("Run the C# self-test first")
    result=np.fromfile(path,dtype="<f4")
    peak=float(np.max(np.abs(resample_poly(result,4,1))))
    assert peak<=10**(-1/20)*1.005, f"true peak {20*np.log10(peak):.3f} dBTP"


def test_analysis_flags_input_clipping(tmp_path):
    audio=np.zeros(16000,dtype=np.float32);audio[10]=1
    path=tmp_path/"clipped.wav";sf.write(path,audio,16000,subtype="FLOAT")
    result=analyze(path)
    assert result["clipped_samples"]==1
    assert result["warnings"]


def test_review_guard_precedes_model_loading(tmp_path):
    folder=tmp_path/"data/datasets/abcd";folder.mkdir(parents=True)
    (folder/"manifest.json").write_text(json.dumps({"id":"abcd","sources":[],"segments":[],"reviewed":False}))
    with pytest.raises(ValueError,match="Import a recording"):
        prepare_dataset(Job(tmp_path,"test",lambda *_:None),{"dataset_id":"abcd"})


def test_cancellation_has_no_side_effect(tmp_path):
    job=Job(tmp_path,"test",lambda *_:None);job.cancel.set()
    with pytest.raises(Cancelled):job.progress("Must not run")


def test_latency_measurement_recovers_known_delay(tmp_path):
    rng=np.random.default_rng(5)
    source=rng.normal(0,.05,8000).astype(np.float32)
    capture=np.pad(source,(1600,0))
    sf.write(tmp_path/"source.wav",source,16000,subtype="FLOAT")
    sf.write(tmp_path/"capture.wav",capture,16000,subtype="FLOAT")
    result=measure_latency(Job(tmp_path,"test",lambda *_:None),{"source":str(tmp_path/"source.wav"),"captured":str(tmp_path/"capture.wav")})
    assert abs(result["measured_delay_ms"]-100)<.1


def test_sources_keep_original_and_deduplicate(tmp_path):
    source=tmp_path/"original.wav"
    sf.write(source,np.sin(np.arange(16000)*.03)*.1,16000)
    job=Job(tmp_path,"test",lambda *_:None)
    result=import_sources(job,{"sources":[str(source),str(source)],"permission":"Original test recording"})
    assert result["source_count"]==1
    manifest=json.loads(Path(result["manifest"]).read_text("utf-8"))
    assert not manifest["reviewed"]
    assert Path(manifest["sources"][0]["original"]).read_bytes()==source.read_bytes()


def test_rejected_training_copies_do_not_survive_resume(tmp_path):
    original=tmp_path/"approved.wav";original.write_bytes(b"original recording")
    rejected=tmp_path/"rejected.wav";rejected.write_bytes(b"retained original")
    generated=tmp_path/"training/audio";generated.mkdir(parents=True)
    (generated/rejected.name).write_bytes(rejected.read_bytes())
    sync_training_audio(generated,[{"audio":str(original),"split":"train","approved":True},
        {"audio":str(rejected),"split":"train","approved":False}])
    assert {p.name for p in generated.iterdir()}=={original.name}
    assert original.read_bytes()==b"original recording" and rejected.read_bytes()==b"retained original"


def test_comparison_keeps_equal_loudness_and_duplicate_names(tmp_path):
    a=tmp_path/"a";b=tmp_path/"b";a.mkdir();b.mkdir()
    smooth=(np.sin(np.arange(48000)*.043)*.2).astype(np.float32)
    peaky=np.zeros(48000,dtype=np.float32);peaky[1000:1020]=.9
    sf.write(a/"same.wav",smooth,48000,subtype="FLOAT");sf.write(b/"same.wav",peaky,48000,subtype="FLOAT")
    report=compare(Job(tmp_path,"compare",lambda *_:None),{"sources":[str(a/"same.wav"),str(b/"same.wav")]})
    paths=[s["matched"] for s in report["samples"]]
    assert len(set(paths))==2
    waves=[sf.read(p)[0] for p in paths]
    rms=[np.sqrt(np.mean(w**2)) for w in waves]
    assert abs(rms[0]-rms[1])<1e-6
    assert all(np.max(np.abs(resample_poly(w,4,1)))<=10**(-1/20) for w in waves)


def test_interrupted_tts_checkpoint_cannot_replace_complete_generation(tmp_path):
    output=tmp_path/"training";generations=output/"checkpoints";generations.mkdir(parents=True)
    first=generations/"step-1";first.mkdir();(first/"training.pt").write_bytes(b"first state")
    publish_tts_checkpoint(output,first)
    interrupted=generations/"step-2-partial";interrupted.mkdir();(interrupted/"weights.tmp").write_bytes(b"incomplete")
    assert tts_checkpoint(output)==first.resolve()
    second=generations/"step-2";second.mkdir();(second/"training.pt").write_bytes(b"second state")
    publish_tts_checkpoint(output,second)
    assert tts_checkpoint(output)==second.resolve() and first.exists()
    third=generations/"step-3";third.mkdir();publish_tts_checkpoint(output,third)
    assert not first.exists() and second.exists() and interrupted.exists()


def test_empty_import_fails_before_creating_a_dataset(tmp_path):
    with pytest.raises(ValueError,match="Choose recordings"):
        import_sources(Job(tmp_path,"empty",lambda *_:None),{"sources":["  "],"permission":"Synthetic test"})
    assert not (tmp_path/"data/datasets").exists()


def test_tts_invalid_markers_fail_before_model_load(tmp_path):
    from tts_engine import TtsEngine
    engine=TtsEngine(tmp_path)
    def forbidden_load(*_):raise AssertionError("GPU model loaded before validation")
    engine.load=forbidden_load
    for text,message in [("{{breath:bad}}","form"),("{{breath:9}}","missing")]:
        with pytest.raises(ValueError,match=message):
            engine.generate(Job(tmp_path,"invalid",lambda *_:None),{"profile":{},"text":text})


def test_tts_breath_markers_are_never_spoken_and_paragraph_gaps_survive(tmp_path):
    from tts_engine import TtsEngine
    breath=tmp_path/"breath.wav";sf.write(breath,np.full(2400,.03,dtype=np.float32),24000)
    spoken=[]
    class Model:
        model=type("Config",(),{"tts_model_type":"custom_voice"})()
        def get_supported_speakers(self):return ["voicemole"]
        def generate_custom_voice(self,**args):
            spoken.append(args["text"])
            audio=np.full(1200,.02,dtype=np.float32);audio[-1]=.07
            return [audio],24000
    engine=TtsEngine(tmp_path);engine.model=Model();engine.load=lambda *_:None
    result=engine.generate(Job(tmp_path,"breaths",lambda *_:None),{"profile":{"tts_checkpoint":"UI fixture","breath_clips":[str(breath)]},"text":"One.\n\nTwo. {{breath:0}} Three."})
    audio,sr=sf.read(result["output"])
    assert spoken==["One.","Two.","Three."] and sr==24000
    assert len(audio)==3*1200+6000+2400 and abs(audio[-1]-.07)<1e-6


def test_research_keeps_sources_when_cache_and_model_response_are_corrupt(tmp_path,monkeypatch):
    import hashlib
    import ddgs
    import research as module
    cache=tmp_path/"data/research/cache";cache.mkdir(parents=True)
    key=hashlib.sha256(b"Audit voice\n4").hexdigest()
    (cache/(key+".json")).write_text("{damaged")
    class Search:
        def __init__(self,**_):pass
        def text(self,*_,**__):return [{"title":"Reference","href":"https://example.com/reference","body":"Description only"}]
    monkeypatch.setattr(ddgs,"DDGS",Search)
    class Response:
        def raise_for_status(self):pass
        def json(self):return {"choices":[]}
    monkeypatch.setattr(module.requests,"post",lambda *_,**__:Response())
    result=module.research(Job(tmp_path,"research",lambda *_:None),{"description":"Audit voice","limit":4,"links":[],"local_references":[]})
    assert len(result["results"]["sources"])==1 and result["results"]["inferred_description"] is None
    assert len(result["results"]["incomplete"])==2 and Path(result["report"]).exists()
