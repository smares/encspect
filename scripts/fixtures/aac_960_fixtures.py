"""Hand-built fixtures of frames of 960 samples (docs/design/aac-main-ltp-er.md, pull request 4): MP4 files of AAC LC and AAC LTP whose access units hold raw data blocks of
960 and 120 lines (frameLengthFlag 1), with SBR and parametric stereo over them, and the error resilient types at 960 (aac_er_fixtures.py). The values are patterns, not audio,
so that every tool of the filter bank, TNS, stereo, long-term prediction and SBR runs on something. aac_block_fixtures.py lists them with the others."""

import aac_model as M
from aac_block_fixtures import channel, mp4_only, share, stream
from mp4_boxes import asc, rate_index

GAIN = 100
SWEEP_GAIN = 80
# The envelope start value: the model's 40 is 2^20 of energy a band in 1.5 dB steps and above the largest value of 3 dB steps (35, 4.6.18.3), which the frames of the other classes than FIXFIX
# use; libxaac's fixed point does not follow either (an RMS of 139 to 11,700 LSB away from the analyzer's), and with 12 and less it does (below 3 LSB).
ENV_START = 12
STATS = "MP4/mdat/Track 1 Samples/AAC/Statistics"
ASC_PATH = "MP4/moov/trak/mdia/minf/stbl/stsd/mp4a/esds/ES_Descriptor/DecoderConfigDescriptor/DecoderSpecificInfo/AudioSpecificConfig"
SEQUENCES = [(M.ONLY_LONG, 0), (M.ONLY_LONG, 1), (M.LONG_START, 1), (M.EIGHT_SHORT, 0), (M.EIGHT_SHORT, 1), (M.LONG_STOP, 0), (M.ONLY_LONG, 1), (M.ONLY_LONG, 0)]
SEQUENCE_NAMES = ["Only Long", "Long Start", "Eight Short", "Long Stop"]

# At least 46 long bands of 960 lines and 12 short bands of 120 at every rate used here.
LONG = [(11, 3), (1, 2), (2, 2), (3, 2), (4, 2), (5, 2), (6, 2), (7, 2), (8, 2), (9, 2), (10, 2), (11, 4), (0, 3), (13, 4), (11, 12)]
SHORT = [[(11, 2), (5, 3), (1, 4), (0, 5)], [(9, 4), (3, 6), (13, 4)], [(10, 3), (7, 4), (2, 7)], [(4, 6), (6, 6), (8, 2)]]
GROUPS = (2, 2, 1, 3)
PAIR_LONG = ([(11, 3), (5, 6), (1, 4), (9, 3), (0, 2), (13, 3), (7, 4), (3, 3), (2, 6), (4, 5), (6, 5)],
             [(9, 4), (3, 3), (14, 3), (15, 3), (0, 2), (13, 3), (5, 4), (1, 6), (7, 6), (2, 5), (10, 5)])
PAIR_SHORT = ([[(11, 2), (5, 3), (1, 4), (0, 5)], [(9, 4), (3, 6), (13, 4)], [(10, 3), (7, 4), (2, 7)], [(4, 6), (6, 6), (8, 2)]],
              [[(9, 2), (3, 3), (14, 4), (0, 5)], [(7, 4), (15, 6), (13, 4)], [(5, 3), (1, 4), (2, 7)], [(11, 6), (4, 6), (10, 2)]])


def block(elements, object_type, rate, short_frame=True):
    return M.raw_data_block(elements, object_type=object_type, rate_index=rate_index(rate), short_frame=short_frame)[0]


def mono_ics(sequence, shape, i, rate, gain=GAIN, **options):
    if sequence == M.EIGHT_SHORT:
        return channel(sequence, shape, SHORT, groups=GROUPS, seed=i, gain=gain, rate=rate, short_frame=True)
    return channel(sequence, shape, [LONG], seed=i, gain=gain, rate=rate, short_frame=True, **options)


