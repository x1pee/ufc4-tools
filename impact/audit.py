"""Static NOA checks and numeric execution of the changed expression trees, no game."""
import math
import re
import struct
from impact_rules import BASE, REGIONS, OLD_JOINT, require, descriptor, CUTOFF, JOINT

# A limited grammar for these records only, including named args on the original macro.
ARITY = {'GETD':(2,3),'SETD':(3,4),'GETV':(1,), 'GETR':(1,),'SETR':(2,), 'CGTF':(2,),
         'CEQI':(2,), 'CEQF':(2,), 'CLTF':(2,), 'IFTE':(3,), 'IFT_':(2,), '_NOT':(1,),
         'LRPF':(3,), 'CLMF':(3,), 'CSTI':(1,), 'Azz2':(5,), 'PSSB':(3,), 'TSTR':(2,)}
def parse(text):
    tokens = re.findall(r'[^(),]+|[(),]',text)
    i = 0
    def read():
        nonlocal i
        key = tokens[i]
        i += 1
        require(key not in '(),', 'Missing argument')
        if i==len(tokens) or tokens[i]!='(':
            return key
        i += 1
        args = [read()]
        while tokens[i]==',':
            i += 1
            args.append(read())
        require(tokens[i]==')', 'Unbalanced '+key)
        i += 1
        key = re.sub(r'^(?:@?\w+):(?=[A-Za-z_])','',key)
        op,_,num = key.partition(':')
        if num:
            require(op in ('_DO_','_ALL','_ANY','MAC_','AtER','MULF','DIVF','SUBF','ADDF','MAXF','MINF'),key)
            size = int(num) + (0 if op in ('_DO_','_ALL','_ANY') else 1)
            require(len(args)==size,'Bad variadic arity '+key+' '+str(len(args)))
        else:
            require(len(args) in ARITY.get(op,()), 'Bad fixed arity '+key+' '+str(len(args)))
        return op,args
    tree = read()
    require(i==len(tokens),'Trailing expression')
    return tree


def evaluate(t,ctx):
    if isinstance(t,str):
        if t.startswith('#'):
            return int(t[1:t.index('{')])
        return float(t)
    op,args = t
    def ev(k): return evaluate(args[k],ctx)
    if op=='GETV': return ctx[args[0]]
    if op=='GETR': return ctx.get('r0',ctx['pre'])
    if op=='GETD':
        k = args[1]
        if k.startswith('data_noa_'): return ctx['enabled']
        if k.startswith('Fighter_Injury_Swell_'): return ctx['swelling']
        if k.startswith('Fighter_Injury_Blood_'): return ctx['pre']
        if k.startswith('Tuneable_Injury_Blood_Cap_'): return 1.0
        if k.startswith('Tuneable_Injury_Blood_Probability_'): return 0.03
        if k=='Global_Injury_Cap': return ctx['cap']
        if k=='Pres_MatDamage_BloodSinceSwap': return ctx['floor']
        if k==JOINT.decode(): return float(OLD_JOINT.split(b',')[ev(2)])
        raise ValueError(k)
    if op=='MAC_':
        # The unchanged native macro reads the fighter rating and strike count.
        # Supply its combined multiplier as a test input, not a claim about a roster rating.
        require(args[0]=='FighterInjury.HasOccurred' and args[3]=='ApplyCutsMultiplier:1','Shared macro altered')
        return ctx['eStrikeDamage']>2 and ctx['eRandom']<=ev(1)*ev(2)*ctx['ratingFactor']
    if op=='_ALL': return all(evaluate(arg,ctx) for arg in args)
    if op=='_ANY': return any(evaluate(arg,ctx) for arg in args)
    if op=='_NOT': return not ev(0)
    if op=='IFTE': return ev(1 if ev(0) else 2)
    a = [evaluate(arg,ctx) for arg in args]
    if op=='LRPF': return a[0]+(a[1]-a[0])*a[2]
    if op=='CLMF': return max(a[1],min(a[0],a[2]))
    if op=='CGTF': return a[0]>a[1]
    if op=='CLTF': return a[0]<a[1]
    if op=='CEQI': return a[0]==a[1]
    if op=='SUBF': return a[0]-a[1]
    if op=='DIVF': return a[0]/a[1]
    if op=='ADDF': return sum(a)
    if op=='MULF': return math.prod(a)
    if op=='MINF': return min(a)
    raise ValueError(op)


