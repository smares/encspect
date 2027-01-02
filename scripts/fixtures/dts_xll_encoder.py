"""An encoder of the DTS-HD lossless extension (XLL) for test fixtures, written from ETSI TS 102 114 V1.6.1 (clause and table numbers below are its) and sharing
nothing with the analyzer's C# code: from source samples at their resolution it makes the residuals (the inverse of 8.5.3 to 8.6.1), codes them segment by
segment (8.5.2, C.8) under a plan that names the code of every segment, and writes the channel set sub-headers, navigation index and common header (8.3).

The readings the text leaves open are those docs/design/dts-xll-decoding.md settled by running FFmpeg: the predictor's sign, the code of the first samples of a
segment that reuses segment 0's parameters, the unsigned least significant parts and their place (indexed by the original channel), and the band data CRC-16 words
(Table 8-2; the range of the CRC-16 over the least significant part is the least certain of them). One frequency band (at most 96 kHz) only.
"""

import statistics

import dts_model as m
from dts_model import crc16

SYNC = 0x41A29547
# The reflection coefficients by quantization index, in Q16 (8.5.4).
TABLE = [0, 3070, 5110, 7140, 9156, 11154, 13132, 15085, 17010, 18904, 20764, 22588, 24373, 26117, 27818, 29474, 31085, 32648, 34164, 35631, 37049, 38418,
         39738, 41008, 42230, 43404, 44530, 45609, 46642, 47630, 48575, 49477, 50337, 51157, 51937, 52681, 53387, 54059, 54697, 55302, 55876, 56421, 56937, 57426,
         57888, 58326, 58741, 59132, 59502, 59852, 60182, 60494, 60789, 61066, 61328, 61576, 61809, 62029, 62236, 62431, 62615, 62788, 62951, 63105, 63250, 63386,
         63514, 63635, 63749, 63855, 63956, 64051, 64140, 64224, 64302, 64376, 64446, 64512, 64573, 64631, 64686, 64737, 64785, 64830, 64873, 64913, 64950, 64986,
         65019, 65050, 65079, 65107, 65133, 65157, 65180, 65202, 65222, 65241, 65259, 65275, 65291, 65306, 65320, 65333, 65345, 65357, 65368, 65378, 65387, 65396,
         65405, 65413, 65420, 65427, 65434, 65440, 65446, 65451, 65456, 65461, 65466, 65470, 65474, 65478, 65481, 65485, 65488, 65491]
assert len(TABLE) == 128


