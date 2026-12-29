"""Reversible, same-size keyboard icon patch for this exact UFC4 UI archive.

Only 153 raw GNF and 8 bounded compressed members are written. Index, member length, GNF
headers and all other archive bytes stay unchanged. Never run during a game.
"""
from pathlib import Path
import argparse
import hashlib
import json
import os
import stat
import ctypes
import msvcrt
import subprocess
import sys
sys.path.insert(0,str(Path(__file__).resolve().parent))
# Use Python 3.14 or newer for standard-library Zstandard.
try:
    from compression import zstd as _zstd_available
except ImportError:
    raise RuntimeError('Python 3.14 or newer is required for Zstandard')
from gnf_codec import encode_rgba, metadata
from compressed_codec import unpack as unpack_compressed, encode_gnf_wrapped
from render_bitmap_keys import render_keycap_rgba

HERE=Path(__file__).resolve().parent
GAME=HERE.parent
ARCHIVE=GAME/'CUSA14209-merged/databigs/inxp_ui_40.big'
CONFIG=Path(os.environ['LOCALAPPDATA'])/'UFC4Native/bbport.ini'
MANIFEST=HERE/'ps8-raw-manifest.json'
BACKUP=HERE/'glyph-backups'
STATE=BACKUP/'state.json'
JOURNAL=BACKUP/'journal.json'

def connected_gamepads():
    """Use the same SDL device list as the port, including Bluetooth DualSense."""
    sdl=ctypes.CDLL(str(GAME/'games/UFC4/bin/SDL3.dll'))
    sdl.SDL_Init.argtypes=[ctypes.c_uint32]
    sdl.SDL_Init.restype=ctypes.c_bool
    sdl.SDL_GetError.restype=ctypes.c_char_p
    sdl.SDL_GetGamepads.argtypes=[ctypes.POINTER(ctypes.c_int)]
    sdl.SDL_GetGamepads.restype=ctypes.POINTER(ctypes.c_uint32)
    sdl.SDL_GetGamepadNameForID.argtypes=[ctypes.c_uint32]
    sdl.SDL_GetGamepadNameForID.restype=ctypes.c_char_p
    sdl.SDL_free.argtypes=[ctypes.c_void_p]
    sdl.SDL_free.restype=None
    sdl.SDL_Quit.restype=None
    try:
        if not sdl.SDL_Init(0x00002000): # SDL_INIT_GAMEPAD
            raise RuntimeError(sdl.SDL_GetError().decode(errors='replace'))
        count=ctypes.c_int()
        ids=sdl.SDL_GetGamepads(ctypes.byref(count))
        if not ids:
            raise RuntimeError(sdl.SDL_GetError().decode(errors='replace'))
        try:
            return [(sdl.SDL_GetGamepadNameForID(ids[index]) or b'Gamepad').decode(errors='replace')
                    for index in range(count.value)]
        finally:
            sdl.SDL_free(ids)
    finally:
        sdl.SDL_Quit()

def select_profile(args):
    mode_file=HERE/'glyph-mode.txt'
    if args.restore or (mode_file.exists() and mode_file.read_text().strip()=='disabled'):
        return True
    if not args.auto:
        return False
    try:
        devices=connected_gamepads()
    except (OSError, RuntimeError, AttributeError) as error:
        print(json.dumps({'automatic_icons':'keyboard','detection_error':str(error)}))
        return False
    print(json.dumps({'automatic_icons':'playstation' if devices else 'keyboard',
                      'connected_gamepads':devices}))
    return bool(devices)

def sha(b): return hashlib.sha256(b).hexdigest()
def json_read(p, default): return json.loads(p.read_text(encoding='utf-8-sig')) if p.exists() else default
def json_write(p,obj):
    p.parent.mkdir(parents=True,exist_ok=True)
    tmp=p.with_suffix(p.suffix+'.tmp')
    with tmp.open('w',encoding='utf8') as f:
        json.dump(obj,f,ensure_ascii=False,indent=2);f.write('\n');f.flush();os.fsync(f.fileno())
    os.replace(tmp,p)
def bindings():
    ids=['cross','circle','square','triangle','l1','r1','l2','r2','l3','r3','options','touchpad','touchpad_right','up','down','left','right','move_up','move_down','move_left','move_right','look_up','look_down','look_left','look_right']
    names=['Space','Left Shift','E','Q','1','3','R','F','Z','C','Return','Tab','Backspace','I','K','J','L','W','S','A','D','Up','Down','Left','Right']
    defaults=dict(zip(ids,names))
    for line in CONFIG.read_text(encoding='utf-8-sig').splitlines():
        key,sep,value=line.partition('=')
        if sep and key.startswith('key.') and key[4:] in defaults: defaults[key[4:]]=value
    return defaults
def profile_hash():
    return sha(json.dumps({'schema':3,'bindings':bindings(),'manifest':sha(MANIFEST.read_bytes())},sort_keys=True).encode())
