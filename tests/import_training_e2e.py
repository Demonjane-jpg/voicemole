"""Explicit synthetic integration; does not read or modify the personal voice library."""
import argparse,json,sys,uuid
from pathlib import Path
sys.path.insert(0,str(Path(__file__).parents[1]/"workers"))
from common import Job,save_json,configure_hf

root=Path(__file__).parents[1]
configure_hf(root)  # Match the worker bootstrap before importing model/HF libraries.
report=root/"artifacts/import-training-e2e/report.json"
parser=argparse.ArgumentParser();parser.add_argument("stage",choices=["prepare","train","resume","generate"]);args=parser.parse_args()
def emit(event,data): print(data.get("text",event),flush=True)
job=Job(root,"pipeline-"+uuid.uuid4().hex,emit)
if args.stage=="prepare":
    from media import import_sources,prepare_dataset,approve_dataset
    sources=[root/"artifacts/fixtures/reference.wav",root/"artifacts/fixtures/second.wav"]
    result=import_sources(job,{"sources":[str(s) for s in sources],"permission":"Generic locally generated speech integration fixtures"})
    assert result["source_count"]==2 and not result["failures"]
    prepared=prepare_dataset(job,{"dataset_id":result["dataset_id"],"include_unreviewed":True})
    approve_dataset(job,{"dataset_id":result["dataset_id"],"sources_only":True})
    approve_dataset(job,{"dataset_id":result["dataset_id"]})
    manifest=Path(result["manifest"]);before=manifest.read_bytes()
    cached=prepare_dataset(job,{"dataset_id":result["dataset_id"],"include_unreviewed":True})
    assert cached["cached"] and manifest.read_bytes()==before
    data={"dataset_id":result["dataset_id"],"import":result,"preparation":prepared,"cached_review_retained":True}
else:
    data=json.loads(report.read_text("utf-8"))
    from tts_engine import TtsEngine
    engine=TtsEngine(root)
    if args.stage in {"train","resume"}:
        data[args.stage]=engine.train(job,{"dataset_id":data["dataset_id"],"steps":1 if args.stage=="train" else 2})
        assert Path(data[args.stage]["adapter"],"adapter.safetensors").is_file()
    else:
        result=data["resume"]
        generated=engine.generate(job,{"profile":{"references":[result["reference"]],"reference_transcript":result["reference_transcript"],"tts_adapter":result["adapter"]},"text":"A clear sentence should finish naturally."})
        import numpy as np,soundfile as sf
        audio,rate=sf.read(generated["output"])
        assert len(audio)>rate and np.isfinite(audio).all() and np.max(np.abs(audio))<1
        data["generation"]=generated
save_json(report,data)
print("PASS: synthetic end-to-end "+args.stage,flush=True)
