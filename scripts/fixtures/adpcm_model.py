"""An independent reading of the ADPCM and GSM 6.10 blocks of WAV and AIFF-C, for the manifests' decoded_pcm_md5 and their cross-check (crosscheck_adpcm_gsm_pcm.py).

Written from the specifications apart from the analyzer: IMA's "Recommended Practices for Enhancing Digital Audio Compatibility in Multimedia Systems" (version 3.00:
the step table, the index adjustments and the series of additions that rebuild a difference), Microsoft's "Multimedia Standards Update" (April 1994: the block layouts of
Microsoft ADPCM and of IMA ADPCM in WAVE, the adaptation table), Apple's QuickTime File Format specification (the 34-byte packets of "ima4"), and ETSI GSM 06.10 as
libgsm 1.0.22 (Jutta Degener and Carsten Bormann, Technische Universitaet Berlin; the permissive notice is in THIRD-PARTY-NOTICES.md) implements it.
What the analyzer's decoders "adpcm" and "gsm610" output is the canonical layout of docs/design/decoders.md ("The PCM path"): the samples interleaved, signed 16 bits,
little-endian.

    decode(kind, channels, block_bytes, data, coefficients=())   {"samples", "md5", "bits", "format"} of the whole samples the data gives, per channel

kind is "ms", "ima-wav", "ima-qt", "gsm" or "gsm-wav49". The functions return the samples per channel (a list of lists) before they are interleaved.
"""

import hashlib
import struct

STEPS = [
    7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 19, 21, 23, 25, 28, 31, 34, 37, 41, 45, 50, 55, 60, 66, 73, 80, 88, 97, 107, 118, 130, 143, 157, 173, 190, 209, 230, 253, 279, 307, 337,
    371, 408, 449, 494, 544, 598, 658, 724, 796, 876, 963, 1060, 1166, 1282, 1411, 1552, 1707, 1878, 2066, 2272, 2499, 2749, 3024, 3327, 3660, 4026, 4428, 4871, 5358, 5894, 6484,
    7132, 7845, 8630, 9493, 10442, 11487, 12635, 13899, 15289, 16818, 18500, 20350, 22385, 24623, 27086, 29794, 32767,
]
INDEX = [-1, -1, -1, -1, 2, 4, 6, 8]
# No source states a limit for the delta a stream can drive up (an encoder keeps it near the step of the signal); the decoder saturates it, at the value that makes FFmpeg 6.1.1's
# output on a run of codes 7 followed by alternating 1 and 15 equal for three run lengths (a bracket of 2,783,000 to 3,096,000 measured black-box; (2^31 - 1) // 768 is in it).
MAX_DELTA = 2796202
ADAPTATION = [230, 230, 230, 230, 307, 409, 512, 614, 768, 614, 512, 409, 307, 230, 230, 230]


def clamp16(value):
    return max(-32768, min(32767, value))


def ima(code, predictor, index, rounding=False):
    """One IMA step: the series of additions of the recommendation, or (rounding=True) the product FFmpeg's WAVE decoder computes."""
    step = STEPS[index]
    if rounding:
        diff = ((2 * (code & 7) + 1) * step) >> 3
    else:
        diff = step >> 3
        if code & 4:
            diff += step
        if code & 2:
            diff += step >> 1
        if code & 1:
            diff += step >> 2
    predictor = clamp16(predictor - diff if code & 8 else predictor + diff)
    return predictor, max(0, min(88, index + INDEX[code & 7]))


def s16(data, at):
    return struct.unpack_from("<h", data, at)[0]


