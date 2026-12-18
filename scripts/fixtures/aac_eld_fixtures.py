"""Hand-built fixtures of ER AAC ELD with low delay SBR (docs/design/aac-main-ltp-er.md, pull request 3): MP4 files whose access units hold er_raw_data_block_eld with real
low_delay_sbr_data, written with aac_er_model.py (the core) and aac_model.py (the SBR syntax), so that the walk, sbr_ld_grid, the complex low delay filter banks, the 16 and 15
slot paths and the downsampled mode run in the tests. The values are patterns, not audio. aac_block_fixtures.py lists them with the others."""

import aac_er_fixtures as F
import aac_er_model as E
import aac_model as M
from aac_block_fixtures import mp4_only, stream
from mp4_boxes import Bits

GAIN = 84
HEADER = {"start": 5, "stop": 9, "xover": 0, "amp_res": 1}


class EldConfig(E.Config):
    """ELDSpecificConfig (Table 4.199): the frame length, the resilience flags, and low delay SBR with its headers, CRC flag and rate mode."""

    def __init__(self, rate=24000, channels=1, frame=512, headers=(HEADER,), dual=True, crc=False, section=False, scalefactor=False, spectral=False, sbr=True):
        super().__init__(39, rate, channels, frame, section, scalefactor, spectral)
        self.headers = list(headers)
        self.dual = dual
        self.crc = crc
        self.sbr = sbr

    def asc(self):
        bits = Bits()
        bits.put(31, 5).put(39 - 32, 6).put(self.index, 4).put(self.channel_configuration, 4)
        bits.put(1 if self.frame == 480 else 0, 1).put(1 if self.section else 0, 1).put(1 if self.scalefactor else 0, 1).put(1 if self.spectral else 0, 1)
        bits.put(1 if self.sbr else 0, 1)
        if self.sbr:
            bits.put(1 if self.dual else 0, 1).put(1 if self.crc else 0, 1)
            for header in self.headers:
                M.sbr_header(bits, header)
        bits.put(0, 4)
        bits.put(0, 2)
        return bits.align().bytes()

    @property
    def sbr_rate(self):
        # The frequency tables are those of twice the core's rate in both modes (4.6.18, SBR's sampling rate).
        return 2 * self.rate

    @property
    def out_rate(self):
        return 2 * self.rate if self.dual else self.rate

    @property
    def slots(self):
        return self.frame // 32


# bs_transient_position -> (envelopes, borders, index of the envelope that starts the transient) for 512 samples (Table 4.198).
def envelopes_of(grid, position, frame):
    if grid == "LDTRAN":
        count = {0: 2, 1: 2}.get(position, 3 if 2 <= position <= 10 else 2)
        if frame == 480 and position == 10:
            count = 2
        return count
    return {"FIXFIX1": 1, "FIXFIX2": 2, "FIXFIX4": 4}[grid]


def ld_grid(w, grid, position, count, amp_res=None):
    if grid == "LDTRAN":
        w.put(1, 1).put(position, 4)
        for _ in range(count):
            w.put(1, 1)                                  # bs_freq_res
        return
    w.put(0, 1).put({1: 0, 2: 1, 4: 2}[count], 2)
    if count == 1:
        w.put(amp_res, 1)
    w.put(1, 1)


def low_delay_sbr_data(config, counts, grid="FIXFIX1", position=2, pair=False, coupled=False, header=None, crc=False, time=False, harmonic=False, amp_res=1):
    """low_delay_sbr_data (Table 4.86) for one single channel or channel pair element: an optional CRC, the header flag and header, and the data of the standard syntax with
    sbr_ld_grid for the grid (a time/frequency grid of high resolution envelopes)."""
    count = envelopes_of(grid, position, config.frame)
    noises = 2 if count > 1 else 1
    coarse = (amp_res == 1) if count == 1 else (header or config.headers[0]).get("amp_res", 1) == 1
    n_q = counts[2]

    def write(w):
        body = M.Writer()
        body.put(1 if header else 0, 1)
        if header:
            M.sbr_header(body, header)

        def channel_directions(b):
            for _ in range(count):
                b.put(1 if time else 0, 1)
            for _ in range(noises):
                b.put(1 if time else 0, 1)

        def envelopes(b, balance):
            for e in range(count):
                M.sbr_envelope(b, counts, (12 if balance else 12 if coarse else 24) - e, balance, coarse, time and e == 0)

        def noise(b, balance):
            for k in range(noises):
                M.sbr_noise(b, counts, (6 if balance else 20) - k, balance, time and k == 0)

        if not pair:
            body.put(0, 1)                               # bs_data_extra
            ld_grid(body, grid, position, count, amp_res)
            channel_directions(body)
            body.put(0, 2 * n_q)
            envelopes(body, False)
            noise(body, False)
            M.sbr_harmonics(body, counts, harmonic)
        elif coupled:
            body.put(0, 1)
            body.put(1, 1)                               # bs_coupling
            ld_grid(body, grid, position, count, amp_res)
            channel_directions(body)
            channel_directions(body)
            body.put(0, 2 * n_q)
            envelopes(body, False)
            noise(body, False)
            envelopes(body, True)
            noise(body, True)
            M.sbr_harmonics(body, counts, harmonic)
            M.sbr_harmonics(body, counts, False)
        else:
            body.put(0, 1)
            body.put(0, 1)
            ld_grid(body, grid, position, count, amp_res)
            ld_grid(body, grid, position, count, amp_res)
            channel_directions(body)
            channel_directions(body)
            body.put(0, 4 * n_q)
            envelopes(body, False)
            envelopes(body, False)
            noise(body, False)
            noise(body, False)
            M.sbr_harmonics(body, counts, harmonic)
            M.sbr_harmonics(body, counts, False)

        body.put(0, 1)                                   # bs_extended_data
        if config.crc:
            w.put(M.crc10(body.value, body.count) ^ (1 if crc == "wrong" else 0), 10)
        w.put(body.value, body.count)
    return write


