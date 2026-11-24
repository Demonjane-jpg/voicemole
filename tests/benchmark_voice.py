"""Frozen-profile, actual-model stage evidence. No microphone, activation, training or listening."""
import argparse,copy,json,sys,time,subprocess,hashlib
from pathlib import Path
import numpy as np
import soundfile as sf
sys.path.insert(0,str(Path(__file__).parents[1]/"workers"))
from common import Job,configure_hf,cached_models_only,read_audio,save_json
from reference_scan import digest
from audio import StreamingDetailMixer
from voice_analysis import features

def main():
    parser=argparse.ArgumentParser();parser.add_argument('--profile-id',required=True);parser.add_argument('--source',required=True);parser.add_argument('--fast',action='store_true');parser.add_argument('--seconds',type=float,default=8);parser.add_argument('--output',required=True);options=parser.parse_args()
    root=Path(__file__).parents[1].resolve();configure_hf(root);folder=Path(options.output).resolve();folder.mkdir(parents=True,exist_ok=True)
    profiles=json.loads((root/'data/voices.json').read_text('utf-8-sig'));profile=copy.deepcopy(next(p for p in profiles if p['id']==options.profile_id))
    source=Path(options.source).resolve();profile['versions']=[];profile['training_runs']=[]
    save_json(folder/'profile-snapshot.json',profile)
    metadata={'profile_id':profile['id'],'source':str(source),'source_sha256':digest(source),'reference_hashes':{p:digest(p) for p in profile['references']},'checkpoint_hashes':{k:digest(v) if Path(v).is_file() else None for k,v in profile.items() if k.endswith('checkpoint') and v},'source_native_rate':sf.info(source).samplerate,'hardware_audio_tested':False,'perceptual_listening_performed':False,'active_model_changed':False}
    audio,_=read_audio(source,48000);audio=audio[:int(options.seconds*48000)];sf.write(folder/'source.wav',audio,48000,subtype='FLOAT')
    gained=audio*10**(profile.get('audio',{}).get('input_gain_db',0)/20);sf.write(folder/'resampled-gained.wav',gained,48000,subtype='FLOAT')
    from seed_engine import SeedEngine
    import torch
    torch.manual_seed(712);np.random.seed(712)
    engine=SeedEngine(root);job=Job(root,'benchmark-'+folder.name,lambda _,d:print(d.get('text',''),flush=True))
    with cached_models_only():state=engine.start_stream(job,{'profile':profile,'fast':options.fast,'block_ms':240,'diffusion_steps':profile.get('audio',{}).get('live_diffusion_steps',4),'capture_stages':True})
    delay=engine.cross+engine.search+engine.right;pending=np.pad(gained,(0,delay+engine.block));parts={key:[] for key in ('input','preprocessed','aligned_source','before_crossfade','model_output','detail_output')};timings=[];stages=[];positions=[]
    wanted=len(gained)+delay;sent=0
    for start in range(0,len(pending),engine.block):
        chunk=pending[start:start+engine.block];out,elapsed=engine.process_stream(np.pad(chunk,(0,engine.block-len(chunk))))
        count=min(len(out),wanted-sent)
        for key in parts:parts[key].append(engine.last_stages[key][:count])
        positions.append({'input_start_frame':start,'output_start_frame':sent,'frames':count});sent+=count;timings.append(elapsed);stages.append(engine.stage_metrics)
        if sent>=wanted:break
    assembled={k:np.concatenate(v) for k,v in parts.items()}
    for key,value in assembled.items():sf.write(folder/(key+'.wav'),value,48000,subtype='FLOAT')
    # Both branches reuse exactly the SAME model output; a controlled DSP comparison.
    sf.write(folder/'detail-bypassed.wav',assembled['model_output'],48000,subtype='FLOAT')
    settings=folder/'audio-settings.json';save_json(settings,profile.get('audio',{}))
    runner=root/'artifacts/audio-tests/unit-runner/Voicemole.AudioTests.exe'
    for label,name in [('baseline','detail_output'),('detail-bypassed','model_output')]:
        subprocess.run([str(runner),'--render-dsp',str(folder/(name+'.wav')),str(folder/(label+'-output-dsp.wav')),str(settings)],check=True,cwd=root)
    from media import compare
    comparison=compare(Job(root,'benchmark-'+folder.name+'-ab',lambda *_:None),{'sources':[str(folder/'baseline-output-dsp.wav'),str(folder/'detail-bypassed-output-dsp.wav')]})
    measurements={}
    for key in ('input','preprocessed','model_output','detail_output'):
        x=assembled[key];boundaries=np.cumsum([p['frames'] for p in positions])[:-1];jumps=np.abs(x[boundaries]-x[boundaries-1])
        measurements[key]={'acoustic':features(x),'maximum_boundary_step':float(jumps.max()) if len(jumps) else 0.,'maximum_adjacent_step':float(np.max(np.abs(np.diff(x)))),'frames':len(x)}
    metadata.update(configuration=state,positions=positions,stage_metrics=stages,inference_p95_ms=float(np.percentile(timings,95)),measurements=measurements,comparison=comparison,frames=sent,expected_frames=wanted,scope='Real Seed-VC conversion, native C# output DSP and file delivery. Device sinks/loopback and human listening are not tested. Detail on/off reuse identical model output; this is an investigation, not proof of better naturalness.')
    save_json(folder/'results.json',metadata);print(json.dumps({'report':str(folder/'results.json'),'comparison':comparison},indent=2))

if __name__=='__main__':main()
