#!/usr/bin/env python3
"""Compares the PCM that Encspect's decoder of Extended HE-AAC (USAC) delivers with ISO's reference waveforms and with libxaac's test decoder
(docs/design/usac.md, "Checks"; docs/design/lossy-decoders.md, "The PCM cross-checks"; docs/development.md, "Extended HE-AAC decoding").

    crosscheck_usac_pcm.py [--pcmdump CMD] [--only PREFIX] [--every N] [--always PREFIX]... [--xaacdec PATH | --libxaac] [--no-conformance] [--no-fixtures] [--keep DIR]

CMD runs a built tests/Encspect.PcmDump (the default is its Release build in the repository).

- **Conformance streams** (tests/conformance/usac-conformance.json, fetched one at a time by byte range from ISO's ZIP and kept in the download cache by their SHA-256; the reference
  waveform of 24 bits is fetched by range, converted and deleted at once): every stream with a reference whose tool the decoder takes (the frequency domain core, eSBR at the ratios 2:1, 8:3 and 4:1 with copy-up patching or the QMF-based harmonic transposer, PVC, the streams
  that name no tool of the walk's other parts), each compared by position within the float bound of the design (per channel the RMS of the difference at most 2^-15 / sqrt(12) of full scale and
  the largest magnitude at most 2^-14). The reference starts at the media time of the stream's edit list, which is where the analyzer's untrimmed positions are matched. A stream the analyzer
  does not decode whole fails the run unless it is in NOT_DECODED_WHOLE (empty: it decodes all 265). --only takes a name prefix, --every N every Nth stream.
  For the `Lpd_*` and `Cct_*` streams the conformance criterion of ISO/IEC 23003-7:2022 is computed as well (4.4.3, 4.4.4: a segmental SNR of at least 50 dB over segments of 256 samples, 40 dB for the Lpc streams, and for the Cct streams an RMS/LSB of 7 bits); a stream that fails it fails the run, whatever its float-bound entry says.
- **Fixtures** (the Extended HE-AAC files of tests/fixtures/aac and tests/fixtures/mp4; ANALYZER_NOTHING and LIBXAAC_NOTHING name those one side decodes nothing of): with libxaac's test decoder (`xaacdec`, built from the pinned commit by
  libxaac_tool.py, or --xaacdec), 16 bits, peak limiter off, compared from position 0 as crosscheck_aac_pcm.py compares AAC (the analyzer's floats rounded to nearest, an RMS of 1 LSB and 32 LSB at most).
- DIFFERENCES (conformance streams) and FIXTURE_DIFFERENCES and FIXTURE_BOUNDED (fixtures, against libxaac) list the streams that miss a bound with the reason (the stale-entry rule of docs/development.md: an entry that meets its bound again fails the run).

Exit status 0 where every bound holds, 1 where one fails, 2 for a usage error.
"""

import argparse
import array
import json
import math
import pathlib
import shlex
import struct
import subprocess
import sys
import tempfile

HERE = pathlib.Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))

import crosscheck_aac_pcm as aac  # noqa: E402
import usac_conformance as conformance  # noqa: E402

ROOT = HERE.parents[1]
FIXTURES = ROOT / "tests" / "fixtures"
DEFAULT_PCMDUMP = aac.DEFAULT_PCMDUMP

