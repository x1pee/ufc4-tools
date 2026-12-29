"""Read the roster counts and user-selected names without exporting any game resources."""
from pathlib import Path
from compression import zstd
import argparse
import datetime
import hashlib
import json
import struct
import xml.etree.ElementTree as ET

ORDER = ['inxp_misc_60.big', 'inxp_ui_40.big', 'game_ui_200.big', 'patch_inxp900.big', 'patch_game900.big']

def read_table(path):
    with path.open('rb') as f:
        h=f.read(48)
        assert h[:2]==b'EB'
        version,count,flags,nameoff,namesize,xname,xfolder,nfolder,total=struct.unpack('>HIIIIBBHQ',h[2:32])
        f.seek(nameoff); names=f.read(namesize)
        f.seek((nameoff+count*xname+15)&~15)
        folders=[f.read(xfolder).split(b'\0',1)[0].decode('utf-8') for _ in range(nfolder)]
        stride=20 if flags&0x10000 else 16
        block=64 if flags&0x200 else 16
        f.seek(48); table=f.read(count*stride)
        entries={}
        for i in range(count):
            off,zsize,size,crc=struct.unpack_from('>IIII',table,i*stride)
            folder=struct.unpack_from('>H',names,i*xname)[0]
            name=names[i*xname+2:(i+1)*xname].split(b'\0',1)[0].decode('utf-8')
            full=(folders[folder]+'/'+name).lstrip('/')
            entries[full]=dict(path=full,archive=str(path),offset=off*block,compressed_size=zsize,
                size=size,stored_size=zsize or size,crc=crc,entry_offset=48+i*stride,stride=stride,block=block)
        return entries

def sha(data):
    return hashlib.sha256(data).hexdigest()

def meta(path):
    s = path.stat()
    return dict(bytes=s.st_size, mtime_ns=s.st_mtime_ns, ino=s.st_ino, dev=s.st_dev)

def unpack(data):
    if data[:8] != b'chunzstd':
        return data
    marker, total, cap, chunks = struct.unpack_from('>IIII', data, 8)
    assert marker <= 2 and total <= 20*1024*1024
    p, result = 36, bytearray()
    while len(result) < total:
        p = (p+7)&~7
        while p%16 != 8:
            p += 8
        size, kind = struct.unpack_from('>II', data, p)
        p += 8
        blob = data[p:p+size]
        decoded = blob if kind == 4 else zstd.decompress(blob)
        assert len(decoded) == min(cap, total-len(result))
        result += decoded
        p += size
    return bytes(result)

def attrs(record):
    return {a.get('name'):a.get('value') for a in record.findall('attribute')}

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('archives', type=Path, help='Local databigs directory')
    parser.add_argument('--find', default='', help='Optional case-insensitive record name fragment')
    args=parser.parse_args()
    GAME=args.archives.resolve(strict=True)
    archive_names = ORDER
    before = {name:meta(GAME/name) for name in archive_names}
    tables = {name:read_table(GAME/name) for name in archive_names}
    merged = {}
    for name in ORDER:
        merged.update(tables[name])
    documents = {}
    for db in ['ufc-global/ufcglobal', 'ufc-career/ufccareer']:
        for kind in ['common', 'tuningdata', 'schemas']:
            member = f'samplegame/data/common/gamemodes/database/{db}-{kind}.ftx'
            row = merged[member]
            assert row['stored_size'] < 2_000_000
            with open(row['archive'], 'rb') as f:
                f.seek(row['offset'])
                raw = f.read(row['stored_size'])
            assert len(raw) == row['stored_size']
            decoded = unpack(raw)
            documents[f'{db}-{kind}'] = ET.fromstring(decoded)
    fighters, arrays, dlc, schemas, misc = {}, {}, {}, {}, {}
    for key, root in documents.items():
        fighters[key] = []
        arrays[key], dlc[key], schemas[key] = {}, [], {}
        for store in root.findall('store'):
            if store.get('type') == 'Fighter':
                for r in store.findall('record'):
                    fighters[key].append(dict(record=r.get('name'), assetId=int(r.get('assetId')), store=store.get('name'), **attrs(r)))
            if store.get('type') == 'DlcItem':
                for r in store.findall('record'):
                    dlc[key].append(dict(record=r.get('name'), **attrs(r)))
            if store.get('type') == 'Fighter[]':
                for r in store.findall('record'):
                    arrays[key][r.get('name')] = [x.strip() for x in (r.text or '').strip().split(',') if x.strip()]
        for tag, name in [('enum','EarnedDlcUnlockId'),('schema','DlcItem'),('schema','DlcUnlock')]:
            for r in root.iter(tag):
                if r.get('name') == name:
                    schemas[key][name] = [dict(a.attrib) for a in r.findall('attribute')]
    global_fighters = fighters['ufc-global/ufcglobal-tuningdata']
    career_fighters = fighters['ufc-career/ufccareer-tuningdata']
    byname = {r['record']:r for r in global_fighters}
    global_common = 'ufc-global/ufcglobal-common'
    registered = []
    for item in dlc[global_common]:
        refs = arrays[global_common][item['Fighters']]
        registered.append(dict(item=item, fighters=[byname.get(name, {'record':name,'missing':True}) for name in refs]))
    if before != {name:meta(GAME/name) for name in archive_names}:
        raise RuntimeError('Archive changed during inspection')
    result = dict(fighters=len(global_fighters),career_fighters=len(career_fighters),
                  registered_groups=len(registered))
    if args.find.strip():
        result['matches'] = [row['record'] for row in global_fighters
                             if args.find.casefold() in row['record'].casefold()]
    print(json.dumps(result,ensure_ascii=False,indent=2))


if __name__ == '__main__':
    main()
