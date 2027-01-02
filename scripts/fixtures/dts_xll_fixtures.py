"""The coded lossless (XLL) fixtures of make_dts_fixtures.py, in tests/fixtures/dts/xll-coded: core-less extension substreams with real residuals, built by
dts_xll_encoder.py. Each undamaged fixture's manifest carries the MD5 of the source samples (pcm_md5), which crosscheck_dts_fixtures.py compares with FFmpeg's
decoded PCM, so two independent implementations of the specification witness it. FFmpeg does not compare the band data CRC-16 words, so their values and the
reports of their failures rest on the encoder and the text alone.
"""

import array
import hashlib
import random

import crosscheck_dts_core as core_streams
import dts_integer_core
import dts_lossless_fixtures as lossless
import dts_model as m
import dts_xll_encoder as xll
import mp4_boxes as mp4

FOLDER = "xll-coded"
STEREO_MASK, STEREO_ASSET = 0x06, 0x02
NAME = "DTS-HD Master Audio"
# Where FFmpeg puts each speaker bit of Table 6-22 in its output: front left, front right, front center, LFE, back pair, side pair.
WAVE_RANK = {0: 2, 1: 0, 2: 1, 5: 3, 7: 4, 8: 5, 6: 8, 3: 9, 4: 10, 9: 9, 10: 10}
SKIP_LIBDCA = {"libdca": "libdca reads raw DTS with a core only."}
CRC_NOTE = "ffmpeg does not compare the band data CRC-16 words, so it decodes the frames without an error"


def crosscheck(cc, core=False, core_channels=2, **extra):
    skip = {**({} if core else SKIP_LIBDCA), "ffprobe_bitrate": "ffmpeg's lossless decoder sets the bit rate to 0 so ffprobe lists none", **extra.pop("skip", {})}
    options = {"libdca_channels": core_channels} if core else {"libdca": False}
    return cc(ffprobe_bitrate=False, skip=skip, **options, **extra)


def _product(factor, value, down=False):
    """A product in units of 2 ** -23, rounded to the nearest with a tie up, or down."""
    return (factor * value + (1 << 22) - down) >> 23


# The rotations of the join of two frequency bands after the first step of its lattice: the outer and the inner factor of three lifting steps.
JOIN_ROTATIONS = [(20577, 41153), (-122631, -245210), (393647, 785564), (-904476, -1788164), (1696305, 3259333), (-2825313, -5074941), (4430736, 6928550)]


def join(low, high, history):
    """The samples of one channel above 96 kHz from its two frequency bands and the upper one's seven decimator history samples: the filter as observed in FFmpeg's
    output (docs/design/dts-xll-decoding.md, "Two frequency bands")."""
    delays = list(history)
    out = []
    for lo, hi in zip(low, high):
        q = lo - _product(1737338, hi)
        p = hi + _product(11863284, q, down=True)
        b = q - _product(5931642, p)
        a = p + b
        for (outer, inner), at in zip(JOIN_ROTATIONS, range(6, -1, -1)):
            x = a - _product(outer, b)
            y = b + _product(inner, x)
            a, b = x - _product(outer, y), y
            delays[at], a = a, delays[at]
        x = a + _product(6791313, b, down=True)
        y = _product(8204883, x, down=True) - b
        a, b = y, x - _product(6791313, y)
        out += [max(-(1 << 23), min((1 << 23) - 1, v)) for v in (a, b)]
    return out


def _samples(s):
    """The samples a decoder of the set gives, at the source resolution, channel by channel in the order of the mask's bits."""
    if s.high is None:
        return s.pcm
    top = 1 << (s.resolution - 1)
    out = [None] * s.channels
    for channel in range(s.channels):
        out[channel] = [max(-top, min(top - 1, v)) for v in join(s.pcm[channel], s.high.pcm[channel], s.history[channel])]
    return out


def pcm_md5(units_sets):
    """The MD5 of the source samples as FFmpeg's pcm_s32le output holds them after a shift to the storage width: interleaved in its channel order."""
    out = array.array("i")
    for sets in units_sets:
        channels = []
        for s in sets:
            speakers = [bit for bit in range(32) if s.mask & (1 << bit)]
            channels += [(WAVE_RANK[bit], [v << (s.storage - s.resolution) for v in samples]) for bit, samples in zip(speakers, _samples(s))]
        for frame in zip(*(samples for _, samples in sorted(channels, key=lambda c: c[0]))):
            out.extend(frame)
    return hashlib.md5(out.tobytes()).hexdigest()


class CoredSets:
    """Lossless channel sets coded against a core with content: the core frames, and for each unit the sets that code the sources' difference from the core.

    core_map names the channels coded against the core, counted through the sets. With downmix codes a later set is mixed into the channels of the sets before it
    (docs/design/dts-xll-core.md, "Where the core enters" and "Three sets")."""

    def __init__(self, source, amode, lff, core_map, codes=None, seed=11, is_first_silent=False, scale=(20, 60), pattern=None, doubled=False, xch=False, alone=None, later=None):
        """source(unit) gives the sets of the decoded samples; core_map[i] is the core channel of channel i, or None; codes and later are the downmix codes of the second and third set; is_first_silent leaves the first core frame
        without content. pattern(unit) gives, per core channel, the share of subbands predicted from their history (ADPCM), and whether the second channel takes its
        upper subbands from the first by joint intensity coding and the frame starts without predictor history (HFLAG 0); doubled sets run at twice the core's
        sampling frequency. xch adds XCh's center surround as one more core channel, in every third unit taking its upper subbands from the left surround by joint
        intensity coding; core_map counts it behind the primary channels, the LFE channel behind it. alone(unit) gives the channels that a unit codes as
        they are, without the core."""
        self.source, self.amode, self.lff, self.core_map, self.is_first_silent = source, amode, lff, core_map, is_first_silent
        self.codes = [None, codes, later]
        self.primary = m.primary_channels(amode)
        self.xch = xch
        channels = self.primary + xch
        self.pattern = pattern
        self.rng = random.Random(seed)
        self.core = dts_integer_core.Core(channels, lff > 0, doubled)
        self.options = dict(abits=[0, 1, 2, 3, 5, 8], adpcm=True, transient=False, scale=scale, spread=6, sel=[[1] * 10 for _ in range(channels)], shuff=[5] * channels)
        self.alone = alone or (lambda unit: set())
        self.units = {}

    def _unit(self, unit):
        if unit in self.units:
            return self.units[unit]
        assert unit == len(self.units), "units are made in order, since the core's state crosses them"
        primary = self.primary
        channels = primary + self.xch
        subs, vqsub, joinx = [20] * channels, [18] * channels, [0] * channels
        shares, is_joint, is_reset = self.pattern(unit) if self.pattern else ([0.5] * channels, False, False)
        if is_joint:
            subs[1], vqsub[1], joinx[1] = 12, 10, 1
        if self.xch and unit % 3 == 2:
            subs[primary], vqsub[primary], joinx[primary] = 12, 10, 4
        silent = unit == 0 and self.is_first_silent
        options = dict(self.options, abits=[0], adpcm=False) if silent else self.options
        vq = subs if silent else vqsub
        subframe = dict(ssc=2, channels=[core_streams.channel_values(self.rng, dict(options, share=shares[c]), c, subs, vq, joinx, 2) for c in range(channels)])
        if self.lff:
            subframe["lfe"] = [0 if silent else self.rng.randrange(-128, 128) for _ in range(8)]
            subframe["lfe_index"] = self.rng.randrange(124)
        description = dict(amode=self.amode, lff=self.lff, filts=1, hflag=0 if is_reset else 1, rate=15, subs=subs, vqsub=vq, joinx=joinx, adj={}, subframes=[subframe])
        if self.xch:
            # The core frame holds the primary channels, the XCh extension (6.4) the sixth with the same subframes.
            core = dict(description, subs=subs[:primary], vqsub=vqsub[:primary], joinx=joinx[:primary], subframes=[dict(subframe, channels=subframe["channels"][:primary])])
            extension = m.xch(p=m.defaults(amode=self.amode), subs=subs[primary] - 2, vqsub=vqsub[primary] - 1, joinx=joinx[primary], ssc=[2],
                              values=[dict(ssc=2, channels=[subframe["channels"][primary]])], core_subs=subs[:primary],
                              channel=dict(bhuff=[6], shuff=[6], thuff=[0], sel=self.options["sel"][primary:]))
            frame = m.values_frame(core, sel=self.options["sel"][:primary], thuff=[0] * primary, ext_id=0, ext=1, pcmr=0b101, extensions=[extension])
        else:
            frame = m.values_frame(description, sel=self.options["sel"], thuff=[0] * channels)
        self.units[unit] = (frame, self._coded(self.source(unit), self.core.decode(description), self.alone(unit)))
        return self.units[unit]

    def _coded(self, sources, planes, alone):
        tables = dts_integer_core.tables()
        round_shift = dts_integer_core.round_shift
        firsts = [sum(part.channels for part in sources[:k]) for k in range(len(sources))]

        def row(k, channel):
            """The codes of set k's downmix for a channel of the sets before it: its scale, then one coefficient for each channel of set k."""
            width = sources[k].channels + 1
            return self.codes[k][channel * width:][:width]

        def mixed_into(k):
            return [later for later in range(k + 1, len(sources)) if self.codes[later]]

        def sign(k, channel):
            return 1 if row(k, channel)[0] & 0x100 else -1

        # The reciprocal of a scale without its sign, which the core takes and a downmix coefficient does not.
        def inverse(k, channel):
            return tables["InverseDownmix"][(row(k, channel)[0] & 0xFF) - 1 - 40]

        def factor(channel, later, j):
            code = row(later, channel)[1 + j]
            if not code & 0xFF:
                return 0
            value = round_shift(inverse(later, channel) * tables["Downmix"][(code & 0xFF) - 1], 16)
            value = value if code & 0x100 else -value
            if later == 1 and len(sources) == 3 and self.codes[2]:
                value = round_shift(sign(2, channel) * inverse(2, channel) * value, 16)
                value = round_shift(sign(2, firsts[1] + j) * tables["Downmix"][(row(2, firsts[1] + j)[0] & 0xFF) - 1] * value, 15)
            return value

        # What each set's channels hold before the reversal, the last set first: the sources and what later sets mix into them.
        held = [None] * len(sources)
        for k in reversed(range(len(sources))):
            held[k] = []
            for i, samples in enumerate(sources[k].pcm):
                channel = firsts[k] + i
                mixed = [(factor(channel, later, j), held[later][j]) for later in mixed_into(k) for j in range(sources[later].channels)]
                held[k].append([v + sum(round_shift(f * other[n], 15) for f, other in mixed) for n, v in enumerate(samples)])

        coded = []
        for k, part in enumerate(sources):
            shift = 24 - part.resolution
            pcm, residual = [], 0
            for i, samples in enumerate(held[k]):
                channel = firsts[k] + i
                source = self.core_map[channel] if channel < len(self.core_map) else None
                if source is None or channel in alone:
                    pcm.append(samples)
                    residual |= 1 << i
                    continue
                core = planes[source]
                inverses = [sign(later, channel) * inverse(later, channel) for later in mixed_into(k)]
                if inverses:
                    scaled = inverses[0] if len(inverses) == 1 else round_shift(inverses[0] * inverses[1], 16)
                    core = [round_shift(v * scaled, 16) for v in core]
                # The core enters limited to 24 bits (docs/design/dts-xll-core.md, "Overflow").
                pcm.append([v - max(-(1 << 23), min((1 << 23) - 1, round_shift(core[n], shift))) for n, v in enumerate(samples)])
            coded.append(xll.ChannelSet(pcm, part.mask, resolution=part.resolution, storage=part.storage, rate=part.rate, primary=k == 0, residual=residual,
                                        dmix=dict(embedded=True, codes=self.codes[k]) if self.codes[k] else None))
        return coded

    def sets(self, unit):
        return self._unit(unit)[1]

    def frame(self, unit):
        return self._unit(unit)[0]