def ms_block(block, channels, coefficients):
    out = [[] for _ in range(channels)]
    if len(block) < 7 * channels:
        return out
    c1, c2, delta, s1, s2 = [], [], [], [], []
    at = 0
    for _ in range(channels):
        pair = coefficients[min(block[at], len(coefficients) - 1)]
        c1.append(pair[0])
        c2.append(pair[1])
        at += 1
    for target in (delta, s1, s2):
        for _ in range(channels):
            target.append(s16(block, at))
            at += 2
    for c in range(channels):
        out[c] += [s2[c], s1[c]]

    def sample(c, code):
        total = s1[c] * c1[c] + s2[c] * c2[c]
        predicted = -(-total // 256) if total < 0 else total // 256   # C division, toward zero
        value = clamp16(predicted + (code - 16 if code >= 8 else code) * delta[c])
        delta[c] = max(16, min(MAX_DELTA, (ADAPTATION[code] * delta[c]) >> 8))
        s2[c], s1[c] = s1[c], value
        return value

    for byte in block[at:]:
        if channels == 1:
            out[0] += [sample(0, byte >> 4), sample(0, byte & 15)]
        else:
            out[0].append(sample(0, byte >> 4))
            out[1].append(sample(1, byte & 15))
    return out


def ima_wav_block(block, channels, rounding=False):
    out = [[] for _ in range(channels)]
    if len(block) < 4 * channels:
        return out
    state = []
    for c in range(channels):
        state.append([s16(block, 4 * c), min(block[4 * c + 2], 88)])
        out[c].append(state[c][0])
    for g in range((len(block) - 4 * channels) // (4 * channels)):
        for c in range(channels):
            at = 4 * channels + (g * channels + c) * 4
            for byte in block[at:at + 4]:
                for code in (byte & 15, byte >> 4):
                    state[c][0], state[c][1] = ima(code, state[c][0], state[c][1], rounding)
                    out[c].append(state[c][0])
    return out


def ima_qt(data, channels, carry=False):
    """Packets of 34 bytes a channel. carry=True is FFmpeg's behavior, observed black-box: a packet whose step index equals the running one, and whose header predictor is
    within 127 of the running predictor, keeps the running predictor (the header holds the top 9 bits of it only)."""
    out = [[] for _ in range(channels)]
    running = [[0, 0] for _ in range(channels)]
    for p in range(0, len(data) - 34 * channels + 1, 34 * channels):
        for c in range(channels):
            packet = data[p + 34 * c:p + 34 * c + 34]
            word = packet[0] << 8 | packet[1]
            predictor = struct.unpack("<h", struct.pack("<H", word & 0xFF80))[0]
            index = min(word & 0x7F, 88)
            if carry and running[c][1] == index and abs(predictor - running[c][0]) <= 0x7F:
                predictor, index = running[c]
            for byte in packet[2:]:
                for code in (byte & 15, byte >> 4):
                    predictor, index = ima(code, predictor, index)
                    out[c].append(predictor)
            running[c] = [predictor, index]
    return out


# --- GSM 6.10 -----------------------------------------------------------------------------------

LAR_B2 = [0, 0, 4096, -5120, 188, -3584, -682, -2288]
LAR_MIN = [-32, -32, -16, -16, -8, -8, -4, -4]
LAR_INVA = [13107, 13107, 13107, 13107, 19223, 17476, 31454, 29708]
QLB = [3277, 11469, 21299, 32767]
FAC = [18431, 20479, 22527, 24575, 26623, 28671, 30719, 32767]
WIDTHS = [6, 6, 5, 5, 4, 4, 3, 3]


def add(a, b):
    return clamp16(a + b)


def sub(a, b):
    return clamp16(a - b)


def mult_r(a, b):
    return 32767 if a == -32768 and b == -32768 else (a * b + 16384) >> 15


class Gsm:
    def __init__(self):
        self.history = [0] * 280
        self.lar = [[0] * 8, [0] * 8]
        self.j = 0
        self.v = [0] * 9
        self.lag = 40
        self.msr = 0

    def frame(self, p):
        """160 samples from the 76 parameters of a frame (8 log-area ratios, then 4 times lag, gain, grid, maximum and 13 pulses)."""
        excitation = []
        history = self.history
        for j in range(4):
            lag, gain, grid, maximum = p[8 + 17 * j:12 + 17 * j]
            pulses = p[12 + 17 * j:25 + 17 * j]
            exponent = 0
            if maximum > 15:
                exponent = (maximum >> 3) - 1
            mantissa = maximum - (exponent << 3)
            if mantissa == 0:
                exponent, mantissa = -4, 7
            else:
                while mantissa <= 7:
                    mantissa = mantissa << 1 | 1
                    exponent -= 1
                mantissa -= 8
            shift = sub(6, exponent)
            rounding = 0 if shift - 1 >= 16 or shift - 1 < 0 else 1 << (shift - 1)
            erp = [0] * 40
            for i, code in enumerate(pulses):
                value = mult_r(FAC[mantissa], ((code << 1) - 7) << 12)
                value = add(value, rounding)
                erp[grid + 3 * i] = value >> shift
            nr = self.lag if lag < 40 or lag > 120 else lag
            self.lag = nr
            for k in range(40):
                history[120 + k] = add(erp[k], mult_r(QLB[gain], history[120 + k - nr]))
            excitation += history[120:160]
            history[0:120] = history[40:160]
        current = self.lar[self.j ^ 1]
        previous = self.lar[self.j]
        self.j ^= 1
        for i in range(8):
            value = (add(p[i], LAR_MIN[i]) << 10)
            value = (value + 32768) % 65536 - 32768
            value = mult_r(LAR_INVA[i], sub(value, LAR_B2[i]))
            current[i] = add(value, value)
        out = [0] * 160
        for first, count, mix in ((0, 13, 0), (13, 14, 1), (27, 13, 2), (40, 120, 3)):
            if mix == 0:
                larp = [add(add(previous[i] >> 2, current[i] >> 2), previous[i] >> 1) for i in range(8)]
            elif mix == 1:
                larp = [add(previous[i] >> 1, current[i] >> 1) for i in range(8)]
            elif mix == 2:
                larp = [add(add(previous[i] >> 2, current[i] >> 2), current[i] >> 1) for i in range(8)]
            else:
                larp = list(current)
            rrp = []
            for x in larp:
                m = 32767 if x == -32768 else abs(x)
                m = m << 1 if m < 11059 else m + 11059 if m < 20070 else add(m >> 2, 26112)
                rrp.append(-m if x < 0 else m)
            v = self.v
            for k in range(first, first + count):
                sri = excitation[k]
                for i in range(7, -1, -1):
                    sri = sub(sri, mult_r(rrp[i], v[i]))
                    v[i + 1] = add(v[i], mult_r(rrp[i], sri))
                out[k] = v[0] = sri
        for k in range(160):
            self.msr = add(out[k], mult_r(self.msr, 28180))
            value = add(self.msr, self.msr) & 0xFFF8
            out[k] = value - 65536 if value >= 32768 else value
        return out


def gsm_parameters(data, start, lsb_first):
    bit = start
    values = []

    def read(width):
        nonlocal bit
        value = 0
        for i in range(width):
            index = bit >> 3
            b = ((data[index] >> (bit & 7)) if lsb_first else (data[index] >> (7 - (bit & 7)))) & 1 if index < len(data) else 0
            value = value | b << i if lsb_first else value << 1 | b
            bit += 1
        return value

    for w in WIDTHS:
        values.append(read(w))
    for _ in range(4):
        for w in (7, 2, 2, 6):
            values.append(read(w))
        for _ in range(13):
            values.append(read(3))
    return values


def gsm(data, wav49):
    decoder = Gsm()
    out = []
    if not wav49:
        # A frame without the magic nibble 0xD is lost (libgsm refuses it): its samples are not output, the filters' state goes with it, and the five frames after it are decoded
        # and withheld (not output either).
        skip = 0
        for p in range(0, len(data) - 32, 33):
            if data[p] >> 4 != 0xD:
                decoder = Gsm()
                skip = 5
                continue
            frame = decoder.frame(gsm_parameters(data[p:p + 33], 4, False))
            if skip:
                skip -= 1
            else:
                out += frame
        return [out]
    for p in range(0, len(data), 65):
        block = data[p:p + 65]
        out += decoder.frame(gsm_parameters(block, 0, True))
        if len(block) >= 65:
            out += decoder.frame(gsm_parameters(block, 260, True))
    return [out]


def samples_of(kind, channels, block_bytes, data, coefficients=()):
    if kind in ("ms", "ima-wav"):
        columns = [[] for _ in range(channels)]
        for p in range(0, len(data), block_bytes):
            block = ms_block(data[p:p + block_bytes], channels, coefficients) if kind == "ms" else ima_wav_block(data[p:p + block_bytes], channels)
            for c in range(channels):
                columns[c] += block[c]
        return columns
    if kind == "ima-qt":
        return ima_qt(data, channels)
    return gsm(data, kind == "gsm-wav49")


def decode(kind, channels, block_bytes, data, coefficients=()):
    columns = samples_of(kind, channels, block_bytes, data, coefficients)
    count = len(columns[0])
    body = b"".join(struct.pack("<h", columns[c][i]) for i in range(count) for c in range(channels))
    return {"samples": count, "md5": hashlib.md5(body).hexdigest(), "bits": 16, "format": "integer"}
