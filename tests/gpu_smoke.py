"""Real inference and training checks using a generic Windows TTS test fixture, never a user's mic."""
import argparse
import json
import os
import sys
from pathlib import Path
import numpy as np
import soundfile as sf
sys.path.insert(0,str(Path(__file__).parents[1]/"workers"))
from common import Job,configure_hf,read_audio,save_json

parser=argparse.ArgumentParser()
parser.add_argument("--engine",choices=["seed","tts","adapter"],required=True)
options=parser.parse_args()
root=Path(__file__).parents[1].resolve();configure_hf(root)
job=Job(root,"gpu-"+options.engine,lambda event,data:print(data.get("text",data),flush=True))
reference=str(root/"artifacts/fixtures/reference.wav")
profile={"references":[reference],"reference_transcript":"This is a local voice test. The quiet ending should finish naturally. A clear sentence leaves enough space for a breath.","audio":{"source_detail_blend":.25,"noise_reduction":.08}}
if options.engine=="seed":
    from seed_engine import SeedEngine
    engine=SeedEngine(root)
    result=engine.convert(job,{"profile":profile,"source":reference})
    audio,sr=read_audio(result["output"])
    assert np.isfinite(audio).all() and len(audio)>sr
    state=engine.start_stream(job,{"profile":profile})
    source,_=read_audio(reference,48000)
    times=[];parts=[]
    for start in range(0,min(len(source),48000*4),engine.block):
        chunk=source[start:start+engine.block]
        output,elapsed=engine.process_stream(np.pad(chunk,(0,engine.block-len(chunk))))
        assert len(output)==engine.block and np.isfinite(output).all()
        parts.append(output);times.append(elapsed)
    sf.write(root/"artifacts/tests/stream-preview.wav",np.concatenate(parts),48000)
    result["stream_inference_ms"]=times
    result["stream_p95_ms"]=float(np.percentile(times,95))
    result["sustainable"]=result["stream_p95_ms"]<320
elif options.engine=="tts":
    from tts_engine import TtsEngine
    engine=TtsEngine(root)
    result=engine.generate(job,{"profile":profile,"text":"The last word should finish naturally. This speech was generated locally."})
    audio,sr=read_audio(result["output"])
    assert np.isfinite(audio).all() and len(audio)>sr
else:
    from tts_engine import TtsEngine
    engine=TtsEngine(root)
    result=engine.adapter_smoke(job,{"source":reference,"text":profile["reference_transcript"]})
save_json(root/"artifacts/tests"/(options.engine+"-gpu.json"),result)
print(json.dumps(result,indent=2),flush=True)