def tie_sets(units=2, count=1024):
    """make(unit) for a stereo set at 192 kHz in whose every sample one product of the joining filter is exactly a half of the last place."""
    constants = [1737338, 11863284, 5931642]
    for p, s in ((20577, 41153), (-122631, -245210), (393647, 785564), (-904476, -1788164), (1696305, 3259333), (-2825313, -5074941), (4430736, 6928550)):
        constants += [p, s, p]
    constants += [6791313, 8204883, 6791313]
    down = {1, 24, 25}
    rnd = random.Random(7)
    limit = (1 << 23) // 4

    def times(i, value):
        return (constants[i] * value + (1 << 22) - (i in down)) >> 23

    def pick():
        return rnd.randint(-limit, limit)

    def pair(delays):
        i = rnd.randrange(27)
        tie = ((1 << 22) // (constants[i] & -constants[i])) * rnd.choice((1, -1))
        if i < 3:
            if i == 0:
                high, low = tie, pick()
                return low, high
            if i == 1:
                high = pick()
                return tie + times(0, high), high
            q = pick()
            high = tie - times(1, q)
            return q + times(0, high), high
        k, j = divmod(i - 3, 3)
        a = pick() if k == 0 else delays[7 - k]
        if i == 4:
            b0 = pick()
            a = tie + times(3, b0)
        base, last = 3 + 3 * k, k == 7

        def operand(b):
            if j == 0:
                return b
            x = a + times(base, b) if last else a - times(base, b)
            return x if j == 1 else times(base + 1, x) - b if last else b + times(base + 1, x)

        low, high = -(1 << 28), 1 << 28
        sign = 1 if operand(high) > operand(low) else -1
        while high - low > 1:
            middle = (low + high) // 2
            if sign * operand(middle) >= sign * tie:
                high = middle
            else:
                low = middle
        b = b0 if i == 4 else high
        for stage in range(k - 1, -1, -1):
            aa, y = pick(), b
            x = aa + times(5 + 3 * stage, y)
            b = y - times(4 + 3 * stage, x)
            a = x + times(3 + 3 * stage, b)
            if stage > 0:
                want = delays[7 - stage]
                for _ in range(60):
                    if want == a:
                        break
                    aa += want - a
                    x = aa + times(5 + 3 * stage, y)
                    b = y - times(4 + 3 * stage, x)
                    a = x + times(3 + 3 * stage, b)
                else:
                    break
        p = a - b
        q = b + times(2, p)
        high = p - times(1, q)
        return q + times(0, high), high

    made = []
    for _ in range(units):
        channels = []
        for _ in range(2):
            history = [pick() for _ in range(7)]
            delays, lows, highs = list(history), [], []
            for _ in range(count):
                low, high = pair(delays)
                if max(abs(low), abs(high)) > 1 << 27:
                    low, high = rnd.randint(-999, 999), rnd.randint(-999, 999)
                lows.append(low)
                highs.append(high)
                q = low - times(0, high)
                p = high + times(1, q)
                b = q - times(2, p)
                a = p + b
                for stage in range(7):
                    x = a - times(3 + 3 * stage, b)
                    y = b + times(4 + 3 * stage, x)
                    a = x - times(5 + 3 * stage, y)
                    b = y
                    delays[6 - stage], a = a, delays[6 - stage]
            channels.append((lows, highs, history))
        made.append(channels)

    return lambda unit: [xll.ChannelSet([c[0] for c in made[unit]], STEREO_MASK, rate=192000, high=xll.ChannelSet([c[1] for c in made[unit]], STEREO_MASK),
                                        history=[c[2] for c in made[unit]])]


def build(api):
    fixture, rows, cc = api["fixture"], api["rows"], api["cc"]

    def layout(sets):
        mask = 0
        for s in sets:
            mask |= s.mask
        return lossless.layout_of(mask)

    def coded(name, description, make, plan="rice", count=3, segments=1, samples=8, band_crc=0, fixed_width=0, core=False, findings=(), fields=None,
              md5=True, check=None, damage=None, container=None, delay=0, patch=None, declared=None, expected=None, mode="2/0", core_channels=2, doubled=False):
        """make(unit) gives the channel sets of a unit; plan is a name or a function of (segment, set). core is True for a silent stereo core frame beside each unit, or a
        function of the unit that gives its frame; segments may be a function of the unit, whose segments then hold the samples that fill the frame of samples and segments' sum; mode is the core's channel mode. expected(unit) gives the sets a decoder's samples are, where they differ from make's. doubled: the stream is decoded as its core with X96, at twice the sets' rate."""
        units, sources, total = [], [], 0
        length = samples + (segments(0) if callable(segments) else segments)
        split = segments if callable(segments) else lambda unit: segments
        choose = plan if callable(plan) else lambda segment, i: plan
        for unit in range(count):
            sets = make(unit)
            sources.append(sets)
            hooks = damage(unit) if damage else {}
            frame = xll.frame(sets, split(unit), length - split(unit), choose, band_crc=band_crc(unit) if callable(band_crc) else band_crc, fixed_width=fixed_width, **hooks)
            if patch:
                frame = patch(unit, frame)
            first = sets[0]
            per_frame = (1 << length) * (1 if first.high is None else 2)
            samples_of_unit = declared(unit) if declared else per_frame
            total += samples_of_unit
            units.append(xll.unit(frame, sum(s.channels for s in sets), m_speakers(sets), first.rate, first.resolution, samples_of_unit,
                                  core=core(unit) if callable(core) else m.core_frame(size=512) if core else None, delay=delay))
        first = sources[0][0]
        names = layout(sources[0])
        streams = [api["stream"](NAME, first.rate * (1 + doubled), names, mode if core else None, total * (1 + doubled), vbr=True)]
        data = b"".join(units)
        if callable(check):
            check = check([start for start, _ in rows(units)])
        manifest = check or crosscheck(cc, core=core, core_channels=core_channels, **({"pcm_md5": pcm_md5([expected(u) for u in range(count)] if expected else sources)} if md5 else {}))
        fixture(f"{FOLDER}/{name}", ".dts", description, data, rows(units), streams, list(findings), fields=fields, crosscheck=manifest)
        return units

    def stereo(unit, **options):
        resolution = options.get("resolution", 24)
        count = options.pop("samples", 512)
        # left_signal shapes the left channel alone; the right one stays as signal() makes it.
        shape, left = options.pop("signal", {}), options.pop("left_signal", {})
        pcm = [xll.signal(count, resolution, unit * 2 + c, **(left if c == 0 and left else shape)) for c in range(2)]
        return xll.ChannelSet(pcm, STEREO_MASK, **options)

    set_path = "DTS/Frame[0]/Extension Substream/Asset 1 Data/XLL/Channel Set 1"

    # The codes of 8.5.2 and C.8.
    coded("rice", "Three units without a core, each a lossless frame of a stereo 24-bit set coded with Rice codes in two segments of 256 samples.",
          lambda u: [stereo(u)], segments=1, samples=8)
    def loud(u):
        # signal() keeps to the width, so the values are scaled beyond it.
        return [xll.ChannelSet([[6 * v for v in xll.signal(512, 16, u * 2 + c)] for c in range(2)], STEREO_MASK, resolution=16, storage=16)]

    def clipped(sets):
        return [xll.ChannelSet([[min(max(v, -32768), 32767) for v in channel] for channel in sets[0].pcm], STEREO_MASK, resolution=16, storage=16)]

    # A sample outside the storage width is confined to it, which FFmpeg's decoder does too (the MD5 is of the confined samples).
    coded("out-of-range", "Three units whose 16-bit set states samples beyond 16 bits, which a decoder confines to the storage width.", loud, md5=False,
          check=crosscheck(cc, pcm_md5=pcm_md5([clipped(loud(u)) for u in range(3)])))
    coded("linear", "Three units whose lossless set is coded with linear codes, the left channel silent (codes of 0 bits), in four segments.",
          lambda u: [xll.ChannelSet([[0] * 512, xll.signal(512, 24, u)], STEREO_MASK)], plan="linear", segments=2, samples=7)
    coded("hybrid", "Three units whose lossless set is coded with hybrid Rice codes: large samples every 50 are listed and coded linearly.",
          lambda u: [stereo(u, left_signal=dict(spikes=50, amplitude=1000, noise=16))], plan="hybrid", segments=1, samples=8)
    plans = ["linear", "rice", "hybrid", "joint-rice", "joint-linear", "linear", "joint-rice", "rice"]
    coded("segment-types", "Three units of eight segments of 64 samples, each segment with another code: linear, Rice, hybrid Rice, and both with one parameter set for all channels.",
          lambda u: [stereo(u, left_signal=dict(spikes=90))], plan=lambda s, i: plans[s], segments=3, samples=6)
    coded("segment-counts", "Six units whose lossless frames have two, four and eight segments in turn.", lambda u: [stereo(u)], count=6, segments=lambda u: 1 + u % 3, samples=8)
    reuse = ["rice", "reuse", "reuse", "linear", "reuse", "hybrid", "reuse", "reuse"]
    coded("parameter-reuse", "Three units of eight segments in which most reuse the parameters of the one before, those of segment 0 with the first samples coded with the parameter of part 1 (adaptive orders 3 and 5).",
          lambda u: [stereo(u, adaptive=[[40, -20, 10], [30, -12, 8, -4, 2]], left_signal=dict(spikes=100))], plan=lambda s, i: reuse[s], segments=3, samples=6)

    # Prediction (8.5.3, 8.5.4).
    def three(u, seed=0, **options):
        return [xll.ChannelSet([xll.signal(512, 24, u * 3 + c + seed, noise=8) for c in range(3)], 0x07, **options)]

    coded("fixed-prediction", "Three units of three channels predicted with fixed predictors of the orders 1, 2 and 3.", lambda u: three(u, fixed=[1, 2, 3]),
          fields={f"{set_path}/Band Parameters/Fixed Predictor Order/Channel 3": "3"})
    fifteen = [100, -60, 40, -25, 18, -12, 9, -7, 5, -4, 3, -2, 2, -1, 1]
    coded("adaptive-prediction", "Three units of three channels with adaptive predictors of the orders 1, 2 and 15.", lambda u: three(u, adaptive=[[100], [110, -90], fifteen]),
          fields={f"{set_path}/Band Parameters/Adaptive Predictor Order/Channel 3": "15", f"{set_path}/Band Parameters/Reflection Coefficient Indexes/Channel 2/Index 2": "-90"})
    full = dict(amplitude=(1 << 23) - 200, noise=100)
    coded("prediction-clip", "Three units with a full-scale left channel and adaptive predictors of order 2, whose predictions come close to the 24-bit range and stay inside it.",
          lambda u: [stereo(u, adaptive=[[127, -127], [-127, 127]], left_signal=full)], plan="rice")
    coded("clipped-prediction", "Three units of a full-scale signal in both channels whose predictions leave the 24-bit range and are clipped to it (8.5.4).",
          lambda u: [stereo(u, adaptive=[[127, -127], [-127, 127]], signal=full)], plan="rice")

    # Order 15 with the largest reflection coefficients and full-scale samples: the shifted sum passes 32 bits, which 8.5.4 cuts off before it limits the prediction.
    coded("prediction-wrap", "Three units of a full-scale signal predicted with order 15 and the largest reflection coefficients, so that predictions pass 32 bits (8.5.4).",
          lambda u: [stereo(u, adaptive=[[127] * 15, [-127] * 15], signal=dict(amplitude=(1 << 23) - 200, noise=100))], plan="linear")

    coded("lsb-some-units", "Three units of which the second has no least significant parts and the others have them in both channels.",
          lambda u: [stereo(u, lsb=[0, 0] if u == 1 else [3, 1])])

    def fixed_adjusted(u):
        return [xll.ChannelSet([[v & ~3 for v in xll.signal(512, 24, u * 2)], [v & ~1 for v in xll.signal(512, 24, u * 2 + 1)]], STEREO_MASK, lsb=[4, 4], adjust=[2, 1])]

    coded("lsb-fixed-width-adjusted", "Three units with the fixed width of 4 bits of the common header and an adjustment of 2 and 1 bits, which the fixed width does not count.",
          fixed_adjusted, fixed_width=4)
    coded("band-crc-not-in-all", "Three units whose band data CRC-16 words end every segment, but for the second unit, which has none.",
          lambda u: [stereo(u)], band_crc=lambda u: 0 if u == 1 else 1)

    # Pairwise decorrelation and channel order (8.5.5).
    def four(u, **options):
        a = xll.signal(512, 24, u * 2)
        pcm = [a, [(v * 7) // 8 + w for v, w in zip(a, xll.signal(512, 24, u * 2 + 1, amplitude=100, noise=4))],
               xll.signal(512, 24, u * 2 + 2), [-(v // 2) for v in xll.signal(512, 24, u * 2 + 2)]]
        return [xll.ChannelSet(pcm, 0x1E, **options)]

    coded("pairs", "Three units of four channels in two pairs decorrelated with a positive coefficient (7 eighths) and a negative one (-4 eighths).", lambda u: four(u, pairs=[7, -4]),
          fields={f"{set_path}/Band Parameters/Pairwise Coefficients/Pair 2": "-4"})
    coded("channel-order", "Three units of five channels whose coded order is a permutation that is not its own inverse.",
          lambda u: [xll.ChannelSet([xll.signal(512, 24, u * 5 + c) for c in range(5)], 0x1F, orig=[2, 0, 4, 1, 3], pairs=[3, 0])])

    # Least significant parts (8.5.2.5, 8.6.1).
    coded("lsb-widths", "Three units with least significant parts of 3 bits in one channel and 1 bit in the other.", lambda u: [stereo(u, lsb=[3, 1])],
          fields={f"{set_path}/Band Parameters/LSB Width/Channel 1": "3 bits"})
    coded("lsb-fixed-width", "Three units with least significant parts of the fixed width of 4 bits the common header gives.", lambda u: [stereo(u, lsb=[4, 4])], fixed_width=4)

    def adjusted(u):
        pcm = [[v & ~3 for v in xll.signal(512, 24, u * 2)], [v & ~7 for v in xll.signal(512, 24, u * 2 + 1)]]
        return [xll.ChannelSet(pcm, STEREO_MASK, lsb=[4, 0], adjust=[2, 3])]

    coded("lsb-adjustment", "Three units whose channels had bits removed in authoring: 2 of a least significant part of 4 bits, and 3 of a channel without one.", adjusted,
          fields={f"{set_path}/Band Parameters/Bit Width Adjustment/Channel 2": "3 bits"})

    # Resolutions, storage widths, rates and layouts.
    for bits, storage, rate in ((16, 16, 44100), (20, 20, 48000), (16, 24, 48000), (20, 24, 48000)):
        coded(f"{bits}-bit-in-{storage}", f"Three units of a stereo set of {bits} bits stored in {storage}, at {rate} Hz.",
              lambda u, b=bits, s=storage, r=rate: [stereo(u, resolution=b, storage=s, rate=r, adaptive=[[60, -30], [50, -20]], pairs=[2])], plan="rice")
    coded("mono-44k", "Three units of one channel at 44.1 kHz.", lambda u: [xll.ChannelSet([xll.signal(512, 24, u)], 0x01, rate=44100, adaptive=[[80, -40, 20, -10]])])
    coded("5-1-96k", "Three units of a 5.1 set at 96 kHz, 1,024 samples in four segments, with pairs, predictors and least significant parts.",
          lambda u: [xll.ChannelSet([xll.signal(1024, 24, u * 6 + c, noise=200) for c in range(6)], 0x3F, rate=96000, orig=[1, 2, 0, 3, 4, 5], pairs=[5, -2, 0],
                                    adaptive=[[70, -40], [70, -40], [], [50], [50], []], fixed=[0, 0, 2, 0, 0, 0], lsb=[2, 2, 3, 3, 0, 1])], segments=2, samples=8)

    def two_bands(u, count=1024, resolution=24, loudness=5, **choices):
        """A stereo set at 192 kHz: count samples of each frequency band of each channel, and seven decimator history samples."""
        amplitude = (1 << (resolution - 1)) // loudness
        low = [xll.signal(count, resolution, u * 8 + c, amplitude=amplitude) for c in range(2)]
        high = [xll.signal(count, resolution, u * 8 + c + 2, amplitude=amplitude // 4, noise=amplitude // 8 + 1) for c in range(2)]
        history = [xll.signal(7, resolution, u * 8 + c + 4, amplitude=amplitude // 4) for c in range(2)]
        upper = xll.ChannelSet(high, STEREO_MASK, resolution=resolution, storage=resolution, **choices.pop("upper", {}))
        return xll.ChannelSet(low, STEREO_MASK, rate=192000, resolution=resolution, storage=resolution, high=upper, history=history, **choices)

    def split_bands(u, count=1024, resolution=24, mask=STEREO_MASK, channels=2, rate=192000, lower=None, upper=None):
        """A set in two frequency bands whose bands take a least significant part or a bit width adjustment: lower and upper give lsb and adjust per channel."""
        lower, upper = lower or {}, upper or {}
        amplitude = (1 << (resolution - 1)) // 5
        def removed(pcm, choices):
            # The bits an adjustment removed are not coded, so the source holds zeros there.
            return [[v >> a << a for v in channel] for channel, a in zip(pcm, choices.get("adjust") or [0] * channels)]
        low = removed([xll.signal(count, resolution, u * 16 + c, amplitude=amplitude) for c in range(channels)], lower)
        high = removed([xll.signal(count, resolution, u * 16 + c + 6, amplitude=amplitude // 4, noise=amplitude // 8 + 1) for c in range(channels)], upper)
        history = [xll.signal(7, resolution, u * 16 + c + 12, amplitude=amplitude // 4) for c in range(channels)]
        storage = 16 if resolution == 16 else 24
        band = xll.ChannelSet(high, mask, resolution=resolution, storage=storage, **upper)
        return xll.ChannelSet(low, mask, rate=rate, resolution=resolution, storage=storage, high=band, history=history, **lower)

    stated = "Written by the fixtures' own encoder: no real file of this form is known, and FFmpeg's output is the second way of checking."
    coded("two-bands-lsb", "Four segments in three units of a stereo 24-bit set at 192 kHz whose two frequency bands each have a least significant part of their own widths "
          "and a bit width adjustment. " + stated, lambda u: [split_bands(u, lower=dict(lsb=[3, 6], adjust=[0, 2]), upper=dict(lsb=[7, 0], adjust=[2, 4]))],
          segments=2, samples=8, band_crc=3)
    coded("two-bands-adjusted", "Three units of a 16-bit mono set at 176.4 kHz whose upper frequency band has a bit width adjustment and no least significant part, and "
          "whose lower band has a part. " + stated, lambda u: [split_bands(u, resolution=16, mask=1, channels=1, rate=176400, lower=dict(lsb=[2]), upper=dict(adjust=[3]))],
          segments=1, samples=9)
    coded("two-bands-lsb-51", "Three units of a 24-bit 5.1 set at 192 kHz whose two frequency bands have least significant parts and adjustments that differ between "
          "channels. " + stated, lambda u: [split_bands(u, mask=0x3F, channels=6, lower=dict(lsb=[4, 0, 1, 2, 0, 3]),
                                                        upper=dict(lsb=[2, 3, 0, 4, 5, 1], adjust=[1, 0, 2, 0, 3, 0]))], segments=1, samples=9)
    coded("two-bands-fixed-width", "Three units of a stereo 24-bit set at 192 kHz with a fixed least significant width of 4, which shifts the upper frequency band too, "
          "though it has no part of its own. " + stated, lambda u: [split_bands(u, lower=dict(lsb=[4, 4]), upper=dict(adjust=[4, 4]))], fixed_width=4, segments=1, samples=9)

    coded("two-bands-split-unscaled", "Three units of a stereo 24-bit set at 192 kHz whose upper frequency band splits off a least significant part although the "
          "common header's bScalableLSBs is 0, against 8.3.2. " + stated, lambda u: [split_bands(u, upper=dict(lsb=[3, 2]))], segments=1, samples=9,
          damage=lambda unit: {"scalable": False}, findings=[("dts.lossless-inconsistent", "splits off a least significant part although bScalableLSBs is 0")])

    two = "two frequency bands of 1,024 samples each and decimator history samples of 32 bits."
    coded("two-bands", "Three units without a core, each a lossless frame of a stereo 24-bit set at 192 kHz: " + two, lambda u: [two_bands(u)], segments=1, samples=9)
    # Table 8-2: a band above the first has a CRC-16 in mode 3 only, so modes 1 and 2 hold none in it and cover only part of the audio.
    coded("two-bands-crc-mode-2", "Three units of a stereo 24-bit set at 192 kHz with CRC-16 words in mode 2, which gives the upper frequency band none: " + two,
          lambda u: [two_bands(u)], band_crc=2, segments=1, samples=9)
    coded("two-bands-predicted", "Four segments in three units of a stereo 24-bit set at 192 kHz whose frequency bands each have their own pairwise decorrelation, "
          "predictors and original channel order; " + two,
          lambda u: [two_bands(u, orig=None, pairs=[-6], adaptive=[[20, -5], []], fixed=[0, 1],
                               upper=dict(orig=[1, 0], pairs=[5], adaptive=[[10, -30, 4], []], fixed=[0, 2]))], segments=2, samples=8)
    # Samples near full scale, whose join leaves 16 bits, which a decoder confines to the width.
    coded("two-bands-loud", "Three units of a stereo 16-bit set at 192 kHz whose frequency bands are near full scale, so that the joined samples leave the width: "
          + two, lambda u: [two_bands(u, resolution=16, loudness=1)], segments=1, samples=9,
          check=crosscheck(cc, pcm_md5=pcm_md5([[two_bands(u, resolution=16, loudness=1)] for u in range(3)])), md5=False)

    # A second set of one channel, mixed into the stereo set: the sets state the downmixed signal, in each band and in the history samples, and a decoder takes the
    # second set's channel out of each (8.6.2).
    def downmixed(u, in_upper):
        stereo_set = two_bands(u)
        amplitude = (1 << 23) // 20
        center = xll.ChannelSet([xll.signal(1024, 24, u * 8 + 6, amplitude=amplitude)], 0x01, rate=192000, primary=False,
                                high=xll.ChannelSet([xll.signal(1024, 24, u * 8 + 7, amplitude=amplitude // 4)], 0x01), history=[xll.signal(7, 24, u, amplitude=amplitude)],
                                dmix=dict(embedded=True, codes=[0x100 | 241, 0x100 | 201] * 2))
        center.dmix_in_upper = in_upper
        return [stereo_set, center]

    def undone(u, in_upper):
        stereo_set, center = downmixed(u, in_upper)
        tables = dts_integer_core.tables()
        factor = dts_integer_core.round_shift(tables["InverseDownmix"][240 - 40] * tables["Downmix"][200], 16)

        def without(values, mixed):
            return [[v - dts_integer_core.round_shift(factor * other, 15) for v, other in zip(channel, mixed)] for channel in values]

        stereo_set.pcm = without(stereo_set.pcm, center.pcm[0])
        if in_upper:
            stereo_set.high.pcm = without(stereo_set.high.pcm, center.high.pcm[0])
            stereo_set.history = without(stereo_set.history, center.history[0])
        return [stereo_set, center]

    for name, in_upper, where in (("two-bands-downmix", True, "in both frequency bands"), ("two-bands-downmix-lower", False, "in the lower frequency band only")):
        coded(name, "Three units of a stereo set at 192 kHz with two frequency bands and a second set of one channel at the center whose embedded downmix into the first "
              f"is to be reversed {where} (bEmbDMixInExtBand).", lambda u, in_upper=in_upper: downmixed(u, in_upper), segments=1, samples=9,
              expected=lambda u, in_upper=in_upper: undone(u, in_upper))

    def seven_one(u, count=512):
        first = xll.ChannelSet([xll.signal(count, 24, u * 8 + c) for c in range(6)], 0x627, adaptive=[[60], [60], [], [], [30, -10], [30, -10]], pairs=[4, 0, 1])
        rear = xll.ChannelSet([xll.signal(count, 24, u * 8 + c + 6) for c in range(2)], 0x180, primary=False, pairs=[6], lsb=[2, 0])
        return [first, rear]

    coded("7-1-two-sets", "Three units of two channel sets: a 5.1 set with the side surround pair and a set of the rear pair, which form 7.1.", seven_one,
          plan=lambda s, i: "rice" if i == 0 else "linear", segments=2, samples=7,
          fields={f"{set_path}/Band Parameters/Adaptive Predictor Order/Channel 1": "1"})

    # The loads DecoderWorkTests measures (docs/design/dts-xll-decoding.md, "Work units and bounds"): silence in eight channels, which takes the fewest bytes a sample, predictors
    # of the order 15 in eight channels, and pairs with least significant parts.
    def eight(u, sample, **options):
        return [xll.ChannelSet([sample(c) for c in range(8)], 0x7A7, **options)]

    coded("silence-7-1", "Three units of eight silent channels coded with linear codes of 0 bits.", lambda u: eight(u, lambda c: [0] * 512), plan="linear")
    coded("order-15-7-1", "Three units of eight channels, each with an adaptive predictor of the order 15.",
          lambda u: eight(u, lambda c: xll.signal(512, 24, u * 8 + c), adaptive=[fifteen] * 8))
    coded("pairs-lsb-7-1", "Three units of eight channels in four decorrelated pairs with least significant parts of 4 bits.",
          lambda u: eight(u, lambda c: xll.signal(512, 24, u * 8 + c), pairs=[7, -4, 3, 5], lsb=[4] * 8))

    coded("long-band-crc", "Sixteen units of a stereo set with CRC-16 words after the most significant part, for the sweeps of the damage harness.", lambda u: [stereo(u)],
          count=16, band_crc=1)

    # A bit of the first unit's common header is flipped (its version reads as another), so its CRC-16 fails: the stream's decoder is chosen at the second unit.
    def flip_version(unit, frame):
        return frame[:4] + bytes([frame[4] ^ 0x40]) + frame[5:] if unit == 0 else frame

    for name, core, extra in (("first-header-damaged", False, ""), ("first-header-damaged-beside-core", True, " beside a core")):
        starts = crosscheck(cc, core=core, decode=False, ffprobe=False, skip={"decode": "the first unit's header is damaged", "ffprobe": "the first unit's header is damaged"})
        coded(name, f"Six units{extra} whose first lossless common header fails its CRC-16 with a version bit flipped.", lambda u: [stereo(u)], count=6, core=core, patch=flip_version,
              md5=False, findings=[("dts.crc-mismatch", "header CRC-16 (8.3.1) fails"), ("dts.reserved-value", "XLL version")], check=lambda s, manifest=starts: manifest)

    # Lossless headers that fail their CRC-16 in the first units of a stream with a core: the stream waits at most four units for headers it can read, and what
    # it passes by goes to the decoder it then takes (the core's session gets the core frames, the lossless session counts them lost).
    def flip_in(units, set_crc=False):
        def patch(unit, frame):
            if unit not in units:
                return frame
            # The common header's version bit, or the last byte of the CRC-16 of the first channel set sub-header, which follows it.
            start = (((frame[4] & 0x0F) << 4) | (frame[5] >> 4)) + 1
            at = start + ((frame[start] << 2) | (frame[start + 1] >> 6)) if set_crc else 4
            return frame[:at] + bytes([frame[at] ^ 0x40]) + frame[at + 1:]
        return patch

    damaged_findings = [("dts.crc-mismatch", "header CRC-16 (8.3.1) fails"), ("dts.reserved-value", "XLL version")]
    for name, description, count, units, options, more in (
            ("headers-damaged-all-beside-core", "Three units beside a core whose lossless common headers all fail their CRC-16.", 3, range(3), {}, {}),
            ("headers-damaged-two-beside-core", "Six units beside a core whose first two lossless common headers fail their CRC-16.", 6, range(2), {}, {}),
            ("headers-damaged-five-beside-core", "Eight units beside a core whose first five lossless common headers fail their CRC-16.", 8, range(5), {}, {}),
            ("first-header-damaged-96k-beside-core", "Six units of 96 kHz lossless sets beside a 48 kHz core whose first lossless common header fails its CRC-16.", 6, range(1),
             dict(rate=96000, samples=1024), dict(samples=9)),
            ("first-header-damaged-residual-beside-core", "Six units beside a core whose sets are coded against it and whose first lossless common header fails its CRC-16.",
             6, range(1), dict(residual=0), {})):
        manifest = crosscheck(cc, core=True, decode=False, ffprobe=False, skip={"decode": "headers are damaged", "ffprobe": "headers are damaged"})
        coded(name, description, lambda u, options=options: [stereo(u, **options)], count=count, core=True, patch=flip_in(units), md5=False,
              findings=damaged_findings, check=lambda s, manifest=manifest: manifest, **more)
    manifest = crosscheck(cc, core=False, decode=False, ffprobe=False, skip={"decode": "a header is damaged", "ffprobe": "a header is damaged"})
    coded("first-set-header-damaged", "Six units whose first channel set sub-header fails its CRC-16 with a bit of the CRC-16 flipped.", lambda u: [stereo(u)], count=6,
          patch=flip_in(range(1), set_crc=True), md5=False, findings=[("dts.crc-mismatch", "sub-header CRC-16 (8.3.2) fails")], check=lambda s, manifest=manifest: manifest)

    # A stream's source resolution may change from frame to frame while its storage width stays: real encoders write such streams, and the decoder follows.
    coded("mid-resolution", "Six units whose lossless set states a source resolution of 24 bits and, from the fourth on, of 16, in a storage width of 24.",
          lambda u: [stereo(u, resolution=16 if u >= 3 else 24)], count=6)

    # Lossless sets of the 6.1 speakers beside a core with XCh, whose sets either need no core or are coded against it; one wait at the start serves both the lossless
    # headers and XCh.
    def six_one(u, residual=None):
        return [xll.ChannelSet([xll.signal(1024, 24, u * 7 + c) for c in range(7)], 0x7F, residual=residual)]

    sync = ("dts.subframe-sync", "XCh subframe 1")
    for name, description, count, headers, unreadable, residual in (
            ("beside-xch-core", "Six units of a lossless 6.1 set beside a 6.1 core with XCh.", 6, (), (), None),
            ("beside-xch-core-headers-late", "Six units beside a core with XCh whose first two lossless common headers fail their CRC-16.", 6, range(2), (), None),
            ("beside-xch-core-both-late", "Six units beside a core with XCh: the first four lossless common headers fail their CRC-16 and the first two XCh subframes a wrong synchronization word.",
             6, range(4), (0, 1), None),
            ("beside-xch-core-unreadable", "Eight units beside a core with XCh whose first five XCh subframes end with a wrong synchronization word.", 8, (), range(5), None),
            ("beside-xch-core-residual-late", "Six units beside a core with XCh whose sets are coded against it and whose first two lossless common headers fail their CRC-16.",
             6, range(2), (), 0),
            ("beside-xch-core-residual-unreadable", "Eight units beside a core with XCh whose sets are coded against it, the first five XCh subframes ending with a wrong synchronization word: "
             "the core alone is decoded, in one stream.", 8, (), range(5), 0)):
        tones = api["xch_tones"](count, unreadable=unreadable)
        decoded = residual is None and not headers and not unreadable
        reason = ("the sets are coded against a core they were not made with" if residual is not None else "ffmpeg rejects the damaged XCh subframes of the core" if unreadable
                  else "the lossless data is coreless beside an XCh core")
        manifest = crosscheck(cc, core=True, decode=decoded, ffprobe=False, skip={**({} if decoded else {"decode": reason}), "ffprobe": reason})
        # libdca reads the core without XCh: 5.1.
        manifest["libdca_channels"] = 6
        findings = [*(damaged_findings if headers else []), *([sync] if unreadable else [])]
        coded(name, description, lambda u, residual=residual: six_one(u, residual), count=count, core=lambda u, tones=tones: tones[u], patch=flip_in(headers), md5=decoded, segments=2, samples=8,
              mode="3/2", findings=findings, check=lambda s, manifest=manifest: manifest)

    # What the running lossless decoder cannot take from the fourth of six units on: those units are lost, and a finding says why.
    changed = crosscheck(cc, decode=False, ffprobe=False, skip={"decode": "the units change in mid-stream", "ffprobe": "the units change in mid-stream"})
    for name, description, options, later, more in (
            ("mid-residual", "whose channels are coded against a core", {}, dict(residual=0), {}),
            ("mid-storage", "with a storage width of 16 bits in place of 24", dict(resolution=16), dict(resolution=16, storage=16), {}),
            ("mid-sample-count", "whose units state 1024 samples and hold 512", {}, {}, dict(declared=lambda u: 1024 if u >= 3 else 512))):
        core = more.get("core", False)
        start = crosscheck(cc, core=core, decode=False, ffprobe=False, skip={"decode": "the units change in mid-stream", "ffprobe": "the units change in mid-stream"}) if core else changed
        coded(name, f"Six units with a change from the fourth on: lossless frames {description}.", lambda u, options=options, later=later: [stereo(u, **(later if u >= 3 else options))],
              count=6, md5=False, check=lambda s, manifest=start: manifest, **more)

    # Beside a core the same change is followed: the decoder has the core from the first unit on and adds it from the fourth.
    coded("mid-residual-beside-core", "Six units beside a core whose sets are coded as the original and, from the fourth on, against the core.",
          lambda u: [stereo(u, residual=0 if u >= 3 else None)], count=6, core=True)

    # Sets that the text alone would let a decoder read and FFmpeg gives no sample of.
    for name, description, options in (("two-primary-sets", "both of whose channel sets are primary sets", dict(mask=0x180)),
                                       ("first-set-not-primary", "whose first channel set is not a primary set", dict(mask=0x180, primary=False)),
                                       ("set-not-hierarchical", "whose second channel set is not hierarchical", dict(mask=0x180, primary=False, hier=False)),
                                       ("overlapping-masks", "whose two channel sets name the same loudspeakers", dict(mask=STEREO_MASK, primary=False))):
        def refused_sets(u, name=name, options=options):
            later = dict(options)
            second = xll.ChannelSet([xll.signal(512, 24, u * 2 + c + 4) for c in range(2)], later.pop("mask"), **later)
            return [stereo(u, primary=name != "first-set-not-primary"), second]

        skip = crosscheck(cc, decode=False, ffprobe=False, skip={"decode": "the channel sets are refused", "ffprobe": "the channel sets are refused"})
        coded(name, f"Three units without a core {description}.", refused_sets, md5=False, check=lambda s, manifest=skip: manifest)

    # Several sets add a bit to the width of the coding parameters (8.3.2), which shows where the storage width is 16 bits or less.
    def two_sets_16(u):
        options = dict(resolution=16, storage=16)
        first = xll.ChannelSet([xll.signal(512, 16, u * 8 + c, spikes=90) for c in range(6)], 0x627, pairs=[4, 0, 1], **options)
        rear = xll.ChannelSet([xll.signal(512, 16, u * 8 + c + 6) for c in range(2)], 0x180, primary=False, **options)
        return [first, rear]

    coded("two-sets-16-bit", "Three units of two channel sets of 16 bits, 5.1 and the rear pair, with each code in one of four segments: the parameters are one bit wider than in a frame of one set.",
          two_sets_16, plan=lambda s, i: ["rice", "linear", "hybrid", "joint-rice"][s], segments=2, samples=7)

    # Segment type 1 (one parameter set for all channels) in segment 0 codes part 1 with the parameter of the highest adaptive order.
    coded("joint-first-segment", "Three units whose first segment has one linear parameter set for both channels, with adaptive orders 1 and 5, which two later segments reuse.",
          lambda u: [stereo(u, adaptive=[[-127], [-127, 30, -12, 8, -4]], left_signal=dict(noise=4))], plan=lambda s, i: ["joint-linear", "reuse", "rice", "reuse"][s], segments=2, samples=7)

    # Band data CRC-16 words (Table 8-2), with least significant parts so that the modes differ.
    crc_sets = lambda u: [stereo(u, lsb=[2, 3])]
    for mode, where in ((1, "the most significant part"), (2, "the most and the least significant part"), (3, "the parts of band 0 and of the extension bands, of which there are none")):
        coded(f"band-crc-{mode}", f"Three units whose band data holds a CRC-16 at the end of {where} of every segment.", crc_sets, band_crc=mode, segments=1, samples=8,
              check=crosscheck(cc, pcm_md5=pcm_md5([crc_sets(u) for u in range(3)])))

    # A core beside sets whose residual flags are 1: the core is not needed.
    coded("beside-core", "Three units of a stereo core frame and a lossless set whose channels are all coded without the core.", lambda u: [stereo(u)], core=True)

    # The core's X96 doubles the core's sampling frequency, which the samples of sets coded without the core do not depend on.
    extension = m.x96(p=m.defaults(amode=2, nch=2), ssc=[2], highres=1, nch=2, content=dict(highres=1, start=27, end=[44, 44], joinx=[0, 0], shuff=[0, 0], bhuff=[0, 0], seed=1))
    coded("beside-x96-core", "Three units of a stereo core frame with X96 and a lossless set of 48 kHz whose channels are all coded without the core: the decoded samples are at 48 kHz.",
          lambda u: [stereo(u)], core=lambda u: m.core_frame(coded=True, seed=1 + u, rate=29, ext_id=2, ext=1, extensions=[extension], ssc=[2], nblks=15), core_channels=2)

    # A core that says X96 is not the whole core where its X96 cannot be read: sets coded against the core are refused there too.
    def x96_core(damaged):
        def frame(u):
            data = m.core_frame(coded=True, seed=1 + u, rate=29, ext_id=2, ext=1, extensions=[extension], ssc=[2], nblks=15)
            if u not in damaged:
                return data
            at = data.rindex(bytes([0x1D, 0x95, 0xF2, 0x62]))
            return data[:at] + bytes(1) + data[at + 1:]
        return frame

    unread = crosscheck(cc, core=True, decode=False, ffprobe=False, libdca=False,
                        skip={key: "ffmpeg and libdca treat a damaged X96 extension differently." for key in ("decode", "ffprobe", "libdca")})
    for name, description, count, damaged in (
            ("first-x96-unreadable", "Six units beside a core with X96 whose sets are coded against the core, the first with a damaged X96 sync word.", 6, {0}),
            ("first-five-x96-unreadable", "Eight units beside a core with X96 whose sets are coded against the core, the first five with a damaged X96 sync word.", 8, set(range(5))),
            ("all-x96-unreadable", "Six units beside a core with X96 whose sets are coded against the core, every one with a damaged X96 sync word.", 6, set(range(6)))):
        coded(name, description, lambda u: [stereo(u, residual=0)], count=count, core=x96_core(damaged), md5=False, check=lambda starts: unread, doubled=name == "first-x96-unreadable", findings=[("dts.extension-missing", "X96")])

    # What the analyzer's decoder does not decode (docs/design/dts-xll-decoding.md, "What step 1 refuses"), of the reasons no other fixture gives.
    refused = "ffmpeg refuses the frames"
    coded("residual-coded", "Three units without a core whose lossless set states that its channels are coded against a core.", lambda u: [stereo(u, residual=0)], md5=False,
          check=lambda starts: crosscheck(cc, decode=False, ffprobe=False, decode_errors={str(s): "Residual encoded channels are present without core" for s in starts},
                                          skip={"decode": refused, "ffprobe": "ffprobe gives no channels for a stream ffmpeg's decoder refuses"}))
    coded("residual-coded-beside-core", "Three units of a stereo core frame and a lossless set whose channels are coded against the core.", lambda u: [stereo(u, residual=0)],
          core=True)
    # The core with content beside the residual: what the sets code is the source less the core's 24 bits rounded to the resolution, so a decoder that adds its own core
    # back gives the source, which FFmpeg does too.
    def cored(name, description, source, amode, lff, core_map, mode, codes=None, count=6, core_channels=2, segments=1, samples=8, band_crc=0, **options):
        made = CoredSets(source, amode, lff, core_map, codes, **options)
        return coded(name, description, made.sets, core=made.frame, mode=mode, count=count, expected=source, core_channels=core_channels, segments=segments, samples=samples,
                     band_crc=band_crc)

    cored("core-residual", "Six units of a stereo core frame with content and a lossless set of 24 bits coded against it.", lambda u: [stereo(u)], 2, 0, [0, 1], "2/0")
    cored("core-residual-16-bit", "Six units of a stereo core frame with content and a lossless set of 16 bits coded against it.",
          lambda u: [stereo(u, resolution=16, storage=16)], 2, 0, [0, 1], "2/0")

    def six_one_source(unit, resolution=24):
        return [xll.ChannelSet([xll.signal(512, resolution, unit * 7 + c) for c in range(7)], 0x7F, resolution=resolution, storage=resolution)]

    for name, resolution in (("core-residual-6-1", 24), ("core-residual-6-1-16-bit", 16)):
        cored(name, f"Six units of a 6.1 core frame with XCh and a lossless 6.1 set of {resolution} bits coded against it; in every third unit the center surround takes its upper "
              "subbands from the left surround by joint intensity coding.", lambda u, resolution=resolution: six_one_source(u, resolution), 9, 2, [0, 1, 2, 3, 4, 6, 5], "3/2",
              core_channels=6, xch=True)

    def every_subband(unit):
        """Every subband of the seven channels predicted, but for units 8, 12 and 13, which have no prediction, and unit 16, without predictor history."""
        return [0.0 if unit in (8, 12, 13) else 1.0] * 6, False, unit == 16

    cored("core-residual-6-1-long", "Twenty units of a 6.1 core frame with XCh, subband prediction in every subband of most of them, and a lossless 6.1 set coded against it.",
          six_one_source, 9, 2, [0, 1, 2, 3, 4, 6, 5], "3/2", core_channels=6, xch=True, count=20, pattern=every_subband)

    cored("core-residual-6-1-mixed", "Twenty units like core-residual-6-1-long, of which the first, the seventh and the thirteenth code every channel as it is, without the core, as real "
          "streams change from unit to unit.", six_one_source, 9, 2, [0, 1, 2, 3, 4, 6, 5], "3/2", core_channels=6, xch=True, count=20, pattern=every_subband,
          alone=lambda unit: set(range(7)) if unit in (0, 6, 12) else set())
    cored("core-residual-6-1-center-alone", "Twenty units like core-residual-6-1-long whose center surround is coded as it is, without the core.", six_one_source, 9, 2,
          [0, 1, 2, 3, 4, 6, 5], "3/2", core_channels=6, xch=True, count=20, pattern=every_subband, alone=lambda unit: {6})

    def center_unpredicted(unit):
        """Like every_subband, but for unit 10, whose center surround has no prediction."""
        return [1.0] * 5 + [0.0 if unit == 10 else 1.0], False, False

    cored("core-residual-6-1-center-turns", "Twenty units like core-residual-6-1-long of which the ninth and the tenth code the center surround as it is, without the core, "
          "and the eleventh codes it against a core that does not predict it.", six_one_source, 9, 2, [0, 1, 2, 3, 4, 6, 5], "3/2", core_channels=6, xch=True, count=20,
          pattern=center_unpredicted, alone=lambda unit: {6} if unit in (8, 9) else set())

    cored("core-residual-band-crc", "Six units like core-residual whose band data holds a CRC-16: it holds, and covers only the coded residual.", lambda u: [stereo(u)],
          2, 0, [0, 1], "2/0", band_crc=1)

    def five_one(unit, mask=0x3F):
        return xll.ChannelSet([xll.signal(512, 24, unit * 6 + c) for c in range(6)], mask)

    def prediction(unit):
        """Every subband predicted, but for: unit 6 with joint intensity coding and the second channel otherwise unpredicted, unit 7 without prediction in the first channel, unit 8 without any, units 12 and
        13 likewise (a loss before them leaves only the filters to settle), and unit 16 without predictor history."""
        shares = [1.0, 1.0]
        if unit == 6:
            shares = [1.0, 0.0]
        elif unit == 7:
            shares = [0.0, 1.0]
        elif unit in (8, 12, 13):
            shares = [0.0, 0.0]
        return shares, unit == 6, unit == 16

    long_units = cored("core-residual-long", "Twenty-four units of a stereo core frame with subband prediction, joint intensity coding in one and frames without predictor history "
                       "or prediction among them, and a lossless set of 24 bits coded against it.", lambda u: [stereo(u)], 2, 0, [0, 1], "2/0", count=24, pattern=prediction)
    cored("core-residual-long-96k", "Twenty-four units of a stereo core frame with subband prediction at 48 kHz and a lossless set at 96 kHz coded against it.",
          lambda u: [stereo(u, rate=96000, samples=1024)], 2, 0, [0, 1], "2/0", count=24, doubled=True, segments=2, samples=8, pattern=prediction)

    cored("core-residual-5-1", "Six units of a 5.1 core frame with content and a lossless 5.1 set coded against it.", lambda u: [five_one(u)], 9, 2, list(range(6)),
          "3/2", core_channels=6)

    # The first unit is digital silence, as in real files: FFmpeg gives the core alone for the first frame of such a stream ("Forcing XLL recovery mode").
    def seven_one(unit):
        sets = [five_one(unit, 0x627), xll.ChannelSet([xll.signal(512, 24, unit * 2 + c + 40) for c in range(2)], 0x180, primary=False)]
        if unit == 0:
            for s in sets:
                s.pcm = [[0] * 512 for _ in s.pcm]
        return sets

    # Rows of a scale and one code per channel of the second set, for each channel of the first: C, L, R, LFE, Lss, Rss. The rear pair is mixed into the side pair.
    def code(index):
        return 0x100 | (index + 1)

    one, mix = code(240), code(200)
    downmix = [one, 0, 0, code(220), 0, 0, code(220), 0, 0, one, 0, 0, one, mix, 0, one, 0, mix]
    cored("core-residual-downmix", "Six units of a 5.1 core frame and two lossless sets for 7.1, the first coded against the core and holding the second's rear pair mixed "
          "into its side pair, which the downmix codes of the second undo; the first unit is silent.", seven_one, 9, 2, [0, 1, 2, 5, 3, 4], "3/2", codes=downmix, is_first_silent=True, core_channels=6)
    # The same with both scales negative, which the core takes with its sign and the coefficients do not.
    negative = [value & 0xFF if i % 3 == 0 else value for i, value in enumerate(downmix)]
    cored("core-residual-downmix-negative-scales", "Six units like core-residual-downmix whose downmix scales have no sign bit.", seven_one, 9, 2, [0, 1, 2, 5, 3, 4], "3/2",
          codes=negative, is_first_silent=True, core_channels=6)
    # The same with one coefficient negative: a code without its sign bit (C.9).
    signs = [*downmix[:13], mix & 0xFF, *downmix[14:]]
    cored("core-residual-downmix-signs", "Six units like core-residual-downmix with one downmix coefficient negative.", seven_one, 9, 2, [0, 1, 2, 5, 3, 4], "3/2",
          codes=signs, is_first_silent=True, core_channels=6)
    # A stereo set coded against the core that holds the downmix of a second set. A downmix scale of a hundredth (D.11 index 40) takes a loud core beyond 24 bits, where it
    # is limited after the rounding to the residual's unit: at 16 bits that leaves it as it is.
    def loud_pair(unit, resolution):
        options = dict(resolution=resolution, storage=resolution)
        sets = [xll.ChannelSet([xll.signal(512, resolution, unit * 4 + c) for c in range(2)], STEREO_MASK, **options),
                xll.ChannelSet([xll.signal(512, resolution, unit * 4 + c + 2) for c in range(2)], 0x180, primary=False, **options)]
        if unit == 0:
            for part in sets:
                part.pcm = [[0] * 512 for _ in part.pcm]
        return sets

    cored("core-overflow", "Six units of a loud stereo core frame and two sets of 16 bits, whose downmix codes scale the core of the first set by 100.", lambda u: loud_pair(u, 16), 2, 0, [0, 1],
          "2/0", codes=[code(40), 0, 0, code(40), 0, 0], scale=(80, 120), is_first_silent=True)
    # A loud core scaled up by the downmix reversal passes 24 bits and enters limited to them: a scale of 100 (D.11 index 40) at 24 bits, and of 32 (index 60) at 20,
    # where the limit comes after the rounding to the residual's unit. The rear pair is mixed into the front pair, which is limited all the same.
    for name, resolution, scale in (("core-limited", 24, 40), ("core-limited-20-bit", 20, 60)):
        cored(name, f"Six units of a loud stereo core frame and two sets of {resolution} bits, whose downmix codes scale the core beyond 24 bits, where it is limited.",
              lambda u, resolution=resolution: loud_pair(u, resolution), 2, 0, [0, 1], "2/0", codes=[code(scale), code(228), 0, code(scale), 0, code(228)], scale=(100, 125),
              is_first_silent=True)
    # Three sets as in the dcadec sample xll_71_24_48_768_1: the front pair; the center, LFE and side pair; the rear pair. Each later set is mixed into the sets before it.
    def three_sets(unit):
        sets = [stereo(unit), xll.ChannelSet([xll.signal(512, 24, unit * 6 + c + 60) for c in range(4)], 0x621, primary=False),
                xll.ChannelSet([xll.signal(512, 24, unit * 6 + c + 64) for c in range(2)], 0x180, primary=False)]
        if unit == 0:
            for part in sets:
                part.pcm = [[0] * 512 for _ in part.pcm]
        return sets

    # The rows of a later set: a scale and one coefficient for each of its channels, for each channel of the sets before it. A coefficient without its sign bit is negative.
    def rows_of(channels, columns, scale_sign=0x100):
        return [value for i in range(channels) for value in [scale_sign | (181 + 7 * i + 3 * columns),
                *[0 if (i + j) % 5 == 4 else (0 if (i + 2 * j) % 3 == 2 else 0x100) | (190 + (11 * i + 13 * j) % 40) for j in range(columns)]]]

    for name, what, core_map, scale_sign in (
            ("core-residual-three-sets", "its center and side pair coded against the core", [None, None, 0, None, 3, 4], 0x100),
            ("core-residual-three-sets-front", "every channel of the first two sets but the LFE channel coded against the core", [1, 2, 0, None, 3, 4], 0x100),
            ("core-residual-three-sets-negative", "downmix scales without their sign bit, and every channel of the first two sets but the LFE channel coded against the core",
             [1, 2, 0, None, 3, 4], 0)):
        cored(name, f"Six units of a 5.1 core frame and three lossless sets for 7.1 with embedded downmixes, {what}; the first unit is silent.", three_sets, 9, 2, core_map,
              "3/2", codes=rows_of(2, 4, scale_sign), later=rows_of(6, 2, scale_sign), is_first_silent=True, core_channels=6)

    # The third set's scales with different signs, which its factor in the second set's coefficients takes along, those of a front channel and of a second set's channel.
    mixed = [value & 0xFF if i % 3 == 0 and i // 3 in (0, 3) else value for i, value in enumerate(rows_of(6, 2))]
    cored("core-residual-three-sets-mixed", "Six units like core-residual-three-sets-front in which the third set's scales for the front left channel and for the second "
          "set's side left channel have no sign bit.", three_sets, 9, 2, [1, 2, 0, None, 3, 4], "3/2", codes=rows_of(2, 4), later=mixed, is_first_silent=True, core_channels=6)
    # A negative coefficient whose factor through the third set lies exactly between two values (D.11 index 202 over itself, and the third set's scale at index 193):
    # it tells the rounding of the signed product from that of its magnitude.
    tied, later = rows_of(2, 4), rows_of(6, 2)
    tied[0], tied[1], later[0] = code(202), 202 + 1, code(193)
    cored("core-residual-three-sets-tie", "Six units like core-residual-three-sets-front in which a negative coefficient of the second set lies exactly between two values "
          "once it is taken through the third set's scale.", three_sets, 9, 2, [1, 2, 0, None, 3, 4], "3/2", codes=tied, later=later, is_first_silent=True, core_channels=6)

    coded("sets-differ", "Three units of two lossless sets without a core, the first of 24 bits and the second of 20.",
          lambda u: [stereo(u), xll.ChannelSet([xll.signal(512, 20, u * 2 + c + 4) for c in range(2)], 0x180, resolution=20, primary=False)], md5=False,
          check=lambda starts: crosscheck(cc, decode=False, ffprobe=False, decode_errors={str(s): "No valid DCA sub-stream found" for s in starts},
                                          skip={"decode": refused, "ffprobe": "ffprobe gives no channels for a stream ffmpeg's decoder refuses"}))
    def nine_channels_check():
        manifest = crosscheck(cc)
        manifest["ffprobe_layout"] = "9 channels (FL+FR+FC+LFE+BL+BR+BC+SL+SR)"
        manifest["skip"] = {**manifest["skip"], "ffprobe_layout": "channel_layouts.py has no name for ffmpeg's nine speakers of this set"}
        return manifest

    coded("nine-channels", "Three units of two lossless sets without a core, of eight channels and of one: more channels than the analyzer decodes.",
          lambda u: [xll.ChannelSet([xll.signal(512, 24, u * 9 + c) for c in range(8)], 0x627 | 0x180),
                     xll.ChannelSet([xll.signal(512, 24, u * 9 + 8)], 1 << 6, primary=False)], md5=False, check=nine_channels_check())
    def unmasked(u):
        sets = [stereo(u)]
        sets[0].states_mask = False
        return sets

    coded("no-channel-mask", "Three units without a core whose channel set states no channel mask.", unmasked, md5=False,
          check=crosscheck(cc, decode=False, ffprobe=False, skip={"decode": "ffmpeg decodes no sample of a set without a channel mask",
                                                                  "ffprobe": "ffmpeg decodes no sample of a set without a channel mask"}),
          findings=[])
    coded("decoding-delay", "Three units whose asset descriptor states a decoding delay of one frame for the lossless decoder.", lambda u: [stereo(u)], core=True, md5=False, delay=1)

    # Damage.
    def flip_bit(segment_number, offset):
        def hook(segment, i, data):
            if segment != segment_number:
                return data
            changed = bytearray(data)
            changed[offset] ^= 0x10
            return bytes(changed)

        return lambda unit: {"flip": hook} if unit == 1 else {}

    coded("band-crc-mismatch", "Three units with a CRC-16 after each most significant part, one bit flipped inside a sample of the second unit's second segment.",
          lambda u: [stereo(u)], plan="linear", band_crc=1, segments=1, samples=8, damage=flip_bit(1, 100), md5=False,
          check=crosscheck(cc, decode_note=CRC_NOTE), findings=[("dts.crc-mismatch", "band data CRC-16 (8.4.4) fails in segment 2 of channel set 1")])
    coded("two-bands-crc-mismatch", "Three units of a stereo set at 192 kHz with CRC-16 words in mode 3, which alone gives the upper frequency band one, one bit flipped "
          "inside a sample of the upper frequency band of the second unit.", lambda u: [two_bands(u)], band_crc=3, segments=1, samples=9, md5=False, check=crosscheck(cc, decode_note=CRC_NOTE),
          damage=lambda unit: {"flip": lambda segment, i, data: data[:100] + bytes([data[100] ^ 1]) + data[101:] if (segment, i) == (1, 1) else data} if unit == 1 else {},
          findings=[("dts.crc-mismatch", "band data CRC-16 (8.4.4) fails in segment 2 of channel set 1 in frequency band 1")])
    coded("lsb-crc-not-compared", "Three units with CRC-16 words after both parts, one bit flipped in a least significant part of the second unit: that CRC-16 is not compared.",
          lambda u: [stereo(u, lsb=[2, 3])], band_crc=2, segments=1, samples=8, md5=False, check=crosscheck(cc, decode_note=CRC_NOTE),
          damage=lambda unit: {"flip": lambda segment, i, data: data[:-3] + bytes([data[-3] ^ 1]) + data[-2:]} if unit == 1 else {})

    def shorten(unit):
        return {"alter": lambda segment, i, data: data[:-1] if segment == 1 else data} if unit == 1 else {}

    def lengthen(unit):
        return {"alter": lambda segment, i, data: data + b"\0" if segment == 0 else data} if unit == 1 else {}

    coded("segment-overrun", "Three units; in the second, the navigation index gives the second segment one byte too few, so its codes run past its end.",
          lambda u: [stereo(u)], plan="rice", segments=1, samples=8, damage=shorten, md5=False,
          check=lambda starts: crosscheck(cc, decode=False, decode_errors={str(starts[1]): "Read past end of XLL band data"}, skip={"decode": "ffmpeg reports the frame it cannot read"}),
          findings=[("dts.lossless-data-invalid", "in segment 2 of channel set 1 the codes run past its end")])
    coded("segment-short", "Three units; in the second, the first segment has one byte more than its codes fill.", lambda u: [stereo(u)], segments=1, samples=8, damage=lengthen, md5=False,
          check=crosscheck(cc), findings=[("dts.lossless-data-invalid", "in segment 1 of channel set 1 the codes end 1 byte before the end of the most significant part")])

    def shorten_upper(unit):
        return {"alter": lambda segment, i, data: data[:-1] if (segment, i) == (1, 1) else data} if unit == 1 else {}

    coded("two-bands-lsb-overrun", "Three units of a stereo set at 192 kHz whose upper frequency band has a least significant part; in the second, the navigation index "
          "gives the upper band's second segment one byte too few.", lambda u: [split_bands(u, upper=dict(lsb=[4, 4]))], segments=1, samples=9, damage=shorten_upper, md5=False,
          check=crosscheck(cc, decode=False, skip={"decode": "the comparison with ffmpeg is of whole streams, and it does not check the codes against the segment's size"}),
          findings=[("dts.lossless-data-invalid", "in segment 2 of channel set 1 in frequency band 1")])

    # The refusals are the decoder's findings, which DtsLosslessDecoderTests asserts; a manifest's findings are the parser's.
    def refused(name, description, make, reason, check=None, **options):
        coded(name, description, make, md5=False, check=check or crosscheck(cc, decode=False, skip={"decode": reason}), **options)

    refused("four-bands", "Three units of a stereo set at 192 kHz whose sub-header states four frequency bands (bXtraFreqBands).",
            lambda u: [two_bands(u, four_bands=True)], "a channel set has four frequency bands", segments=1, samples=9,
            check=crosscheck(cc, decode=False, ffprobe=False, skip={"decode": "ffmpeg refuses four bands", "ffprobe": "ffmpeg refuses four bands and gives no channels"}))

    def mixed_reversal(u):
        sets = [stereo(u, samples=1024), xll.ChannelSet([xll.signal(1024, 24, u * 4 + 2)], 0x01, primary=False, dmix=dict(embedded=True, codes=[0x100 | 241, 0x100 | 201] * 2)),
                xll.ChannelSet([xll.signal(1024, 24, u * 4 + 3)], 0x40, primary=False, dmix=dict(embedded=True, codes=[0x100 | 241, 0x100 | 201] * 3))]
        for k, s in enumerate(sets):
            s.rate = 192000
            s.high = xll.ChannelSet([xll.signal(1024, 24, u * 4 + 8 + c, amplitude=1 << 18) for c in range(len(s.pcm))], s.mask)
            s.history = [[0] * 7 for _ in s.pcm]
        sets[2].dmix_in_upper = False
        return sets

    refused("two-bands-downmix-mixed", "Three units of a stereo set at 192 kHz and two later sets whose downmixes are embedded; the upper frequency band reverses the second set's "
            "and not the third's (bEmbDMixInExtBand).", mixed_reversal, "its upper frequency band reverses the second set's downmix and not the third's", segments=1, samples=9)

    coded("two-bands-loud-24", "Three units of a stereo 24-bit set at 192 kHz whose frequency bands are near full scale, so that the joined samples leave the width.",
          lambda u: [two_bands(u, loudness=1)], segments=1, samples=9)
    coded("two-bands-20-bit", "Three units of a stereo 20-bit set at 192 kHz.", lambda u: [two_bands(u, resolution=20)], segments=1, samples=9)

    def four_channels(u):
        amplitude = 1 << 20
        low = [xll.signal(1024, 24, u * 16 + c, amplitude=amplitude) for c in range(4)]
        high = [xll.signal(1024, 24, u * 16 + c + 6, amplitude=amplitude // 4, noise=amplitude // 8) for c in range(4)]
        history = [xll.signal(7, 24, u * 16 + c + 10, amplitude=amplitude // 4) for c in range(4)]
        return [xll.ChannelSet(low, 0x606, rate=192000, high=xll.ChannelSet(high, 0x606), history=history)]

    coded("two-bands-four-channels", "Three units of a 24-bit set of four channels at 192 kHz.", four_channels, segments=1, samples=9)

    coded("two-bands-ties", "Two units of a stereo 24-bit set at 192 kHz whose frequency bands are chosen so that in every sample one of the 27 products of the joining filter "
          "lies exactly between two values, which decides its rounding (docs/design/dts-xll-decoding.md).", tie_sets(), count=2, plan="linear", segments=1, samples=9)

    def bad_order(u):
        s = stereo(u, pairs=[1])
        if u == 1:
            s.stated_orig = [0, 0]
        return [s]

    coded("channel-order-invalid", "Three units; the second's original channel order names channel 1 twice, so it is no permutation.", bad_order, md5=False,
          check=crosscheck(cc, decode_note="ffmpeg takes the order as it stands and reports nothing"),
          findings=[("dts.lossless-inconsistent", "the original channel order is no permutation")])

    def bad_index(u):
        s = stereo(u, adaptive=[[1, 2], [3]])
        if u == 1:
            s.stated_adaptive = [[1, -128], [3]]
        return [s]

    coded("reflection-index-invalid", "Three units; the second states a reflection coefficient index of -128, which the table of 8.5.4 does not hold.", bad_index, md5=False,
          check=lambda starts: crosscheck(cc, decode=False, decode_errors={str(starts[1]): "Invalid XLL reflection coefficient index"}, skip={"decode": "ffmpeg refuses the frame's index"}),
          findings=[("dts.lossless-inconsistent", "reflection coefficient index of -128")])

    # MediaInfo reads no format from a core-less file that ends inside a unit unless 32 units come before (measured with MediaInfo 26.01), so the units are silent.
    silent = xll.ChannelSet([[0] * 512] * 2, STEREO_MASK)
    units = [xll.unit(xll.frame([silent], 1, 8, lambda s, i: "linear"), 2, STEREO_ASSET, 48000, 24, 512)] * 33
    data = b"".join(units)[:-12]
    fixture(f"{FOLDER}/cut-last-unit", ".dts", "Thirty-three silent units of which the file ends inside the last one.", data, [*rows(units[:32]), [len(units[0]) * 32, len(units[0]) - 12]],
            [api["stream"](NAME, 48000, lossless.STEREO, None, 33 * 512, vbr=True, lost=512)], [("dts.frame-truncated", "fewer than its header says")],
            crosscheck=crosscheck(cc, decode=False, skip={"decode": "ffmpeg rejects the cut frame", "ffprobe": "ffprobe lists the cut frame as a packet"}, ffprobe=False))

    # The long stream with a core in MP4, whose packets a container's checksum can fail.
    entry = mp4.mp4a(2, 48000, mp4.box("ddts", m.ddts(48000, 2637000, 2478625, construction=17, core_layout=2, core_size=328, layout=0x0002)), format=b"dtsh")
    data, boxes, chunks = mp4.movie([mp4.Track(1, long_units, 48000, 2, entry, durations=[512] * len(long_units))])
    at, sample_rows = chunks[0][0], []
    for sample in long_units:
        sample_rows.append([at, len(sample)])
        at += len(sample)
    fixture(f"{FOLDER}/core-residual-long-in-mp4", ".mp4", "The units of core-residual-long in MP4 with a dtsh sample entry.", data, sample_rows,
            [api["stream"](NAME, 48000, lossless.STEREO, "2/0", 24 * 512, vbr=True)], [], fmt="MP4", boxes=[[p, o, s] for p, o, s in boxes],
            crosscheck=crosscheck(cc, core=True, skip={"libdca": "libdca reads raw DTS only."}, pcm_md5=pcm_md5([[stereo(u)] for u in range(24)])) | {"libdca": False})

    # The same stream in MP4 (dtsh, a core beside the lossless set).
    samples = [xll.unit(xll.frame([stereo(u)], 1, 8, lambda s, i: "rice"), 2, STEREO_ASSET, 48000, 24, 512, core=m.core_frame(size=512)) for u in range(3)]
    entry = mp4.mp4a(2, 48000, mp4.box("ddts", m.ddts(48000, 2637000, 2637000, construction=17, core_layout=2, core_size=512, layout=0x0002)), format=b"dtsh")
    track = mp4.Track(1, samples, 48000, 2, entry, durations=[512] * len(samples))
    data, boxes, chunks = mp4.movie([track])
    at = chunks[0][0]
    sample_rows = []
    for sample in samples:
        sample_rows.append([at, len(sample)])
        at += len(sample)
    fixture(f"{FOLDER}/in-mp4", ".mp4", "Three units of a core frame and a lossless set in MP4 with a dtsh sample entry.", data, sample_rows,
            [api["stream"](NAME, 48000, lossless.STEREO, "2/0", 1536, vbr=True)], [], fmt="MP4", boxes=[[p, o, s] for p, o, s in boxes],
            crosscheck=crosscheck(cc, core=True, skip={"libdca": "libdca reads raw DTS only."}, pcm_md5=pcm_md5([[stereo(u)] for u in range(3)])) | {"libdca": False})


def m_speakers(sets):
    """The activity mask of Table 7-10 whose speakers the sets' masks of Table 6-22 name."""
    wanted = 0
    for s in sets:
        wanted |= s.mask
    mask = 0
    for bit, targets in enumerate(m.MASK_7_10_TO_6_22):
        speakers = sum(1 << t for t in targets)
        if wanted & speakers == speakers:
            mask |= 1 << bit
    return mask