def fields_of(object_type, name, streams, rate, extra=None):
    fields = {ASC_PATH + "/Audio Object Type": f"{object_type} ({name})", ASC_PATH + "/Frame Length": "960 samples"}
    total = len(streams)
    for sequence, label in enumerate(SEQUENCE_NAMES):
        count = sum(1 for s in streams if s.sequence == sequence)
        if count:
            fields[f"{STATS}/Block Usage/{label}"] = share(count, total, "channel stream")
    fields.update(extra or {})
    return fields


def fixture(name, description, config, rate, channels, blocks, entry, fields, findings=(), skip=None, frame=960, trace_skip=None, **crosscheck):
    check = {"ffprobe": True, "mp4box": True, "decode": True, "faad": None, "skip": dict(skip or {})}
    if trace_skip:
        check["faad_trace_skip"] = {str(k): v for k, v in trace_skip.items()}
    check.update(crosscheck)
    return ("mp4",) + mp4_only(name, description, config, rate, channels, blocks, [frame] * len(blocks), [entry], fields, findings, check)


def lc_windows():
    rate = 44100
    blocks = []
    streams = []
    for i in range(12):
        sequence, shape = SEQUENCES[i % len(SEQUENCES)]
        ics = mono_ics(sequence, shape, i, rate)
        streams.append(ics)
        blocks.append(block([M.Element(M.SCE, ics=ics)], 2, rate))
    return fixture("lc-960-windows", "AAC LC with frames of 960 samples (frameLengthFlag 1), mono at 44100 Hz: twelve blocks of long windows of 960 lines in both shapes, a long start, eight short windows "
                   "of 120 lines in two groupings, shapes and a long stop, with every Huffman codebook and noise substitution.", asc(2, rate, 1, frame960=True), rate, 1, blocks,
                   stream("AAC LC", rate, 1, "Mono", len(blocks) * 960), fields_of(2, "AAC LC", streams, rate))


def lc_tools():
    rate = 32000
    blocks = []
    streams = []
    for i in range(12):
        sequence, shape = SEQUENCES[i % len(SEQUENCES)]
        options = {}
        if sequence != M.EIGHT_SHORT and i % 2 == 0:
            compress = i % 4 // 2
            resolution = 1 - compress
            options = {"tns": [[(16, 8, i % 2, compress, resolution, [(j + i) % 3 for j in range(8)])]], "pulse": (4, [(3, 5), (6, 2)])}
        ics = mono_ics(sequence, shape, i + 40, rate, gain=100, **options)
        streams.append(ics)
        blocks.append(block([M.Element(M.SCE, ics=ics)], 2, rate))
    return fixture("lc-960-tns-pulse", "AAC LC with frames of 960 samples, mono at 32000 Hz: a TNS filter (the 960-line band table sets its range) and pulse data in every other long block, with "
                   "short windows of 120 lines between.", asc(2, rate, 1, frame960=True), rate, 1, blocks, stream("AAC LC", rate, 1, "Mono", len(blocks) * 960),
                   fields_of(2, "AAC LC", streams, rate))


def lc_pair():
    rate = 48000
    blocks = []
    streams = []
    for i in range(12):
        sequence, shape = SEQUENCES[i % len(SEQUENCES)]
        if sequence == M.EIGHT_SHORT:
            a = channel(sequence, shape, PAIR_SHORT[0], groups=GROUPS, seed=i, rate=rate, short_frame=True)
            b = channel(sequence, shape, PAIR_SHORT[1], groups=GROUPS, seed=20 + i, rate=rate, short_frame=True)
        else:
            a = channel(sequence, shape, [PAIR_LONG[0]], seed=i, rate=rate, short_frame=True)
            b = channel(sequence, shape, [PAIR_LONG[1]], seed=20 + i, rate=rate, short_frame=True)
        mask = (1, 2, 0)[i % 3]
        ms_used = [[(k + g) % 2 for k in range(a.max_sfb)] for g in range(len(a.groups))]
        streams += [a, b]
        blocks.append(block([M.Element(M.CPE, ics=(a, b), common=True, mask=mask, ms_used=ms_used)], 2, rate))
    return fixture("lc-960-pair", "AAC LC with frames of 960 samples, a channel pair with a common window at 48000 Hz: mid/side stereo in some bands of two thirds of the blocks, intensity stereo in the "
                   "second channel's bands of codebooks 14 and 15, noise substitution, long and short windows. Some blocks combine ms_mask_present 2 with intensity stereo, which `aac.ms-mask-all-with-intensity` reports.", asc(2, rate, 2, frame960=True), rate, 2, blocks,
                   stream("AAC LC", rate, 2, "Stereo", len(blocks) * 960), fields_of(2, "AAC LC", streams, rate),
                   findings=[["aac.ms-mask-all-with-intensity", "ms_mask_present 2 (all bands)"], ["aac.noise-substitution-in-one-channel", "in only one channel"]])