# Streams that miss the float bound, each with what the difference is (the stale-entry rule of docs/development.md applies). The eight streams of TCX frames only of the linear prediction
# domain core: the analyzer follows libxaac there (the DCT-IV, the noise shaping and the overlap of ixheaacd_tcx_mdct) and equals libxaac's output within 3 LSB of 16 bits (libxaac's rounding to
# 16 bits and its fixed-point transform), but libxaac's output is as far from the reference as the analyzer's: 4 LSB at most for the Tcx streams, 91 LSB for the Lpc streams, a gain and phase
# error of 0.05 to 0.3 percent in the strongest lines of the signal (docs/design/usac.md, "As built: LPD a"). The RMS bound holds for the Tcx streams, the largest magnitude does not.
# Each entry also holds the largest difference and the RMS (of full scale) it is expected not to exceed, a margin of 50 percent over the measured 0.00012 to 0.00023 and 4.9e-6 to 7.8e-6
# (Tcx), 0.0028 and 0.0051 and 1.4e-4 and 2.7e-4 (Lpc): a regression of the LPC or TCX decoding fails the entry.
LPD_ROUNDING_REASON = "float rounding amplified by low-frequency LPC resonances: libxaac is at the same distance from the reference, and the stream meets the conformance criterion of ISO/IEC 23003-7:2022 (4.4.3, 4.4.4), computed below (docs/design/usac.md, as built LPD a and LPD b)"
LPD_FAC_REASON = "the FAC filter of a one-unit run of the linear prediction domain core that starts with ACELP: ISO's reference takes the filter of the frame's end (23003-3 7.16.3 steps 5 and 6), libxaac and the analyzer the last subframe's; both choices meet the criterion of 4.4.4.1 (docs/design/usac.md, as built LPD b)"
DIFFERENCES = {
    "Cct_1_c0_CAc_0x08.mp4": (LPD_FAC_REASON, 0.0071, 0.00012),
    "Cct_1_c1_CAc_0x08.mp4": (LPD_FAC_REASON, 0.0043, 0.0001),
    "Cct_1_c0_Cnf_0x08.mp4": (LPD_ROUNDING_REASON, 0.00032, 2.3e-05),
    "Cct_1_c0_Cnf_0x16.mp4": (LPD_ROUNDING_REASON, 0.00051, 2.1e-05),
    "Cct_1_c0_Cnf_0x19.mp4": (LPD_ROUNDING_REASON, 0.00057, 2.6e-05),
    "Cct_1_c0_Cnf_0x1a.mp4": (LPD_ROUNDING_REASON, 0.00035, 2e-05),
    "Cct_1_c0_FltCnf_0x1b.mp4": (LPD_ROUNDING_REASON, 0.00012, 3.2e-06),
    "Cct_1_c0_Flt_0x1b.mp4": (LPD_ROUNDING_REASON, 0.00012, 3.2e-06),
    "Cct_1_c1_Cnf_0x16.mp4": (LPD_ROUNDING_REASON, 0.00065, 2.7e-05),
    "Cct_1_c1_FltCnf_0x1b.mp4": (LPD_ROUNDING_REASON, 0.00012, 3e-06),
    "Cct_2_c0_Cbf_0x08.mp4": (LPD_ROUNDING_REASON, 0.00011, 2.3e-06),
    "Cct_2_c0_Cnf_0x08.mp4": (LPD_ROUNDING_REASON, 0.0033, 0.00015),
    "Cct_2_c0_Cnf_0x16.mp4": (LPD_ROUNDING_REASON, 0.0038, 0.00021),
    "Cct_2_c0_Cnf_0x19.mp4": (LPD_ROUNDING_REASON, 0.0032, 0.00012),
    "Cct_2_c0_Cnf_0x1a.mp4": (LPD_ROUNDING_REASON, 0.0023, 9.8e-05),
    "Cct_2_c0_Cnf_0x1b.mp4": (LPD_ROUNDING_REASON, 0.0014, 5.9e-05),
    "Cct_2_c1_Cnf_0x08.mp4": (LPD_ROUNDING_REASON, 0.0032, 0.00015),
    "Cct_2_c1_Cnf_0x16.mp4": (LPD_ROUNDING_REASON, 0.0035, 0.00018),
    "Cct_2_c1_Cnf_0x19.mp4": (LPD_ROUNDING_REASON, 0.0018, 9.5e-05),
    "Cct_2_c1_Cnf_0x1a.mp4": (LPD_ROUNDING_REASON, 0.002, 9.8e-05),
    "Cct_2_c1_Cnf_0x1b.mp4": (LPD_ROUNDING_REASON, 0.00098, 6.2e-05),
    "Lpd_1_c0_Ace_0x1b.mp4": (LPD_ROUNDING_REASON, 0.00018, 1.3e-05),
    "Lpd_1_c0_Avq_0x1b.mp4": (LPD_ROUNDING_REASON, 0.00017, 9.3e-06),
    "Lpd_1_c0_Lpd_0x1b.mp4": (LPD_ROUNDING_REASON, 0.00017, 8.7e-06),
    "Lpd_1_c1_Ace_0x1a.mp4": (LPD_ROUNDING_REASON, 0.0005, 2e-05),
    "Lpd_1_c1_Avq_0x1a.mp4": (LPD_ROUNDING_REASON, 0.00015, 8.6e-06),
    "Lpd_1_c1_Bpf_0x06.mp4": (LPD_ROUNDING_REASON, 0.00018, 2.4e-06),
    "Lpd_1_c1_Lpd_0x1a.mp4": (LPD_ROUNDING_REASON, 0.0002, 9.3e-06),
    "Lpd_2_c0_Ace_0x1b.mp4": (LPD_ROUNDING_REASON, 0.00069, 2.7e-05),
    "Lpd_2_c0_Avq_0x1b.mp4": (LPD_ROUNDING_REASON, 0.00075, 2.6e-05),
    "Lpd_2_c0_Lpd_0x1b.mp4": (LPD_ROUNDING_REASON, 0.00065, 2.1e-05),
    "Lpd_2_c1_Ace_0x1a.mp4": (LPD_ROUNDING_REASON, 0.0014, 4.5e-05),
    "Lpd_2_c1_Avq_0x1a.mp4": (LPD_ROUNDING_REASON, 0.0015, 3.8e-05),
    "Lpd_2_c1_Bpfa_0x06.mp4": (LPD_ROUNDING_REASON, 0.00015, 2.7e-06),
    "Lpd_2_c1_Bpfs_0x06.mp4": (LPD_ROUNDING_REASON, 0.00011, 2.6e-06),
    "Lpd_2_c1_Lpd_0x1a.mp4": (LPD_ROUNDING_REASON, 0.0017, 3.3e-05),
    "Lpd_1_c0_Lpc_0x1b.mp4": (LPD_ROUNDING_REASON, 0.0042, 0.00021),
    "Lpd_1_c0_Tcx_0x1b.mp4": (LPD_ROUNDING_REASON, 0.00018, 7.4e-06),
    "Lpd_1_c1_Lpc_0x1a.mp4": (LPD_ROUNDING_REASON, 0.0077, 0.00041),
    "Lpd_1_c1_Tcx_0x1a.mp4": (LPD_ROUNDING_REASON, 0.00033, 1.2e-05),
    "Lpd_2_c0_Lpc_0x1b.mp4": (LPD_ROUNDING_REASON, 0.0042, 0.00021),
    "Lpd_2_c0_Tcx_0x1b.mp4": (LPD_ROUNDING_REASON, 0.0002, 8e-06),
    "Lpd_2_c1_Lpc_0x1a.mp4": (LPD_ROUNDING_REASON, 0.0077, 0.00041),
    "Lpd_2_c1_Tcx_0x1a.mp4": (LPD_ROUNDING_REASON, 0.00035, 1.2e-05),
}

