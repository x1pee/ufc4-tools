"""Pure native trace parser and strict SCOM/SANN -> original-stream resolver.

QUEUED timestamps are never emitted as audible captions. PROGRESS is gated by
an external, validated runtime state in the standalone producer.
"""
from __future__ import annotations
import csv,collections,math,re,struct

FLOAT=r'[-+]?(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][-+]?\d+)?'
QUEUED=re.compile(r'UFC4_SPEECH_QUEUED_V2 sid=(\d{1,10}) voice=(.*?) duration_s=('+FLOAT+r') counter_raw=(\d{1,10}) desc_a=([0-9a-fA-F]{1,16}) desc_b=([0-9a-fA-F]{1,16}) tsc=(\d{1,20}) voice_obj=([0-9a-fA-F]{1,16})(?=$|\s)')
PROGRESS=re.compile(r'UFC4_SPEECH_PROGRESS_V2 sid=(\d{1,10}) voice=(.*?) duration_s=('+FLOAT+r') counter_raw=(\d{1,10}) live_counter_raw=(\d{1,10}) voice_obj=([0-9a-fA-F]{1,16}) tsc=(\d{1,20})(?=$|\s)')
FREE=re.compile(r'UFC4_SPEECH_FREE_V3 voice=(.*?) voice_obj=([0-9a-fA-F]{1,16}) live_counter_raw=(\d{1,10}) last_counter_raw=(\d{1,10}) last_sid=(\d{1,10}) tsc=(\d{1,20}) site=([0-9a-fA-F]{1,8})(?=$|\s)')

def parse(line):
    m=QUEUED.search(line)
    if m:
        sid,voice,duration,counter,da,db,tsc,obj=m.groups()
        guid=(int(db,16)>>32).to_bytes(4,'big').decode('ascii','replace')
        e=dict(kind='queued',sid=int(sid),voice=voice,duration_s=float(duration),counter_raw=int(counter),desc_a=da,desc_b=db,stream=guid,tsc=int(tsc),voice_obj=obj.lower())
    else:
        m=PROGRESS.search(line)
        if m:
            sid,voice,duration,counter,live,obj,tsc=m.groups()
            e=dict(kind='progress',sid=int(sid),voice=voice,duration_s=float(duration),counter_raw=int(counter),live_counter_raw=int(live),tsc=int(tsc),voice_obj=obj.lower())
        else:
            m=FREE.search(line)
            if not m:return None
            voice,obj,live,last,sid,tsc,site=m.groups()
            e=dict(kind='free',sid=int(sid),voice=voice,duration_s=0.,counter_raw=int(last),live_counter_raw=int(live),tsc=int(tsc),voice_obj=obj.lower(),site=int(site,16))
    if not math.isfinite(e['duration_s']) or e['duration_s']<0 or e['duration_s']>600:return None
    if len(e['voice'])>160 or not 0<=e['sid']<=0xffffffff or e['counter_raw']>0xffffffff or not 0<e['tsc']<=0xffffffffffffffff:return None
    if e.get('live_counter_raw',0)>0xffffffff:return None
    return e

def counter_float(raw):return struct.unpack('<f',struct.pack('<I',raw))[0]

class Catalog:
    def __init__(self,path):
        self.rows=[];self.by_sid=collections.defaultdict(list);self.by_pair=collections.defaultdict(set)
        with open(path,newline='',encoding='utf-8-sig')as f:
            for raw in csv.DictReader(f):
                row=dict(bank=raw['bank'],sid=int(raw['sid']),offset=int(raw['actual_header_offset']),duration_s=float(raw['duration_seconds']),local_index=int(raw.get('subsong_local_index',-1)))
                if not row['bank'].startswith(('speech_samples_','buffer_samples')):continue
                self.rows.append(row);self.by_sid[row['sid']].append(row);self.by_pair[(row['bank'],row['sid'])].add(row['offset'])

    def key(self,row):
        pair=(row['bank'],row['sid']);key=row['bank']+':'+str(row['sid'])
        return key+'@'+str(row['offset'])if len(self.by_pair[pair])>1 else key

    def resolve(self,sid,stream,duration_s):
        if stream not in ('SCOM','SANN'):return None,'unsupported_stream'
        prefix='speech_samples_'if stream=='SCOM'else'buffer_samples'
        candidates=[r for r in self.by_sid.get(sid,[])if r['bank'].startswith(prefix)]
        if not candidates:return None,'unknown_sid'
        candidates=[r for r in candidates if abs(r['duration_s']-duration_s)<=.001]
        unique={(r['bank'],r['offset']):r for r in candidates}
        if not unique:return None,'duration_mismatch'
        if len(unique)>1:return None,'ambiguous_stream'
        row=next(iter(unique.values())).copy();row['speech_id']=self.key(row)
        return row,'resolved'

