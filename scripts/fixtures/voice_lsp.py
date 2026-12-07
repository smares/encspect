#!/usr/bin/env python3
"""The 10 independent LSPs of the WMA Voice probes (make_voice_probes.py round 3, analyze_voice_impulse.py): the stage tables are read from
src/Encspect.Formats.Wma/Decoding/VoiceDecodingTables.cs, the dequantization is docs/design/wma-voice-decoding.md's ("LSPs"), the greedy
quantizer picks the stage indexes nearest a target set, and lpc() converts angles to the synthesis filter's coefficients. Standard library only
(the Windows runner has no numpy)."""

import math
import pathlib
import re

ROOT = pathlib.Path(__file__).resolve().parents[2]
TABLES = ROOT / "src" / "Encspect.Formats.Wma" / "Decoding" / "VoiceDecodingTables.cs"
MULTIPLIERS = (5.2187144800e-3, 1.4626986422e-3, 9.6179549166e-4, 1.1325736225e-3)
BASES = (-0.215522, -0.061646, -0.033486, -0.057408)
ROWS = (256, 64, 32, 32)
_cache = {}


def _table(name):
    if name not in _cache:
        text = TABLES.read_text(encoding="utf-8")
        body = re.search(r"\b" + name + r"\s*=\s*\[(.*?)\];", text, re.S).group(1)
        _cache[name] = [float(x) for x in re.findall(r"-?\d+(?:\.\d+)?(?:[eE][-+]?\d+)?", re.sub(r"//.*", "", body))]
    return _cache[name]


def stages_table():
    flat = _table("LspIndependent10")
    if len(flat) != 10 * sum(ROWS) or not all(0 <= v <= 255 and v == int(v) for v in flat):
        raise ValueError("LspIndependent10 is not 384 rows of 10 byte values: the table's source text changed")
    return [flat[10 * r:10 * r + 10] for r in range(sum(ROWS))]


def mean():
    return _table("MeanLsp10")[:10]


def dequantize(stages):
    """The frame's 10 LSP angles (radians) from its four stage indexes, with the mean and the stabilization."""
    t = stages_table()
    row = 0
    lsp = mean()[:]
    for j in range(4):
        for k in range(10):
            lsp[k] += BASES[j] * math.pi + MULTIPLIERS[j] * t[row + stages[j]][k]
        row += ROWS[j]
    return stabilize(lsp)


def stabilize(lsp):
    lsp = list(lsp)
    lsp[0] = max(lsp[0], 0.0015 * math.pi)
    for k in range(1, 10):
        lsp[k] = max(lsp[k], lsp[k - 1] + 0.0125 * math.pi)
    lsp[9] = min(lsp[9], 0.9985 * math.pi)
    if any(lsp[k] < lsp[k - 1] for k in range(1, 10)):
        lsp.sort()
    return lsp


def quantize(target):
    """The stage indexes (greedy, stage by stage) whose dequantized set is nearest the target angles."""
    t = stages_table()
    residual = [a - b for a, b in zip(target, mean())]
    row = 0
    out = []
    for j in range(4):
        best = None
        for r in range(ROWS[j]):
            cand = [BASES[j] * math.pi + MULTIPLIERS[j] * t[row + r][k] for k in range(10)]
            d = sum((cand[k] - residual[k]) ** 2 for k in range(10))
            if best is None or d < best[0]:
                best = (d, r, cand)
        out.append(best[1])
        residual = [residual[k] - best[2][k] for k in range(10)]
        row += ROWS[j]
    return tuple(out)


def _convolve(a, b):
    out = [0.0] * (len(a) + len(b) - 1)
    for i, x in enumerate(a):
        for j, y in enumerate(b):
            out[i + j] += x * y
    return out


def lpc(omega):
    """A(z) = 1 + sum a[j] z^-(j+1) of the LSP angles, as a list of 11 coefficients starting with 1."""
    f1 = [1.0]
    f2 = [1.0]
    for i in range(5):
        f1 = _convolve(f1, [1, -2 * math.cos(omega[2 * i]), 1])
        f2 = _convolve(f2, [1, -2 * math.cos(omega[2 * i + 1]), 1])
    p = _convolve(f1, [1, 1])
    q = _convolve(f2, [1, -1])
    return [0.5 * (p[i] + q[i]) for i in range(11)]
