"""Frozen, file-only investigation using real inference and native capture/DSP/router code.

No training, activation, physical audio endpoints, or listening claims. All generated
audio lives under the specified diagnostic folder, including the comparison exports.
"""
import argparse,copy,json,sys,shutil,subprocess,time
from pathlib import Path
import numpy as np
import soundfile as sf
from scipy.signal import resample_poly
sys.path.insert(0,str(Path(__file__).parents[1]/'workers'))
from common import Job,configure_hf,cached_models_only,save_json
from reference_scan import digest
from voice_analysis import features


def freeze_profile(root,identity,folder):
    profile=copy.deepcopy(next(p for p in json.loads((root/'data/voices.json').read_text('utf-8-sig')) if p['id']==identity))
    profile['versions']=[];profile['training_runs']=[];locations={}
    for original in profile['references']:
        source=Path(original);target=folder/'references'/(digest(source)+source.suffix)
        target.parent.mkdir(parents=True,exist_ok=True);shutil.copy2(source,target);locations[original]=str(target)
    profile['references']=[locations[p] for p in profile['references']]
    for entry in profile.get('reference_metadata',[]):
        if entry['path'] in locations:entry['path']=locations[entry['path']]
    if profile.get('conditioning_manifest'):
        state=json.loads(Path(profile['conditioning_manifest']).read_text('utf-8'))
        for row in state['references']:row['path']=locations[row['path']]
        state['representative_reference']=locations[state['representative_reference']]
        destination=folder/'conditioning.json';save_json(destination,state);profile['conditioning_manifest']=str(destination)
    save_json(folder/'profile.json',profile);return profile