class Bridge:
    def __init__(self,catalog,clock,run_id,onset_offset_ms=0,validated_free_sites=(),stream_offsets_ms=None,free_offsets_ms=None,free_streams=None,free_stream_offsets_ms=None):
        self.catalog=catalog;self.clock=clock;self.run_id=run_id
        self.onset_offset_ns=round(onset_offset_ms*1e6)
        self.queued={};self.stats=collections.Counter();self.last_visible_voice=None;self.last_visible_tsc=0;self.last_visible_stream=None;self.serial=0
        self.validated_free_sites=frozenset(validated_free_sites)
        self.stream_offsets_ns={k:round(float(v)*1e6)for k,v in (stream_offsets_ms or{}).items()}
        self.free_offsets_ns={int(k):round(float(v)*1e6)for k,v in (free_offsets_ms or{}).items()}
        self.free_stream_offsets_ns={int(k):{stream:round(float(offset)*1e6)for stream,offset in offsets.items()}for k,offsets in (free_stream_offsets_ms or{}).items()}
        self.free_streams={int(k):frozenset(v)for k,v in (free_streams or{}).items()}
        if 0x1bc2851 in self.validated_free_sites:raise ValueError('Normal overlap FREE2851 is early; it must never clear captions.')

    def consume(self,line,now_ns):
        e=parse(line)
        if e is None:return []
        self.stats[e['kind']]+=1
        if e['kind']=='free':
            if e['site']not in self.validated_free_sites:
                self.stats['free_ignored_unvalidated_or_overlap']+=1;return []
            if self.last_visible_stream not in self.free_streams.get(e['site'],frozenset()):
                self.stats['free_unvalidated_stream']+=1;return []
            if e['voice_obj']!=self.last_visible_voice or e['tsc']<self.last_visible_tsc:return []
            stream=self.last_visible_stream
            self.queued={k:v for k,v in self.queued.items()if k[0]!=e['voice_obj']or v[0]['tsc']>e['tsc']}
            self.last_visible_voice=None;self.last_visible_stream=None;self.stats['validated_cancel_clear']+=1
            offset=self.free_stream_offsets_ns.get(e['site'],{}).get(stream,self.free_offsets_ns.get(e['site'],0))
            stamp_ns=self.clock.utc_ns(e['tsc'])+offset
            return [dict(type='clear',event_id=f'{self.run_id}:free:{e["voice_obj"]}:{e["tsc"]}',timestamp_utc=self.clock.iso_ns(stamp_ns),source='native_validated_cancel',stream=stream,native_voice_obj=e['voice_obj'],native_tsc=e['tsc'],native_free_site=e['site'])]
        key=(e['voice_obj'],e['counter_raw'])
        if e['kind']=='queued':
            row,reason=self.catalog.resolve(e['sid'],e['stream'],e['duration_s'])
            self.queued[key]=(e,row,reason)
            if len(self.queued)>8192:
                floor=e['tsc']-round(self.clock.hz*600)
                self.queued={k:v for k,v in self.queued.items()if v[0]['tsc']>=floor}
                if len(self.queued)>8192:self.queued.clear();self.stats['queue_capacity_reset']+=1
            self.stats['queued_'+reason]+=1
            return []
        request=self.queued.pop(key,None)
        if request is None:self.stats['progress_without_request']+=1;return []
        q,row,reason=request
        if q['sid']!=e['sid'] or q['voice']!=e['voice'] or q['tsc']>e['tsc']:
            self.stats['correlation_mismatch']+=1;return []
        if abs(q['duration_s']-e['duration_s'])>.001:
            self.stats['progress_duration_mismatch']+=1;return []
        # A delayed game update can consume several already-finished entries.
        # Only the actual current counter can create a fresh caption.
        if not math.isfinite(counter_float(e['live_counter_raw']))or e['counter_raw']!=e['live_counter_raw']:
            self.stats['backlog_entry']+=1;return []
        stamp_ns=self.clock.utc_ns(e['tsc'])+self.onset_offset_ns+self.stream_offsets_ns.get(q['stream'],0)
        if stamp_ns>now_ns+150_000_000:self.stats['future_progress']+=1;return []
        # Delivery can be late while a long original clip is still playing.
        # Preserve its real timestamp: the overlay selects the elapsed cue.
        # Expired clips cannot create a caption or clear a newer one.
        duration_s=row['duration_s']if row is not None else e['duration_s']
        if stamp_ns+round(duration_s*1e9)<=now_ns:
            self.stats['expired_progress']+=1;return []
        event_id=f'{self.run_id}:{e["voice_obj"]}:{e["counter_raw"]}:{e["tsc"]}'
        # A real new phrase also ends this voice's previous caption when its
        # own text is unavailable or its bank is outside the supported scope.
        out=[]
        if self.last_visible_voice==e['voice_obj']:
            out.append(dict(type='clear',event_id=event_id+':clear',timestamp_utc=self.clock.iso_ns(stamp_ns)))
            self.last_visible_voice=None;self.last_visible_stream=None
        if row is None:self.stats['progress_'+reason]+=1;return out
        duration=round(row['duration_s']*1000)
        if not 1<=duration<=120000:self.stats['invalid_duration']+=1;return []
        self.serial+=1
        # The current overlay is a single active bilingual caption. Do not let
        # an ended phrase persist if the next real phrase has no ASR entry yet.
        out.append(dict(event_id=event_id,speech_id=row['speech_id'],timestamp_utc=self.clock.iso_ns(stamp_ns),duration_ms=duration,speaker=e['voice'],source='native_progress_v2',stream=q['stream'],native_sid=e['sid'],native_voice_obj=e['voice_obj'],native_counter_raw=e['counter_raw'],native_tsc=e['tsc']))
        self.last_visible_voice=e['voice_obj'];self.last_visible_tsc=e['tsc'];self.last_visible_stream=q['stream'];self.stats['caption_events']+=1
        return out

