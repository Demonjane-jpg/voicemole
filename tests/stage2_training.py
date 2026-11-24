"""Isolated synthetic import/train/resume test. Never selects a user's dataset."""
import argparse
import json
import sys
import uuid
from pathlib import Path
sys.path.insert(0,str(Path(__file__).parents[1]/"workers"))
from common import Job,configure_hf,save_json
parser=argparse.ArgumentParser();parser.add_argument("phase",choices=["prepare","seed","resume-seed","tts","resume-tts","reload-tts"]);args=parser.parse_args()
root=Path(__file__).parents[1].resolve();configure_hf(root);report=root/"artifacts/stage2/training-results.json"
job=Job(root,"stage2-training-"+uuid.uuid4().hex,lambda _,d:print(d.get("text",d),flush=True))
if args.phase=="prepare":
    from media import import_sources,prepare_dataset,approve_dataset
    result=import_sources(job,{"sources":[str(root/"artifacts/fixtures/reference.wav"),str(root/"artifacts/fixtures/second.wav")],"permission":"Synthetic test: generic locally generated speech fixtures, no microphone audio."})
    prepared=prepare_dataset(job,{"dataset_id":result["dataset_id"],"include_unreviewed":True})
    approve_dataset(job,{"dataset_id":result["dataset_id"],"sources_only":True});approve_dataset(job,{"dataset_id":result["dataset_id"]})
    state={"dataset_id":result["dataset_id"],"import":result,"preparation":prepared}
else:
    state=json.loads(report.read_text("utf-8"))
    manifest=json.loads(Path(state["import"]["manifest"]).read_text("utf-8"))
    assert all(s["permission"].startswith("Synthetic test:") for s in manifest["sources"])
    if args.phase in {"seed","resume-seed"}:
        from seed_engine import SeedEngine
        result=SeedEngine(root).train(job,{"dataset_id":state["dataset_id"],"steps":2 if args.phase=="resume-seed" else 1})
    elif args.phase=="reload-tts":
        from tts_engine import TtsEngine
        version=state["resume-tts"]
        result=TtsEngine(root).generate(job,{"profile":{"references":[version["reference"]],"reference_transcript":version["reference_transcript"],"tts_checkpoint":version["checkpoint"],"tts_adapter":version["adapter"]},"text":"A trained voice keeps the final word complete."})
        import soundfile as sf,numpy as np
        audio,rate=sf.read(result["output"]);assert rate==24000 and len(audio)>rate and np.isfinite(audio).all()
    else:
        from tts_engine import TtsEngine
        result=TtsEngine(root).train(job,{"dataset_id":state["dataset_id"],"steps":2 if args.phase=="resume-tts" else 1})
    state[args.phase]=result
save_json(report,state);print("PASS: isolated synthetic "+args.phase,flush=True)
