"""Bounded bitmap-only codec for the shipped UFC4 buttonart CWS resource.

No archive IO. SWF headers, tag headers, bytecode, shapes and sprite timelines
are preserved byte-for-byte. Only owned lossless-bitmap zlib spans change.
"""
import hashlib
import importlib.util
import json
import struct
import zlib
from pathlib import Path

HERE=Path(__file__).resolve().parent
font_path=HERE/'render_bitmap_keys.py'
if not font_path.is_file(): font_path=HERE.parents[1]/'ufc4-hud/render_bitmap_keys.py'
spec=importlib.util.spec_from_file_location('_ufc_bitmap_font',font_path)
font_module=importlib.util.module_from_spec(spec);spec.loader.exec_module(font_module)
FONT=font_module.FONT
def sha(data):return hashlib.sha256(data).hexdigest()

def decode_cws(raw):
    if raw[:3]!=b'CWS':raise ValueError('Expected exact CWS resource')
    stream=zlib.decompressobj();body=stream.decompress(raw[8:])+stream.flush()
    if not stream.eof or stream.unused_data.strip(b'\0'):raise ValueError('Unexpected CWS trailing payload')
    data=b'FWS'+raw[3:8]+body
    if len(data)!=struct.unpack_from('<I',data,4)[0]:raise ValueError('SWF declared length mismatch')
    return data

def tags(data,start,end):
    pos=start;result=[]
    while pos+2<=end:
        offset=pos;word=struct.unpack_from('<H',data,pos)[0];pos+=2
        code=word>>6;size=word&63
        if size==63:size=struct.unpack_from('<I',data,pos)[0];pos+=4
        if pos+size>end:raise ValueError('SWF tag out of bounds')
        row={'tag':code,'offset':offset,'content_offset':pos,'bytes':size}
        if code in (2,20,22,32,36,39,83):row['character_id']=struct.unpack_from('<H',data,pos)[0]
        result.append(row);pos+=size
        if code==0:break
    return result