def ltp_mono():
    rate = 22050
    blocks = []
    streams = []
    for i in range(14):
        sequence, shape = SEQUENCES[i % len(SEQUENCES)]
        options = {}
        if sequence != M.EIGHT_SHORT and i > 0:
            options = {"predictor": ((min(2047, 3 + 151 * i), i % 4, [1, 1, 0, 1] * 7 + [1, 1]),)}
        ics = mono_ics(sequence, shape, i + 60, rate, **options)
        streams.append(ics)
        blocks.append(block([M.Element(M.SCE, ics=ics)], 4, rate))
    return fixture("ltp-960", "AAC LTP (object type 4) with frames of 960 samples, mono at 22050 Hz: long-term prediction in every long block after the first (lags up to 2,047, more than the 1,920 samples of two "
                   "frames, so the history behind the decoder's output is 2,048 samples long), around a long start, eight short windows and a long stop.", asc(4, rate, 1, frame960=True), rate, 1, blocks,
                   stream("AAC LTP", rate, 1, "Mono", len(blocks) * 960), fields_of(4, "AAC LTP", streams, rate), ffprobe=False,
                   trace_skip={13: "faad2 2.11 decodes the file with the warning \"excess frame detected in MP4 file\" and prints no decisions for its last block, a long stop with long-term prediction; the cause is unverified."},
                   skip={"ffprobe": "ffmpeg lists no stream for AAC LTP in an MP4 file.", "decode": "ffmpeg's decoder decodes long-term prediction but differs from the analyzer's output within its floats' last bits (crosscheck_aac_pcm.py, DIFFERENCES)."})


def main_960():
    """AAC Main with frames of 960 samples: read, not decoded (the predictor bands of the standard are the 1,024-line ones), so the file holds the refusal."""
    rate = 44100
    blocks = []
    streams = []
    for i in range(8):
        sequence, shape = SEQUENCES[i % len(SEQUENCES)]
        ics = mono_ics(sequence, shape, i + 80, rate)
        streams.append(ics)
        blocks.append(block([M.Element(M.SCE, ics=ics)], 1, rate))
    return fixture("main-960", "AAC Main (object type 1) with frames of 960 samples, mono at 44100 Hz, eight blocks of long and short windows without prediction: the blocks are read and not decoded, since the "
                   "predictor limit of ISO/IEC 13818-7 (Table 62) is given for 1,024 lines.", asc(1, rate, 1, frame960=True), rate, 1, blocks, stream("AAC Main", rate, 1, "Mono", len(blocks) * 960),
                   fields_of(1, "AAC Main", streams, rate))


SBR_HEADER = {"amp_res": 1, "start": 5, "stop": 9, "xover": 0}
GRIDS = ["FIXFIX", "FIXVAR", "VARFIX", "VARVAR"]