def static_checks(before,after,records):
    require(len(before)==len(after) and CUTOFF in after,'Cleanup or size changed')
    require(after.count(b'Tuneable_BetweenRound_Regen_Injury_Blood')==9,'Cleanup references')
    require(before.count(b'MACi(_ALL:2(CLEF(GETV(eRandom),GETR(9)),CGTF(GETV(eStrikeDamage),2.0)))')>=1,
            'Native minimum changed')
    trees = {}
    undo = bytearray(after)
    for (region,kind),(p,ref,n) in records.items():
        end = after.index(b'\0',p)
        require(end<=p+n and not any(after[end:p+n+1]),'Slot overflow')
        require(descriptor(after,p,end-p)==ref,'Pointer changed')
        original = before[p:p+n].decode()
        text = after[p:end].decode()
        # Verify the event which supplies all 5 GETV values for each pair of rules.
        condref = ref - (16 if kind in ('add','scale') else 0)
        lst = BASE + struct.unpack_from('<Q',after,condref+32)[0]
        event = BASE + struct.unpack_from('<Q',after,lst)[0]
        require(after.startswith(b'Injury_Possible_Blood\0',event),'Wrong event')
        undo[ref+8:ref+16] = before[ref+8:ref+16]
        undo[p:p+n] = before[p:p+n]
        require(re.findall(r'SETD\([^,]+,[^,]+,',text)==re.findall(r'SETD\([^,]+,[^,]+,',original),'Writes changed')
        if kind=='cut':
            require(text.partition('MAC_:3')[0].removesuffix('_ANY:2(')==original.partition('MAC_:3')[0].removesuffix('_ANY:2('),'Routing changed')
        if kind=='scale':
            expected = original[original.index(',PSSB('):].replace('SUBF:1(GETR(0),1.0)',
                                        'MULF:1(1.7,SUBF:1(GETR(0),1.0))')
            require(text[text.index(',PSSB('):]==expected,'Unplanned emitter, timer or floor change')
        if kind=='add':
            require(text[text.index('GETD(DataCat_Tuneables,Tuneable_Injury_Blood_Cap_'):]
                    == original[original.index('GETD(DataCat_Tuneables,Tuneable_Injury_Blood_Cap_'):],'Cap or audio changed')
        for field in re.findall(r'GETD\(DataCat_Fighter,(\w+),',text):
            require(field.encode() in before,'Unknown field '+field)
        trees[region,kind] = parse(text)
    require(bytes(undo)==before,'A byte outside the 28 expressions or lengths changed')
    # No aliased string descriptor points into a shortened slot.
    for m in re.finditer(rb'(?=(.{3}\0{5})(.{2}\0\0)\2)',before,re.S):
        # BDP0 packs references on 8-byte boundaries relative to the data
        # section. A match one byte early reads both lengths multiplied by 256.
        if (m.start()-BASE)%8:
            continue
        ptr = BASE+int.from_bytes(m[1],'little')
        if ptr>=len(before) or not any(m[2]):continue
        for p,ref,n in records.values():
            require(not (p<ptr<=p+n), 'Interior string reference')
    return trees


def audit(before,after,records):
    tree = static_checks(before,after,records)
    count = 0
    peak = 0
    for hit in range(23):
        for level in (0,0.06,0.1,0.33,0.75,1.0):
            for strength in (0,2,2.01,3,7,12,100):
                active = 0
                for site,zone in REGIONS.items():
                    ctx = dict(eStrikeDamage=strength,eInjuryRegion=hit,eStrikeJoint=1,pre=level,cap=1,
                               eRandom=0.00001,swelling=0.8,enabled=True,ratingFactor=0.33)
                    fx = evaluate(tree[site,'spray'],ctx)
                    require(fx == (hit in zone and strength>2 and level>0.06),'Incorrect splash routing')
                    active += int(fx)
                    if hit>9 or strength<=2 or level>=1:
                        require(not evaluate(tree[site,'cut'],ctx), 'Cut on invalid event')
                    count += 1
                peak = max(active,peak)
                require(active<=2,'Too many plumes')
    examples = {}
    for site,zone in REGIONS.items():
        hit = zone[1] if site.endswith('Eye') else zone[0]
        ctx = dict(eStrikeDamage=12,eInjuryRegion=hit,eStrikeJoint=1,pre=0.0,cap=1,
                   eRandom=0.01,swelling=0,enabled=True,ratingFactor=0.5)
        cut = tree[site,'cut']
        add = tree[site,'add'][1][1][1][3]
        scale = tree[site,'scale'][1][0][1][1]
        mat = tree[site,'scale'][1][3][1][2]
        require(evaluate(cut,ctx),'Primary region unreachable: '+site)
        for override in ({'enabled':False},{'cap':0.0},{'eStrikeJoint':6},{'eStrikeJoint':7},
                         {'eRandom':0.2},{'eRandom':0.10,'eStrikeDamage':3}):
            require(not evaluate(cut,ctx|override),'Gate failure '+site+str(override))
        for override in ({'eRandom':0.2,'swelling':0.5},{'eRandom':0.4,'pre':0.25}):
            require(evaluate(cut,ctx|override),'Reopen failure')
        for joint in range(8):
            for pre in (0,0.1,0.55,0.90,1):
                prev_scale,prev_amount = 1,pre
                for d in (2.01,3,5,7,10,12,100):
                    sample = ctx|dict(eStrikeJoint=joint,eStrikeDamage=d,pre=pre)
                    val = evaluate(add,sample)
                    amplitude = evaluate(scale,sample)
                    floor = evaluate(mat,sample|dict(floor=4.0,r0=amplitude))
                    require(4.0<=floor<=6.46501 and (pre>0 or floor==4.0),'Mat accumulator out of bounds')
                    require(prev_scale<=amplitude<=2.45001 and prev_amount<=val<=1,'Non-monotone curve')
                    require(evaluate(add,sample|dict(cap=0.65))<=0.65,'Global cap ignored')
                    prev_scale,prev_amount=amplitude,val
                    count+=1
        series = []
        for _ in range(4):
            ctx['pre'] = evaluate(add,ctx)
            series.append(round(ctx['pre'],4))
        require(series[0]<0.5<=series[1]<0.7<=series[2] and series[2]==1,'Unexpected buildup')
        examples[site]=series
    return dict(expressions=len(tree),checks_on_numeric_inputs=count,peak_eligible_emitters=peak,
                series_if_accepted_damage12=examples,round_carryover=0,unchanged_outside_rules=True,
                simulated_macro_rating=True)
