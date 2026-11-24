"""Actual held-out studio A/B with two immutable synthetic training versions."""
import json,sys
from pathlib import Path
import numpy as np
sys.path.insert(0,str(Path(__file__).parents[1]/"workers"))
from common import Job,configure_hf,save_json,cached_models_only,read_audio
from seed_engine import SeedEngine
from media import compare
from training_contract import load_training_dataset
root=Path(__file__).parents[1].resolve();configure_hf(root)
state=json.loads((root/"artifacts/stage2/training-results.json").read_text("utf-8"))
manifest,rows,reference=load_training_dataset(Path(state["import"]["manifest"]).parent)
version=state["resume-seed"];engine=SeedEngine(root);source=rows["validation"][0]["audio"]
baseline={"references":[reference["audio"]],"audio":{"source_detail_blend":.25,"noise_reduction":.08}}
candidate={**baseline,"conversion_checkpoint":version["checkpoint"],"conversion_config":version["config"]}
outputs=[]
with cached_models_only():
    for label,profile in [("baseline",baseline),("candidate",candidate)]:
        result=engine.convert(Job(root,"stage2-heldout-"+label,lambda _,d:print(d.get("text",d),flush=True)),{"source":source,"profile":profile})
        audio,rate=read_audio(result["output"])
        assert np.isfinite(audio).all() and len(audio)>rate
        outputs.append(result["output"])
matched=compare(Job(root,"stage2-heldout-ab",lambda *_:None),{"sources":outputs})
save_json(root/"artifacts/stage2/seed-evaluation.json",{"comparison":matched,"validation_source":source,"active_profile_changed":False,"listening_performed":False})
print("PASS: actual held-out baseline/candidate conversion and loudness-matched A/B; no profile was activated.")
