"""Reconstruct the prior source-detail blend on IDENTICAL model output for controlled A/B."""
import json
import sys
from pathlib import Path
import numpy as np
import soundfile as sf
sys.path.insert(0,str(Path(__file__).parents[1]/"workers"))
from common import Job,save_json
from media import compare
root=Path(__file__).parents[1].resolve();folder=root/"artifacts/stage2"
for mode in ("realism","fast"):
    state=json.loads((folder/f"{mode}-results.json").read_text("utf-8"));block=int(state["configuration"]["block_ms"]*48)
    source,_=sf.read(folder/f"{mode}-preprocessed.wav",dtype="float32");model,_=sf.read(folder/f"{mode}-model_output.wav",dtype="float32")
    # Prior code used index left, irrespective of SOLA's 0..20 ms shift.
    dry=np.concatenate((np.zeros(4800,np.float32),source))[:len(model)];legacy=model.copy();all_weights=[]
    for offset in range(0,len(model),block):
        x,y=dry[offset:offset+block],model[offset:offset+block];weights=[];step=960
        for start in range(0,len(x),step):
            frame=x[start:start+step];spectrum=np.abs(np.fft.rfft(frame*np.hanning(len(frame))))+1e-9
            flatness=np.exp(np.mean(np.log(spectrum)))/np.mean(spectrum)
            missing=float(np.clip(1-np.mean(y[start:start+len(frame)]**2)/max(np.mean(frame*frame),1e-12),0,1))
            weights.append(float(np.clip(flatness*3,0,1))*max(.3,missing)*.25)
        curve=np.interp(np.arange(len(x)),np.arange(len(weights))*step+step/2,weights).astype(np.float32)
        legacy[offset:offset+len(x)]=y*(1-curve)+x*curve;all_weights.extend(curve)
    baseline=folder/f"{mode}-legacy-detail.wav";sf.write(baseline,legacy,48000,subtype="FLOAT")
    result=compare(Job(root,"stage2-"+mode+"-ab",lambda *_:None),{"sources":[str(baseline),str(folder/f"{mode}-detail_output.wav")]})
    save_json(folder/f"{mode}-ab.json",{"comparison":result,"legacy_mean_detail_weight":float(np.mean(all_weights)),
        "new_mean_detail_weight":float(np.mean([s["detail_weight_mean"] for s in state["stage_metrics"]])),
        "comparison_scope":"Source-detail mixing on identical model output. Does not compare different model weights or prove perceptual quality.","human_listening_performed":False})
    print(mode+": "+result["report"])