def sbr_blocks(count, layout, ps, core, crc=lambda i: False):
    """Blocks of a channel element at the core rate with an SBR fill element after it: every fourth carries the header, and the frame class of the grid goes through the four classes."""
    counts = M.sbr_bands(SBR_HEADER, 2 * core)
    out = []
    for i in range(count):
        header = SBR_HEADER if i % 4 == 0 else None
        grid = GRIDS[i % 4]
        payload = M.sbr_payload(counts, header, pair=layout != "mono", ps=ps, grid=grid, env_start=ENV_START, crc=crc(i), time_env=i % 4 == 1, time_noise=i % 4 == 1 and layout == "mono")
        fill = M.Element(M.FIL, payload=payload)
        if layout == "mono":
            ics = channel(M.ONLY_LONG, 1, [[(11, 4), (3, 16)]], gain=SWEEP_GAIN, seed=i, rate=core, short_frame=True)
            out.append(block([M.Element(M.SCE, ics=ics), fill], 2, core))
        else:
            a = channel(M.ONLY_LONG, 1, [[(11, 4), (3, 16)]], gain=SWEEP_GAIN, seed=i, rate=core, short_frame=True)
            b = channel(M.ONLY_LONG, 1, [[(11, 4), (3, 16)]], gain=SWEEP_GAIN, seed=i + 1, rate=core, short_frame=True)
            out.append(block([M.Element(M.CPE, ics=(a, b), common=True, mask=0, ms_used=[[0] * a.max_sfb]), fill], 2, core))
    return out


def sbr_crc_failed():
    """SBR over frames of 960 samples whose EXT_SBR_DATA_CRC payloads fail their CRC-10 in blocks 5 to 7: their output is written and what depends on it is left out of the measurements. (ADTS has
    no frameLengthFlag, so no ADTS CRC-16 can fail at 960 samples; the CRC-10 of SBR is the checksum of this length.)"""
    core = 22050
    blocks = sbr_blocks(12, "stereo", False, core, crc=lambda i: "wrong" if 5 <= i <= 7 else True)
    fields = {ASC_PATH + "/Audio Object Type": "2 (AAC LC)", ASC_PATH + "/Sync Extension/HasSbr": "true", f"{STATS}/SBR": share(12, 12, "access unit")}
    return fixture("sbr-960-crc-failed", "HE-AAC with frames of 960 samples, a channel pair at 22050 Hz with SBR to 44100 Hz, every SBR payload with a CRC-10 and the CRC wrong in blocks 5 to 7.",
                   asc(2, core, 2, sbr=True, signaling="backward", extension_rate=2 * core, frame960=True), core, 2, blocks, stream("HE-AAC", 2 * core, 2, "Stereo", 12 * 1920), fields,
                   findings=[["aac.sbr-crc-mismatch", "3 raw data blocks hold an SBR payload whose CRC differs"]], ffprobe=False,
                   skip={"ffprobe": "ffmpeg decodes the core of HE-AAC with frames of 960 samples only: it lists 22050 Hz and no SBR.",
                         "decode": "ffmpeg's decoder does not decode SBR over frames of 960 samples."})


def sbr_stereo():
    core = 22050
    blocks = sbr_blocks(12, "stereo", False, core)
    fields = {ASC_PATH + "/Audio Object Type": "2 (AAC LC)", ASC_PATH + "/Sync Extension/HasSbr": "true", ASC_PATH + "/Frame Length": "960 samples", f"{STATS}/SBR": share(12, 12, "access unit"), f"{STATS}/SBR/SBR Headers": "3 headers"}
    return fixture("sbr-960-stereo", "HE-AAC with frames of 960 samples (15 SBR time slots of two QMF columns): a channel pair at 22050 Hz with SBR to 44100 Hz, the four frame classes of the grid "
                   "in turn (FIXFIX, FIXVAR, VARFIX, VARVAR, whose last border sits at 15 time slots) and a header in every fourth block.", asc(2, core, 2, sbr=True, signaling="backward", extension_rate=2 * core, frame960=True),
                   core, 2, blocks, stream("HE-AAC", 2 * core, 2, "Stereo", 12 * 1920), fields, ffprobe=False,
                   skip={"ffprobe": "ffmpeg decodes the core of HE-AAC with frames of 960 samples only: it lists 22050 Hz and no SBR.",
                         "decode": "ffmpeg's decoder does not decode SBR over frames of 960 samples; libxaac's does and agrees (crosscheck_aac_pcm.py --libxaac)."})


