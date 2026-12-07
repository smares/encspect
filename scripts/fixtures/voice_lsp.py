#!/usr/bin/env python3
"""The 10 independent LSPs of the WMA Voice probes (make_voice_probes.py round 3, analyze_voice_impulse.py): the stage tables are read from
src/Encspect.Formats.Wma/Decoding/VoiceDecodingTables.cs, the dequantization is docs/design/wma-voice-decoding.md's ("LSPs"), the greedy
quantizer picks the stage indexes nearest a target set, and lpc() converts angles to the synthesis filter's coefficients. numpy only."""

import math
import pathlib
import re

import numpy as np

ROOT = pathlib.Path(__file__).resolve().parents[2]
TABLES = ROOT / "src" / "Encspect.Formats.Wma" / "Decoding" / "VoiceDecodingTables.cs"
MULTIPLIERS = (5.2187144800e-3, 1.4626986422e-3, 9.6179549166e-4, 1.1325736225e-3)
BASES = (-0.215522, -0.061646, -0.033486, -0.057408)
ROWS = (256, 64, 32, 32)
_cache = {}


def _table(name):
    if name not in _cache:
        text = TABLES.read_text()
        body = re.search(r"\b" + name + r"\s*=\s*\[(.*?)\];", text, re.S).group(1)
        _cache[name] = np.array([float(x) for x in re.findall(r"-?\d+(?:\.\d+)?(?:[eE][-+]?\d+)?", re.sub(r"//.*", "", body))])
    return _cache[name]


def stages_table():
    return _table("LspIndependent10").reshape(sum(ROWS), 10)


def mean():
    return _table("MeanLsp10")[:10]


def dequantize(stages):
    """The frame's 10 LSP angles (radians) from its four stage indexes, with the mean and the stabilization."""
    t = stages_table()
    row = 0
    lsp = np.zeros(10)
    for j in range(4):
        lsp += BASES[j] * math.pi + MULTIPLIERS[j] * t[row + stages[j]]
        row += ROWS[j]
    lsp = lsp + mean()
    return stabilize(lsp)


def stabilize(lsp):
    lsp = lsp.copy()
    lsp[0] = max(lsp[0], 0.0015 * math.pi)
    for k in range(1, 10):
        lsp[k] = max(lsp[k], lsp[k - 1] + 0.0125 * math.pi)
    lsp[9] = min(lsp[9], 0.9985 * math.pi)
    if np.any(np.diff(lsp) < 0):
        lsp.sort()
    return lsp


def quantize(target):
    """The stage indexes (greedy, stage by stage) whose dequantized set is nearest the target angles."""
    t = stages_table()
    residual = np.asarray(target, dtype=float) - mean()
    row = 0
    out = []
    for j in range(4):
        cand = BASES[j] * math.pi + MULTIPLIERS[j] * t[row:row + ROWS[j]]
        k = int(np.argmin(np.sum((cand - residual) ** 2, axis=1)))
        out.append(k)
        residual = residual - cand[k]
        row += ROWS[j]
    return tuple(out)


def lpc(omega):
    """A(z) = 1 + sum a[j] z^-(j+1) of the LSP angles, as an array of 11 coefficients starting with 1."""
    f1 = np.array([1.0])
    f2 = np.array([1.0])
    for i in range(5):
        f1 = np.convolve(f1, [1, -2 * math.cos(omega[2 * i]), 1])
        f2 = np.convolve(f2, [1, -2 * math.cos(omega[2 * i + 1]), 1])
    p = np.convolve(f1, [1, 1])
    q = np.convolve(f2, [1, -1])
    return 0.5 * (p + q)[:11]