# Fixtures that miss the libxaac bound, each with what the difference is (the same stale-entry rule). libxaac sets the SBR mode of a pair's second channel only from the frame before, so at the
# start of a stream that channel gets no eSBR in its first frame and its noise index (4.6.18.7.6, reset to 0 at the start) stays one frame behind the first channel's. The analyzer follows
# the specification; libxaac with that one line changed (the mode taken as the original SBR where it is still unset) equals the analyzer within 1 LSB.
# Fixtures libxaac's test decoder refuses, each with why (the stale-entry rule: one it decodes again fails the run).
FIXTURE_DIFFERENCES = {
    "xaac-random-access.m4a": "libxaac takes the SBR mode of a pair's second channel from the frame before, so that channel's noise index stays one frame behind the first channel's in every frame (see docs/design/usac.md, as built eSBR 3a)",
    "xaac-esbr-copy-up.m4a": "libxaac takes the SBR mode of a pair's second channel from the frame before (noise index one frame behind in every frame); the first channel is within 1 LSB",
    "xaac-esbr-8-3.m4a": "libxaac takes the SBR mode of a pair's second channel from the frame before (noise index one frame behind in every frame); the first channel is within 1 LSB, and with that line changed libxaac equals the analyzer within 1 LSB",
    "exhale-sbr-silent-lead.m4a": "libxaac takes the SBR mode of a pair's second channel from the frame before (noise index, 4.6.18.7.6, one frame behind in every frame); the first channel is within 1 LSB, and the second channel of this file, white noise coded as the eSBR band's noise, shows it most (made by write_silent_lead)",
    "xaac-switched.m4a": "libxaac takes the SBR mode of a pair's second channel from the frame before (noise index one frame behind in every frame); the first channel is within 2 LSB, and the second channel's difference lies above 10 kHz, in the band eSBR builds",
    "xaac-switched-random-access.m4a": "libxaac takes the SBR mode of a pair's second channel from the frame before (noise index one frame behind in every frame); the first channel is within 2 LSB, the second channel's difference lies in the band eSBR builds, as in xaac-switched.m4a",
    "xaac-switched-cut-preroll-one.m4a": "libxaac takes the SBR mode of a pair's second channel from the frame before (noise index one frame behind in every frame); outside the samples of LIBXAAC_START_UP the first channel is within 4 LSB (as in xaac-switched-random-access.m4a, which it is cut from)",
    "xaac-switched-cut-preroll.m4a": "libxaac takes the SBR mode of a pair's second channel from the frame before (noise index one frame behind in every frame); the first channel is within 2 LSB (as in xaac-switched-random-access.m4a, which it is cut from)",
    "xaac-switched-preroll-ends-fd-lpd.m4a": "libxaac takes the SBR mode of a pair's second channel from the frame before (noise index one frame behind in every frame); outside the samples of LIBXAAC_START_UP the first channel is within 7 LSB (derived from xaac-switched-random-access.m4a)",
    "xaac-switched-preroll-ends-fd-fd.m4a": "libxaac takes the SBR mode of a pair's second channel from the frame before (noise index one frame behind in every frame); the first channel is within 7 LSB (derived from xaac-switched-random-access.m4a)",
    "xaac-switched-crossfade.m4a": "libxaac takes the SBR mode of a pair's second channel from the frame before (noise index one frame behind in every frame); outside the samples of LIBXAAC_START_UP the first channel is within 3 LSB",
    "xaac-esbr-tools.m4a": "libxaac takes the SBR mode of a pair's second channel from the frame before (noise index one frame behind in every frame); the first channel is within 1 LSB, with bs_sbr_preprocessing and inter-TES in use",
}

