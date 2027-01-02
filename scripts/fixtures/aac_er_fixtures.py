"""Hand-built fixtures of the error resilient syntax (docs/design/aac-main-ltp-er.md): ER AAC LC, LTP and LD in MP4 files, written with aac_er_model.py: every
combination of the three tools (virtual codebooks, RVLC, Huffman codeword reordering) in mono and stereo, long and short windows, LTP with and without a repeated lag, the
frame lengths of 512 and 480, extension payloads, the configurations item 2 does not decode (epConfig 1 to 3), and the blocks that break the tools' checks on purpose.
aac_block_fixtures.py lists them with the others; the values are patterns, not audio, so that every tool runs on something.
"""

import aac_er_model as E
import aac_model as M
from aac_block_fixtures import LAV, mp4_only, share, stream
from mp4_boxes import Bits

ASC_PATH = "MP4/moov/trak/mdia/minf/stbl/stsd/mp4a/esds/ES_Descriptor/DecoderConfigDescriptor/DecoderSpecificInfo/AudioSpecificConfig"
STATS = "MP4/mdat/Track 1 Samples/AAC/Statistics"
TYPE_NAMES = {17: "ER AAC LC", 19: "ER AAC LTP", 23: "ER AAC LD"}
MODES = {1: ("Mono", ["front center"]), 2: ("Stereo", ["front left", "front right"]),
         6: ("5.1", ["front center", "front left", "front right", "back left", "back right", "LFE"]),
         11: ("6.1", ["front center", "front left", "front right", "side left", "side right", "back center", "LFE"]),
         12: ("7.1", ["front center", "front left", "front right", "side left", "side right", "back left", "back right", "LFE"]),
         13: ("22.2", ["front center", "front left of center", "front right of center", "front left", "front right", "side left", "side right", "back left", "back right",
                       "back center", "LFE", "LFE 2", "top front center", "top front left", "top front right", "top side left", "top side right", "top center",
                       "top back left", "top back right", "top back center", "bottom front center", "bottom front left", "bottom front right"]),
         14: ("7.1", ["front center", "front left", "front right", "back left", "back right", "LFE", "top front left", "top front right"])}
WINDOWS = ["Only Long", "Long Start", "Eight Short", "Long Stop"]

BOOKS = [(11, 3), (1, 2), (2, 2), (3, 2), (4, 2), (5, 2), (6, 2), (7, 2), (8, 2), (9, 2), (10, 2), (11, 4), (0, 3), (13, 4), (11, 15)]
# The same without noise substitution, whose random values differ from decoder to decoder, for the files that FFmpeg's decoder is compared on.
BOOKS_QUIET = [(11, 3), (1, 2), (2, 2), (3, 2), (4, 2), (5, 2), (6, 2), (7, 2), (8, 2), (9, 2), (10, 2), (11, 4), (0, 3), (9, 4), (11, 15)]
SHORT_QUIET = [[(11, 2), (5, 3), (1, 4), (0, 3)], [(9, 4), (3, 4), (5, 4)], [(10, 3), (7, 4), (2, 5)]]
SHORT = [[(11, 2), (5, 3), (1, 4), (0, 3)], [(9, 4), (3, 4), (13, 4)], [(10, 3), (7, 4), (2, 5)]]
# One band each of codebook 11 and every virtual codebook, as the section resilience codes them.
VIRTUAL = [(1, 3), (2, 2), (11, 1)] + [(book, 1) for book in range(16, 32)] + [(9, 3), (5, 4), (7, 4), (0, 2), (13, 3), (10, 4)]
VIRTUAL_SHORT = [[(11, 1), (16, 1), (21, 1), (31, 1), (5, 3), (1, 4)], [(11, 1), (18, 1), (3, 4), (13, 5)], [(26, 1), (7, 4), (0, 6)]]
SECTION_BOOKS = [(1, 3), (11, 1), (20, 1), (2, 2), (5, 3), (31, 1), (9, 3), (0, 2), (13, 3), (7, 4), (16, 1), (10, 3)]


def values(book, count, seed):
    """Quantized values for a band of a codebook (a virtual one with its own largest value): every value it can code in turn, and escapes in codebook 11 and the
    virtual codebooks that allow them."""
    largest = E.VIRTUAL_LARGEST[book] if book >= 16 else LAV[book]
    cap = min(largest, 40)
    span = 2 * cap + 1
    out = [((i * 7 + seed * 3) % span) - cap for i in range(count)]
    if book >= 11 and largest >= 16:
        for at, value in zip(range(1, count, 5), [16, 17, min(largest, 31), min(largest, 255), -min(largest, 1000), 64, -100]):
            if abs(value) <= largest:
                out[at] = value
    return out


def spread(n):
    """Scalefactor steps of up to 30 in both directions in a few bands, so that RVLC's escapes are used."""
    return [0, 0, 1, -2, 0, 13, -12, -1, 2, 0, 1, 20, 0, -3, 0, 0, 7, 8, -30, 0][n % 20]


def fit(sections, bands):
    """The sections cut off after bands bands."""
    out = []
    left = bands
    for book, length in sections:
        if left <= 0:
            break
        take = min(length, left)
        out.append((book, take))
        left -= take
    if left > 0:
        out.append((0, left))
    return out


