"""Bounded EA chunzstd wrapper codec. No file I/O or installed-game mutations.

encode_gnf_wrapped(original_stored, new_decoded) returns exactly the original
stored length or raises CapacityError. The original decoded GNF header, size,
wrapper header, chunk-size geometry and compression kind are preserved.
Only chunk byte counts/compressed payloads change; trailing capacity is zeroed.
"""
import struct
from compression import zstd

class CapacityError(ValueError):
    pass

def _align_chunk_header(pos):
    return ((pos+7)&~7) + (8 if ((pos+7)&~7)%16 == 0 else 0)

def parse_wrapper(data):
    if data[:8] != b'chunzstd' or len(data)<48:
        raise ValueError('Expected an EA chunzstd member')
    marker, fullsize, chunk_size, count = struct.unpack_from('>IIII', data, 8)
    if marker>2 or not fullsize or not chunk_size or count!=(fullsize+chunk_size-1)//chunk_size:
        raise ValueError('Unsupported chunzstd header')
    pos=36; produced=0; chunks=[]; decoded=[]
    for _ in range(count):
        pos=_align_chunk_header(pos)
        if pos+8>len(data): raise ValueError('Truncated chunk header')
        size,kind=struct.unpack_from('>II',data,pos)
        if kind not in (4,8): raise ValueError('Unsupported chunzstd chunk kind')
        payload_start=pos+8
        if payload_start+size>len(data): raise ValueError('Chunk exceeds member span')
        payload=data[payload_start:payload_start+size]
        raw=payload if kind==4 else zstd.decompress(payload)
        if len(raw)!=min(chunk_size,fullsize-produced): raise ValueError('Decoded chunk length mismatch')
        chunks.append(dict(header_offset=pos,payload_offset=payload_start,size=size,kind=kind))
        decoded.append(raw);produced+=len(raw);pos=payload_start+size
    if produced!=fullsize: raise ValueError('Decoded member length mismatch')
    return dict(marker=marker,fullsize=fullsize,chunk_size=chunk_size,count=count,
                chunks=chunks,used_bytes=pos,padding_bytes=len(data)-pos),b''.join(decoded)

def unpack(data):
    return parse_wrapper(data)[1]

def _pack(original_stored,new_decoded,level):
    wrapper,old=parse_wrapper(original_stored)
    if old[:4]!=b'GNF ' or new_decoded[:4]!=b'GNF ': raise ValueError('Expected decoded GNF data')
    header_size=8+struct.unpack_from('<I',old,4)[0]
    if len(new_decoded)!=len(old) or new_decoded[:header_size]!=old[:header_size]:
        raise ValueError('Decoded GNF header/length changes are not allowed')
    result=bytearray(original_stored[:36])
    for index,chunk in enumerate(wrapper['chunks']):
        header_pos=_align_chunk_header(len(result))
        padding_size=header_pos-len(result)
        # Preserve alignment padding from the original corresponding chunk.
        original_pad_start=chunk['header_offset']-padding_size
        result.extend(original_stored[original_pad_start:chunk['header_offset']])
        begin=index*wrapper['chunk_size']
        raw=new_decoded[begin:begin+wrapper['chunk_size']]
        payload=raw if chunk['kind']==4 else zstd.compress(raw,level=level)
        result.extend(struct.pack('>II',len(payload),chunk['kind']))
        result.extend(payload)
    return bytes(result)

def encode_gnf_wrapped(original_stored,new_decoded):
    packed=_pack(original_stored,new_decoded,22)
    capacity=len(original_stored)
    if len(packed)>capacity:
        raise CapacityError(f'chunzstd payload needs {len(packed)} bytes; fixed capacity is {capacity}')
    packed+=b'\0'*(capacity-len(packed))
    if len(packed)!=capacity or unpack(packed)!=new_decoded:
        raise ValueError('Internal wrapper round-trip validation failed')
    return packed

def encoded_size(original_stored,new_decoded,level=22):
    """Probe bytes needed before fixed-span padding, including wrapper/chunk headers."""
    return len(_pack(original_stored,new_decoded,level))
