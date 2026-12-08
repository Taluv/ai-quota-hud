from __future__ import annotations

from dataclasses import dataclass
from typing import List, Tuple


@dataclass(frozen=True)
class _VersionSpec:
    version: int
    size: int
    max_bytes: int
    blocks: int
    data_per_block: int
    ecc_per_block: int
    align_centers: Tuple[int, ...]


_SPECS: List[_VersionSpec] = [
    _VersionSpec(1, 21, 17, 1, 19, 7, ()),
    _VersionSpec(2, 25, 32, 1, 34, 10, (6, 18)),
    _VersionSpec(3, 29, 53, 1, 55, 15, (6, 22)),
    _VersionSpec(4, 33, 78, 1, 80, 20, (6, 26)),
    _VersionSpec(5, 37, 106, 1, 108, 26, (6, 30)),
    _VersionSpec(6, 41, 134, 2, 68, 18, (6, 34)),
]


def _build_gf_tables() -> Tuple[List[int], List[int]]:
    exp = [0] * 512
    log = [0] * 256
    x = 1
    for i in range(255):
        exp[i] = x
        log[x] = i
        x <<= 1
        if x & 0x100:
            x ^= 0x11D
    for i in range(255, 512):
        exp[i] = exp[i - 255]
    return exp, log


_GF_EXP, _GF_LOG = _build_gf_tables()


def _gf_mul(a: int, b: int) -> int:
    if a == 0 or b == 0:
        return 0
    return _GF_EXP[_GF_LOG[a] + _GF_LOG[b]]


def _compute_rs(data: bytes, ecc_len: int) -> bytes:
    gen = [0] * (ecc_len + 1)
    gen[0] = 1
    for i in range(ecc_len):
        root = _GF_EXP[i]
        for j in range(i + 1, 0, -1):
            gen[j] = gen[j - 1] ^ _gf_mul(gen[j], root)
        gen[0] = _gf_mul(gen[0], root)

    rem = [0] * ecc_len
    for byte in data:
        factor = byte ^ rem[0]
        rem[:-1] = rem[1:]
        rem[-1] = 0
        if factor != 0:
            for j in range(ecc_len):
                rem[j] ^= _gf_mul(gen[ecc_len - 1 - j], factor)
    return bytes(rem)


def _append_bits(bits: List[int], val: int, count: int) -> None:
    for i in range(count - 1, -1, -1):
        bits.append((val >> i) & 1)


