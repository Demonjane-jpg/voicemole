"""CPU evidence for DSP, review gates and bounded/private live analysis. Not listening tests."""
import base64
import hashlib
import json
import sys
from pathlib import Path
import numpy as np
import pytest
import soundfile as sf
sys.path.insert(0,str(Path(__file__).parents[1]/"workers"))
from audio import StreamingNoiseReducer,StreamingDetailMixer
from voice_analysis import features,AnalysisEngine,decode_snapshot
from conditioning import build_conditioning,load_conditioning
from common import Job


def tone(hz=220,seconds=3):return (.08*np.sin(2*np.pi*hz*np.arange(int(48000*seconds))/48000)).astype(np.float32)
def encode(x):return base64.b64encode(np.asarray(x,dtype="<f4").tobytes()).decode()


def test_detail_mixer_does_not_double_voiced_source():
    source=tone();converted=tone(330)*.5
    result=StreamingDetailMixer(1).process(source,converted)
    assert np.max(np.abs(result[4800:]-converted[4800:]))<1e-5


def test_missing_noise_like_breaths_are_retained_with_smooth_weights():
    source=np.random.default_rng(29).normal(0,.005,48000).astype(np.float32)
    mixer=StreamingDetailMixer(.6);result=mixer.process(source,np.zeros_like(source))
    assert np.sqrt(np.mean(result[4800:]**2))>.001
    assert np.max(np.abs(np.diff(mixer.last_weights)))<.001


def test_noise_reduction_is_callback_boundary_invariant():
    x=np.concatenate((tone(),np.full(1337,.0003,np.float32)))
    whole=StreamingNoiseReducer(.5).process(x)
    reducer=StreamingNoiseReducer(.5)
    chunks=np.concatenate([reducer.process(x[i:i+137]) for i in range(0,len(x),137)])
    np.testing.assert_allclose(whole,chunks,atol=1e-7)
    assert chunks[-1]>.0002


def test_detail_mixer_state_is_continuous_at_model_block_boundaries():
    x=np.random.default_rng(11).normal(0,.01,48000).astype(np.float32)
    whole=StreamingDetailMixer(.5).process(x,np.zeros_like(x))
    mixer=StreamingDetailMixer(.5)
    streamed=np.concatenate([mixer.process(x[i:i+11520],np.zeros_like(x[i:i+11520])) for i in range(0,len(x),11520)])
    np.testing.assert_allclose(whole,streamed,atol=1e-7)


def test_measured_pitch_and_whisper_uncertainty():
    f=features(tone(220))
    assert abs(f["pitch_median_hz"]-220)<4 and f["pitch_confident_frames"]>5
    assert features(np.zeros(48000,np.float32))["pitch_median_hz"] is None


def fixture_profile(tmp_path):
    entries=[]
    for number,hz in enumerate((220,230)):
        path=tmp_path/f"ref{number}.wav";sf.write(path,tone(hz),48000,subtype="FLOAT")
        entries.append({"id":str(number),"path":str(path),"sha256":hashlib.sha256(path.read_bytes()).hexdigest(),"review_status":"Reviewed","provenance":"Generated tone fixture, not human voice."})
    return {"id":"qa","references":[e["path"] for e in entries],"reference_metadata":entries}


def analyze(tmp_path,profile):
    engine=AnalysisEngine(tmp_path)
    # DSP-only test: real speaker embeddings are covered by the separate GPU/CPU model check.
    engine.embedding=lambda *_:None
    report=engine.references(Job(tmp_path,"analysis",lambda *_:None),{"profile":profile})
    return engine,report


def test_multi_reference_measurements_and_reviewed_conditioning(tmp_path):
    profile=fixture_profile(tmp_path);engine,report=analyze(tmp_path,profile)
    assert report["coverage"]["recordings"]==2 and all(r["measurements"]["pitch_median_hz"] for r in report["references"])
    state=build_conditioning(Job(tmp_path,"condition",lambda *_:None),{"profile":profile,"analysis":report})
    profile["conditioning_manifest"]=state["conditioning_manifest"]
    entries=load_conditioning(profile)
    assert len(entries)==2 and sum(e["weight"] for e in entries)==pytest.approx(1) and not state["model_trained"]
    profile["reference_metadata"][0]["review_status"]="Needs review"
    with pytest.raises(ValueError,match="revoked"):load_conditioning(profile)


def test_conditioning_rejects_changed_files_and_unreviewed_sources(tmp_path):
    profile=fixture_profile(tmp_path);_,report=analyze(tmp_path,profile)
    profile["reference_metadata"]=[]
    with pytest.raises(ValueError,match="Review usable"):build_conditioning(Job(tmp_path,"bad",lambda *_:None),{"profile":profile,"analysis":report})
    profile=fixture_profile(tmp_path)
    Path(profile["references"][0]).write_bytes(b"changed")
    with pytest.raises(ValueError,match="changed"):build_conditioning(Job(tmp_path,"stale",lambda *_:None),{"profile":profile,"analysis":report})


