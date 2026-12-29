"""Patch button art using only the verified original from the local game."""
import argparse,ctypes,hashlib,json,msvcrt,os,stat,subprocess,sys
from pathlib import Path
from swf_button_codec import build,sha,make_manifest

HERE=Path(__file__).resolve().parent
DEFAULT_CONFIG=Path(os.environ['LOCALAPPDATA'])/'UFC4Native/bbport.ini'

def load_json(path,default):return json.loads(path.read_text(encoding='utf-8-sig')) if path.exists() else default
def save_json(path,value):
    path.parent.mkdir(parents=True,exist_ok=True);temporary=path.with_suffix(path.suffix+'.tmp')
    with temporary.open('w',encoding='utf8') as stream:
        json.dump(value,stream,ensure_ascii=False,indent=2);stream.write('\n');stream.flush();os.fsync(stream.fileno())
    os.replace(temporary,path)

def read_bindings(path):
    ids=['cross','circle','square','triangle','l1','r1','l2','r2','l3','r3','options','touchpad','touchpad_right','up','down','left','right','move_up','move_down','move_left','move_right','look_up','look_down','look_left','look_right']
    defaults=['Space','Left Shift','E','Q','1','3','R','F','Z','C','Return','Tab','Backspace','I','K','J','L','W','S','A','D','Up','Down','Left','Right']
    result=dict(zip(ids,defaults))
    for line in path.read_text(encoding='utf-8-sig').splitlines():
        key,sep,value=line.partition('=')
        if sep and key.startswith('key.') and key[4:] in result:result[key[4:]]=value
    return result

def exclusive(path):
    kernel=ctypes.WinDLL('kernel32',use_last_error=True);create=kernel.CreateFileW
    create.argtypes=[ctypes.c_wchar_p,ctypes.c_uint32,ctypes.c_uint32,ctypes.c_void_p,ctypes.c_uint32,ctypes.c_uint32,ctypes.c_void_p];create.restype=ctypes.c_void_p
    handle=create(str(path),0xC0000000,0,None,3,0x80,None)
    if handle in (None,ctypes.c_void_p(-1).value):raise ctypes.WinError(ctypes.get_last_error())
    return os.fdopen(msvcrt.open_osfhandle(handle,os.O_RDWR|os.O_BINARY),'r+b',buffering=0)

def replace_span(path,offset,before,after,state_path,journal_path,record,opener=exclusive,fail_after_write=False):
    """CAS replacement plus readback and rollback, injectable for isolated tests."""
    if len(before)!=len(after):raise ValueError('Resource size change refused')
    old_size=path.stat().st_size
    if offset<48 or offset+len(before)>old_size:raise ValueError('Resource range outside archive')
    save_json(journal_path,dict(record,before_sha256=sha(before),after_sha256=sha(after)))
    mode=path.stat().st_mode;changed=False
    try:
        if not mode&stat.S_IWRITE:os.chmod(path,mode|stat.S_IWRITE)
        with opener(path) as stream:
            stream.seek(offset)
            if stream.read(len(before))!=before:raise ValueError('Archive changed during SWF preparation')
            changed=True;stream.seek(offset)
            if stream.write(after)!=len(after):raise OSError('Partial SWF write')
            stream.flush();os.fsync(stream.fileno());stream.seek(offset)
            if stream.read(len(after))!=after:raise OSError('SWF write readback mismatch')
            if fail_after_write:raise RuntimeError('Injected rollback QA fault')
        if path.stat().st_size!=old_size:raise ValueError('Archive length changed')
        save_json(state_path,dict(record,applied_sha256=sha(after)))
        journal_path.unlink()
    except Exception:
        if changed:
            with opener(path) as stream:
                stream.seek(offset)
                if stream.write(before)!=len(before):raise OSError('Partial SWF rollback')
                stream.flush();os.fsync(stream.fileno());stream.seek(offset)
                if stream.read(len(before))!=before:raise OSError('SWF rollback readback mismatch')
        raise
    finally:
        if not mode&stat.S_IWRITE:os.chmod(path,mode)