def core(config, i, pair=False):
    sections = [F.BOOKS_QUIET]
    if pair:
        a = F.er_channel(config, M.ONLY_LONG, 0, sections, seed=i, gain=GAIN)
        b = F.er_channel(config, M.ONLY_LONG, 0, [[(9, 3), (5, 4), (3, 4), (0, 3)]], seed=20 + i, bands=a.max_sfb, gain=GAIN)
        return a, b
    return F.er_channel(config, M.ONLY_LONG, 0, sections, seed=i, gain=GAIN)


def eld_fixture(name, description, config, plan, damage=None, **extra):
    """plan: one dict of low_delay_sbr_data options for each block (for each element); the core is a pattern."""
    kinds = config.elements()
    counts = M.sbr_bands(config.headers[0], config.sbr_rate)
    blocks = []
    streams = []
    for i, options in enumerate(plan):
        pair = kinds[0] == M.CPE
        a = core(config, i, pair)
        if pair:
            ics = a
            element = M.Element(M.CPE, ics=ics, common=True, mask=0, ms_used=[[0] * ics[0].max_sfb])
            streams += list(ics)
        else:
            element = M.Element(kinds[0], ics=a)
            streams.append(a)
        header = options.get("header", config.headers[0] if i == 0 else None)
        options = {k: v for k, v in options.items() if k != "header"}
        write = None
        if config.sbr:
            bands = M.sbr_bands(header or config.headers[0], config.sbr_rate)
            write = low_delay_sbr_data(config, bands, pair=pair, header=header, **options)
        data = E.raw_data_block(config, [element], sbr=[write] if write else None)
        if damage and i == damage[0]:
            data = data[:len(data) + damage[1]]
        blocks.append(data)
    mode, layout = F.MODES[config.channel_configuration]
    out_rate = config.out_rate if config.sbr else config.rate
    factor = 2 if config.sbr and config.dual else 1
    samples = len(blocks) * config.frame * factor
    entry = stream("ER AAC ELD with SBR" if config.sbr else "ER AAC ELD", out_rate, len(layout), mode, samples, vbr=True, layout=layout, **({"lost_samples": extra["lost"] * config.frame * factor} if extra.get("lost") else {}))
    fields = {F.ASC_PATH + "/Audio Object Type": "39 (ER AAC ELD)", F.ASC_PATH + "/HasLowDelaySbr": "true" if config.sbr else "false"}
    crosscheck = {"ffprobe": False, "mp4box": True, "decode": False, "faad": None,
                  "skip": {"ffprobe": "ffmpeg cannot open its decoder for ELD with low-delay SBR, so it lists no stream.", "faad": "faad2 decodes ER AAC LD but not ELD.",
                           "decode": "ffmpeg's decoder does not decode ELD with low-delay SBR; libxaac's does and agrees (crosscheck_aac_pcm.py --libxaac).",
                           "faad_trace": "faad2 does not decode the file."}}
    return ("mp4",) + mp4_only(name, description, config.asc(), config.rate, len(layout), blocks, [config.frame] * len(blocks), [entry], fields, extra.get("findings", []), crosscheck)