# Fixtures where the analyzer departs from libxaac in both channels, with a bound just above the measured difference: name -> (reason, largest difference in LSB, RMS in LSB). An entry
# whose file meets the usual bound fails the run.
FIXTURE_BOUNDED = {
    "xhe-fdk-tones-24k.m4a": (
        "MPEG Surround 2-1-2: the set added at the frame's end writes its phase resolution, which the threshold of the phase smoothing reads; libxaac leaves that entry as it was, "
        "and FDK AAC's output, as a black box, is the analyzer's (docs/design/usac.md, \"Where libxaac departs from the standard\")", 171, 5.7),
    "usac-gain-span-harmonic-sbr.m4a": (
        "outside the samples of LIBXAAC_START_UP: behind a nearly silent unit the envelope adjuster lifts the nearly silent patch by about 61 dB, and with it the rounding by which the two "
        "decoders' QMF low bands differ; given Encspect's low band, libxaac agrees within 1.02 LSB in every unit (docs/design/usac.md, \"Where libxaac departs from the standard\")", 20, 1.2),
}


# The conformance streams the analyzer does not decode whole against their reference (nothing decoded, decoded in part, or only before the reference starts), each with the reason. Empty: the
# analyzer decodes all 265 streams of the manifest whole. A stream that is skipped and not listed fails the run, and a listed stream that is decoded whole fails it too.
NOT_DECODED_WHOLE = {}

# The fixtures the analyzer decodes no sample of (the walk refuses them, as their findings say), each with the reason. A listed file the analyzer decodes, and an unlisted file it does not, fails the run.
ANALYZER_NOTHING = {
    "usac-extension-past-end.m4a": "a fill extension element states a payload of 200 bytes in an access unit of 12 (aac.usac-extension-past-end)",
    "usac-fac-invalid.m4a": "the forward aliasing cancellation data of a linear prediction frame codes a quantizer beyond the syntax (aac.usac-fac-invalid)",
    "usac-lpd-mode-reserved.m4a": "a linear prediction domain frame states the reserved lpd_mode 31 (aac.usac-lpd-mode-reserved)",
    "usac-max-sfb-invalid.m4a": "the first window states max_sfb 63, more bands than a long window has (aac.usac-max-sfb-invalid)",
    "usac-mps-data-invalid.m4a": "the MPEG Surround 2-1-2 data states what the standard does not allow (aac.usac-mps-data-invalid)",
    "usac-preroll-config-unreadable.m4a": "the pre-roll element's UsacConfig has 66 channel streams, more than the walk reads (aac.usac-units-not-read)",
    "usac-preroll-invalid.m4a": "the pre-roll element states an access unit of 100 bytes in a payload of a few (aac.usac-preroll-invalid)",
    "usac-sbr-data-invalid.m4a": "the eSBR data states what the standard does not allow (aac.usac-sbr-data-invalid)",
    "usac-sbr-envelope-borders.m4a": "the eSBR envelope borders do not rise (aac.usac-sbr-data-invalid)",
    "usac-spectral-value-invalid.m4a": "the arithmetic-coded spectrum escapes beyond the largest value decoders take (aac.usac-spectral-value-invalid)",
    "usac-time-warped-mdct.m4a": "time-warped MDCT: the time warping data is read, not applied, so the decoder does not take the stream",
    "usac-units-not-read.m4a": "the UsacConfig lists 66 channel streams, more than the walk reads (aac.usac-units-not-read)",
    "xhe-aac-mps212-sbr-after-upmix-harmonic.m4a": "harmonic SBR after the MPEG Surround upmix, which the decoder refuses as the standard does not define it",
}