class FileTail:
    """Short-lived read handles; no write/share lock held on a game log."""
    def __init__(self,path,start_at_end=True):
        self.path=path;self.offset=0;self.identity=None;self.pending=b'';self.start_at_end=start_at_end;self.first=True;self.skipping_line=False
    def drain(self):
        try:
            with open(self.path,'rb')as f:
                # On this Windows/Python build st_ctime_ns changes on append.
                # Device + file index identify the NTFS file across writes.
                s=__import__('os').fstat(f.fileno());identity=(s.st_dev,s.st_ino)
                if self.identity!=identity or s.st_size<self.offset:
                    self.offset=s.st_size if self.first and self.start_at_end else 0
                    self.identity=identity;self.pending=b'';self.first=False;self.skipping_line=False
                f.seek(self.offset);raw=f.read(262144);self.offset+=len(raw)
        except FileNotFoundError:return []
        if self.skipping_line:
            end=raw.find(b'\n')
            if end<0:return []
            raw=raw[end+1:];self.skipping_line=False
        parts=(self.pending+raw).split(b'\n');self.pending=parts.pop()
        if len(self.pending)>32768:self.pending=b'';self.skipping_line=True
        return [p.decode('utf-8','replace').rstrip('\r')for p in parts if len(p)<=32768 and b'UFC4_SPEECH_'in p]