def main(argv=None):
    parser=argparse.ArgumentParser();parser.add_argument('--restore',action='store_true');parser.add_argument('--dry-run',action='store_true');parser.add_argument('--config',type=Path,default=DEFAULT_CONFIG);args=parser.parse_args(argv)
    archive=HERE.parent/'CUSA14209-merged/databigs/inxp_ui_40.big'
    resource={'offset':258384384, 'stored_size':88036, 'path':'buttonart.swf'}
    if archive.name!='inxp_ui_40.big' or archive.stat().st_size!=283346176:raise ValueError('Exact UFC4 archive required')
    if not args.dry_run:
        tasks=subprocess.run(['tasklist.exe','/FI','IMAGENAME eq sacredfire-game.exe','/FO','CSV','/NH'],capture_output=True,creationflags=subprocess.CREATE_NO_WINDOW,check=True)
        if b'sacredfire-game.exe' in tasks.stdout.lower():raise RuntimeError('Close UFC4 before modifying SWF buttons')
    mode_file=HERE/'glyph-mode.txt'
    if mode_file.exists() and mode_file.read_text().strip()=='disabled':args.restore=True
    with archive.open('rb') as stream:stream.seek(resource['offset']);before=stream.read(resource['stored_size'])
    if len(before)!=resource['stored_size']:raise ValueError('Short archive resource read')
    saved=HERE/'glyph-backups/buttonart.original.swf'
    template=saved.read_bytes() if saved.exists() else before
    if sha(template)!='f3d69e4ec09c88b869686724674096a0eae95af18104c67b21c52e0767cc4de3':
        raise ValueError('Use the original SWF in an unmodified archive on first run.')
    manifest=make_manifest(template,resource)
    keys={} if args.restore else read_bindings(args.config)
    desired,validation=(template,{'restored':True}) if args.restore else build(template,keys,manifest)
    backup=HERE/'glyph-backups';state_path=backup/'swf-state.json';journal_path=backup/'swf-journal.json'
    state=load_json(state_path,{});journal=load_json(journal_path,{})
    allowed={manifest['original_sha256'],sha(desired),state.get('applied_sha256'),journal.get('before_sha256'),journal.get('after_sha256')}
    if sha(before) not in allowed:raise ValueError('Unknown SWF modification; refusing overwrite')
    fingerprint=sha(json.dumps({'schema':1,'bindings':keys,'manifest':sha(json.dumps(manifest,sort_keys=True).encode()),'codec':sha((HERE/'swf_button_codec.py').read_bytes())},sort_keys=True).encode()) if not args.restore else 'original'
    record={'archive':str(archive),'path':resource['path'],'offset':resource['offset'],'size':resource['stored_size'],'original_sha256':manifest['original_sha256'],'profile_hash':fingerprint,'bitmap_validation':validation}
    if args.dry_run:
        print(json.dumps(dict(record,dry_run=True,needs_write=before!=desired)));return
    original_backup=backup/'buttonart.original.swf'
    if original_backup.exists():
        if sha(original_backup.read_bytes())!=manifest['original_sha256']:raise ValueError('Original SWF backup hash mismatch')
    else:
        backup.mkdir(parents=True,exist_ok=True)
        with original_backup.open('xb') as stream:stream.write(template);stream.flush();os.fsync(stream.fileno())
    if before==desired:
        save_json(state_path,dict(record,applied_sha256=sha(desired)))
        if journal_path.exists():journal_path.unlink()
        print('SWF buttons already match the selected profile.');return
    replace_span(archive,resource['offset'],before,desired,state_path,journal_path,record)
    print(json.dumps(dict(record,applied=True,applied_sha256=sha(desired))))
if __name__=='__main__':
    try:main()
    except Exception as error:print('SWF keyboard buttons failed: '+str(error),file=sys.stderr);sys.exit(1)