# The positions of a fixture that rest on the stand-in filter of ISO/IEC 23003-3 7.13.12, which libxaac does not apply (docs/design/usac.md, "Where libxaac departs from the standard"):
# and those of a first unit where libxaac windows the pre-roll's last unit with the next one's window slope, not its own (7.9.3.2, 7.9.3.3), and the 128 samples of a crossfade (applyCrossfade, 7.18.3.3), which libxaac does not apply: name -> FIRST:END, left out of the comparison (the stale-entry rule: a file whose first channel meets the bound with them in fails the run). UsacLpdWithheldTests checks the filter itself.
LIBXAAC_START_UP = {
    "xaac-switched-cut-preroll-one.m4a": "0:2048",
    "xaac-switched-preroll-ends-fd-lpd.m4a": "0:4096",
    "xaac-fd-preroll-cut-fill.m4a": "0:1024",
    "usac-gain-span-harmonic-sbr.m4a": "0:16384",
    "xaac-switched-crossfade.m4a": "92160:92288",
    "xaac-lpd-crossfade-no-sbr.m4a": "28672:28800",
    "xhe-fdk-mono-switch.m4a": "90112:90240",
}

# The fixtures libxaac decodes nothing of where the analyzer decodes some, each with the reason. A listed file libxaac decodes, and an unlisted file it does not, fails the run.
LIBXAAC_NOTHING = {
    "usac-preroll-config-invalid.m4a": "the pre-roll element carries a configuration that is no UsacConfig (aac.usac-preroll-config-invalid)",
    "usac-reserved-rate.m4a": "the UsacConfig states the reserved usacSamplingFrequencyIndex 13 (aac.reserved-sample-rate)",
    "usac-three-channel-elements.m4a": "observed: libxaac's test decoder writes nothing for this 5.1 stream of a single channel element, two channel pair elements and a low frequency element",
    "xaac-esbr-pvc-mode3.m4a": "observed: libxaac's test decoder stops with a fatal error in the unit with bs_pvc_mode 3 and writes nothing",
}


def edit_list_start(data):
    """The media time of the first entry of the stream's edit list: the sample of the decoder's output that the file's first sample is."""
    at = data.find(b"elst")
    if at < 0:
        return 0
    version = data[at + 4]
    return struct.unpack(">i", data[at + 16:at + 20])[0] if version == 0 else struct.unpack(">q", data[at + 20:at + 28])[0]


def wav_samples(data):
    """A reference waveform of 24 bits as 32-bit floats (little-endian bytes) and its channel count."""
    fmt = data.find(b"fmt ")
    channels = struct.unpack("<H", data[fmt + 10:fmt + 12])[0]
    bits = struct.unpack("<H", data[fmt + 22:fmt + 24])[0]
    if bits != 24:
        raise ValueError(f"a reference of {bits} bits")
    start = data.find(b"data")
    size = struct.unpack("<I", data[start + 4:start + 8])[0]
    raw = data[start + 8:start + 8 + size]
    count = len(raw) // 3
    out = bytearray(count * 4)
    for i in range(count):
        value = int.from_bytes(raw[3 * i:3 * i + 3], "little", signed=True)
        out[4 * i:4 * i + 4] = struct.pack("<f", value / 8388608.0)
    return bytes(out), channels


SEGMENT = 256


def segmental_snr(mine, reference, channels):
    """CompAudio's segmental SNR in dB over segments of 256 samples of every channel pooled (ISO/IEC 23003-7:2022 4.4.3, 4.4.4: 50 dB; 40 dB for the Lpc streams): per segment 1 + signal energy
    over the energy of the difference, the geometric mean of the segments minus 1."""
    step = SEGMENT * channels
    total = 0.0
    count = 0
    for at in range(0, len(reference) - step + 1, step):
        signal = 0.0
        error = 0.0
        for i in range(at, at + step):
            r = reference[i]
            d = mine[i] - r
            signal += r * r
            error += d * d
        total += math.log(1.0 + signal / (error + 1e-30))
        count += 1
    return 10.0 * math.log10(max(math.exp(total / count) - 1.0, 1e-30)) if count else 0.0


