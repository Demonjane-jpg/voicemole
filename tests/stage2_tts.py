"""Real Qwen multi-reference generation on the same generic synthetic fixture."""
import json
import sys
from pathlib import Path
import numpy as np
sys.path.insert(0,str(Path(__file__).parents[1]/"workers"))
from common import Job,configure_hf,read_audio,save_json,cached_models_only
from tts_engine import TtsEngine
root=Path(__file__).parents[1].resolve();configure_hf(root)
paths=[str(root/"artifacts/fixtures/reference.wav"),str(root/"artifacts/stage2/second-synthetic-reference.wav")]
profile={"id":"stage2-synthetic","references":paths,"reference_metadata":[{"path":p,"review_status":"Reviewed","provenance":"Generic synthetic test fixture."} for p in paths],
    "conditioning_manifest":str(root/"data/conditioning/stage2-fast.json")}
text="First, this is a local speech test. Quiet breaths and sentence endings need room to finish. The first group ends with lantern.\n\nSecond, keep this voice steady while speaking. Each requested word should be present in the exported recording. This group ends with silver.\n\nFinally, leave space for a natural pause and a complete final word. No microphone was recorded for this test. The final word is willow."
job=Job(root,"stage2-tts",lambda _,d:print(d.get("text",d),flush=True))
with cached_models_only():result=TtsEngine(root).generate(job,{"profile":profile,"text":text})
audio,rate=read_audio(result["output"])
assert rate==24000 and np.isfinite(audio).all() and len(audio)>24000
save_json(root/"artifacts/stage2/tts-results.json",{"generation":result,"text":text,"hardware_listening_performed":False})
print(json.dumps(result,indent=2),flush=True)