def er_channel(config, sequence, shape, sections, groups=(1,), gain=80, seed=0, steps=None, bands=None, **options):
    """An ErIcs whose bands of codebooks 1 to 11 and 16 to 31 hold patterns and whose scalefactors vary around the global gain."""
    offsets = E.long_bands(config.index, config.frame) if sequence != M.EIGHT_SHORT else M.bands(config.index, sequence, config.frame == 960)
    limit = min(len(offsets) - 1, bands) if bands else len(offsets) - 1
    sections = [fit(group, limit if bands else min(limit, sum(length for _, length in group))) for group in sections] if sections else sections
    max_sfb = sum(length for _, length in sections[0]) if sections else 0
    ics = E.ErIcs(sequence, shape, max_sfb, groups, sections or None, gain, **options)
    for g, books in enumerate(ics.codebooks()):
        for sfb, book in enumerate(books):
            if 1 <= book <= 11 or book >= 16:
                ics.values.setdefault((g, sfb), values(book, (offsets[sfb + 1] - offsets[sfb]) * ics.groups[g], seed + sfb + g))
                ics.gains.setdefault((g, sfb), gain + (steps(sfb + g) if steps else ((sfb + g) % 5) - 2))
            elif book == 13:
                ics.gains.setdefault((g, sfb), gain - 90 + 4 + ((steps(sfb) // 3 if steps else 0) + (sfb % 3)))
            elif book in (14, 15):
                ics.gains.setdefault((g, sfb), (sfb % 7) - 3)
    return ics


def window_fields(streams, config):
    """The statistics of the channel streams the model wrote: block usage, window shapes and codebooks."""
    fields = {}
    total = len(streams)
    for sequence, name in enumerate(WINDOWS):
        count = sum(1 for s in streams if s.sequence == sequence)
        if count:
            fields[f"{STATS}/Block Usage/{name}"] = share(count, total, "channel stream")
    names = ["Sine", "KBD"] if config.object_type != 23 else ["Sine", "Low overlap"]
    for shape, name in enumerate(names):
        count = sum(1 for s in streams if s.shape == shape)
        if count:
            fields[f"{STATS}/Window Shapes/{name}"] = share(count, total, "channel stream")
    books = [b for s in streams for group in s.codebooks() for b in group]
    for book in sorted(set(books)):
        fields[f"{STATS}/Codebooks/Codebook {book}"] = share(books.count(book), len(books), "band")
    return fields


def mp4(name, description, config, blocks, streams, findings=(), ffprobe=None, skip=None, extra_fields=None, samples=None, decode=None, ffmpeg=False, lost=0):
    mode, layout = MODES[config.channel_configuration]
    fields = {ASC_PATH + "/Audio Object Type": f"{config.object_type} ({TYPE_NAMES[config.object_type]})", ASC_PATH + "/Error Protection Config": str(config.ep)}
    if config.extension:
        fields[ASC_PATH + "/HasSectionDataResilience"] = "true" if config.section else "false"
        fields[ASC_PATH + "/HasScalefactorDataResilience"] = "true" if config.scalefactor else "false"
        fields[ASC_PATH + "/HasSpectralDataResilience"] = "true" if config.spectral else "false"
    if streams:
        fields.update(window_fields(streams, config))
    fields.update(extra_fields or {})
    count = len(blocks)
    entry = stream(TYPE_NAMES[config.object_type], config.rate, len(layout), mode, samples if samples is not None else count * config.frame, vbr=True, layout=layout,
                   **({"lost_samples": lost * config.frame} if lost else {}))
    skip = dict(skip or {})
    if decode is None and not ffmpeg:
        decode = NO_TOOLS
    if decode is not None:
        skip["decode"] = decode
    skip.setdefault("faad", FAAD_SKIP)
    skip.setdefault("faad_trace", "faad2 does not decode the file.")
    if ffprobe is None:
        ffprobe = not (config.section or config.scalefactor or config.spectral) and config.object_type != 19 and config.ep == 0
    if not ffprobe:
        skip["ffprobe"] = FFPROBE_SKIP
    crosscheck = {"ffprobe": ffprobe, "mp4box": True, "decode": decode is None, "faad": None, "skip": skip}
    return ("mp4",) + mp4_only(name, description, config.asc(), config.rate, len(layout), blocks, [config.frame] * count, [entry], fields, findings, crosscheck)


def mono(config, count, sections, short_sections=None, steps=None, ltp=False, **options):
    """Blocks of one single channel element: with block switching where the type has it (a long start, eight short windows, a long stop), else long windows of alternating
    shapes; with ltp, long-term prediction in every other block (ER AAC LD repeats the lag in every fourth)."""
    sequences = [(M.ONLY_LONG, 0), (M.ONLY_LONG, 1), (M.ONLY_LONG, 0), (M.ONLY_LONG, 1)]
    if short_sections and config.object_type != 23:
        sequences = [(M.ONLY_LONG, 0), (M.LONG_START, 1), (M.EIGHT_SHORT, 0), (M.EIGHT_SHORT, 1), (M.LONG_STOP, 0), (M.ONLY_LONG, 1)]
    kinds = config.elements()
    streams = []
    blocks = []
    for i in range(count):
        sequence, shape = sequences[i % len(sequences)]
        predictor = None
        if ltp and sequence != M.EIGHT_SHORT and i % 2 == 1:
            maximum = 1023 if config.object_type == 23 else 2047
            predictor = (min(maximum, 3 + 97 * i), i % 8, [1, 0, 1, 1] * 10, i % 4 != 3)
        if sequence == M.EIGHT_SHORT:
            ics = er_channel(config, sequence, shape, short_sections, groups=(3, 1, 4), seed=i, steps=steps, **options)
        else:
            ics = er_channel(config, sequence, shape, sections, seed=i, steps=steps, predictor=predictor, **options)
        streams.append(ics)
        blocks.append(E.raw_data_block(config, [M.Element(kinds[0], ics=ics)]))
    return blocks, streams


def pair(config, count, first_sections, second_sections, short_sections=None, steps=None, ltp=False, damage_at=None, damage=None):
    """Blocks of a channel pair element with a common window: mid/side stereo in some blocks, intensity stereo in the second channel's bands of codebook 14 and 15."""
    kinds = config.elements()
    sequences = [(M.ONLY_LONG, 1), (M.ONLY_LONG, 0), (M.ONLY_LONG, 1), (M.ONLY_LONG, 0)]
    if short_sections and config.object_type != 23:
        sequences = [(M.ONLY_LONG, 0), (M.LONG_START, 1), (M.EIGHT_SHORT, 0), (M.EIGHT_SHORT, 1), (M.LONG_STOP, 0), (M.ONLY_LONG, 1)]
    streams = []
    blocks = []
    for i in range(count):
        sequence, shape = sequences[i % len(sequences)]
        if config.object_type == 23:
            shape = i % 2
        ltp_data = None
        if ltp and sequence != M.EIGHT_SHORT:
            ltp_data = [(min(1023 if config.object_type == 23 else 2047, 5 + 31 * i), i % 8, [1, 1, 0, 1] * 10, True), None if i % 3 == 2 else (7 + i, (i + 3) % 8, [0, 1] * 20, i % 2 == 0)]
        if sequence == M.EIGHT_SHORT:
            a = er_channel(config, sequence, shape, short_sections, groups=(2, 2, 4), seed=i, steps=steps)
            b = er_channel(config, sequence, shape, [[(9, 3), (5, 4), (13, 3), (0, 3)], [(3, 4), (7, 4), (13, 4)], [(2, 4), (10, 3), (0, 4)]], groups=(2, 2, 4), seed=20 + i, steps=steps, bands=a.max_sfb)
        else:
            a = er_channel(config, sequence, shape, first_sections, seed=i, steps=steps)
            b = er_channel(config, sequence, shape, second_sections, seed=20 + i, steps=steps, bands=a.max_sfb)
        if ltp_data:
            a.predictor, b.predictor = ltp_data
            a.predictor_present = True
            b.predictor_present = True
        streams += [a, b]
        mask = 1 if i % 3 == 0 else 2 if i % 3 == 1 else 0
        ms_used = [[(b_ % 2) for b_ in range(a.max_sfb)] for _ in range(len(a.groups))]
        blocks.append(E.raw_data_block(config, [M.Element(kinds[0], ics=(a, b), common=True, mask=mask, ms_used=ms_used)], damage=damage if i == damage_at else None))
    return blocks, streams


FAAD_SKIP = "faad2 reads ER AAC in no MP4 file here (its -i prints the label NULL and 44100 Hz); ffmpeg decodes the types without the tools."
FFPROBE_SKIP = "ffmpeg cannot open its decoder for a file with a resilience tool, for ER AAC LTP or for epConfig 1 to 3, so it lists no stream."
NO_TOOLS = "ffmpeg 6.1.1's decoder refuses the resilience tools of the file and ER AAC LTP (object type 19 is \"not implemented\"), and where it decodes long-term prediction in ER AAC LD its output differs from the analyzer's (crosscheck_aac_pcm.py, DIFFERENCES); the analyzer's output equals the ISO/IEC 14496-26 reference waveforms of the same tools."
DECODES_480 = "ffmpeg 6.1.1's decoder decodes frames of 480 samples of ER AAC LD far from the ISO/IEC 14496-26 reference waveform of er_ad1100np_22 (an RMS of 6,891 LSB of 16 bits), where the analyzer's output is within 0.0014, so it is no reference for them."


# --- The fixtures -------------------------------------------------------------------------------------

def lc_plain():
    config = E.Config(17, 22050, 1, extension=False)
    blocks, streams = mono(config, 12, [BOOKS_QUIET], SHORT_QUIET)
    return mp4("er-lc-plain", "ER AAC LC (object type 17) with extensionFlag 0, so with no resilience tool: mono at 22050 Hz, twelve blocks of every window sequence, with every Huffman "
               "codebook and noise substitution, in the order of the error sensitivity categories (the TNS data after the other side information, none here).", config, blocks, streams, ffmpeg=True)


def lc_tns_pulse():
    config = E.Config(17, 22050, 1, extension=False)
    kinds = config.elements()
    streams = []
    blocks = []
    for i in range(6):
        resolution, compress = 1 - (i % 2), i % 2
        tns = [[(18, 8, i % 2, compress, resolution, [(j * 3 + i) % (1 << (3 + resolution - compress)) for j in range(8)])]]
        ics = er_channel(config, M.ONLY_LONG, 1, [BOOKS_QUIET], seed=i, tns=tns, pulse=(4, [(3, 5), (6, 2)]) if i % 2 == 0 else None)
        streams.append(ics)
        blocks.append(E.raw_data_block(config, [M.Element(kinds[0], ics=ics)]))
    return mp4("er-lc-tns-pulse", "ER AAC LC, mono, no resilience tool: TNS data (its flag with the other side information and its coefficients after the other categories) and pulse "
               "data (with the side information) in alternate blocks.", config, blocks, streams, extra_fields={f"{STATS}/Pulse Data": share(3, 6, "channel stream")}, ffmpeg=True)


def lc_virtual():
    config = E.Config(17, 22050, 1, section=True)
    blocks, streams = mono(config, 10, [VIRTUAL], VIRTUAL_SHORT)
    return mp4("er-lc-virtual-codebooks", "ER AAC LC with the virtual codebooks (aacSectionDataResilienceFlag): sections of five-bit codebook numbers, one band each of codebook 11 and "
               "each of the virtual codebooks 16 to 31, whose values keep to the largest value of each.", config, blocks, streams)


def lc_rvlc():
    config = E.Config(17, 22050, 1, scalefactor=True)
    blocks, streams = mono(config, 10, [BOOKS], SHORT, steps=spread)
    return mp4("er-lc-rvlc", "ER AAC LC with RVLC (aacScalefactorDataResilienceFlag): the scalefactors and noise energies as reversible codewords after the other side information, with "
               "differences of up to 30 that need the escape codewords, and the reverse global gain and the last noise energy for backward decoding.", config, blocks, streams)


def lc_hcr():
    config = E.Config(17, 22050, 1, spectral=True)
    blocks, streams = mono(config, 10, [BOOKS], SHORT)
    return mp4("er-lc-hcr", "ER AAC LC with Huffman codeword reordering (aacSpectralDataResilienceFlag): the spectral codewords of long and eight short windows, grouped, sorted by codebook "
               "and place and placed in segments, after the lengths of the reordered data and of its longest codeword.", config, blocks, streams)


def lc_all():
    config = E.Config(17, 32000, 2, section=True, scalefactor=True, spectral=True)
    first = [(1, 3), (11, 1), (20, 1), (2, 2), (5, 3), (31, 1), (9, 3), (0, 2), (13, 3), (7, 4), (16, 1), (10, 3)]
    second = [(9, 4), (11, 1), (17, 1), (3, 3), (14, 4), (15, 6), (0, 2), (13, 3), (4, 4), (6, 4)]
    blocks, streams = pair(config, 12, [first], [second], [[(11, 1), (16, 1), (5, 3), (0, 3)], [(11, 1), (3, 4), (0, 3)], [(7, 4), (1, 4)]], steps=spread)
    return mp4("er-lc-pair-all-tools", "ER AAC LC with all three tools: a channel pair with a common window at 32000 Hz, mid/side stereo in two thirds of the blocks and intensity stereo in "
               "the second channel, noise substitution, long and short windows. Some blocks combine ms_mask_present 2 with intensity stereo, which `aac.ms-mask-all-with-intensity` reports.", config, blocks, streams, findings=[["aac.ms-mask-all-with-intensity", "ms_mask_present 2 (all bands)"], ["aac.noise-substitution-in-one-channel", "in only one channel"]])


def ltp_all():
    config = E.Config(19, 32000, 2, section=True, scalefactor=True, spectral=True)
    first = [(1, 3), (11, 1), (20, 1), (2, 2), (5, 3), (9, 3), (0, 2), (13, 3), (7, 4), (10, 3)]
    blocks, streams = pair(config, 10, [first], [first], [[(11, 1), (16, 1), (5, 3), (0, 3)], [(11, 1), (3, 4), (0, 3)], [(7, 4), (1, 4)]], ltp=True)
    return mp4("er-ltp-pair-all-tools", "ER AAC LTP (object type 19) with all three tools: a channel pair with a common window, whose second channel's long-term prediction data comes "
               "after the first channel's data, long-term prediction in every long block, and long and short windows.", config, blocks, streams, findings=[["aac.noise-substitution-in-one-channel", "in only one channel"]])


def ltp_mono():
    config = E.Config(19, 22050, 1, extension=False)
    blocks, streams = mono(config, 10, [BOOKS], SHORT, ltp=True)
    return mp4("er-ltp-mono", "ER AAC LTP, mono, no resilience tool: the long-term prediction data in the ics_info of the channel (11-bit lags) in every other long block.",
               config, blocks, streams)


def ld(name, description, rate, frame, channels=1, tools=(False, False, False), ltp=True, count=10, ffmpeg=False, decode=None, **extra):
    config = E.Config(23, rate, channels, frame, *tools, extension=extra.pop("extension", None))
    if channels == 2:
        first = [(1, 3), (11, 1), (2, 2), (5, 3), (9, 3), (0, 2), (13, 3), (7, 4), (10, 3)] if not tools[0] else [(1, 3), (11, 1), (20, 1), (2, 2), (5, 3), (9, 3), (0, 2), (13, 3), (7, 4), (10, 3)]
        second = [(9, 4), (3, 3), (14, 4), (15, 6), (0, 2), (13, 3), (4, 4)]
        blocks, streams = pair(config, count, [first], [second], ltp=ltp, **extra)
    else:
        sections = [VIRTUAL[:2] + VIRTUAL[2:8] + [(9, 3), (5, 4), (7, 4), (0, 2), (13, 3), (10, 4)]] if tools[0] else [BOOKS]
        blocks, streams = mono(config, count, [BOOKS_QUIET] if ffmpeg else sections, steps=spread if tools[1] else None, ltp=ltp)
    return mp4(name, description, config, blocks, streams, ffmpeg=ffmpeg, decode=decode, findings=[["aac.ms-mask-all-with-intensity", "ms_mask_present 2 (all bands)"], ["aac.noise-substitution-in-one-channel", "in only one channel"]] if channels == 2 else ())


def ld_fixtures():
    return [
        ld("er-ld-512-plain", "ER AAC LD (object type 23) with no resilience tool, mono at 48000 Hz and 512 lines: no block switching, the window shapes sine and low overlap in "
           "turn, noise substitution, and long-term prediction with ltp_lag_update (a 10-bit lag, or the last one repeated).", 48000, 512, extension=False),
        ld("er-ld-512-no-prediction", "ER AAC LD with no resilience tool and no long-term prediction, mono at 48000 Hz and 512 lines, whose output FFmpeg's decoder decodes too.", 48000, 512, ltp=False,
           extension=False, ffmpeg=True),
        ld("er-ld-480-no-prediction", "ER AAC LD with no resilience tool and no long-term prediction, mono at 32000 Hz and 480 lines.", 32000, 480,
           ltp=False, extension=False, decode=DECODES_480),
        ld("er-ld-512-all-tools", "ER AAC LD with all three tools, mono at 44100 Hz and 512 lines.", 44100, 512, 1, (True, True, True)),
        ld("er-ld-512-pair-all-tools", "ER AAC LD with all three tools, a channel pair with a common window at 44100 Hz and 512 lines, long-term prediction in both channels. Some blocks combine ms_mask_present 2 with intensity stereo, which `aac.ms-mask-all-with-intensity` reports.",
           44100, 512, 2, (True, True, True)),
        ld("er-ld-480-plain", "ER AAC LD with 480 lines (frameLengthFlag 1) at 32000 Hz, mono, no resilience tool.", 32000, 480, extension=False),
        ld("er-ld-480-all-tools", "ER AAC LD with 480 lines and all three tools, a channel pair with a common window at 32000 Hz. Some blocks combine ms_mask_present 2 with intensity stereo, which `aac.ms-mask-all-with-intensity` reports.", 32000, 480, 2, (True, True, True)),
        ld("er-ld-480-rvlc", "ER AAC LD with 480 lines and RVLC, mono at 24000 Hz.", 24000, 480, 1, (False, True, False)),
        ld("er-ld-512-hcr", "ER AAC LD with 512 lines and Huffman codeword reordering, mono at 22050 Hz.", 22050, 512, 1, (False, False, True)),
    ]


def ld_51():
    config = E.Config(23, 48000, 6, 512, False, True, True)
    kinds = config.elements()
    streams = []
    blocks = []
    for i in range(6):
        elements = []
        for k, kind in enumerate(kinds):
            if kind == M.CPE:
                a = er_channel(config, M.ONLY_LONG, i % 2, [[(9, 4), (5, 6), (0, 2), (13, 3)]], seed=i + k)
                b = er_channel(config, M.ONLY_LONG, i % 2, [[(9, 4), (3, 4), (14, 4), (15, 3)]], seed=i + 9 * k)
                streams += [a, b]
                elements.append(M.Element(kind, ics=(a, b), common=True, mask=0, ms_used=[[0] * a.max_sfb]))
            else:
                ics = er_channel(config, M.ONLY_LONG, i % 2 if kind == M.SCE else 0, [[(11, 3), (7, 4), (2, 4)]] if kind == M.SCE else [[(1, 2), (7, 1)]], seed=i + k)
                streams.append(ics)
                elements.append(M.Element(kind, ics=ics))
        blocks.append(E.raw_data_block(config, elements))
    return mp4("er-ld-51", "ER AAC LD at 48000 Hz in channel configuration 6 (5.1): a single channel element, two channel pair elements and an LFE element, which er_raw_data_block "
               "orders without element IDs, RVLC and reordered spectral data.", config, blocks, streams)


def lc_configuration(number, elements, object_type=17):
    """ER AAC LC (or LD, with 512 lines) in a channel configuration Table 4.21 does not list (11 to 14): er_raw_data_block takes the elements Table 1.23 lists in the order received."""
    config = E.Config(object_type, 48000, number, 1024 if object_type == 17 else 512, False, False, False)
    kind_name = "lc" if object_type == 17 else "ld"
    streams = []
    blocks = []
    for i in range(6):
        block = []
        for k, kind in enumerate(config.elements()):
            if kind == M.CPE:
                a = er_channel(config, M.ONLY_LONG, i % 2, [[(9, 4), (5, 6), (0, 2), (3, 3)]], seed=i + k)
                b = er_channel(config, M.ONLY_LONG, i % 2, [[(9, 4), (3, 4), (1, 4), (2, 3)]], seed=i + 9 * k)
                streams += [a, b]
                block.append(M.Element(kind, ics=(a, b), common=True, mask=0, ms_used=[[0] * a.max_sfb]))
            else:
                ics = er_channel(config, M.ONLY_LONG, i % 2 if kind == M.SCE else 0, [[(11, 3), (7, 4), (2, 4)]] if kind == M.SCE else [[(1, 2), (7, 1)]], seed=i + k)
                streams.append(ics)
                block.append(M.Element(kind, ics=ics))
        blocks.append(E.raw_data_block(config, block))
    fixture = mp4(f"er-{kind_name}-channel-configuration-{number}", f"ER AAC {kind_name.upper()} at 48000 Hz in channel configuration {number} ({MODES[number][0]}): er_raw_data_block reads {elements}, "
                  "the elements of ISO/IEC 14496-3 Table 1.23 in the order received (Table 4.21 marks the configurations from 8 on reserved).", config, blocks, streams)
    if number == 11:
        # FFmpeg names configuration 11's surround pair back left and back right, as for mp4/channel-configuration-11.
        fixture[3]["streams"][0]["ffprobe_channel_layout"] = [name.replace("side", "back") for name in MODES[number][1]]
    return fixture


def configuration_fixtures():
    return [lc_configuration(11, "a single channel element, two channel pair elements, a single channel element and an LFE element"),
            lc_configuration(12, "a single channel element, three channel pair elements and an LFE element"),
            lc_configuration(13, "6 single channel elements, 8 channel pair elements and two LFE elements"),
            lc_configuration(14, "a single channel element, two channel pair elements, an LFE element and a channel pair element"),
            lc_configuration(11, "a single channel element, two channel pair elements, a single channel element and an LFE element", 23),
            lc_configuration(13, "6 single channel elements, 8 channel pair elements and two LFE elements", 23)]


def lc_extension_payload():
    config = E.Config(17, 22050, 1, extension=False)
    kinds = config.elements()
    streams = []
    blocks = []
    for i in range(6):
        ics = er_channel(config, M.ONLY_LONG, i % 2, [BOOKS_QUIET], seed=i)
        streams.append(ics)
        # An extension payload of EXT_FILL_DATA after the element: cnt bytes of type 1, the fill nibble and cnt - 1 fill bytes of 0xA5 (Table 4.59).
        payload = [(1, 4), (0, 4)] + [(0xA5, 8)] * (3 + i)
        blocks.append(E.raw_data_block(config, [M.Element(kinds[0], ics=ics)], payload=payload))
    return mp4("er-lc-extension-payload", "ER AAC LC with an extension payload (EXT_FILL_DATA) after the channel element, which er_raw_data_block reads from the bytes the access unit has "
               "left (Table 4.21).", config, blocks, streams, ffmpeg=True)


TWIN_TOOLS = [(1, 3), (2, 2), (11, 1), (31, 1), (20, 1), (17, 1), (16, 1), (9, 3), (5, 4), (7, 4), (13, 3), (10, 4), (3, 4), (6, 3)]
TWIN_SHORT = [[(11, 1), (16, 1), (21, 1), (5, 3), (1, 3)], [(11, 1), (18, 1), (3, 4), (13, 3)], [(26, 1), (7, 4), (0, 4)]]


def twins(kind, object_type, rate, frame):
    """Two files that code the same values, scalefactors and noise: one with no tool and one with all three. A decoder reads the tools' data back to the same values, so the two
    decode to the same samples (a test holds them to it), which no reference decoder can show for ER AAC LTP, and FFmpeg's neither for the other types."""
    plain = E.Config(object_type, rate, 1, frame, extension=False)
    tools = E.Config(object_type, rate, 1, frame, True, True, True)
    out = []
    streams = []
    blocks_plain = []
    blocks_tools = []
    for i in range(10):
        sequence, shape = ({3: (M.LONG_START, 1), 4: (M.EIGHT_SHORT, 0), 5: (M.LONG_STOP, 0)}.get(i) if object_type != 23 else None) or (M.ONLY_LONG, i % 2)
        sections = TWIN_SHORT if sequence == M.EIGHT_SHORT else [TWIN_TOOLS]
        groups = (3, 1, 4) if sequence == M.EIGHT_SHORT else (1,)
        predictor = None
        if object_type in (19, 23) and sequence != M.EIGHT_SHORT and i % 2 == 1:
            predictor = (3 + 97 * i, i % 8, [1, 0, 1, 1] * 10, i % 4 != 3)
        ics = er_channel(tools, sequence, shape, sections, groups=groups, seed=i, steps=spread, predictor=predictor)
        streams.append(ics)
        blocks_tools.append(E.raw_data_block(tools, [M.Element(tools.elements()[0], ics=ics)]))
        as_plain = E.ErIcs(ics.sequence, ics.shape, ics.max_sfb, ics.groups if sequence == M.EIGHT_SHORT else (1,),
                           [[(11 if book >= 16 else book, length) for book, length in group] for group in ics.sections], ics.global_gain, gains=ics.gains, values=ics.values,
                           predictor=predictor)
        blocks_plain.append(E.raw_data_block(plain, [M.Element(plain.elements()[0], ics=as_plain)]))
    name = f"er-{kind}-twin"
    out.append(mp4(name + "-plain", f"{TYPE_NAMES[object_type]} with no resilience tool whose blocks code the same values, scalefactors and noise as the file {name}-tools, which a test holds to the same decoded samples.",
                   plain, blocks_plain, [], decode=NO_TWIN))
    out.append(mp4(name + "-tools", f"{TYPE_NAMES[object_type]} with all three tools (virtual codebooks, RVLC with escapes, reordered spectral data) whose blocks code the same values, scalefactors and noise as the "
                   f"file {name}-plain: the tools' data reads back to the same values, so both decode to the same samples.", tools, blocks_tools, streams, decode=NO_TWIN))
    return out


NO_TWIN = "the pair holds the tools against each other (AacErTwinTests), and FFmpeg decodes neither the file with the tools nor the long-term prediction of these types."


def ep_config(number):
    config = E.Config(23, 48000, 1, 512, False, False, False, extension=False)
    config.ep = number
    blocks = [bytes([(7 * i + j) % 251 for j in range(30 + i)]) for i in range(6)]
    # epConfig 2 and 3 add the ErrorProtectionSpecificConfig, which is not read: the configuration is shown up to epConfig.
    return mp4(f"er-ld-epconfig-{number}", f"ER AAC LD with epConfig {number}: the error protection tool (1.8) is not analyzed and the access units are not read.", config, blocks, [],
               findings=[["aac.error-protection-not-analyzed", "The ErrorProtectionSpecificConfig is not analyzed"]] if number >= 2 else [],
               decode="The analyzer does not decode epConfig 1 to 3 (decode.not-possible), and the blocks are not an access unit's syntax.")


def damaged(name, description, config, damage, findings, pairs=False, sections=None, damaged_error=True):
    """Blocks of valid syntax with the third one broken as damage says: the block before and after stay readable."""
    kinds = config.elements()
    blocks = []
    streams = []
    for i in range(5):
        sections_i = sections or [BOOKS]
        ics = er_channel(config, M.LONG_START if (i == 2 and damage == "ld-sequence") else M.ONLY_LONG, i % 2, sections_i, seed=i, steps=spread if config.scalefactor else None)
        if i == 2 and damage == "vcb-value":
            # A value of 40 in a band of virtual codebook 17, which allows 31.
            ics.values[(0, 5)] = [40] + ics.values[(0, 5)][1:]
        blocks.append(E.raw_data_block(config, [M.Element(kinds[0], ics=ics)], damage=damage if i == 2 else None))
        if i != 2 or not damaged_error:
            streams.append(ics)
    return mp4(name, description, config, blocks, streams, findings=findings, lost=1 if damaged_error else 0, decode="The file holds a block that breaks the syntax on purpose, which FFmpeg's decoder does not read either, and the tools are its own.")


def lag_after_loss():
    """The first block sends a long-term prediction lag, the third breaks, and the ninth repeats the lag with ltp_lag_update 0: a lag the loss took, so its output is withheld."""
    config = E.Config(23, 44100, 1, 512, False, False, True)
    kinds = config.elements()
    blocks = []
    streams = []
    for i in range(10):
        predictor = (100, 3, [1, 0, 1, 1] * 10, True) if i == 0 else ((100, 3, [1, 0, 1, 1] * 10, False) if i == 8 else None)
        ics = er_channel(config, M.ONLY_LONG, i % 2, [BOOKS], seed=i, steps=None, predictor=predictor)
        blocks.append(E.raw_data_block(config, [M.Element(kinds[0], ics=ics)], damage="hcr-length" if i == 2 else None))
        if i != 2:
            streams.append(ics)
    return mp4("er-ld-lag-after-loss", "ER AAC LD whose third block breaks and whose ninth block repeats the long-term prediction lag of the first with ltp_lag_update 0: the lag is lost state, so the "
               "ninth block's output is withheld.", config, blocks, streams, findings=[["aac.hcr-segment-mismatch", "segment"]], lost=1,
               decode="The file holds a block that breaks the syntax on purpose, which FFmpeg's decoder does not read either, and the tools are its own.")


def damaged_fixtures():
    return [lag_after_loss(),
        damaged("er-rvlc-length-mismatch", "ER AAC LD with RVLC whose third block states a length of the RVLC codes that is 4 bits longer than the codes take: the block breaks, as the check "
                "of 4.6.16.2.2 asks.", E.Config(23, 44100, 1, 512, False, True, False), "rvlc-length", [["aac.rvlc-length-mismatch", "states a length of its RVLC scalefactors"]]),
        damaged("er-rvlc-reverse-gain", "ER AAC LD with RVLC whose third block states a reverse global gain one above the last scalefactor its codes reach.",
                E.Config(23, 44100, 1, 512, False, True, False), "rvlc-gain", [["aac.rvlc-end-value-mismatch", "reverse global gain"]]),
        damaged("er-virtual-codebook-value", "ER AAC LD with virtual codebooks whose third block holds a value of 40 in a band of virtual codebook 17, which allows 31.",
                E.Config(23, 44100, 1, 512, True, False, False), "vcb-value", [["aac.value-beyond-virtual-codebook", "virtual codebook 17"]],
                sections=[[(1, 3), (11, 1), (16, 1), (17, 1), (9, 3), (5, 4), (0, 2)]]),
        damaged("er-rvlc-forbidden-codeword", "ER AAC LD with RVLC whose third block starts its scalefactor codes with an asymmetric codeword (Table 4.186), which the code leaves unused.",
                E.Config(23, 44100, 1, 512, False, True, False), "rvlc-forbidden", [["aac.rvlc-forbidden-codeword", "asymmetric RVLC codeword"]]),
        damaged("er-ld-window-sequence", "ER AAC LD whose third block codes a long start window, which the low delay codec has no block switching for (4.6.17.2.2).",
                E.Config(23, 44100, 1, 512, False, False, False, extension=False), "ld-sequence", [["aac.window-sequence-not-allowed", "ER AAC LD codes no block switching"]]),
        damaged("er-hcr-no-codewords-length", "ER AAC LD whose third block holds no spectral codeword (every band is zero) and states reordered spectral data of five bits.",
                E.Config(23, 44100, 1, 512, False, False, True), "hcr-extra", [["aac.hcr-length-mismatch", "no codeword uses"]], sections=[[(0, 20)]]),
        damaged("er-hcr-reserved-lengths", "ER AAC LD whose third block holds no spectral codeword and states 63 as the length of its longest codeword, which 4.6.16.3.2 reserves above 49.",
                E.Config(23, 44100, 1, 512, False, False, True), "hcr-reserved", [["aac.hcr-lengths-reserved", "reserves"]], sections=[[(0, 20)]], damaged_error=False),
        damaged("er-hcr-no-segment", "ER AAC LD whose third block states reordered spectral data of one bit, which no segment of its first codeword's width fits in.",
                E.Config(23, 44100, 1, 512, False, False, True), "hcr-no-segment", [["aac.hcr-no-segment", "no segment"]]),
        damaged("er-hcr-length-mismatch", "ER AAC LD with reordered spectral data whose third block states a length five bits longer than its codewords fill.",
                E.Config(23, 44100, 1, 512, False, False, True), "hcr-length", [["aac.hcr-segment-mismatch", "segment"]]),
    ]


# --- Frames of 960 samples (pull request 4) -------------------------------------------------------------

def lc_960_plain():
    config = E.Config(17, 32000, 1, 960, extension=False)
    blocks, streams = mono(config, 12, [BOOKS_QUIET], SHORT_QUIET)
    return mp4("er-lc-960-plain", "ER AAC LC with frames of 960 samples (frameLengthFlag 1) and no resilience tool: mono at 32000 Hz, twelve blocks of every window sequence with long windows of 960 lines "
               "and short ones of 120, every Huffman codebook and noise substitution, in the order of the error sensitivity categories.", config, blocks, streams, ffmpeg=True)


def lc_960_all():
    config = E.Config(17, 44100, 2, 960, section=True, scalefactor=True, spectral=True)
    first = [(1, 3), (11, 1), (20, 1), (2, 2), (5, 3), (31, 1), (9, 3), (0, 2), (13, 3), (7, 4), (16, 1), (10, 3)]
    second = [(9, 4), (11, 1), (17, 1), (3, 3), (14, 4), (15, 6), (0, 2), (13, 3), (4, 4), (6, 4)]
    blocks, streams = pair(config, 12, [first], [second], [[(11, 1), (16, 1), (5, 3), (0, 3)], [(11, 1), (3, 4), (0, 3)], [(7, 4), (1, 4)]], steps=spread)
    return mp4("er-lc-960-pair-all-tools", "ER AAC LC with frames of 960 samples and all three resilience tools: a channel pair with a common window at 44100 Hz, mid/side stereo in two thirds of the "
               "blocks and intensity stereo in the second channel, noise substitution, long and short windows, the reordered spectral data of 960 and 120 lines. Some blocks combine ms_mask_present 2 with intensity stereo, which `aac.ms-mask-all-with-intensity` reports.", config, blocks, streams, findings=[["aac.ms-mask-all-with-intensity", "ms_mask_present 2 (all bands)"], ["aac.noise-substitution-in-one-channel", "in only one channel"]])


def ltp_960_all():
    config = E.Config(19, 48000, 2, 960, section=True, scalefactor=True, spectral=True)
    first = [(1, 3), (11, 1), (20, 1), (2, 2), (5, 3), (9, 3), (0, 2), (13, 3), (7, 4), (10, 3)]
    blocks, streams = pair(config, 10, [first], [first], [[(11, 1), (16, 1), (5, 3), (0, 3)], [(11, 1), (3, 4), (0, 3)], [(7, 4), (1, 4)]], ltp=True)
    return mp4("er-ltp-960-pair-all-tools", "ER AAC LTP with frames of 960 samples and all three resilience tools: a channel pair with a common window at 48000 Hz, long-term prediction in every long "
               "block, and long and short windows.", config, blocks, streams, findings=[["aac.noise-substitution-in-one-channel", "in only one channel"]])


def ltp_960_mono():
    config = E.Config(19, 24000, 1, 960, extension=False)
    blocks, streams = mono(config, 10, [BOOKS], SHORT, ltp=True)
    return mp4("er-ltp-960-mono", "ER AAC LTP with frames of 960 samples, mono at 24000 Hz, no resilience tool: the long-term prediction data in every other long block.", config, blocks, streams)


def fixtures():
    """(kind, name, data, manifest) of the error resilient fixtures."""
    out = [lc_plain(), lc_tns_pulse(), lc_virtual(), lc_rvlc(), lc_hcr(), lc_all(), ltp_all(), ltp_mono()]
    out += twins("lc", 17, 22050, 1024) + twins("ltp", 19, 22050, 1024) + twins("ld", 23, 44100, 512)
    out += configuration_fixtures() + ld_fixtures() + [ld_51(), lc_extension_payload(), ep_config(1), ep_config(2), ep_config(3)] + damaged_fixtures()
    out += [lc_960_plain(), lc_960_all(), ltp_960_mono(), ltp_960_all()]
    return out