def criterion(name, snr, result):
    """The conformance criterion of ISO/IEC 23003-7:2022 for the linear prediction domain streams: 4.4.3.3 to 4.4.3.7 a segmental SNR of at least 50 dB, 4.4.3.2 (Lpc) at least 40 dB (its LPC
    spectral distance is not measured), and for the combined streams 4.4.4.1 the 50 dB and an RMS/LSB of 7 bits (per channel an RMS of at most 2^-6 / sqrt(12) and a largest difference of at most 2^-5)."""
    needed = 40.0 if "_Lpc_" in name else 50.0
    if snr < needed:
        return f"segmental SNR {snr:.1f} dB, less than the {needed:.0f} dB of the conformance criterion"
    if name.startswith("Cct_"):
        for channel in result["channels"]:
            if channel["rms"] > 2.0 ** -6 / math.sqrt(12) or channel["max"] > 2.0 ** -5:
                return "outside the 7 bits of the RMS/LSB criterion (4.4.4.1)"
    return None


def conformance_run(args, base, dump_command):
    document = json.loads(conformance.MANIFEST.read_text(encoding="utf-8"))
    entries = [e for e in document["streams"] if "reference" in e and e["file"].startswith(args.only)]
    chosen = {e["file"] for e in entries[::args.every]}
    entries = [e for e in entries if e["file"] in chosen or e["file"].startswith(tuple(args.always))]
    found = []
    failed = compared = skipped = 0
    always = tuple(args.always)
    failed_prefixes = [a for a in always if not any(e["file"].startswith(a) for e in document["streams"] if "reference" in e)]
    for prefix in failed_prefixes:
        failed += 1
        print(f"FAIL --always {prefix}: matches no conformance stream")

    def skip(name, why):
        nonlocal skipped, failed
        skipped += 1
        print(f"skip {name}: {why}")
        if name not in NOT_DECODED_WHOLE:
            failed += 1
            print(f"FAIL {name}: skipped, and the stream is not in NOT_DECODED_WHOLE")
        if name.startswith(always):
            failed += 1
            print(f"FAIL {name}: selected by --always and not decoded whole against its reference")
        (base / name).unlink()

    for entry in entries:
        name = entry["file"]
        stream_file = base / name
        stream_file.write_bytes(conformance.verified_bytes(found, entry))
        dump = base / "dump"
        subprocess.run(shlex.split(dump_command) + [str(dump), str(stream_file)], capture_output=True)
        manifest = dump / f"0000-{name}.pcm.json"
        streams = json.loads(manifest.read_text())["streams"] if manifest.exists() else []
        if not streams or "pcm" not in streams[0] or streams[0].get("samples", 0) == 0:
            skip(name, "the analyzer does not decode it")
            continue
        if len(streams[0].get("runs", [])) > 1:
            # Units the decoder does not take (the linear prediction domain core) leave gaps, and the noise generator's state after them is not libxaac's.
            skip(name, f"decoded in part ({len(streams[0]['runs'])} runs)")
            continue
        if streams[0]["samples"] <= edit_list_start(stream_file.read_bytes()):
            # Only the units before the reference's first sample are decoded (the rest uses a tool the decoder does not take: the LPD core).
            skip(name, "decoded only before the reference starts")
            continue
        if name in NOT_DECODED_WHOLE:
            failed += 1
            print(f"FAIL {name}: decoded whole, so its NOT_DECODED_WHOLE entry is not needed: remove it")
        if not found:
            found.append(conformance.members())
        reference, channels = wav_samples(conformance.fetch(found[0], entry["reference"]["member"]))
        pcm = base / "reference.f32"
        pcm.write_bytes(reference)
        start = edit_list_start(stream_file.read_bytes())
        result, problem = aac.compare(manifest, pcm, channels, start)
        compared += 1
        conformance_problem = None
        snr = None
        if result is not None and name.startswith(("Lpd_", "Cct_")):
            mine = array.array("f")
            mine.frombytes((dump / streams[0]["pcm"]).read_bytes())
            theirs = array.array("f")
            theirs.frombytes(reference)
            # 23003-7:2022 4.4.3.1 low-pass filters and downsamples both signals to twice the LPD core's bandwidth before the measure; the decoded Lpd_* streams already run at that rate (9,600 Hz at 768 lines,
            # 12,800 Hz at 1,024), so the step is the identity, which this asserts for the streams whose rate says it (the Lpd_*_Lpd and Bpf streams and the Cct streams run at other rates).
            if name.startswith("Lpd_") and name.endswith(("_Ace_0x1b.mp4", "_Ace_0x1a.mp4", "_Tcx_0x1b.mp4", "_Tcx_0x1a.mp4", "_Lpc_0x1b.mp4", "_Lpc_0x1a.mp4")):
                assert streams[0]["sampleRate"] in (9600, 12800), f"{name}: the sample rate {streams[0]['sampleRate']} is not twice the core's bandwidth, so 4.4.3.1's downsampling is not the identity"
            span = min(len(theirs), len(mine) - start * channels)
            snr = segmental_snr(mine[start * channels:start * channels + span], theirs[:span], channels)
            conformance_problem = criterion(name, snr, result)
        if conformance_problem:
            failed += 1
            print(f"FAIL {name}: {conformance_problem}")
        listed = DIFFERENCES.get(name)
        if problem and listed is None:
            failed += 1
            print(f"FAIL {name}: {problem}")
        elif not problem and listed is not None:
            failed += 1
            print(f"FAIL {name}: listed in DIFFERENCES, but it meets the bound")
        else:
            worst = max(c["max"] for c in result["channels"])
            rms = max(c["rms"] for c in result["channels"])
            if listed is not None:
                reason, bound_max, bound_rms = listed
                if worst > bound_max or rms > bound_rms:
                    failed += 1
                    print(f"FAIL {name}: the difference is {worst:.3g} at the most with an RMS of {rms:.3g}, more than the {bound_max:.3g} and {bound_rms:.3g} the entry says")
                    listed = None
                else:
                    listed = reason
            if (listed is not None or not problem) and not conformance_problem:
                print(f"ok   {name} (largest difference {worst:.2g}, RMS {rms:.2g}" + (f", segmental SNR {snr:.1f} dB" if snr is not None else "") + ")" + (f"; {listed}" if listed else ""))
        stream_file.unlink()
        pcm.unlink()
        for leftover in dump.glob("*"):
            leftover.unlink()
    print(f"conformance: {compared} compared, {skipped} not decoded or decoded in part, {failed} failed")
    return failed


