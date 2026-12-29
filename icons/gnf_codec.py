"""Pure-Python BC7 mode6 encoder for fixed-size UFC4 UI GNF replacements.
No installed game file is opened here. Input/output are caller-owned bytes.
RGBA input is top-down, tightly packed 8-bit channels (width*height*4 bytes).
"""
import struct
WEIGHTS=(0,4,9,13,17,21,26,30,34,38,43,47,51,55,60,64)

def metadata(data):
    if data[:4]!=b'GNF ': raise ValueError('Expected decoded GNF, not chunzstd')
    regs=struct.unpack_from('<8I',data,16)
    return dict(width=(regs[2]&16383)+1,height=((regs[2]>>14)&16383)+1,
                pitch=((regs[4]>>13)&16383)+1,dataformat=(regs[1]>>20)&63,
                numformat=(regs[1]>>26)&15,tilemode=(regs[3]>>20)&31,
                lastlevel=(regs[3]>>16)&15,dataoffset=8+struct.unpack_from('<I',data,4)[0])

def morton(x,y):
    return sum((((x>>i)&1)<<(2*i))|(((y>>i)&1)<<(2*i+1)) for i in range(3))

def encode_bc7_mode6(pixels):
    """16 RGBA tuples -> one valid 16-byte BC7 block. Fits monochrome keycaps."""
    endpoints=[[min(p[c] for p in pixels) for c in range(4)],
               [max(p[c] for p in pixels) for c in range(4)]]
    quantized=[];pbits=[];expanded=[]
    for e in endpoints:
        candidates=[]
        for p in range(2):
            q=[max(0,min(127,round((v-p)/2))) for v in e]
            decoded=[v*2+p for v in q]
            candidates.append((sum((a-b)**2 for a,b in zip(e,decoded)),p,q,decoded))
        _,p,q,decoded=min(candidates)
        pbits.append(p);quantized.append(q);expanded.append(decoded)
    palette=[[((64-i)*expanded[0][c]+i*expanded[1][c]+32)>>6 for c in range(4)] for i in WEIGHTS]
    indices=[min(range(16),key=lambda i:sum((p[c]-palette[i][c])**2 for c in range(4))) for p in pixels]
    if indices[0]>=8:
        quantized.reverse();pbits.reverse();indices=[15-i for i in indices]
    bits=0;count=0
    def put(value,n):
        nonlocal bits,count
        if value<0 or value>=(1<<n):raise ValueError('BC7 bit overflow')
        bits|=value<<count;count+=n
    put(64,7)
    for c in range(4):
        for end in range(2):put(quantized[end][c],7)
    for p in pbits:put(p,1)
    for i,idx in enumerate(indices):put(idx,3 if i==0 else 4)
    assert count==128
    return bits.to_bytes(16,'little')

def encode_rgba(template,rgba):
    """Preserve entire GNF header/length; replace BC7 surface from RGBA input.
    Supports only the verified UFC4 BC7_SRGB, tile13, single-mip format.
    Pads edge blocks transparently. Does not alter archive indices/checksums.
    """
    info=metadata(template)
    if (info['dataformat'],info['numformat'],info['tilemode'],info['lastlevel'])!=(41,9,13,0):
        raise ValueError('Unsupported GNF format: '+str(info))
    w,h,pitch,off=(info[k] for k in ['width','height','pitch','dataoffset'])
    if len(rgba)!=w*h*4 or pitch%32:raise ValueError('Invalid pixel length or pitch')
    payload=bytearray(len(template)-off)
    rows=((h+31)//32)*8
    for by in range(rows):
        for bx in range(pitch//4):
            pix=[]
            for dy in range(4):
                for dx in range(4):
                    x,y=bx*4+dx,by*4+dy
                    pix.append(tuple(rgba[(y*w+x)*4:(y*w+x+1)*4]) if x<w and y<h else (255,255,255,0))
            index=((by//8)*(pitch//32)+bx//8)*64+morton(bx&7,by&7)
            if index*16+16>len(payload):raise ValueError('Tile exceeds fixed payload')
            payload[index*16:(index+1)*16]=encode_bc7_mode6(pix)
    result=template[:off]+payload
    assert len(result)==len(template) and result[:off]==template[:off]
    return result

if __name__=='__main__':
    import pathlib,argparse
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--template',required=True,type=pathlib.Path)
    parser.add_argument('--rgba',required=True,type=pathlib.Path)
    parser.add_argument('--output',required=True,type=pathlib.Path)
    args=parser.parse_args()
    result=encode_rgba(args.template.read_bytes(),args.rgba.read_bytes())
    args.output.write_bytes(result)
