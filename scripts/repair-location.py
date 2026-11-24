"""Repair metadata after moving this workspace. Dry-run by default; byte backups on apply."""
from __future__ import annotations
import argparse
import hashlib
import json
import re
import os
import zipfile
from datetime import datetime, timezone
from pathlib import Path


def remap(value, old, new):
    """Only relocate rooted project paths, including path dictionary keys."""
    if isinstance(value, dict):
        return {remap(k, old, new): remap(v, old, new) for k, v in value.items()}
    if isinstance(value, list):
        return [remap(v, old, new) for v in value]
    if not isinstance(value, str):
        return value
    for source, destination in ((str(old), str(new)), (old.as_uri(), new.as_uri())):
        if value.casefold() == source.casefold():
            return destination
        if value[:len(source)].casefold() == source.casefold() and value[len(source):len(source)+1] in ('/', '\\'):
            return destination + value[len(source):]
    return value


def io_path(path):
    value=str(Path(path).absolute())
    return Path(("\\\\?\\"+value) if os.name=="nt" and not value.startswith("\\\\?\\") else value)


def proposals(root, old):
    changes=[]
    for path in sorted((root/'data').rglob('*')):
        if not path.is_file() or path.suffix not in ('.json', '.jsonl'):
            continue
        before=io_path(path).read_bytes()
        try:
            text=before.decode('utf-8-sig')
            if path.suffix == '.jsonl':
                original=[json.loads(line) for line in text.splitlines() if line.strip()]
                changed=remap(original, old, root)
                after=(''.join(json.dumps(row, ensure_ascii=False)+'\n' for row in changed)).encode('utf-8')
            else:
                original=json.loads(text)
                changed=remap(original, old, root)
                after=(json.dumps(changed, ensure_ascii=False, indent=2)+'\n').encode('utf-8')
        except (ValueError, UnicodeError):
            continue  # Retain existing malformed recovery/history files verbatim.
        if changed != original:
            changes.append((path,before,after))
    for component in ('tools', 'seed', 'tts'):
        env=root/'.runtime'/component
        candidates=[env/'pyvenv.cfg']
        candidates+=list((env/'Scripts').glob('activate*'))
        candidates+=list((env/'Scripts').glob('deactivate*'))
        candidates+=list((env/'Lib/site-packages').glob('*.pth'))
        candidates+=list((env/'Lib/site-packages').glob('*.dist-info/direct_url.json'))
        for path in candidates:
            if not path.is_file():
                continue
            before=io_path(path).read_bytes()
            try:
                text=before.decode('utf-8')
            except UnicodeError:
                continue
            after=text
            # Generated activation scripts can embed paths within assignments.
            for source,destination in ((str(old),str(root)),(old.as_uri(),root.as_uri()),(str(old).replace('\\','/'),str(root).replace('\\','/'))):
                after=re.sub(re.escape(source)+r'(?=[\\/"\s]|$)',lambda _:destination,after,flags=re.IGNORECASE)
            if after != text:
                changes.append((path,before,after.encode('utf-8')))
    return changes


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--root', type=Path, default=Path(__file__).resolve().parents[1])
    parser.add_argument('--old-root', type=Path, required=True)
    parser.add_argument('--apply', action='store_true')
    options=parser.parse_args()
    root=options.root.resolve();old=options.old_root.resolve()
    if root==old or not (root/'workers/worker.py').is_file() or not (root/'data').is_dir():
        raise SystemExit('Choose the moved VoiceMole project and a different former root.')
    changes=proposals(root,old)
    report={'old_root':str(old),'new_root':str(root),'apply':options.apply,'changed_files':len(changes),'files':[]}
    backup=root/'artifacts/location-repair'/datetime.now(timezone.utc).strftime('%Y%m%d-%H%M%S-%f')
    if options.apply:
        backup.mkdir(parents=True,exist_ok=False)
        # Back up every input before making the first metadata change.
        archive=backup/'before.zip'
        with zipfile.ZipFile(archive,'w',zipfile.ZIP_DEFLATED) as saved:
            for path,before,after in changes:
                saved.writestr(str(path.relative_to(root)),before)
        for path,before,after in changes:
            if io_path(path).read_bytes()!=before:
                raise RuntimeError('A file changed during repair; stop VoiceMole and retry: '+str(path))
            temporary=io_path(path.with_name('.relocation-tmp'))
            temporary.write_bytes(after)
            temporary.replace(io_path(path))
            report['files'].append({'path':str(path.relative_to(root)), 'before_sha256':hashlib.sha256(before).hexdigest(),'after_sha256':hashlib.sha256(after).hexdigest()})
        report['backup']=str(backup/'before.zip')
        (backup/'repair.json').write_text(json.dumps(report,indent=2)+'\n',encoding='utf-8')
    print(json.dumps(report if options.apply else {**report,'files':[str(p.relative_to(root)) for p,_,_ in changes]},indent=2))


if __name__=='__main__':
    main()