def fixture_run(args, base, dump_command, xaacdec):
    # The ELD v2 files of libxaac's encoder (xaac-eld-v2-*) are ER AAC ELD, not Extended HE-AAC.
    files = sorted(p for folder in ("aac", "mp4") for p in (FIXTURES / folder).glob("*.m4a")
                   if p.name.startswith(("xaac-", "exhale", "usac-", "xhe-", "faac-3.2-xhe-")) and not p.name.startswith("xaac-eld-v2-"))
    dump = base / "dump"
    subprocess.run(shlex.split(dump_command) + [str(dump)] + [str(f) for f in files], capture_output=True)
    failed = compared = 0
    seen_nothing, seen_libxaac = set(), set()
    for number, path in enumerate(files):
        manifest = dump / f"{number:04d}-{path.name}.pcm.json"
        streams = json.loads(manifest.read_text())["streams"] if manifest.exists() else []
        if not streams or not streams[0].get("samples"):
            seen_nothing.add(path.name)
            if path.name in ANALYZER_NOTHING:
                print(f"skip {path.name}: the analyzer decodes no sample: {ANALYZER_NOTHING[path.name]}")
            else:
                failed += 1
                print(f"FAIL {path.name}: the analyzer decodes no sample, and the file is not in ANALYZER_NOTHING")
            continue
        if path.name in ANALYZER_NOTHING:
            failed += 1
            print(f"FAIL {path.name}: the analyzer decodes it, so its ANALYZER_NOTHING entry is not needed: remove it")
        stream = streams[0]
        channels = stream["channels"]
        raw, meta = aac.er_inputs(path, base)
        wav = base / "xaac.wav"
        wav.unlink(missing_ok=True)
        done = subprocess.run([str(xaacdec), f"-ifile:{raw}", f"-imeta:{meta}", f"-ofile:{wav}", "-mp4:1", "-pcmsz:16", "-peak_limiter_off:1"], capture_output=True)
        values = aac.read_wav(wav) if done.returncode == 0 and wav.exists() else None
        if values is None or len(values) == 0:
            seen_libxaac.add(path.name)
            if path.name in LIBXAAC_NOTHING:
                print(f"skip {path.name}: libxaac decodes nothing: {LIBXAAC_NOTHING[path.name]}")
            else:
                failed += 1
                print(f"FAIL {path.name}: libxaac decodes nothing, and the file is not in LIBXAAC_NOTHING")
            continue
        if path.name in LIBXAAC_NOTHING:
            failed += 1
            print(f"FAIL {path.name}: libxaac decodes it, so its LIBXAAC_NOTHING entry is not needed: remove it")
        reference = base / "xaac.pcm"
        reference.write_bytes(values.tobytes())
        bounds = ["--skip-full-scale", "--max-lsb", str(aac.LIBXAAC_MAX_LSB), "--rms-lsb", "1"]
        span = LIBXAAC_START_UP.get(path.name)
        if span is not None:
            whole, _ = aac.compare(manifest, reference, channels, 0, bounds, fmt="int16")
            if whole and whole["channels"][0]["max"] <= aac.LIBXAAC_MAX_LSB and whole["channels"][0]["rms"] <= 1:
                failed += 1
                print(f"FAIL {path.name}: listed in LIBXAAC_START_UP, but its first channel meets the bound with those positions")
            bounds += ["--exclude", span]
        result, problem = aac.compare(manifest, reference, channels, 0, bounds, fmt="int16")
        compared += 1
        bounded = FIXTURE_BOUNDED.get(path.name)
        if bounded is not None:
            reason, most, rms = bounded
            beyond, problem_beyond = aac.compare(manifest, reference, channels, 0, ["--skip-full-scale", "--max-lsb", str(most), "--rms-lsb", str(rms)] + (["--exclude", span] if span is not None else []), fmt="int16")
            if problem_beyond or not problem:
                failed += 1
                print(f"FAIL {path.name}: listed in FIXTURE_BOUNDED, but " + (problem_beyond or "it meets the usual bound"))
            else:
                print(f"ok   {path.name} (libxaac, within {most} LSB, RMS {rms}); {reason}")
            continue
        listed = FIXTURE_DIFFERENCES.get(path.name)
        first = result["channels"][0] if result else None
        if listed is not None and first is not None and (first["max"] > aac.LIBXAAC_MAX_LSB or first["rms"] > 1):
            # A listed difference is in the second channel of a pair; the first channel still has to meet the bound.
            failed += 1
            print(f"FAIL {path.name}: listed in FIXTURE_DIFFERENCES, but its first channel misses the bound too (largest difference {first['max']:.3g}, RMS {first['rms']:.3g})")
        elif problem and listed is None:
            failed += 1
            per_channel = ", ".join(f"channel {number}: {c['max']:.3g} LSB (RMS {c['rms']:.3g})" for number, c in enumerate(result["channels"])) if result else ""
            print(f"FAIL {path.name}: {problem}" + (f" [{per_channel}]" if per_channel else ""))
        elif not problem and listed is not None:
            failed += 1
            print(f"FAIL {path.name}: listed in FIXTURE_DIFFERENCES, but it meets the bound")
        else:
            worst = max(c["max"] for c in result["channels"])
            print(f"ok   {path.name} (libxaac, largest difference {worst:.2g} LSB)" + (f"; {listed}" if listed else ""))
    for table, seen, what in ((ANALYZER_NOTHING, seen_nothing, "the analyzer decodes it or it is no fixture"), (LIBXAAC_NOTHING, seen_libxaac, "libxaac decodes it or it is no fixture")):
        for name in sorted(set(table) - seen):
            failed += 1
            print(f"FAIL {name}: listed as left out, and {what}: remove it")
    print(f"fixtures: {compared} compared with libxaac, {failed} failed")
    return failed


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("--pcmdump", default=DEFAULT_PCMDUMP)
    parser.add_argument("--only", default="", help="a prefix of the conformance streams' names")
    parser.add_argument("--every", type=int, default=1, help="every Nth conformance stream")
    parser.add_argument("--always", action="append", default=[], metavar="PREFIX", help="also the conformance streams with this name prefix, whatever --every selects (repeatable)")
    parser.add_argument("--xaacdec", type=pathlib.Path, help="libxaac's test decoder, built")
    parser.add_argument("--libxaac", action="store_true", help="build libxaac's test decoder from the pinned commit")
    parser.add_argument("--no-conformance", action="store_true")
    parser.add_argument("--no-fixtures", action="store_true")
    parser.add_argument("--keep", type=pathlib.Path)
    args = parser.parse_args(argv)
    failed = 0
    with tempfile.TemporaryDirectory() as temporary:
        base = args.keep or pathlib.Path(temporary)
        base.mkdir(parents=True, exist_ok=True)
        if not args.no_conformance:
            failed += conformance_run(args, base, args.pcmdump)
        if not args.no_fixtures and (args.xaacdec or args.libxaac):
            xaacdec = args.xaacdec
            if xaacdec is None:
                import libxaac_tool
                xaacdec = libxaac_tool.build(base)
            failed += fixture_run(args, base, args.pcmdump, xaacdec)
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
