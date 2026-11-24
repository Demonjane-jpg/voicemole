"""Explicit, isolated synthetic proof of frozen runs, parent initialization and resume."""
import argparse,copy,json,sys,uuid
from pathlib import Path
sys.path.insert(0,str(Path(__file__).parents[1]/'workers'))
from common import Job,configure_hf,save_json
parser=argparse.ArgumentParser();parser.add_argument('phase',choices=['prepare','seed','tts']);options=parser.parse_args()
project=Path(__file__).parents[1].resolve();root=project/'artifacts/ut';evidence=project/'artifacts/updated-implementation/training-evidence.json';configure_hf(root)
if options.phase=='prepare':
    original=json.loads((project/'artifacts/stage2/training-results.json').read_text('utf-8'))
    manifest=copy.deepcopy(json.loads(Path(original['import']['manifest']).read_text('utf-8')))
    assert all('synthetic test:' in s['permission'].lower() for s in manifest['sources'])
    assert manifest['reviewed'] and all(s['approved'] for s in manifest['sources'])
    manifest['id']=uuid.uuid4().hex;folder=root/'data/datasets'/manifest['id'];folder.mkdir(parents=True,exist_ok=True);save_json(folder/'manifest.json',manifest)
    save_json(evidence,{'dataset_id':manifest['id'],'root':str(root),'synthetic_only':True,'personal_profile_modified':False})
else:
    state=json.loads(evidence.read_text('utf-8'));profile={'id':'synthetic-training-qa','references':[str(project/'artifacts/fixtures/reference.wav')],'reference_transcript':'Generic locally generated speech fixture.','audio':{}}
    if options.phase=='seed':
        from seed_engine import SeedEngine
        engine=SeedEngine(root)
    else:
        from tts_engine import TtsEngine
        engine=TtsEngine(root)
    def train(args):
        job=Job(root,'synthetic-'+uuid.uuid4().hex,lambda _,d:print(d.get('text',''),flush=True))
        return engine.train(job,args)
    args={'dataset_id':state['dataset_id'],'steps':1,'profile':profile,'run_id':uuid.uuid4().hex}
    initial=train(args);resumed=train(args)
    assert initial['training_contract']==resumed['training_contract'] and initial['version_manifest']!=resumed['version_manifest']
    assert Path(initial['version_manifest']).is_file() and Path(resumed['version_manifest']).is_file()
    parent=copy.deepcopy(profile)
    if options.phase=='seed':parent.update(conversion_checkpoint=initial['checkpoint'],conversion_config=initial['config'])
    else:parent.update(tts_adapter=initial['adapter'])
    child=train({**args,'profile':parent,'run_id':uuid.uuid4().hex})
    assert child['training_contract']!=initial['training_contract'] and child['parent_checkpoint']
    assert Path(child['parent_checkpoint']).exists() and str(root) in child['parent_checkpoint']
    contract=json.loads(Path(child['training_contract']).read_text('utf-8'))
    assert contract['parent_hashes'] and contract['training_configuration']
    state[options.phase]={'initial':initial,'resumed':resumed,'child_from_parent':child,'same_run_resume_and_fresh_parent_run':True}
    save_json(evidence,state)
print('PASS: isolated synthetic '+options.phase,flush=True)
