"""Reload the latest synthetic training export and check real GPU speech generation."""
import argparse
import json
import sys
from pathlib import Path
import numpy as np
sys.path.insert(0,str(Path(__file__).parents[1]/"workers"))
from common import Job,configure_hf,read_audio,save_json
from tts_engine import TtsEngine

parser=argparse.ArgumentParser()
parser.add_argument("--small",action="store_true")
args=parser.parse_args()
root=Path(__file__).parents[1].resolve();configure_hf(root)
name="small" if args.small else "tts"
version=json.loads((root/"artifacts/tests"/(name+"-training.json")).read_text("utf-8"))
profile={"tts_checkpoint":version["checkpoint"],"tts_adapter":version["adapter"],
    "references":[version["reference"]],"reference_transcript":version["reference_transcript"]}
job=Job(root,"trained-reload-"+name,lambda event,data:print(data.get("text",""),flush=True))
result=TtsEngine(root).generate(job,{"profile":profile,"text":"A complete checkpoint keeps this voice ready for another sentence."})
audio,sr=read_audio(result["output"])
assert sr==24000 and len(audio)>sr and np.isfinite(audio).all()
save_json(root/"artifacts/tests"/(name+"-reload.json"),result)
print(json.dumps(result,indent=2),flush=True)
