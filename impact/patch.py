"""Build an optional separate archive copy from the original CUSA14209 v28 gameplay member."""
import argparse
from compression import zstd
import hashlib
import json
import os
from pathlib import Path
import shutil
import struct
import sys
import tempfile

from impact_rules import build, require
from audit import audit
sys.path.insert(0,str(Path(__file__).resolve().parents[1]/'icons'))
from compressed_codec import parse_wrapper

OFFSET = 442326272
SIZE = 719612
STOCK = '3321546997812abb7555d62fac390a5d0db4e1858e880f8ca9d970cb47146ac8'
TUNED = '038009171d5a7753d3febca83e4a9667fb3a265ffdd1a87f8df37944a63afd70'

# Recreate the prior numeric tuning in memory. All offsets are relative to the
# verified, decompressed member. No source or replacement archive is distributed.
def baseline(raw):
    b = bytearray(raw)
    for pos in (196991,392909,1156612,1327775,1468626,1547185,1885427):
        b[pos:pos+1] = b'9'
    for pos in (197642,393566,1157188,1328336,1469205,1547761,1886000):
        b[pos:pos+3] = b'7.0'
    b[82372:82373] = b'5'
    b[925408:925410] = b'10'
    b[1918432:1918434] = b'00'
    b[1999206:1999226] = b'5,5,4.75,5.0,5,5,0,0'
    b[2476609:2476610] = b'5'
    require(hashlib.sha256(b).hexdigest()==TUNED, 'Incompatible numeric baseline')
    return bytes(b)


def pack(stored, original, updated, wrapper):
    replacements = {}
    for index, chunk in enumerate(wrapper['chunks']):
        begin = index * wrapper['chunk_size']
        end = begin + wrapper['chunk_size']
        raw = updated[begin:end]
        if raw != original[begin:end]:
            replacements[index] = raw

    # Leave unchanged frames bit-for-bit intact and keep original member capacity.
    for level in (9, 15, 22):
        packed = bytearray(stored[:36])
        for index, chunk in enumerate(wrapper['chunks']):
            align = (len(packed) + 7) & ~7
            header = align + (8 if align % 16 == 0 else 0)
            packed.extend(b'\0' * (header - len(packed)))
            kind = chunk['kind']
            if index in replacements:
                payload = replacements[index]
                if kind == 8:
                    payload = zstd.compress(payload, level=level)
            else:
                start = chunk['payload_offset']
                payload = stored[start:start + chunk['size']]
            packed.extend(struct.pack('>II', len(payload), kind))
            packed.extend(payload)
        if len(packed) <= len(stored):
            packed.extend(b'\0' * (len(stored) - len(packed)))
            result = bytes(packed)
            rebuilt, view = parse_wrapper(result)
            if view != updated or [c['kind'] for c in rebuilt['chunks']] != [c['kind'] for c in wrapper['chunks']]:
                raise ValueError('Wrapper round trip failed')
            return result
    raise ValueError('Repacked resource does not fit its original archive slot')


def prepare(stored):
    require(hashlib.sha256(stored).hexdigest()==STOCK, 'Not the supported stock member')
    wrapper, original = parse_wrapper(stored)
    base = baseline(original)
    edited, records = build(base)
    candidate = pack(stored, original, edited, wrapper)
    report = audit(base, parse_wrapper(candidate)[1], records)
    report['decoded_sha256'] = hashlib.sha256(edited).hexdigest()
    return candidate, report


def export(source, output, old, new):
    # Publish only a fully read-back copy. The user keeps the original.
    require(not output.exists() and output.resolve()!=source.resolve(), 'Specify a new output file')
    with tempfile.TemporaryDirectory(dir=output.parent) as tmp:
        staged = Path(tmp)/'candidate.big'
        shutil.copyfile(source,staged)
        with staged.open('r+b') as f:
            f.seek(OFFSET)
            require(f.read(SIZE)==old,'Source changed')
            f.seek(OFFSET)
            require(f.write(new)==SIZE,'Short write')
            f.flush()
            os.fsync(f.fileno())
        with source.open('rb') as orig, staged.open('rb') as check:
            for stop in (OFFSET,source.stat().st_size):
                while orig.tell()<stop:
                    chunk=orig.read(min(8*1024*1024, stop-orig.tell()))
                    require(chunk and check.read(len(chunk))==chunk, 'Unrelated bytes changed')
                if stop==OFFSET:
                    require(orig.read(SIZE)==old and check.read(SIZE)==new,'Member mismatch')
            require(not check.read(1) and not orig.read(1),'Size mismatch')
        os.link(staged, output)  # Atomic, fails if another file appeared.


def main():
    cli=argparse.ArgumentParser(description=__doc__)
    cli.add_argument('source',type=Path,help='Path to your original patch_inxp900.big')
    cli.add_argument('--out',type=Path,help='Optional NEW file on an NTFS volume')
    args=cli.parse_args()
    with args.source.open('rb') as f:
        f.seek(OFFSET)
        old=f.read(SIZE)
    candidate,report=prepare(old)
    if args.out:
        export(args.source,args.out,old,candidate)
    print(json.dumps(report,indent=2))


if __name__=='__main__':
    main()
