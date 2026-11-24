"""Real cached-model diagnostics on a generic synthetic fixture; never captures a microphone."""
import argparse
import json
import sys
import time
from pathlib import Path
import numpy as np
import soundfile as sf
sys.path.insert(0,str(Path(__file__).parents[1]/"workers"))
from common import Job,configure_hf,cached_models_only,read_audio,save_json,limit_audio
from voice_analysis import AnalysisEngine
from conditioning import build_conditioning

parser=argparse.ArgumentParser();parser.add_argument("--fast",action="store_true");parser.add_argument("--steps",type=int,default=4);parser.add_argument("--block",type=int,default=240);options=parser.parse_args()
root=Path(__file__).parents[1].resolve();configure_hf(root)
folder=root/"artifacts/stage2";folder.mkdir(exist_ok=True)
job=Job(root,"stage2-fast" if options.fast else "stage2-realism",lambda _,d:print(d.get("text",d),flush=True))
fixture=root/"artifacts/fixtures/reference.wav";source,_=read_audio(fixture,48000)
second=folder/"second-synthetic-reference.wav"
if not second.exists():sf.write(second,source[len(source)//2:],48000,subtype="FLOAT")
profile={"id":"stage2-synthetic","references":[str(fixture),str(second)],"reference_transcript":"This is a local voice test. The quiet ending should finish naturally. A clear sentence leaves enough space for a breath.",
    "reference_metadata":[{"id":str(i),"path":str(p),"provenance":"Generic synthetic test fixture, no microphone capture.","review_status":"Reviewed"} for i,p in enumerate([fixture,second])],
    "audio":{"noise_reduction":.08,"source_detail_blend":.25}}
analysis=AnalysisEngine(root)
report=analysis.references(job,{"profile":profile,"save_report":False})
save_json(folder/"reference-measurements.json",report)
# Both files are known cuts from the same generic synthetic fixture. This is an
# explicit test-fixture override, not permission to bypass review for user audio.
condition=build_conditioning(job,{"profile":profile,"analysis":report,"allow_flagged":True});profile["conditioning_manifest"]=condition["conditioning_manifest"]
from seed_engine import SeedEngine
engine=SeedEngine(root)
with cached_models_only():state=engine.start_stream(job,{"profile":profile,"fast":options.fast,"block_ms":options.block,"diffusion_steps":options.steps,"capture_stages":True})
parts={key:[] for key in ["input","preprocessed","aligned_source","model_output","detail_output"]};timings=[];metrics=[]
captured=source[:min(len(source),48000*5)]
delay=engine.cross+engine.search+engine.right
pending=np.concatenate([captured,np.zeros(delay+engine.block,np.float32)])
wanted=len(captured)+delay;sent=0
for start in range(0,len(pending),engine.block):
    output,ms=engine.process_stream(np.pad(pending[start:start+engine.block],(0,max(0,start+engine.block-len(pending)))))
    take=min(len(output),wanted-sent)
    for key in parts:parts[key].append(engine.last_stages[key][:take])
    timings.append(ms);metrics.append(engine.stage_metrics);sent+=take
    if sent>=wanted:break
assert sent==wanted
prefix="fast" if options.fast else "realism"
for key,values in parts.items():
    audio=np.concatenate(values);assert np.isfinite(audio).all();sf.write(folder/f"{prefix}-{key}.wav",audio,48000,subtype="FLOAT")
final=limit_audio(np.concatenate(parts["detail_output"]))
sf.write(folder/f"{prefix}-limited.wav",final,48000,subtype="PCM_24")
# CPU analyzer measures completed snapshots while model timing is measured separately.
source_pair=np.concatenate(parts["aligned_source"])[-144000:];converted_pair=final[-len(source_pair):]
import base64
encode=lambda a:base64.b64encode(a.astype("<f4").tobytes()).decode()
began=time.perf_counter();feedback=analysis.live(job,{"source":encode(source_pair),"converted":encode(converted_pair)});cpu_ms=(time.perf_counter()-began)*1000
result={"configuration":state,"inference_ms":timings,"inference_p95_ms":float(np.percentile(timings,95)),"sustainable":float(np.percentile(timings,95))<state["block_ms"],
    "stage_metrics":metrics,"analysis_cpu_ms":cpu_ms,"feedback":feedback,"captured_frames":len(captured),"output_frames":sent,
    "end_to_end_latency_ms":None,"hardware_audio_tested":False,"perceptual_listening_performed":False,
    "note":"Real Seed-VC inference and CPU CAMPPlus measurements on a synthetic speech fixture. WAVs are stage diagnostics, not a perceptual quality score."}
save_json(folder/f"{prefix}-results.json",result)
print(json.dumps({k:v for k,v in result.items() if k not in {"feedback","stage_metrics","inference_ms"}},indent=2),flush=True)
