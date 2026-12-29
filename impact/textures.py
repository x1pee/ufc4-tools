"""Pure transforms. Supply your own BC1 array or compressed BC3 droplet data."""
import math
import struct
from functools import lru_cache
from pathlib import Path
import sys
sys.path.insert(0,str(Path(__file__).resolve().parents[1]/'icons'))
from gnf_codec import metadata, morton
from compressed_codec import CapacityError, encode_gnf_wrapped, unpack

MICROTILE = tuple(morton(x, y) for y in range(8) for x in range(8))


def layout(data):
    expect = dict(width=2048, height=1024, pitch=2048, dataformat=35, numformat=9,
                  tilemode=13, lastlevel=7, dataoffset=256)
    if metadata(data) != expect or data[28:40] != bytes.fromhex('ac0fd7d604e0ff0000800000'):
        raise ValueError('Unexpected five-slice BC1 texture array')
    offset = expect['dataoffset']
    levels = []
    for level in range(8):
        width, height = 512 >> level, 256 >> level
        pitch = max(width, 8)
        plane_size = pitch * max(height, 8) * 8
        levels.append((offset, width, height, pitch, plane_size))
        offset += plane_size * 8
    if offset != len(data):
        raise ValueError('Unexpected mip alignment or depth padding')
    return levels


def linear_offsets(width, height, pitch):
    return [8 * (64 * ((y // 8) * (pitch // 8) + x // 8) +
                 MICROTILE[(y % 8) * 8 + x % 8])
            for y in range(height) for x in range(width)]


@lru_cache(maxsize=16384)
def read_mask(block):
    a, b, indices = struct.unpack('<HHI', block)
    if a <= b and indices & (indices >> 1) & 0x55555555:
        return None
    left, right = 31 - (a >> 11), 31 - (b >> 11)
    if a > b:
        values = (left, right, (left * 2 + right) // 3, (left + right * 2) // 3)
    else:
        values = (left, right, (left + right) // 2, 0)
    return tuple(values[(indices >> (2 * i)) & 3] for i in range(16))


def gray(ink):
    value = 31 - ink
    return (value << 11) | (((value << 1) | (value >> 4)) << 5) | value


@lru_cache(maxsize=16384)
def encode(ink):
    low, high = min(ink), max(ink)
    if low == high:
        return struct.pack('<HHI', gray(low), gray(low), 0)
    palette = (low, high, (2 * low + high) // 3, (low + 2 * high) // 3)
    indices = 0
    for i, value in enumerate(ink):
        index = min(range(4), key=lambda idx: (abs(palette[idx] - value), -palette[idx]))
        indices |= index << (2 * i)
    return struct.pack('<HHI', gray(low), gray(high), indices)


def spread(seed, width, height, radius, directional=True):
    horizontal = bytearray(len(seed))
    field = bytearray(len(seed))
    for i, value in enumerate(seed):
        if value < 5:
            continue
        y, x = divmod(i, width)
        for dx in range(max(-radius, -x), min(radius, width - x - 1) + 1):
            intensity = max(0, value * (radius + 1 - abs(dx)) // (radius + 1))
            if intensity > horizontal[i + dx]:
                horizontal[i + dx] = intensity
    up = max(1, radius // 2) if directional else radius
    down = max(1, (radius * 3) // 2) if directional else radius
    for i, value in enumerate(horizontal):
        if value < 2:
            continue
        y = i // width
        for dy in range(max(-up, -y), min(down, height - y - 1) + 1):
            reach = (up if dy < 0 else down) + 1
            intensity = value * (reach - abs(dy)) // reach
            dst = i + dy * width
            if intensity > field[dst]:
                field[dst] = intensity
    return field


def spread_mask(stock, active, reduction, radii=(0, 4, 8, 13, 18), directional=True, late_only=False):
    if len(stock) != len(active) or stock[:256] != active[:256]:
        raise ValueError('Source and installed GNF headers differ')
    levels = layout(stock)
    result = bytearray(active)
    coverage = []
    for level, (base, width, height, pitch, size) in enumerate(levels):
        offsets = linear_offsets(width, height, pitch)
        for layer, radius0 in enumerate(radii):
            if not radius0 or ((reduction >= 12 or late_only) and layer < 3):
                continue
            base_of_layer = base + size * layer
            old = [read_mask(stock[base_of_layer+o:base_of_layer+o+8]) for o in offsets]
            seed = bytearray(min(24, (max(p) * 4) // 5) if p else 0 for p in old)
            radius = max(1, (radius0 - reduction) >> level)
            field = spread(seed, width, height, radius, directional)
            added = 0
            for i, strength in enumerate(field):
                if strength < 2 or old[i] is None:
                    continue
                y, x = divmod(i, width)
                right = field[i + (x+1 < width)]
                bottom = field[i + (width if y+1 < height else 0)]
                diagonal = field[i + (width if y+1 < height else 0) + (x+1 < width)]
                ink = tuple(max(old[i][dy*4+dx], round(((4-dy) * ((4-dx)*strength + dx*right) +
                            dy * ((4-dx)*bottom + dx*diagonal)) / 16))
                            for dy in range(4) for dx in range(4))
                if ink == old[i]:
                    continue
                packed = encode(ink)
                off = base_of_layer + offsets[i]
                result[off:off+8] = packed
                if max(old[i]) == 0:
                    added += 1
            if level == 0:
                coverage.append(added)
        # The hardware allocates eight layers, with three padding layers.
        padding = base + size * 5
        if result[padding:base + size * 8] != active[padding:base + size * 8]:
            raise ValueError('Unexpected difference in array padding')
    if len(coverage) < 2 or not all(coverage):
        raise ValueError(f'No added coverage on a later texture stage: {coverage}')
    return bytes(result), coverage


def boost_droplets(stored):
    raw = unpack(stored)
    start = 8 + struct.unpack_from('<I', raw, 4)[0]
    texture_format = (struct.unpack_from('<I', raw, 20)[0] >> 20) & 63
    if raw[:4] != b'GNF ' or start != 256 or texture_format != 37 or (len(raw) - start) % 16:
        raise ValueError('Unexpected BC3 droplet texture')
    for gain in (35, 30, 25, 20, 15):
        modified = bytearray(raw)
        for pos in range(start, len(raw), 16):
            a, b = raw[pos:pos+2]
            left = min(255, (a * (100 + gain) + 50) // 100)
            right = min(255, (b * (100 + gain) + 50) // 100)
            if a > b:
                right = min(right, left - 1)
            modified[pos:pos+2] = bytes((left, right))
        try:
            return encode_gnf_wrapped(stored, modified), gain
        except CapacityError:
            continue
    raise ValueError('Droplet texture cannot be safely encoded in its original slot')