def original_file(row): return BACKUP/(format(row['offset'],'x')+'.gnf')
def get_rows():
    manifest=json_read(MANIFEST,{})
    raw=manifest['supported_same_size_raw_members']; compressed=manifest.get('supported_same_size_compressed_members',[])
    if len(raw)!=153 or len(compressed)!=8: raise RuntimeError('Unexpected manifest member count')
    rows=raw+compressed
    ordered=sorted(rows,key=lambda r:r['offset'])
    for i,row in enumerate(ordered):
        if row.get('compressed_kind')=='chunzstd':
            if not row.get('same_size_wrapper_supported'): raise RuntimeError('Unverified compressed member refused')
        elif not row.get('raw_same_size_supported'): raise RuntimeError('Unknown member encoding refused')
        if row['compressed_size']!=0: raise RuntimeError('Outer archive compression refused')
        if row['stored_size']!=row['size'] or row['size']<=256: raise RuntimeError('Unexpected member size')
        if i and ordered[i-1]['offset']+ordered[i-1]['size']>row['offset']: raise RuntimeError('Overlapping members')
    return ordered
def read_members(rows):
    if not ARCHIVE.is_file(): raise RuntimeError('Exact game archive not found: '+str(ARCHIVE))
    archive_size=ARCHIVE.stat().st_size
    current={}
    with ARCHIVE.open('rb') as f:
        for r in rows:
            if r['offset']<0x100 or r['offset']+r['size']>archive_size: raise RuntimeError('Out-of-bounds member')
            f.seek(r['offset']);b=f.read(r['size'])
            expected=b'chunzstd' if r.get('compressed_kind')=='chunzstd' else b'GNF '
            if len(b)!=r['size'] or not b.startswith(expected): raise RuntimeError('Archive layout mismatch')
            current[str(r['offset'])]=b
    return current
def validate_originals(rows,current,state):
    states=state.get('members',{})
    journal=json_read(JOURNAL,{}).get('members',{})
    for r in rows:
        key=str(r['offset']);allowed={r['stored_sha256']}
        if key in states: allowed.add(states[key]['applied_sha256'])
        if key in journal:
            allowed.add(journal[key]['before_sha256']);allowed.add(journal[key]['after_sha256'])
        if sha(current[key]) not in allowed: raise RuntimeError('Unknown UI modification; refusing overwrite: '+r['path'])
        original=original_file(r)
        if original.exists():
            if sha(original.read_bytes())!=r['stored_sha256']: raise RuntimeError('Original icon backup hash mismatch')
        else:
            b=current[key]
            if sha(b)!=r['stored_sha256']:
                raise RuntimeError('Original icon is unavailable. Restore your unmodified archive first.')
            BACKUP.mkdir(parents=True,exist_ok=True)
            with original.open('xb') as f:
                f.write(b)
                f.flush()
                os.fsync(f.fileno())
def exclusive_archive():
    kernel=ctypes.WinDLL('kernel32',use_last_error=True)
    create=kernel.CreateFileW
    create.argtypes=[ctypes.c_wchar_p,ctypes.c_uint32,ctypes.c_uint32,ctypes.c_void_p,ctypes.c_uint32,ctypes.c_uint32,ctypes.c_void_p]
    create.restype=ctypes.c_void_p
    handle=create(str(ARCHIVE),0xC0000000,0,None,3,0x80,None)
    if handle in (None,ctypes.c_void_p(-1).value):raise ctypes.WinError(ctypes.get_last_error())
    descriptor=msvcrt.open_osfhandle(handle,os.O_RDWR|os.O_BINARY)
    return os.fdopen(descriptor,'r+b',buffering=0)

def write_members(rows,desired,before,profile):
    journal={'profile_hash':profile,'archive':str(ARCHIVE),'members':{str(r['offset']):{'before_sha256':sha(before[str(r['offset'])]),'after_sha256':sha(desired[str(r['offset'])])} for r in rows}}
    json_write(JOURNAL,journal)
    mode=ARCHIVE.stat().st_mode
    completed=[]
    try:
        if not mode&stat.S_IWRITE: os.chmod(ARCHIVE,mode|stat.S_IWRITE)
        with exclusive_archive() as f:
            for r in rows:
                key=str(r['offset']);b=desired[key]
                if len(b)!=r['size']: raise RuntimeError('Size-changing replacement refused')
                f.seek(r['offset'])
                if f.read(r['size'])!=before[key]: raise RuntimeError('Archive changed during preparation')
                completed.append(r)
                f.seek(r['offset'])
                if f.write(b)!=len(b): raise RuntimeError('Partial archive member write')
            f.flush();os.fsync(f.fileno())
        after=read_members(rows)
        if any(after[k]!=v for k,v in desired.items()): raise RuntimeError('Post-write verification failed')
        json_write(STATE,{'profile_hash':profile,'archive':str(ARCHIVE),'coverage':'161 ranges: 153 raw buttons/sticks/dpad/menu and 8 compressed large face icons; controller diagrams excluded','members':{str(r['offset']):{'original_sha256':r['stored_sha256'],'applied_sha256':sha(desired[str(r['offset'])]),'path':r['path']} for r in rows}})
        JOURNAL.unlink()
    except Exception:
        if completed:
            with exclusive_archive() as f:
                for r in completed:
                    key=str(r['offset']);f.seek(r['offset'])
                    if f.write(before[key])!=len(before[key]): raise RuntimeError('Partial archive rollback write')
                f.flush();os.fsync(f.fileno())
        raise
    finally:
        if not mode&stat.S_IWRITE: os.chmod(ARCHIVE,mode)
