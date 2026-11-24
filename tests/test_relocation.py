"""Move repairs retain approvals, content hashes, and external source paths."""
import importlib.util
import json
import subprocess
import sys
import zipfile
from pathlib import Path

SPEC=importlib.util.spec_from_file_location('repair_location',Path(__file__).parents[1]/'scripts/repair-location.py')
repair=importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(repair)


def test_rebase_is_boundary_aware_and_preserves_review_data(tmp_path):
    old=tmp_path/'old';new=tmp_path/'new location'
    value={'audio':str(old/'data/clip.wav'),'hashes':{str(old/'model.pth'):'abc123'},'reviewed':True,'approved_sha256':'abc123','text':'Keep words mentioning '+str(old),'external':str(tmp_path/'external.wav'),'sibling':str(tmp_path/'older/clip.wav'),'uri':(old/'source').as_uri()}
    result=repair.remap(value,old,new)
    assert result['audio']==str(new/'data/clip.wav')
    assert result['hashes']=={str(new/'model.pth'):'abc123'}
    assert result['reviewed'] is True and result['approved_sha256']=='abc123'
    assert result['text']==value['text'] and result['external']==value['external'] and result['sibling']==value['sibling']
    assert result['uri']==(new/'source').as_uri()


def test_repair_backs_up_bytes_and_second_run_is_clean(tmp_path):
    old=tmp_path/'old';root=tmp_path/'project with spaces'
    (root/'workers').mkdir(parents=True);(root/'workers/worker.py').write_text('')
    (root/'data').mkdir();(root/'.runtime/tools').mkdir(parents=True)
    voice=root/'data/voices.json';before=json.dumps([{'id':'stable','references':[str(old/'data/a.wav')],'versions':[],'approved':False}]).encode()
    voice.write_bytes(before)
    (root/'data/train.jsonl').write_text(json.dumps({'audio':str(old/'data/a.wav'),'text':'Corrected words'})+'\n')
    (root/'.runtime/tools/pyvenv.cfg').write_text('home = '+str(old/'.runtime/python')+'\n')
    changes=repair.proposals(root,old)
    assert len(changes)==3 and voice.read_bytes()==before
    run=subprocess.run([sys.executable,str(Path(repair.__file__)), '--root',str(root),'--old-root',str(old),'--apply'],capture_output=True,text=True,check=True)
    report=json.loads(run.stdout)
    with zipfile.ZipFile(report['backup']) as archive:
        name=next(n for n in archive.namelist() if n.replace('\\','/')=='data/voices.json')
        assert archive.read(name)==before
    saved=json.loads(voice.read_text());assert saved[0]['id']=='stable' and saved[0]['approved'] is False
    assert saved[0]['references']==[str(root/'data/a.wav')]
    assert not repair.proposals(root,old)


def test_extended_io_supports_nested_windows_backup_paths(tmp_path):
    path=tmp_path/('a'*80)/('b'*80)/('c'*80)/'record.json'
    extended=repair.io_path(path)
    extended.parent.mkdir(parents=True)
    extended.write_bytes(b'original')
    assert extended.read_bytes()==b'original'


def test_frozen_training_audio_beyond_windows_path_limit(tmp_path):
    sys.path.insert(0,str(Path(__file__).parents[1]/'workers'))
    from common import Job,filesystem_path
    from training_contract import training_run,file_digest,load_training_dataset
    padding=max(1,165-len(str(tmp_path))-1)
    folder=tmp_path/('x'*padding);folder.mkdir()
    a=folder/'a.wav';b=folder/'b.wav';a.write_bytes(b'first original');b.write_bytes(b'second original')
    segments=[{'audio':str(a),'text':'One','source_id':'a','split':'train','approved':True},{'audio':str(b),'text':'Two','source_id':'b','split':'validation','approved':True}]
    manifest={'reviewed':True,'sources':[{'id':'a','approved':True,'permission':'Synthetic'},{'id':'b','approved':True,'permission':'Synthetic'}],'segments':segments}
    rows={split:[{'audio':s['audio'],'ref_audio':str(a),'text':s['text'],'source_id':s['source_id']} for s in segments if s['split']==split] for split in ('train','validation')}
    run=training_run(folder,'seed',rows,Job(tmp_path,'long-path',lambda *_:None),{'run_id':'abc'},manifest)
    frozen=json.loads((run/'dataset/manifest.json').read_text())
    copied=Path(frozen['segments'][0]['audio'])
    assert len(str(copied))>260 and filesystem_path(copied).read_bytes()==a.read_bytes()
    assert file_digest(copied)==file_digest(a)
    load_training_dataset(run/'dataset')
    assert a.read_bytes()==b'first original'