def ps_mono():
    core = 22050
    blocks = sbr_blocks(12, "mono", ("phase", 1, 4, 2), core)
    fields = {ASC_PATH + "/Audio Object Type": "2 (AAC LC)", ASC_PATH + "/Sync Extension/HasSbr": "true", ASC_PATH + "/Frame Length": "960 samples", f"{STATS}/SBR/Parametric Stereo": share(12, 12, "access unit")}
    return fixture("ps-960", "HE-AAC v2 with frames of 960 samples: a mono core at 22050 Hz with SBR and a parametric stereo extension in 20 bands and 2 envelopes of 30 QMF slots, "
                   "with the phase differences, upmixed to stereo at 44100 Hz.", asc(2, core, 1, sbr=True, ps=True, signaling="backward", extension_rate=2 * core, frame960=True), core, 1, blocks,
                   stream("HE-AAC v2", 2 * core, 2, "Parametric stereo", 12 * 1920), fields, ffprobe=False,
                   skip={"ffprobe": "ffmpeg decodes the core of HE-AAC v2 with frames of 960 samples only: it lists 22050 Hz and one channel.",
                         "decode": "ffmpeg's decoder does not decode SBR over frames of 960 samples; libxaac's does and agrees (crosscheck_aac_pcm.py --libxaac)."})


STARTS = [3, 5, 7, 5, 9, 3, 7, 9]


def sbr_sweep(frame):
    """Headers whose start frequency rises and falls every two blocks, over a core with a line in every band: the crossover (kx) rises at 3 to 5, 5 to 7, 5 to 9 and 3 to 7, where the
    low band columns the block before leaves above the old crossover hold no core samples for the generator (libxaac, ixheaacd_rescale_x_overlap), and falls at 7 to 5 and 9 to 3."""
    core = 22050
    short = frame == 960
    blocks = []
    for i in range(16):
        header = dict(SBR_HEADER, start=STARTS[(i // 2) % len(STARTS)]) if i % 2 == 0 else None
        if header:
            current = header
        counts = M.sbr_bands(current, 2 * core)
        payload = M.sbr_payload(counts, header, pair=False, grid=GRIDS[(i // 2) % 2], env_start=ENV_START)
        ics = channel(M.ONLY_LONG, 1, [[(11, 4), (3, 40)]], gain=SWEEP_GAIN, seed=i, rate=core, short_frame=short)
        blocks.append(block([M.Element(M.SCE, ics=ics), M.Element(M.FIL, payload=payload)], 2, core, short))
    name = "sbr-960-crossover" if short else "sbr-crossover-rises"
    fields = {ASC_PATH + "/Audio Object Type": "2 (AAC LC)", ASC_PATH + "/Sync Extension/HasSbr": "true", f"{STATS}/SBR": share(16, 16, "access unit"), f"{STATS}/SBR/SBR Headers": "8 headers"}
    return fixture(name, f"HE-AAC with frames of {frame} samples, a mono core at 22050 Hz with a line in every band and SBR to 44100 Hz: a header with another start frequency in every second "
                   "block (3, 5, 7, 5, 9, 3, 7, 9), so that the crossover of the high band rises in four of the changes and falls in two.",
                   asc(2, core, 1, sbr=True, signaling="backward", extension_rate=2 * core, frame960=short), core, 1, blocks, stream("HE-AAC", 2 * core, 1, "Mono", 16 * 2 * frame), fields,
                   frame=frame, ffprobe=False,
                   skip={"ffprobe": "ffmpeg lists the core's rate and no SBR for frames of 960 samples." if short else "ffmpeg's SBR decoder and the analyzer differ where the crossover rises: libxaac and FDK AAC clear the columns, the analyzer follows them.",
                         "decode": "ffmpeg's decoder does not decode SBR over frames of 960 samples; libxaac's does and agrees (crosscheck_aac_pcm.py --libxaac)." if short else
                         "ffmpeg's decoder keeps the core's samples in the columns where the crossover rises, as the standard's separate buffers do; libxaac and FDK AAC clear them and the analyzer follows (development.md)."})


def fixtures():
    return [lc_windows(), lc_tools(), lc_pair(), ltp_mono(), sbr_stereo(), ps_mono(), sbr_crc_failed(), sbr_sweep(960), sbr_sweep(1024), main_960()]