def test_live_accuracy_is_feedback_only_and_never_saves_audio(tmp_path):
    engine=AnalysisEngine(tmp_path);engine.target=features(tone());engine.embedding=lambda *_:None
    args={"source":encode(tone()),"converted":encode(tone(230))}
    result=engine.live(Job(tmp_path,"live",lambda *_:None),args)
    assert result["feedback_only"] and result["audio_saved"] is False and not list(tmp_path.iterdir())
    assert result["pitch_difference_semitones"]>0
    result=engine.live(Job(tmp_path,"quiet",lambda *_:None),{"source":encode(tone()),"converted":encode(np.zeros(144000,np.float32))})
    assert result["uncertain"] and result["speaker_similarity_estimate"] is None


def test_snapshot_budget_and_nonfinite_validation():
    with pytest.raises(ValueError,match="bounded"):decode_snapshot("A"*1100001)
    with pytest.raises(ValueError,match="invalid audio"):decode_snapshot(encode([float("nan")]))


def test_source_balanced_training_does_not_overweight_long_recording():
    from training_schedule import source_balanced_weights
    rows=[{"source_id":"many","quality_weight":.9} for _ in range(12)]+[{"source_id":"one","quality_weight":.2}]
    weights=source_balanced_weights(rows)
    assert sum(weights[:12])==pytest.approx(weights[12]) and all(w>0 for w in weights)


def test_long_tts_sections_preserve_all_words():
    from tts_engine import speech_chunks
    text=" ".join(f"Word{n}." for n in range(900))
    sections=speech_chunks(text)
    assert all(len(s)<=600 for s in sections) and " ".join(sections).split()==text.split()


def test_base_checkpoint_uses_cloning_api_and_rejects_invalid_output(tmp_path):
    from tts_engine import TtsEngine
    profile=fixture_profile(tmp_path);profile["tts_checkpoint"]="local-base-checkpoint"
    calls=[]
    class Base:
        model=type("Config",(),{"tts_model_type":"base"})()
        def create_voice_clone_prompt(self,**args):return ["base prompt"]
        def generate_voice_clone(self,**args):calls.append(args["text"]);return [tone(seconds=1)],24000
    engine=TtsEngine(tmp_path);engine.model=Base();engine.load=lambda *_:None
    result=engine.generate(Job(tmp_path,"base",lambda *_:None),{"profile":profile,"text":"A Base checkpoint still clones."})
    assert calls==["A Base checkpoint still clones."] and Path(result["output"]).is_file()
    engine.model.generate_voice_clone=lambda **_:([np.array([np.nan],np.float32)],24000)
    with pytest.raises(RuntimeError,match="invalid samples"):engine.generate(Job(tmp_path,"invalid-output",lambda *_:None),{"profile":profile,"text":"No broken export."})
    assert not (tmp_path/"data/exports/tts-invalid-output.wav").exists()


def test_accuracy_worker_does_not_persist_live_job_audio_or_metrics(tmp_path):
    from worker import Worker
    replies=[];worker=Worker(tmp_path,"analysis",replies.append)
    engine=AnalysisEngine(tmp_path);engine.target=features(tone());engine.embedding=lambda *_:None;worker.model=engine
    worker.execute(Job(tmp_path,"private",lambda *_:None),"live_accuracy",{"source":encode(tone()),"converted":encode(tone())})
    worker.executor.shutdown(wait=True)
    assert "result" in replies[-1] and not list(tmp_path.rglob("*.json")) and not list(tmp_path.rglob("*.wav"))


def test_offline_training_resolves_legacy_cached_weights_without_network(tmp_path):
    from model_sources import cached_file
    repo="example/legacy-model";base=tmp_path/".runtime/upstream/seed-vc/checkpoints/models--example--legacy-model"
    (base/"refs").mkdir(parents=True);(base/"refs/main").write_text("a"*40)
    weight=base/"snapshots"/("a"*40)/"model.bin";weight.parent.mkdir(parents=True);weight.write_bytes(b"fixture")
    assert cached_file(tmp_path,repo,"model.bin")==str(weight)
    with pytest.raises(ValueError,match="missing"):cached_file(tmp_path,repo,"missing.bin")


def test_explicit_seed_download_includes_all_training_dependencies(tmp_path,monkeypatch):
    import huggingface_hub
    from types import SimpleNamespace
    from download_models import download
    (tmp_path/".runtime").mkdir();requests=[]
    monkeypatch.setattr(huggingface_hub,"HfApi",lambda:SimpleNamespace(model_info=lambda _:SimpleNamespace(sha="a"*40)))
    monkeypatch.setattr(huggingface_hub,"snapshot_download",lambda repo,**args:requests.append((repo,args.get("allow_patterns"))) or str(tmp_path))
    download(Job(tmp_path,"download-contract",lambda *_:None),"seed")
    assert "se_db.pt" in next(patterns for repo,patterns in requests if repo=="Plachta/Seed-VC")
    assert next(patterns for repo,patterns in requests if repo=="myshell-ai/OpenVoiceV2")==["converter/checkpoint.pth","converter/config.json"]