class Bits:
    """Bits most significant first, kept as a list of strings (dts_model's integer is too slow for coded audio)."""

    def __init__(self):
        self.parts = []
        self.count = 0

    def put(self, value, width):
        assert 0 <= value < (1 << width), (value, width)
        if width:
            self.parts.append(format(value, f"0{width}b"))
            self.count += width

    def zeros_and_one(self, zeros):
        self.parts.append("0" * zeros + "1")
        self.count += zeros + 1

    def align(self):
        if self.count % 8:
            self.put(0, 8 - self.count % 8)

    def bytes(self):
        text = "".join(self.parts)
        text += "0" * (-len(text) % 8)
        return int(text, 2).to_bytes(len(text) // 8, "big") if text else b""


def fold(value):
    """C.8: the unsigned code of a signed value."""
    return value << 1 if value >= 0 else ((-value) << 1) - 1


class ChannelSet:
    """One channel set: pcm holds a list of samples for each channel, at the source resolution, in the order of the channel mask's bits.

    The other choices are by coded channel (the order of the stream, orig[c] being where channel c ends up): pairs holds a coefficient for each pair, adaptive a list of
    reflection coefficient indexes for each channel (empty for none), fixed an order of the fixed predictor, lsb and adjust a width and an adjustment by original channel."""

    def __init__(self, pcm, mask, rate=48000, resolution=24, storage=24, orig=None, pairs=None, adaptive=None, fixed=None, lsb=None, adjust=None,
                 primary=True, hier=True, dmix=None, residual=None, high=None, history=None, four_bands=False):
        n = len(pcm)
        self.pcm, self.mask, self.rate, self.resolution, self.storage = pcm, mask, rate, resolution, storage
        self.orig = orig
        self.pairs = pairs or [0] * (n // 2)
        self.adaptive = adaptive or [[] for _ in range(n)]
        self.fixed = fixed or [0] * n
        self.lsb = lsb or [0] * n
        self.adjust = adjust or [0] * n
        self.primary, self.hier, self.dmix = primary, hier, dmix
        # Above 96 kHz the set has two frequency bands: pcm is the lower one, high the upper one, history the upper one's seven decimator history samples per coded
        # channel, stored in history_bits bits each. high is a list of samples for each channel, coded without prediction, or a ChannelSet with choices of its own.
        if high is not None and not isinstance(high, ChannelSet):
            high = ChannelSet(high, mask, resolution=resolution, storage=storage)
        if high is not None:
            high.is_upper = True
        self.high, self.history, self.history_bits = high, history or [[0] * 7 for _ in range(n)], 32
        # Of the upper band: whether the set's embedded downmix is reversed in it too (bEmbDMixInExtBand).
        self.dmix_in_upper = True
        # Four bands (bXtraFreqBands): the three above the first are written alike, as high; for refusals only, since no filter for them is known.
        self.four_bands = four_bands
        self.residual = (1 << n) - 1 if residual is None else residual
        # What the header states where it differs from what the residuals were made with (damage).
        self.stated_orig = None
        self.stated_adaptive = None
        # Without a channel mask the sub-header states a position for each channel in its place (25 bits each, left at 0 here).
        self.states_mask = True
        self.is_upper = False

    @property
    def channels(self):
        return len(self.pcm)


def coefficients(indexes):
    """8.5.4: the direct form coefficients, that of the last sample first, from the reflection coefficient indexes."""
    reflection = [TABLE[i] if i >= 0 else -TABLE[-i] for i in indexes]
    result = []
    for order, k in enumerate(reflection):
        result = [result[i] + ((k * result[order - 1 - i] + (1 << 15)) >> 16) for i in range(order)] + [k]
    return result


def _predict(samples, indexes, order):
    """The residuals of one channel: the inverse of the decoder's sample = residual - clip24(prediction), or of the fixed predictor's running sums."""
    if indexes:
        lp = coefficients(indexes)
        out = list(samples)
        for n in range(len(lp), len(samples)):
            x = (sum(lp[k] * samples[n - 1 - k] for k in range(len(lp))) + (1 << 15)) >> 16
            x = ((x + (1 << 31)) & 0xFFFFFFFF) - (1 << 31)  # 8.5.4 casts to 32 bits before it limits.
            out[n] = samples[n] + max(-(1 << 23), min((1 << 23) - 1, x))
        return out
    out = list(samples)
    for _ in range(order):
        out = [out[0]] + [out[i] - out[i - 1] for i in range(1, len(out))]
    return out


def _residuals(s, fixed_width):
    """The stream's residuals (by coded channel) and least significant values (by original channel) of a set: the inverse of 8.5.5 and 8.6.1."""
    n = s.channels
    msb, lsb = [], []
    for c in range(n):
        width = fixed_width or s.lsb[c]
        adjust = s.adjust[c]
        if fixed_width:
            shift = fixed_width
        else:
            shift = width - 1 + adjust if width and adjust else width + adjust
        # The bits an adjustment removed are not coded, so the source has to hold zeros there for the output to equal it.
        assert all(v & ((1 << adjust) - 1) == 0 for v in s.pcm[c]), "an adjusted channel's removed bits are not zero"
        msb.append([v >> shift for v in s.pcm[c]])
        lsb.append([(v & ((1 << shift) - 1)) >> adjust for v in s.pcm[c]])
    orig = s.orig or list(range(n))
    coded = [msb[orig[c]] for c in range(n)]
    for pair, a in enumerate(s.pairs):
        if a:
            coded[2 * pair + 1] = [d - ((a * b + 4) >> 3) for b, d in zip(coded[2 * pair], coded[2 * pair + 1])]
    residual = [_predict(c, s.adaptive[i], s.fixed[i]) for i, c in enumerate(coded)]
    return residual, lsb


def _width(values):
    """The bits a linear code needs for values; 1 is not representable (a nonzero ABIT stands for one more bit)."""
    bits = max((fold(v).bit_length() for v in values), default=0)
    return 0 if bits == 0 else max(2, bits)


def _best_k(values, limit):
    codes = [fold(v) for v in values]
    return min(range(limit), key=lambda k: sum((u >> k) + 1 + k for u in codes)) if codes else 0


def _abit_bits(s, sets):
    bits = 5 if s.storage > 16 else 4 if s.storage > 8 else 3
    return bits + 1 if (sets > 1 or s.high is not None or s.is_upper) and bits < 5 else bits


def _parameters(s, sets, residual, ranges, plan):
    """The coding parameters of a segment's parameter sets under plan ('rice', 'linear', 'hybrid', 'joint-rice', 'joint-linear'), wide enough for every segment
    of ranges (the owner and the segments that reuse its parameters); part 1 is that of the first range where it is segment 0."""
    joint = plan.startswith("joint")
    rice = not plan.endswith("linear")
    nabit = _abit_bits(s, sets)
    highest = max((len(a) for a in s.adaptive), default=0)
    out = []
    groups = [list(range(s.channels))] if joint else [[c] for c in range(s.channels)]
    for group in groups:
        first = ranges[0][0] == 0
        part1 = (highest if joint else len(s.adaptive[group[0]])) if first else 0
        head, tail = [], []
        for start, end in ranges:
            for c in group:
                head += residual[c][start:start + part1]
                tail += residual[c][start + part1:end]
        # A hybrid code lists the samples far above the others and chooses its parameter for those that stay, as an encoder would.
        threshold = 16 * statistics.median(fold(v) for v in tail) if plan == "hybrid" and tail else None
        listed = [] if threshold is None else [v for v in tail if fold(v) > threshold]
        if listed:
            tail = [v for v in tail if fold(v) <= threshold]
        if rice:
            limit = min(28, 1 << nabit)
            k0, k1 = _best_k(head, limit), _best_k(tail, limit)
        else:
            k0, k1 = _width(head), _width(tail)
        aux = 0
        if plan == "hybrid":
            aux = max(1, max((fold(v).bit_length() for v in listed + tail), default=1))
        out.append(dict(rice=rice, k0=k0, k1=k1, aux=aux, part1=part1, threshold=threshold))
    return dict(joint=joint, groups=out)


def _code(bits, values, rice, k):
    for v in values:
        u = fold(v)
        if rice:
            bits.zeros_and_one(u >> k)
            bits.put(u & ((1 << k) - 1), k)
        else:
            assert u < (1 << k) if k else u == 0, (v, k)
            bits.put(u, k)


def _segment(s, sets, residual, segment, samples, parameters, reuse):
    """One channel set's most significant part of one segment (8.5.2.2, 8.5.2.3), byte aligned."""
    bits = _segment_bits(s, sets, residual, segment, samples, parameters, reuse)
    bits.align()
    return bits.bytes()


def _segment_bits(s, sets, residual, segment, samples, parameters, reuse):
    nabit = _abit_bits(s, sets)
    bits = Bits()
    if segment:
        bits.put(1 if reuse else 0, 1)
    if not reuse:
        bits.put(1 if parameters["joint"] else 0, 1)
        for g in parameters["groups"]:
            bits.put(1 if g["rice"] else 0, 1)
            if not parameters["joint"] and g["rice"]:
                bits.put(1 if g["aux"] else 0, 1)
                if g["aux"]:
                    bits.put(g["aux"] - 1, nabit)
        for g in parameters["groups"]:
            abit = (lambda k: k) if g["rice"] else (lambda k: 0 if k == 0 else k - 1)
            if segment == 0:
                bits.put(abit(g["k0"]), nabit)
            bits.put(abit(g["k1"]), nabit)
    start = segment * samples
    for c in range(s.channels):
        g = parameters["groups"][0 if parameters["joint"] else c]
        part1 = g["part1"]
        values = residual[c][start:start + samples]
        _code(bits, values[:part1], g["rice"], g["k0"])
        rest = values[part1:]
        if g["aux"] and g["rice"]:
            location = (samples - 1).bit_length()
            isolated = [i for i, v in enumerate(rest) if fold(v) > g["threshold"]][: (1 << location) - 1]
            bits.put(len(isolated), location)
            for i in isolated:
                bits.put(i, location)
            chosen = set(isolated)
            for i, v in enumerate(rest):
                if i in chosen:
                    bits.put(fold(v), g["aux"])
                else:
                    _code(bits, [v], True, g["k1"])
        else:
            _code(bits, rest, g["rice"], g["k1"])
    return bits


def _high_segment(s, sets, residual, segment, samples):
    """One channel set's part of one segment of the upper frequency band (8.5.2), with the decimator history behind the codes of the first segment (8.5.2.4)."""
    parameters = _parameters(s.high, sets, residual, [(segment * samples, (segment + 1) * samples)], "rice")
    bits = _segment_bits(s.high, sets, residual, segment, samples, parameters, False)
    if segment == 0:
        bits.put(s.history_bits - 1, 5)
        for channel in s.history:
            for value in channel:
                assert -(1 << (s.history_bits - 1)) <= value < 1 << (s.history_bits - 1)
                bits.put(value & ((1 << s.history_bits) - 1), s.history_bits)
    bits.align()
    return bits.bytes()


def _prediction(bits, s):
    """The pairwise decorrelation and predictors of one frequency band of a set, as its sub-header states them."""
    n = s.channels
    orig = s.stated_orig or s.orig
    pairwise = orig is not None or any(s.pairs)
    bits.put(1 if pairwise else 0, 1)
    if pairwise:
        for v in orig or range(n):
            bits.put(v, (n - 1).bit_length())
        for a in s.pairs:
            bits.put(1 if a else 0, 1)
            if a:
                bits.put(fold(a), 7)
    adaptive = s.stated_adaptive or s.adaptive
    for a in adaptive:
        bits.put(len(a), 4)
    for a, order in zip(adaptive, s.fixed):
        if not a:
            bits.put(order, 2)
    for a in adaptive:
        for index in a:
            bits.put(fold(index), 8)


def _set_header(s, hier_offset, mask_bits, size_bits, lsb_size, scalable, upper_lsb_size=0):
    """One channel set sub-header (8.3.2, Table 8-4) with its size and CRC-16."""
    n = s.channels
    bits = Bits()
    bits.put(0, 10)
    bits.put(n - 1, 4)
    bits.put(s.residual, n)
    bits.put(s.resolution - 1, 5)
    bits.put(s.storage - 1, 5)
    bits.put(m.MAX_SAMPLE_RATE_CODES[s.rate], 4)
    bits.put(0, 2)  # nFsInterpolate
    bits.put(0, 2)  # nReplacementSet
    bits.put(1 if s.primary else 0, 1)
    bits.put(1 if s.dmix else 0, 1)
    if s.dmix:
        bits.put(1 if s.dmix["embedded"] else 0, 1)
        if s.primary:
            bits.put(s.dmix.get("type", 1), 3)
    bits.put(1 if s.hier else 0, 1)
    if s.dmix:
        count = m.DMIX_PRIMARY_CHANNELS[s.dmix.get("type", 1)] * n if s.primary else hier_offset * (n + 1)
        # The codes are all 0 unless the set names them (9 bits each: the sign, 1 for positive, and the table's index plus 1).
        for code in s.dmix.get("codes", [0] * count):
            bits.put(code, 9)
    bits.put(1 if s.states_mask else 0, 1)  # bChMaskEnabled
    if s.states_mask:
        bits.put(s.mask, mask_bits)
    else:
        bits.put(0, 25 * n)
    assert (s.rate > 96000) == (s.high is not None)
    if s.high is not None:
        bits.put(1 if s.four_bands else 0, 1)  # bXtraFreqBands
    _prediction(bits, s)
    if scalable:
        bits.put(lsb_size, size_bits)
        for v in s.lsb:
            bits.put(v, 4)
        for v in s.adjust:
            bits.put(v, 4)
    for _ in range((3 if s.four_bands else 1) if s.high is not None else 0):
        _prediction(bits, s.high)
        if s.dmix and s.dmix["embedded"]:
            bits.put(1 if s.dmix_in_upper else 0, 1)  # bEmbDMixInExtBand
        split = any(s.high.lsb)
        bits.put(1 if split else 0, 1)  # bMSBLSBSplitEnInExtBands
        if split:
            bits.put(upper_lsb_size, size_bits)
            for v in s.high.lsb:
                bits.put(v, 4)
        adjusted = any(s.high.adjust)
        bits.put(1 if adjusted else 0, 1)  # bFlagScalableResExtBand
        if adjusted:
            for v in s.high.adjust:
                bits.put(v, 4)
    bits.align()
    raw = bytearray(bits.bytes() + b"\0\0")
    size = len(raw) - 1
    raw[0] = size >> 2
    raw[1] = (raw[1] & 0x3F) | ((size & 3) << 6)
    raw[-2:] = crc16(bytes(raw[:-2])).to_bytes(2, "big")
    return bytes(raw)


def frame(sets, segments_log, samples_log, plan, band_crc=0, fixed_width=0, alter=None, flip=None, scalable=None):
    """A lossless frame of 2 ** segments_log segments of 2 ** samples_log samples (the first set's rate).

    plan(segment, set index) names the code of a segment: 'rice', 'linear', 'hybrid', 'joint-rice', 'joint-linear' or 'reuse'. alter(segment, set, bytes) replaces a
    most significant part before its CRC-16 and the sizes are made; flip(segment, set, bytes) changes the finished segment data (CRC words included), keeping the length;
    both see the upper frequency band's data of set i as that of set len(sets) + i."""
    segments, samples = 1 << segments_log, 1 << samples_log
    residual, low = zip(*(_residuals(s, fixed_width) for s in sets))
    # A split upper band takes the common flag too (bScalableLSBs: "both ... are true"); scalable states the flag where it is to differ.
    if scalable is None:
        scalable = fixed_width > 0 or any(any(s.lsb) or any(s.adjust) or (s.high is not None and any(s.high.lsb)) for s in sets)
    # A fixed width shifts an upper band too, split or not (8.6.1, the assembling pseudo-code); an unsplit band's source then holds zeros there.
    upper = [None if s.high is None else _residuals(s.high, fixed_width) for s in sets]
    for s, values in zip(sets, upper):
        assert values is None or not fixed_width or any(s.high.lsb) or not any(v for part in values[1] for v in part), "an unsplit band under a fixed width holds low bits"
    upper_lsb_sizes = [0] * len(sets)
    data, sizes, lsb_sizes = [], [], [0] * len(sets)
    states = [None] * len(sets)
    for segment in range(segments):
        for i, s in enumerate(sets):
            per = samples * s.rate // sets[0].rate
            choice = plan(segment, i)
            if choice != "reuse":
                ranges = [(segment * per, (segment + 1) * per)]
                later = segment + 1
                while later < segments and plan(later, i) == "reuse":
                    ranges.append((later * per, (later + 1) * per))
                    later += 1
                states[i] = _parameters(s, len(sets), residual[i], ranges, choice)
            chunk = _segment(s, len(sets), residual[i], segment, per, states[i], choice == "reuse")
            if alter:
                chunk = alter(segment, i, chunk)
            if band_crc >= 1:
                chunk += crc16(chunk).to_bytes(2, "big")
            if scalable:
                bits = Bits()
                for c in range(s.channels):
                    width = s.lsb[c]
                    for v in low[i][c][segment * per:(segment + 1) * per]:
                        bits.put(v, width)
                bits.align()
                part = bits.bytes()
                lsb_sizes[i] = len(part)
                if band_crc >= 2 and part:
                    part += crc16(part).to_bytes(2, "big")
                chunk += part
            if flip:
                chunk = flip(segment, i, chunk)
            data.append(chunk)
            sizes.append(len(chunk))
    for _, segment in ((band, g) for band in range(3 if sets[0].four_bands else 1) for g in range(segments)):
        for i, s in enumerate(sets):
            if s.high is None:
                continue
            chunk = _high_segment(s, len(sets), upper[i][0], segment, samples)
            if alter:
                chunk = alter(segment, len(sets) + i, chunk)
            if any(s.high.lsb):
                bits = Bits()
                for c in range(s.channels):
                    for v in upper[i][1][c][segment * samples:(segment + 1) * samples]:
                        bits.put(v, s.high.lsb[c])
                bits.align()
                part = bits.bytes()
                upper_lsb_sizes[i] = len(part)
                chunk += part
            # Table 8-2: a band above the first has a CRC-16 only in mode 3, at its end.
            if band_crc == 3:
                chunk += crc16(chunk).to_bytes(2, "big")
            if flip:
                chunk = flip(segment, len(sets) + i, chunk)
            data.append(chunk)
            sizes.append(len(chunk))
    size_bits = max(max(sizes).bit_length() + 1, max(lsb_sizes + upper_lsb_sizes).bit_length() + 1)
    mask_bits = max(8, max(s.mask.bit_length() for s in sets))
    headers, offset = b"", 0
    for i, s in enumerate(sets):
        headers += _set_header(s, offset, mask_bits, size_bits, lsb_sizes[i], scalable, upper_lsb_sizes[i])
        offset += s.channels
    navigation = Bits()
    for size in sizes:
        navigation.put(size - 1, size_bits)
    navigation.align()
    index = navigation.bytes()
    index += crc16(index).to_bytes(2, "big")

    def common(total):
        bits = Bits()
        bits.put(SYNC, 32)
        bits.put(0, 4)  # nVersion - 1
        bits.put(0, 8)  # nHeaderSize - 1
        bits.put(23, 5)  # nBits4FrameFsize - 1
        bits.put(total - 1, 24)
        bits.put(len(sets) - 1, 4)
        bits.put(segments_log, 4)
        bits.put(samples_log, 4)
        bits.put(size_bits - 1, 5)
        bits.put(band_crc, 2)
        bits.put(1 if scalable else 0, 1)
        bits.put(mask_bits - 1, 5)
        if scalable:
            bits.put(fixed_width, 4)
        bits.align()
        raw = bytearray(bits.bytes() + b"\0\0")
        size = len(raw) - 1
        raw[4] = (raw[4] & 0xF0) | (size >> 4)
        raw[5] = (raw[5] & 0x0F) | ((size & 15) << 4)
        raw[-2:] = crc16(bytes(raw[4:-2])).to_bytes(2, "big")
        return bytes(raw)

    body = headers + index + b"".join(data)
    total = len(common(1)) + len(body)
    total += -total % 4
    out = common(total) + body
    return out + bytes(total - len(out))


def unit(xll, channels, speakers, rate, resolution, samples, core=None, delay=0):
    """One unit: an extension substream whose asset holds the lossless frame, alone (coding mode 1, Table 7-14) or beside a core component and a core frame.

    speakers is the asset's activity mask (Table 7-10)."""
    reference = 44100 if rate % 44100 == 0 else 48000
    duration = samples * reference // rate // 512 - 1
    asset = dict(channels=channels, mask=speakers, max_rate=rate, bit_resolution=resolution, raw={"xll": xll}, sizes={"xll": len(xll)})
    if core is None:
        asset.update(mode=1)
    else:
        asset.update(components=["core", "xll"], sizes={"core": 96, "xll": len(xll)}, xll_delay=delay)
    return (core or b"") + m.exss([asset], wide=True, ref_clock=1 if reference == 44100 else 2, duration_code=duration)


def _wave(n, period, amplitude):
    """A triangle wave of integers."""
    half = period // 2
    return [amplitude * (2 * abs((i % period) - half) - half) // half for i in range(n)]


def signal(count, bits, seed, amplitude=None, noise=64, spikes=0):
    """A channel of test audio of a resolution: a triangle wave with noise, and spikes of large values every spikes samples."""
    top = 1 << (bits - 1)
    amplitude = amplitude if amplitude is not None else top // 5
    state = 1 + seed * 7919
    out = []
    for i, w in enumerate(_wave(count, 37 + 6 * seed, amplitude)):
        state = (state * 1103515245 + 12345) & 0x7FFFFFFF
        value = w + ((state >> 8) % (2 * noise + 1)) - noise
        if spikes and i % spikes == spikes - 1:
            value += top // 3 if (i // spikes) % 2 else -(top // 3)
        out.append(max(-top, min(top - 1, value)))
    return out