def rect_size(data,pos):return (5+4*(data[pos]>>3)+7)//8
def matrix_size(data,pos):
    start=pos;bit=pos*8
    def ub(count):
        nonlocal bit
        value=0
        for unused in range(count):value=(value<<1)|((data[bit//8]>>(7-bit%8))&1);bit+=1
        return value
    if ub(1):ub(ub(5)*2)
    if ub(1):ub(ub(5)*2)
    ub(ub(5)*2)
    return (bit+7)//8-start
def parse(data):
    start=8+rect_size(data,8)+4
    records=tags(data,start,len(data));by_id={r['character_id']:r for r in records if 'character_id' in r}
    exports=[]
    for row in records:
        if row['tag']!=76:continue
        pos=row['content_offset'];count=struct.unpack_from('<H',data,pos)[0];pos+=2
        for i in range(count):
            cid=struct.unpack_from('<H',data,pos)[0];pos+=2;end=data.index(0,pos)
            exports.append({'name':data[pos:end].decode('utf8'),'character_id':cid});pos=end+1
    return records,by_id,exports

def sprite_bitmap(data,by_id,cid):
    sprite=by_id[cid]
    if sprite['tag']!=39:raise ValueError('Export is not a sprite')
    children=tags(data,sprite['content_offset']+4,sprite['content_offset']+sprite['bytes'])
    shapes=[]
    for child in children:
        p=child['content_offset']
        if child['tag']==26 and data[p]&2:shapes.append(struct.unpack_from('<H',data,p+3)[0])
        elif child['tag']==4:shapes.append(struct.unpack_from('<H',data,p)[0])
    if len(set(shapes))!=1:raise ValueError('Unexpected sprite display list')
    shape=by_id[shapes[0]]
    if shape['tag']!=2:raise ValueError('Unexpected shape version')
    pos=shape['content_offset']+2
    pos+=rect_size(data,pos)
    count=data[pos];pos+=1
    if count==255:count=struct.unpack_from('<H',data,pos)[0];pos+=2
    bitmap_ids=[]
    for unused in range(count):
        kind=data[pos];pos+=1
        if kind==0:pos+=3;continue
        if kind not in (0x40,0x41,0x42,0x43):raise ValueError('Unsupported fill style')
        bitmap_id=struct.unpack_from('<H',data,pos)[0];pos+=2
        pos+=matrix_size(data,pos)
        if bitmap_id in by_id and by_id[bitmap_id]['tag']==36:bitmap_ids.append(bitmap_id)
    if len(set(bitmap_ids))!=1:raise ValueError('Expected exactly one owned bitmap fill')
    bitmap_id=bitmap_ids[0]
    bitmap=by_id[bitmap_id]
    if bitmap['tag']!=36:raise ValueError('Expected lossless2 bitmap')
    pos=bitmap['content_offset'];rid,fmt,width,height=struct.unpack_from('<HBHH',data,pos)
    if rid!=bitmap_id or fmt!=5 or not(4<=width<=256 and 4<=height<=256):raise ValueError('Unexpected bitmap format/dimensions')
    span_start=pos+7;span_size=bitmap['bytes']-7
    if len(zlib.decompress(data[span_start:span_start+span_size]))!=width*height*4:raise ValueError('Unexpected bitmap stride')
    return dict(bitmap_character_id=bitmap_id,width=width,height=height,span_offset=span_start,span_size=span_size,bitmap_tag_offset=bitmap['offset'])

def mapping(name):
    name=name.lower().removeprefix('buttons.').removeprefix('btn_').removesuffix('_mc').replace('_highlight','')
    name=name.removesuffix('_ps').removesuffix('_xb')
    singles={'ue_digital_one':'cross','ue_digital_two':'circle','ue_digital_three':'square','ue_digital_four':'triangle','left_bumper':'l1','left_trigger':'l2','right_bumper':'r1','right_trigger':'r2','start':'options','select':'touchpad','las_c':'l3','ras_c':'r3'}
    if name in singles:return {'kind':'key','input_ids':[singles[name]]}
    if name=='left_right_bumper':return {'kind':'chord','input_ids':['l1','r1']}
    if name=='left_right_trigger':return {'kind':'chord','input_ids':['l2','r2']}
    for prefix,group in [('las','move'),('ras','look')]:
        if not name.startswith(prefix):continue
        suffix=name[len(prefix):].removeprefix('_')
        directions={'':'uldr','a':'uldr','u':'u','d':'d','l':'l','r':'r','rl':'lr','ud':'ud','url':'ulr','left_arrow':'l','right_arrow':'r'}
        if suffix not in directions:return None
        ids=[group+'_'+{'u':'up','d':'down','l':'left','r':'right'}[d] for d in directions[suffix]]
        return {'kind':'key' if len(ids)==1 else 'directions','input_ids':ids}
    return None

def untouched_hash(data,rows):
    digest=hashlib.sha256();pos=0
    for row in sorted(rows,key=lambda r:r['span_offset']):
        if row['span_offset']<pos:raise ValueError('Overlapping bitmap ownership')
        digest.update(data[pos:row['span_offset']]);pos=row['span_offset']+row['span_size']
    digest.update(data[pos:]);return digest.hexdigest()

def make_manifest(raw,resource):
    decoded=decode_cws(raw);records,by_id,exports=parse(decoded);unique={};unmapped=[]
    for export in exports:
        action=mapping(export['name'])
        if action is None:unmapped.append(export);continue
        bitmap=sprite_bitmap(decoded,by_id,export['character_id']);cid=bitmap['bitmap_character_id']
        if cid in unique:
            if unique[cid]['input_ids']!=action['input_ids'] or unique[cid]['kind']!=action['kind']:raise ValueError('Aliased bitmap has conflicting inputs')
            unique[cid]['exports'].append(export['name'])
        else:unique[cid]=dict(bitmap,**action,exports=[export['name']])
    rows=sorted(unique.values(),key=lambda row:row['span_offset'])
    result={'schema':1,'resource':resource,'original_sha256':sha(raw),'decoded_sha256':sha(decoded),'decoded_length':len(decoded),'version':raw[3],'bitmap_rows':rows,'unmapped_exports':unmapped,'export_count':len(exports),'all_tag_metadata_sha256':sha(json.dumps(records,sort_keys=True).encode()),'untouched_decoded_sha256':untouched_hash(decoded,rows)}
    for row in rows:row['original_span_sha256']=sha(decoded[row['span_offset']:row['span_offset']+row['span_size']])
    return result

def short_key(value):
    value=value.split(',')[0].strip()
    if value.lower() in ('keypad enter','num enter'):return 'NENT'
    label=font_module.normalize_label(value)
    if '?' in label:raise ValueError('Unsupported/overlong key label: '+value)
    return label

def render(row,bindings):
    w,h=row['width'],row['height'];pixels=bytearray(w*h*4)
    def box(x,y,bw,bh,label):
        x,y,bw,bh=map(int,(x,y,bw,bh))
        if bw<5 or bh<7:raise ValueError('Bitmap key tile too small')
        for py in range(max(0,y),min(h,y+bh)):
            for px in range(max(0,x),min(w,x+bw)):
                border=px in (x,x+bw-1) or py in (y,y+bh-1)
                color=(255,55,62,70) if border else (255,255,255,255)
                off=(py*w+px)*4;pixels[off:off+4]=bytes(color) # premultiplied ARGB
        cell_x=max(1,(bw-2)//max(1,(len(label)*6-1)))
        cell_y=max(1,min((bh-2)//7,cell_x*2))
        tw=(len(label)*6-1)*cell_x;th=7*cell_y
        if tw>bw or th>bh:raise ValueError('Key label cannot fit losslessly: '+label)
        left=x+(bw-tw)//2;top=y+(bh-th)//2
        for index,letter in enumerate(label):
            for fy,bits in enumerate(FONT[letter]):
                for fx,bit in enumerate(bits):
                    if bit!='1':continue
                    for dy in range(cell_y):
                        for dx in range(cell_x):
                            px=left+(index*6+fx)*cell_x+dx;py=top+fy*cell_y+dy
                            if not(0<=px<w and 0<=py<h):raise ValueError('Font out of bounds')
                            off=(py*w+px)*4;pixels[off:off+4]=bytes((255,35,42,50))
    labels=[short_key(bindings[key]) for key in row['input_ids']]
    if row['kind']=='key':box(0,0,w,h,labels[0])
    elif row['kind']=='chord':
        if w>=h*1.5:
            bw=(w-5)//2;box(0,0,bw,h,labels[0]);box(w-bw,0,bw,h,labels[1])
            # A visible plus separates simultaneous shoulder modifiers.
            for px,py in [(w//2,h//2-1),(w//2,h//2),(w//2,h//2+1),(w//2-1,h//2),(w//2+1,h//2)]:pixels[(py*w+px)*4:(py*w+px)*4+4]=bytes((255,35,42,50))
        else:
            bh=(h-5)//2;box(0,0,w,bh,labels[0]);box(0,h-bh,w,bh,labels[1])
            for px,py in [(w//2,h//2-1),(w//2,h//2),(w//2,h//2+1),(w//2-1,h//2),(w//2+1,h//2)]:pixels[(py*w+px)*4:(py*w+px)*4+4]=bytes((255,35,42,50))
    elif row['kind']=='directions':
        bw=max(5,w//3);bh=max(7,h//3)
        for key,label in zip(row['input_ids'],labels):
            suffix=key.rsplit('_',1)[1]
            x=(w-bw)//2;y=(h-bh)//2
            if suffix=='left':x=0
            if suffix=='right':x=w-bw
            if suffix=='up':y=0
            if suffix=='down':y=h-bh
            box(x,y,bw,bh,label)
    else:raise ValueError('Unknown bitmap renderer')
    return bytes(pixels)

def build(raw,bindings,manifest):
    if sha(raw)!=manifest['original_sha256']:raise ValueError('Immutable SWF template hash mismatch')
    original=decode_cws(raw);result=bytearray(original);changed=[]
    for row in manifest['bitmap_rows']:
        start,size=row['span_offset'],row['span_size']
        if sha(original[start:start+size])!=row['original_span_sha256']:raise ValueError('Owned span mismatch')
        argb=render(row,bindings);packed=zlib.compress(argb,9)
        if len(packed)>size:raise ValueError('Bitmap does not fit fixed tag span')
        packed=packed+b'\0'*(size-len(packed))
        if zlib.decompress(packed)!=argb:raise ValueError('Lossless bitmap roundtrip failed')
        result[start:start+size]=packed
        changed.append({'bitmap_character_id':row['bitmap_character_id'],'exports':row['exports'],'keys':[bindings[key].split(',')[0].strip() for key in row['input_ids']],'packed_bytes':len(packed.rstrip(b'\0')),'available_bytes':size})
    result=bytes(result)
    if len(result)!=len(original) or result[:8]!=original[:8]:raise ValueError('SWF header changed')
    records,by_id,exports=parse(result)
    if sha(json.dumps(records,sort_keys=True).encode())!=manifest['all_tag_metadata_sha256']:raise ValueError('SWF tag metadata changed')
    if untouched_hash(result,manifest['bitmap_rows'])!=manifest['untouched_decoded_sha256']:raise ValueError('Non-owned SWF bytes changed')
    wrapped=b'CWS'+raw[3:8]+zlib.compress(result[8:],9)
    if len(wrapped)>len(raw):raise ValueError('CWS does not fit fixed archive resource span')
    compressed_size=len(wrapped);wrapped+=b'\0'*(len(raw)-len(wrapped))
    if decode_cws(wrapped)!=result:raise ValueError('CWS roundtrip failed')
    return wrapped,{'owned_bitmaps':len(changed),'mapped_exports':sum(len(row['exports']) for row in manifest['bitmap_rows']),'resource_size':len(wrapped),'cws_used_bytes':compressed_size,'unowned_decoded_sha256':untouched_hash(result,manifest['bitmap_rows']),'all_tag_metadata_sha256':manifest['all_tag_metadata_sha256'],'changed':changed}