def fixtures():
    out = []
    out.append(eld_fixture("eld-mono-plain", "ER AAC ELD (512 samples) with no SBR, mono at 24000 Hz: a pattern of every Huffman codebook in six blocks, the core of the low-delay SBR files.", EldConfig(24000, 1, sbr=False),
                           [{}] * 6))
    mono = lambda **k: EldConfig(24000, 1, **k)
    plain = [dict(grid="FIXFIX1", amp_res=1)] * 6
    out.append(eld_fixture("eld-sbr-mono-fixfix", "ER AAC ELD (512 samples, dual-rate low-delay SBR), mono at 24000 Hz: FIXFIX with one envelope of 3 dB steps, then of 1.5 dB, then two and four "
                           "envelopes, and one block with an SBR header of its own.", mono(),
                           [dict(grid="FIXFIX1", amp_res=1), dict(grid="FIXFIX1", amp_res=0), dict(grid="FIXFIX2"), dict(grid="FIXFIX4"),
                            dict(grid="FIXFIX2", header=dict(HEADER, start=6)), dict(grid="FIXFIX2", time=True)]))
    out.append(eld_fixture("eld-sbr-mono-ldtran", "ER AAC ELD, mono, dual-rate low-delay SBR: LD_TRAN frames at bs_transient_position 0, 2, 7, 10 and 15 (two or three envelopes), the "
                           "noise floor in two parts.", mono(), [dict(grid="LDTRAN", position=p) for p in (0, 2, 7, 10, 15, 4)]))
    out.append(eld_fixture("eld-sbr-mono-480", "ER AAC ELD with frames of 480 samples (15 time slots), mono at 24000 Hz, dual-rate low-delay SBR: FIXFIX with one and two envelopes and LD_TRAN "
                           "at positions 3 and 10 (whose entry has two envelopes for 480).", mono(frame=480),
                           [dict(grid="FIXFIX1", amp_res=1), dict(grid="FIXFIX2"), dict(grid="LDTRAN", position=3), dict(grid="LDTRAN", position=10), dict(grid="FIXFIX1", amp_res=0)]))
    out.append(eld_fixture("eld-sbr-mono-480-fixfix4", "ER AAC ELD with frames of 480 samples (15 time slots), mono at 24000 Hz, dual-rate low-delay SBR: a FIXFIX block of one envelope, then two of four "
                           "envelopes (borders 0, 4, 8, 12 and 15 as 4.6.18.3.3 gives them; libxaac's low delay grid gives four envelopes of no width).", mono(frame=480),
                           [dict(grid="FIXFIX1", amp_res=1), dict(grid="FIXFIX4"), dict(grid="FIXFIX4")]))
    # A header whose patches stop two bands short of its range (k2 23, patches to 21: the last patch is narrower than 3 bands and dropped, Figure 4.48) after one that fills
    # bands 21 and 22: the bands the patches leave out are zero, not what the block before generated there.
    fills = dict(start=3, stop=3, xover=0, amp_res=1)
    short = dict(start=3, stop=1, xover=0, amp_res=1)
    out.append(eld_fixture("eld-sbr-unfilled-bands", "ER AAC ELD, mono, dual-rate low-delay SBR whose headers alternate between one whose patches fill its SBR range (QMF bands 11 to 26) and one whose last "
                           "patch is dropped, so that bands 21 and 22 of its range (11 to 22) have no patch: they stay zero in that block, whatever the block before generated there.",
                           mono(headers=(fills,)), [dict(grid="FIXFIX2", header=h) for h in (fills, short, fills, short, fills, short)]))
    stereo = EldConfig(24000, 2)
    out.append(eld_fixture("eld-sbr-stereo", "ER AAC ELD, stereo (a channel pair element with a common window), dual-rate low-delay SBR: coupled and uncoupled SBR channels, FIXFIX and LD_TRAN.",
                           stereo, [dict(grid="FIXFIX1", amp_res=1), dict(grid="FIXFIX2", coupled=True), dict(grid="LDTRAN", position=5), dict(grid="LDTRAN", position=5, coupled=True),
                                    dict(grid="FIXFIX1", amp_res=0, coupled=True), dict(grid="FIXFIX4")]))
    out.append(eld_fixture("eld-sbr-crc", "ER AAC ELD, mono, low-delay SBR with the CRC flag of the configuration set: a 10-bit CRC before each block's SBR data, the third of them wrong.",
                           mono(crc=True), [dict(grid="FIXFIX1", amp_res=1), dict(grid="FIXFIX2"), dict(grid="FIXFIX2", crc="wrong"), dict(grid="LDTRAN", position=6)],
                           findings=[["aac.sbr-crc-mismatch", "SBR payload whose CRC differs"]]))
    out.append(eld_fixture("eld-sbr-downsampled", "ER AAC ELD, mono, downsampled low-delay SBR (ldSbrSamplingRate 0): the output has the core's rate, only the lowest 32 QMF bands are synthesized.",
                           mono(dual=False), [dict(grid="FIXFIX1", amp_res=1), dict(grid="FIXFIX2"), dict(grid="LDTRAN", position=4), dict(grid="FIXFIX1", amp_res=0)]))
    out.append(eld_fixture("eld-sbr-truncated", "ER AAC ELD, mono, low-delay SBR: the third block ends inside its SBR data, which is reported and not applied.",
                           mono(), [dict(grid="FIXFIX2")] * 5, damage=(2, -3), lost=1, findings=[["aac.sbr-past-fill", "runs past its fill element"]]))
    return out
