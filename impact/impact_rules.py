"""Visual impact rules for seven facial regions. Never opens an archive for writing."""
import re
import struct
JOINT = b'Tuneable_Injury_Blood_StrikeJoint_Probability_Multiplier'
CUTOFF = b'Tuneable_BetweenRound_Regen_Injury_Blood\0' + b'0.00\0'
BASE = 22228
REGIONS = {
    'LeftBrow': (0, 2), 'RightBrow': (1, 3), 'LeftEye': (2, 4), 'RightEye': (3, 5),
    'NoseBridge': (6, 7), 'Nostrils': (6, 7), 'Lip': (8, 9)
}
LABELS = 'left_brow right_brow left_eye right_eye left_cheek right_cheek left_nose right_nose lip lower_jaw'.split()
STRENGTH = 'CLMF(DIVF:1(SUBF:1(GETV(eStrikeDamage),2.0),10.0),0.0,1.0)'
ORIGINAL_AMOUNT = ('LRPF(GETD(DataCat_Tuneables,Tuneable_Injury_Blood_Amount_Min),'
                   'GETD(DataCat_Tuneables,Tuneable_Injury_Blood_Amount_Max),'
                   'CLMF(DIVF:1(GETV(eStrikeDamage),7.00),0.0,1.0))')
OLD_JOINT = b'5,5,4.75,5.0,5,5,0,0'


def require(ok, why):
    if not ok:
        raise ValueError(why)


def once(src, old, new):
    require(src.count(old) == 1, 'Unexpected source fragment: ' + old[:80])
    return src.replace(old, new, 1)


def blood(region):
    return f'GETD(DataCat_Fighter,Fighter_Injury_Blood_{region},GETV(eOpponent))'


def rewrite(kind, region, text):
    b = blood(region)
    if kind == 'cut':
        # Keep the original area, enabled flags, resistance, joint, game options and caps.
        old = ('LRPF(GETD(DataCat_Tuneables,Tuneable_Injury_Blood_ProbabilityVsDamage_Multiplier_0),'
               'GETD(DataCat_Tuneables,Tuneable_Injury_Blood_ProbabilityVsDamage_Multiplier_1),'
               + b + ')')
        out = once(text, old, f'LRPF(9.0,22.0,{b})')
        decay = 'POWF(0.9,MAC_(FighterInjury.NumDamagedRegions))'
        # Use the local residual swelling as a proxy after a wipe. No phantom blood,
        # extra timer, cross-fighter state or write to the injury/health system.
        local = {'Lip': 'LowerJaw', 'NoseBridge': 'Nose', 'Nostrils': 'Nose'}.get(
            region, region.replace('Brow', 'Forehead'))
        remaining = f'GETD(DataCat_Fighter,Fighter_Injury_Swell_{local},GETV(eOpponent))'
        out = once(out, decay, f'MULF:1(LRPF(0.60,2.4,{STRENGTH}),LRPF(1.0,2.1,{remaining}))')
        if region in ('Nostrils', 'NoseBridge'):
            # The old shortcut could open a cut on swelling alone, bypassing the
            # game's minimum strike and joint checks. Both sites now go via the macro.
            out = once(out, '_ANY:2(MAC_:3(FighterInjury.HasOccurred,', 'MAC_:3(FighterInjury.HasOccurred,')
            out = once(out, f',CGTF({remaining},0.5))', '')
        return out
    if kind == 'add':
        require(text.startswith(f'_DO_:5(SETR(0,{b}),'), 'Pre-hit register no longer present')
        # GETR(0) is the amount already present on THIS site before the event.
        return once(text, ORIGINAL_AMOUNT, f'MULF:2(LRPF(0.075,0.32,{STRENGTH}),LRPF(1.0,1.30,GETR(0)),'
                    'IFTE(CEQI(GETV(eStrikeJoint),#3{Elbow}),1.12,1.0))')
    if kind == 'spray':
        mask = ','.join(f'CEQI(GETV(eInjuryRegion),#{i}{{{LABELS[i]}}})' for i in REGIONS[region])
        # Region first. Empty sites, non-head contacts and weak brushes cannot start a plume.
        return (f'_ALL:4(_ANY:2({mask}),CGTF({b},0.06),CGTF(GETV(eStrikeDamage),2.0),'
                f'CLTF(GETV(eRandom),MULF:1(LRPF(0.52,1.0,{STRENGTH}),LRPF(0.45,0.98,{b}))))')
    require(kind == 'scale' and text.startswith('_DO_:4(SETR(0,LRPF('), 'Unexpected FX action')
    # Preserve the matching corner, emitters, reset timers and existing mat accumulator.
    prefix = text.split(',PSSB(', 1)[0]
    out = once(text, prefix, f'_DO_:4(SETR(0,LRPF(1.0,2.45,MULF:1({b},LRPF(0.22,1.0,{STRENGTH}))))')
    # Compensate for suppressing remote plumes. Only count actual regional FX.
    # Still uses the stock arena state machine; no new particle pass or decals.
    return once(out, 'SUBF:1(GETR(0),1.0)', 'MULF:1(1.7,SUBF:1(GETR(0),1.0))')