def measure(audio,rate,boundaries=()):
    audio=np.asarray(audio,np.float32)
    indices=np.asarray([n for n in boundaries if 0<n<len(audio)],int)
    return {'sample_rate':rate,'frames':len(audio),'finite':bool(np.isfinite(audio).all()),'clipped_samples':int(np.sum(np.abs(audio)>=.9999)),
            'sample_peak':float(np.max(np.abs(audio))) if len(audio) else 0.,'true_peak_4x':float(np.max(np.abs(resample_poly(audio,4,1)))) if len(audio) else 0.,
            'maximum_boundary_step':float(np.max(np.abs(audio[indices]-audio[indices-1]))) if len(indices) else None,
            'maximum_adjacent_step':float(np.max(np.abs(np.diff(audio)))) if len(audio)>1 else 0.,
            'tail_100ms_rms':float(np.sqrt(np.mean(audio[-min(len(audio),rate//10):]**2))) if len(audio) else 0.,'acoustic':features(audio,rate)}


def main():
    parser=argparse.ArgumentParser();parser.add_argument('--profile-id');parser.add_argument('--profile');parser.add_argument('--source',required=True);parser.add_argument('--output',required=True);parser.add_argument('--seconds',type=float,default=8);parser.add_argument('--fast',action='store_true');parser.add_argument('--studio',action='store_true');parser.add_argument('--ablate-preprocessing',action='store_true');args=parser.parse_args()
    if not args.profile_id and not args.profile:parser.error('Supply a profile snapshot or authorized profile ID.')
    if not 0<args.seconds<=60:parser.error('Use a bounded passage of at most 60 seconds.')
    root=Path(__file__).parents[1].resolve();folder=Path(args.output).resolve();folder.mkdir(parents=True,exist_ok=True);configure_hf(root)
    profile=json.loads(Path(args.profile).resolve().read_text('utf-8-sig')) if args.profile else freeze_profile(root,args.profile_id,folder)
    save_json(folder/'profile.json',profile)
    source=Path(args.source).resolve();native,rate=sf.read(source,frames=int(sf.info(source).samplerate*args.seconds),dtype='float32',always_2d=True)
    native=native.mean(1);sf.write(folder/'source-native.wav',native,rate,subtype='FLOAT')
    settings=folder/'audio-settings.json';save_json(settings,profile.get('audio',{}))
    runner=root/'artifacts/audio-tests/unit-runner/Voicemole.AudioTests.exe'
    def run_native(mode,source,destination):subprocess.run([str(runner),mode,str(source),str(destination),str(settings)],check=True,cwd=root)
    run_native('--render-capture',folder/'source-native.wav',folder/'resampled-gained.wav')
    gained,_=sf.read(folder/'resampled-gained.wav',dtype='float32')
    import torch
    from seed_engine import SeedEngine,LARGE_WEIGHT,LARGE_CONFIG
    from model_sources import cached_file
    checkpoint=profile.get('fast_conversion_checkpoint' if args.fast else 'conversion_checkpoint') or cached_file(root,'Plachta/Seed-VC','DiT_uvit_tat_xlsr_ema.pth' if args.fast else LARGE_WEIGHT)
    config=profile.get('fast_conversion_config' if args.fast else 'conversion_config') or cached_file(root,'Plachta/Seed-VC','config_dit_mel_seed_uvit_xlsr_tiny.yml' if args.fast else LARGE_CONFIG)
    report={'profile_id':profile['id'],'profile_snapshot_sha256':digest(folder/'profile.json'),'reference_hashes':{p:digest(p) for p in profile['references']},'checkpoint_hashes':{str(p):digest(p) for p in (checkpoint,config)},'source':str(source),'source_sha256':digest(source),'source_native_rate':rate,'passage_seconds':len(native)/rate,'seed':712,'block_ms':320,'hardware_verified':False,'listening_performed':False,'training_performed':False,'active_model_changed':False,'variants':{}}
    engine=SeedEngine(root)
    def render(label,variant):
        target=folder/label;target.mkdir(exist_ok=True);torch.manual_seed(712);np.random.seed(712)
        job=Job(folder,'capture-'+label,lambda _,d:print(d.get('text',''),flush=True))
        with cached_models_only():state=engine.start_stream(job,{'profile':variant,'fast':args.fast,'block_ms':320,'calibrate':False,'diffusion_steps':variant.get('audio',{}).get('live_diffusion_steps',4),'capture_stages':True})
        delay=engine.cross+engine.search+engine.right;pending=np.pad(gained,(0,delay+engine.block));wanted=len(gained)+delay;sent=0
        parts={k:[] for k in ('input','preprocessed','aligned_source','before_crossfade','model_output','detail_output')};timings=[];positions=[]
        for index,start in enumerate(range(0,len(pending),engine.block)):
            chunk=pending[start:start+engine.block];out,elapsed=engine.process_stream(np.pad(chunk,(0,engine.block-len(chunk))))
            count=min(len(out),wanted-sent)
            for key in parts:parts[key].append(engine.last_stages[key][:count])
            raw=target/'native-windows';raw.mkdir(exist_ok=True)
            for key,native_rate in [('native_model_window',state['native_model_rate']),('encoder_input_window',16000)]:
                sf.write(raw/f'{index:04d}-{key}.wav',engine.last_stages[key],native_rate,subtype='FLOAT')
            positions.append({'input_start_frame':start,'output_start_frame':sent,'frames':count,'stages':engine.stage_metrics,'native_windows_include_context_and_overlap':True});sent+=count;timings.append(elapsed)
            if sent>=wanted:break
        assembled={k:np.concatenate(v) for k,v in parts.items()};boundaries=np.cumsum([p['frames'] for p in positions])[:-1]
        measurements={}
        for key,value in assembled.items():
            sf.write(target/(key+'.wav'),value,48000,subtype='FLOAT');measurements[key]=measure(value,48000,boundaries)
        for name,key in [('baseline','detail_output'),('detail-bypassed','model_output')]:
            run_native('--render-dsp',target/(key+'.wav'),target/(name+'-output-dsp.wav'))
            run_native('--render-routing',target/(key+'.wav'),target/(name+'-route'))
            processed,_=sf.read(target/(name+'-output-dsp.wav'),dtype='float32');routed,_=sf.read(target/(name+'-route-headphones.wav'),dtype='float32')
            if not np.array_equal(processed,routed):raise AssertionError('Router delivery differs from the same native DSP pass.')
            aligned=processed[delay+240:delay+240+len(gained)]
            if len(aligned)!=len(gained):raise AssertionError('Diagnostic comparison lost the final timeline.')
            sf.write(target/(name+'-aligned.wav'),aligned,48000,subtype='FLOAT');measurements[name+'-output-dsp']=measure(processed,48000)
        from media import compare
        comparison=compare(Job(folder,'matched-'+label,lambda *_:None),{'sources':[str(target/'baseline-aligned.wav'),str(target/'detail-bypassed-aligned.wav')]})
        report['variants'][label]={'configuration':state,'positions':positions,'measurements':measurements,'inference_p95_ms':float(np.percentile(timings,95)),'frames':sent,'expected_frames':wanted,'comparison':comparison,'alignment':'Both detail branches share identical model output/SOLA timing. Nominal 100 ms context and 5 ms limiter lookahead removed equally; physical routing unverified.'}
        save_json(folder/'results.json',report)
        return target
    baseline=render('baseline',profile)
    if args.ablate_preprocessing:
        bypass=copy.deepcopy(profile);bypass.setdefault('audio',{})['noise_reduction']=0
        render('preprocessing-bypassed',bypass)
    if args.studio:
        if args.fast:raise ValueError('Studio comparison uses the larger conversion model; select realism.')
        job=Job(folder,'studio',lambda _,d:print(d.get('text',''),flush=True))
        with cached_models_only():result=engine.convert(job,{'profile':profile,'source':str(folder/'source-native.wav'),'seed':712,'capture_stages':True})
        from media import compare
        comparison=compare(Job(folder,'studio-live',lambda *_:None),{'sources':[str(baseline/'baseline-aligned.wav'),result['output']]})
        report['studio']={'result':result,'comparison':comparison,'limitations':'Studio uses 25 diffusion steps and FFT preprocessing; live uses the frozen live step count and continuous preprocessing. Different pipelines, not a single-variable quality verdict.'}
    report['limitations']=['File input replaces physical microphone capture.','Software native router sinks replace headphones/virtual-cable hardware.','Pitch diagnostics are heuristic; the speech conversion model does not expose a separate F0 stage.','Laughter, whispers, breath labels, naturalness and sentence endings require listening.','Comparison samples are stage ablations, not proof of a perceived quality improvement.']
    save_json(folder/'results.json',report);print(json.dumps({'report':str(folder/'results.json'),'variants':list(report['variants'])},indent=2))


if __name__=='__main__':main()