def main():
    parser=argparse.ArgumentParser()
    mode=parser.add_mutually_exclusive_group()
    mode.add_argument('--restore',action='store_true')
    mode.add_argument('--auto',action='store_true',help='Use PlayStation icons when SDL sees a connected gamepad')
    parser.add_argument('--dry-run',action='store_true')
    args=parser.parse_args()
    if not args.dry_run:
        tasks=subprocess.run(['tasklist.exe','/FI','IMAGENAME eq sacredfire-game.exe','/FO','CSV','/NH'],capture_output=True,creationflags=subprocess.CREATE_NO_WINDOW,check=True)
        if b'sacredfire-game.exe' in tasks.stdout.lower(): raise RuntimeError('Close UFC 4 before changing the game icons')
    args.restore=select_profile(args)
    from apply_swf_buttons import main as swf_preflight
    swf_preflight(['--dry-run'] + (['--restore'] if args.restore else []))
    rows=get_rows();state=json_read(STATE,{})
    current=read_members(rows);validate_originals(rows,current,state)
    wanted='original' if args.restore else profile_hash()
    if not JOURNAL.exists() and state.get('profile_hash')==wanted and all(sha(current[str(r['offset'])])==state['members'][str(r['offset'])]['applied_sha256'] for r in rows):
        print('Icons already match the selected keyboard/original profile.');return args
    if args.restore:
        desired={str(r['offset']):original_file(r).read_bytes() for r in rows}
    else:
        raw_dir=HERE/'glyph-generated';raw_dir.mkdir(exist_ok=True)
        subprocess.run([str(HERE/'UFC4KeyboardHUD.exe'),'--raster-glyphs',str(MANIFEST),str(raw_dir),'--config',str(CONFIG)],check=True,creationflags=subprocess.CREATE_NO_WINDOW,timeout=40)
        desired={};cache={};keys=bindings()
        for r in rows:
            original=original_file(r).read_bytes()
            if r.get('compressed_kind')=='chunzstd':
                decoded=unpack_compressed(original);info=metadata(decoded)
                primary=keys[r['button_id']].split(',')[0].strip() or '--'
                rgba=render_keycap_rgba(info['width'],info['height'],primary)
                new_decoded=encode_rgba(decoded,rgba)
                if metadata(new_decoded)!=info: raise RuntimeError('Compressed GNF invariants failed')
                new=encode_gnf_wrapped(original,new_decoded)
                if len(new)!=len(original) or unpack_compressed(new)!=new_decoded: raise RuntimeError('Compressed wrapper invariants failed')
                (raw_dir/(format(r['offset'],'x')+'.decoded.gnf')).write_bytes(new_decoded)
                (raw_dir/(format(r['offset'],'x')+'.rgba')).write_bytes(rgba)
            else:
                rgba=(raw_dir/(format(r['offset'],'x')+'.rgba')).read_bytes();info=metadata(original)
                cache_key=(info['width'],info['height'],info['pitch'],len(original),sha(rgba))
                if cache_key not in cache: cache[cache_key]=encode_rgba(original,rgba)[info['dataoffset']:]
                new=original[:info['dataoffset']]+cache[cache_key]
                if len(new)!=len(original) or metadata(new)!=info: raise RuntimeError('GNF invariants failed')
            (raw_dir/(format(r['offset'],'x')+'.gnf')).write_bytes(new)
            desired[str(r['offset'])]=new
    report={'members':len(rows),'profile_hash':wanted,'archive':str(ARCHIVE),'dry_run':args.dry_run,'headers_and_sizes_preserved':True}
    json_write(HERE/'glyph-preflight.json',report)
    if args.dry_run: print(json.dumps(report));return args
    write_members(rows,desired,current,wanted)
    print(json.dumps(report));print('Verified all '+str(len(rows))+' written members. Original ranges backed up in '+str(BACKUP))
    return args
if __name__=='__main__':
    try:
        args=main()
        from apply_swf_buttons import main as apply_swf_main
        swf_args=[]
        if args.restore:swf_args.append('--restore')
        if args.dry_run:swf_args.append('--dry-run')
        if not args.dry_run: apply_swf_main(swf_args)
    except Exception as e:
        print('Keyboard icon update failed: '+str(e),file=sys.stderr);sys.exit(1)