def _is_mask_dark(mask: int, r: int, c: int) -> bool:
    if mask == 0:
        return (r + c) % 2 == 0
    if mask == 1:
        return r % 2 == 0
    if mask == 2:
        return c % 3 == 0
    if mask == 3:
        return (r + c) % 3 == 0
    if mask == 4:
        return ((r // 2) + (c // 3)) % 2 == 0
    if mask == 5:
        return ((r * c) % 2 + (r * c) % 3) == 0
    if mask == 6:
        return (((r * c) % 2) + ((r * c) % 3)) % 2 == 0
    if mask == 7:
        return (((r + c) % 2) + ((r * c) % 3)) % 2 == 0
    return False


def _draw_finder(m: List[List[bool]], is_fn: List[List[bool]], top: int, left: int, size: int) -> None:
    for dy in range(-1, 8):
        for dx in range(-1, 8):
            r = top + dy
            c = left + dx
            if 0 <= r < size and 0 <= c < size:
                dark = (0 <= dx <= 6 and 0 <= dy <= 6) and (
                    dx in (0, 6) or dy in (0, 6) or (2 <= dx <= 4 and 2 <= dy <= 4)
                )
                m[r][c] = dark
                is_fn[r][c] = True


def _draw_alignment(m: List[List[bool]], is_fn: List[List[bool]], cr: int, cc: int) -> None:
    for dy in range(-2, 3):
        for dx in range(-2, 3):
            dark = abs(dx) == 2 or abs(dy) == 2 or (dx == 0 and dy == 0)
            m[cr + dy][cc + dx] = dark
            is_fn[cr + dy][cc + dx] = True


def _write_format_info(m: List[List[bool]], mask: int) -> None:
    data = (1 << 3) | (mask & 7)
    rem = data
    for _ in range(10):
        rem = (rem << 1) ^ (((rem >> 9) & 1) * 0x537)
    bits = ((data << 10) | rem) ^ 0x5412
    size = len(m)

    for i in range(6):
        m[8][i] = bool((bits >> (14 - i)) & 1)
    m[8][7] = bool((bits >> 8) & 1)
    m[8][8] = bool((bits >> 7) & 1)
    m[7][8] = bool((bits >> 6) & 1)
    for i in range(9, 15):
        m[14 - i][8] = bool((bits >> (14 - i)) & 1)

    for i in range(7):
        m[size - 1 - i][8] = bool((bits >> (14 - i)) & 1)
    for i in range(7, 15):
        m[8][size - 15 + i] = bool((bits >> (14 - i)) & 1)


def _compute_penalty(m: List[List[bool]]) -> int:
    size = len(m)
    penalty = 0

    for r in range(size):
        run = 1
        for c in range(1, size):
            if m[r][c] == m[r][c - 1]:
                run += 1
                if run == 5:
                    penalty += 3
                elif run > 5:
                    penalty += 1
            else:
                run = 1

    for c in range(size):
        run = 1
        for r in range(1, size):
            if m[r][c] == m[r - 1][c]:
                run += 1
                if run == 5:
                    penalty += 3
                elif run > 5:
                    penalty += 1
            else:
                run = 1

    for r in range(size - 1):
        for c in range(size - 1):
            v = m[r][c]
            if m[r][c + 1] == v and m[r + 1][c] == v and m[r + 1][c + 1] == v:
                penalty += 3

    dark_count = sum(1 for row in m for cell in row if cell)
    pct = (dark_count * 100) // (size * size)
    penalty += (abs(pct - 50) // 5) * 10
    return penalty


def encode_qr(text: str) -> List[List[bool]]:
    payload = (text or "").encode("utf-8")
    spec = _SPECS[-1]
    for candidate in _SPECS:
        if len(payload) <= candidate.max_bytes:
            spec = candidate
            break
    else:
        payload = payload[: spec.max_bytes]

    total_data_bytes = spec.blocks * spec.data_per_block
    bits: List[int] = []
    _append_bits(bits, 0x4, 4)
    _append_bits(bits, len(payload), 8)
    for b in payload:
        _append_bits(bits, b, 8)

    max_bits = total_data_bytes * 8
    _append_bits(bits, 0, min(4, max_bits - len(bits)))
    while len(bits) % 8 != 0:
        bits.append(0)

    data_bytes = bytearray()
    for i in range(0, len(bits), 8):
        val = 0
        for k in range(8):
            val = (val << 1) | bits[i + k]
        data_bytes.append(val)

    pad_toggle = 0
    while len(data_bytes) < total_data_bytes:
        data_bytes.append(0xEC if pad_toggle == 0 else 0x11)
        pad_toggle ^= 1

    data_blocks = [
        bytes(data_bytes[i * spec.data_per_block : (i + 1) * spec.data_per_block])
        for i in range(spec.blocks)
    ]
    ecc_blocks = [_compute_rs(blk, spec.ecc_per_block) for blk in data_blocks]

    stream_bits: List[int] = []
    for i in range(spec.data_per_block):
        for blk in data_blocks:
            _append_bits(stream_bits, blk[i], 8)
    for i in range(spec.ecc_per_block):
        for blk in ecc_blocks:
            _append_bits(stream_bits, blk[i], 8)

    size = spec.size
    is_fn = [[False] * size for _ in range(size)]
    base = [[False] * size for _ in range(size)]

    _draw_finder(base, is_fn, 0, 0, size)
    _draw_finder(base, is_fn, 0, size - 7, size)
    _draw_finder(base, is_fn, size - 7, 0, size)

    for r in spec.align_centers:
        for c in spec.align_centers:
            if not is_fn[r][c]:
                _draw_alignment(base, is_fn, r, c)

    for i in range(8, size - 8):
        dark = i % 2 == 0
        if not is_fn[6][i]:
            base[6][i] = dark
            is_fn[6][i] = True
        if not is_fn[i][6]:
            base[i][6] = dark
            is_fn[i][6] = True

    base[size - 8][8] = True
    is_fn[size - 8][8] = True
    for i in range(9):
        if i != 6:
            is_fn[8][i] = True
            is_fn[i][8] = True
    for i in range(8):
        is_fn[8][size - 1 - i] = True
        if i < 7:
            is_fn[size - 1 - i][8] = True

    best_matrix: List[List[bool]] = base
    best_penalty = 10**9

    for mask in range(8):
        cand = [row[:] for row in base]
        bit_idx = 0
        upward = True
        right = size - 1
        while right >= 1:
            if right == 6:
                right = 5
            for step in range(size):
                r = (size - 1 - step) if upward else step
                for dx in range(2):
                    c = right - dx
                    if is_fn[r][c]:
                        continue
                    raw_bit = stream_bits[bit_idx] if bit_idx < len(stream_bits) else 0
                    bit_idx += 1
                    cand[r][c] = bool(raw_bit) ^ _is_mask_dark(mask, r, c)
            upward = not upward
            right -= 2

        _write_format_info(cand, mask)
        penalty = _compute_penalty(cand)
        if penalty < best_penalty:
            best_penalty = penalty
            best_matrix = cand

    return best_matrix
