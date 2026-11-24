import argparse
import json
import sys
from pathlib import Path
sys.path.insert(0,str(Path(__file__).parents[1]/"workers"))
from common import Job,configure_hf,save_json
parser=argparse.ArgumentParser();parser.add_argument("--engine",choices=["seed","tts","small"],required=True)
parser.add_argument("--steps",type=int,default=1)
args=parser.parse_args();root=Path(__file__).parents[1].resolve();configure_hf(root)
paths=sorted((root/"data/datasets").glob("*/manifest.json"),key=lambda p:p.stat().st_mtime)
path=next(p for p in reversed(paths) if len(json.loads(p.read_text("utf-8")).get("segments",[]))>=2)
manifest=json.loads(path.read_text("utf-8"))
assert all("synthetic test" in s["permission"].lower() for s in manifest["sources"])
for segment in manifest["segments"]:segment["approved"]=True
manifest["reviewed"]=True;save_json(path,manifest)
for split in ["train","validation"]:
    lines=[{"audio":s["audio"],"text":s["text"],"ref_audio":s["ref_audio"]} for s in manifest["segments"] if s["split"]==split]
    (path.parent/(split+".jsonl")).write_text("\n".join(json.dumps(x) for x in lines)+"\n","utf-8")
job=Job(root,"training-smoke-"+args.engine,lambda e,d:print(d.get("text",""),flush=True))
if args.engine=="seed":
    from seed_engine import SeedEngine
    result=SeedEngine(root).train(job,{"dataset_id":manifest["id"],"steps":args.steps})
else:
    from tts_engine import TtsEngine
    result=TtsEngine(root).train(job,{"dataset_id":manifest["id"],"steps":args.steps,"small":args.engine=="small"})
save_json(root/"artifacts/tests"/(args.engine+"-training.json"),result)
print(json.dumps(result,indent=2),flush=True)