def originals(blob):
    for m in re.finditer(rb'[^\0]+', blob):
        s = m[0]
        if s.startswith(b'_ALL:4(') and b'InjuryProbability_Joint:GETD(DataCat_StrikeJoint,'+JOINT in s:
            kind = 'cut'
            region = re.search(rb'data_noa_Fighter_Injury_Blood_(\w+)_Enabled', s)[1]
        elif s.startswith(b'_DO_:5(') and ORIGINAL_AMOUNT.encode() in s:
            kind = 'add'
            region = re.search(rb'Fighter_Injury_Blood_(\w+),GETV\(eOpponent\)', s)[1]
        elif s.startswith((b'_ANY:1(_ALL:3(', b'_ALL:3(')) and b'Tuneable_FX_Blood_Particle_Probability_0' in s:
            kind = 'spray'
            region = re.search(rb'Fighter_Injury_Blood_(\w+),GETV\(eOpponent\)', s)[1]
        elif s.startswith(b'_DO_:4(SETR(0,LRPF(') and b'Tuneable_FX_Blood_Particle_Threshold' in s and b'PSSB(' in s:
            kind = 'scale'
            region = re.search(rb'Fighter_Injury_Blood_(\w+),GETV\(eOpponent\)', s)[1]
        else:
            continue
        require(region.decode() in REGIONS, 'Unknown regional expression')
        yield m.start(), kind, region.decode(), s.decode()


def descriptor(blob, pos, size):
    ptr = struct.pack('<Q', pos - BASE)
    ref = blob.index(ptr)
    require(blob.count(ptr) == 1 and 0 < pos-ref < 1750, f'Shared or missing descriptor at {pos}')
    require(struct.unpack_from('<II', blob, ref+8) == (size+1, size+1), 'Length mismatch')
    return ref


def build(blob):
    require(len(blob) == 3208752 and blob[8:12] == b'BDP0' and CUTOFF in blob, 'Unsupported baseline')
    result = bytearray(blob)
    records = {}
    for pos, kind, site, old in originals(blob):
        new = rewrite(kind, site, old)
        require(len(new) <= len(old), f'{kind} {site} string overflow {len(new)} > {len(old)}')
        ref = descriptor(blob, pos, len(old))
        require((site,kind) not in records, 'Duplicated rule')
        records[site,kind] = (pos, ref, len(old))
        result[pos:pos+len(old)] = new.encode().ljust(len(old), b'\0')
        struct.pack_into('<II', result, ref+8, len(new)+1, len(new)+1)
    require(set(records) == {(s,k) for s in REGIONS for k in ('cut','add','spray','scale')}, 'Incomplete coverage')
    require(JOINT+b'\0'+OLD_JOINT+b'\0' in blob, 'Unsupported joint data')
    return bytes(result), records
