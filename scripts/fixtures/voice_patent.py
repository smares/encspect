#!/usr/bin/env python3
"""The postfilter of US 6,941,263 B2 as a function of a frame's LPC (docs/design/wma-voice-decoding-microsoft.md, "Round 5: the patent's postfilter").

Steps, with the patent's column and line (US 6,941,263 B2, "Frequency domain postfiltering for quality enhancement of coded speech"):

  1. Tilt removal: mu = R(1) / R(0) over the coefficients, a'_i = a_i - 0.7 mu a_(i-1) for i = 1 to p and a'_(p+1) = -0.7 mu a_p (col. 6, l. 36 to 64).
  2. The coefficients, zero padded to N = 128, are transformed; H(k) is the inverse magnitude in dB, -20 log10 |A'(k)| (col. 6, l. 65 to col. 7, l. 12).
  3. Normalized: H^ = (H - Hmin) / (Hmax - Hmin) + 0.1 (col. 7, l. 13 to 18).
  4. T(k) = g |H^|^gamma with g = (ln 10 / 20 c) (Hmax - Hmin); c = 1.47 voiced, 1.3 unvoiced; gamma = 0.25 (col. 7, l. 19 to 34).
  5. Phase: the Hilbert transform of T (col. 7, l. 40 to 52), as the real cepstrum's minimum phase; F(k) = L(k) e^(j theta(k)) with L = e^T,
     that is L = 10^(q H^gamma), q = (Hmax - Hmin) / (20 c) (col. 7, l. 53 to 64).
  6. f = IDFT(F), kept for n = 0 to N - M, zero beyond (col. 8, l. 1 to 10); the patent leaves M open and M = 80, WMA Voice's half frame, gives 49 taps.
  7. Unit energy: g_n = g / sqrt(sum g^2) (col. 8, l. 11 to 18).

The patent states the phase step loosely (T taken to the time domain, multiplied by j and transformed back, without the sign split of a Hilbert
transform), so the phase is the standard minimum-phase construction and its sign a parameter: +1 is minimum phase, -1 its conjugate (maximum phase).
Standard library only.
"""

import cmath
import math

N = 128
M = 80
GAMMA = 0.25
C_VOICED = 1.47
C_UNVOICED = 1.3
TILT = 0.7
OFFSET = 0.1
WIDTH = 1.0
_cache = {}


def _fft(values, inverse=False):
    """Radix 2 transform of a list of complex values (inverse unnormalized)."""
    n = len(values)
    if n == 1:
        return list(values)
    even = _fft(values[0::2], inverse)
    odd = _fft(values[1::2], inverse)
    sign = 1 if inverse else -1
    out = [0j] * n
    for k in range(n // 2):
        t = cmath.exp(sign * 2j * math.pi * k / n) * odd[k]
        out[k] = even[k] + t
        out[k + n // 2] = even[k] - t
    return out


def tilt_factor(a):
    """R(1) / R(0) of the sequence 1, a_1, ..., a_p."""
    seq = [1.0] + list(a)
    return sum(seq[k] * seq[k + 1] for k in range(len(seq) - 1)) / sum(v * v for v in seq)


def inverse_db(a, tilt=TILT):
    """H(k), k = 0 to 64: the inverse magnitude of the tilt-removed A'(z) = 1 + sum a'_i z^-i in dB (cached per coefficient set)."""
    key = (tuple(a), tilt)
    if key not in _cache:
        seq = [1.0] + list(a)
        mu = tilt_factor(a)
        shifted = [seq[i] - tilt * mu * (seq[i - 1] if i else 0.0) for i in range(len(seq))] + [-tilt * mu * seq[-1]]
        spectrum = _fft([complex(v) for v in shifted] + [0j] * (N - len(shifted)))
        _cache[key] = [-20 * math.log10(max(abs(spectrum[k]), 1e-30)) for k in range(N // 2 + 1)]
    return _cache[key]


def patent_filter(a, gamma=GAMMA, c=C_UNVOICED, sign=1, tilt=TILT, offset=OFFSET, width=WIDTH, taps=N - M + 1):
    """The patent's filter taps (unit energy) for the LPC a_1 to a_p of A(z) = 1 + sum a_i z^-i, as a list of `taps` values."""
    h = inverse_db(a, tilt)
    hmin, hmax = min(h), max(h)
    span = max(hmax - hmin, 1e-12)
    q = span / (20 * c)
    log_l = [math.log(10) * q * (offset + width * (v - hmin) / span) ** gamma for v in h]
    full = log_l + log_l[-2:0:-1]
    cepstrum = [v.real / N for v in _fft([complex(v) for v in full], inverse=True)]
    fold = [cepstrum[0]] + [2 * cepstrum[n] for n in range(1, N // 2)] + [cepstrum[N // 2]] + [0.0] * (N // 2 - 1)
    phase = _fft([complex(v) for v in fold])
    spectrum = [cmath.exp(complex(p.real, sign * p.imag)) for p in phase]
    f = [v.real / N for v in _fft(spectrum, inverse=True)][:taps]
    norm = math.sqrt(sum(v * v for v in f))
    return [v / norm for v in f]
