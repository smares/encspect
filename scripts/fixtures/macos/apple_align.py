#!/usr/bin/env python3
"""Aligns Apple's decode (a float WAV from afconvert) with Encspect's (tests/Encspect.PcmDump): the lag in frames within +-4096 that
maximizes the cross-correlation, and the residual after alignment. A probe, not a check.

    apple_align.py DUMP_FOLDER APPLE_FOLDER OUT.json

DUMP_FOLDER holds the <n>-<name>.pcm.json manifests and .s<k>.pcm files; APPLE_FOLDER the <stem>.f32.wav files of apple_audio_probe.py decode.
Apple[i] matches Encspect[i + lag]: a positive lag means Apple's output starts lag frames later in the stream (a decoder that trims its delay).
"""
import json
import struct
import sys
from pathlib import Path

import numpy as np

MAXLAG = int(__import__('os').environ.get('ALIGN_MAXLAG', 8192))


def read_wav_f32(path):
    d = Path(path).read_bytes()
    pos, fmt = 12, None
    while pos + 8 <= len(d):
        cid, size = d[pos:pos + 4], struct.unpack("<I", d[pos + 4:pos + 8])[0]
        if cid == b"fmt ":
            fmt = struct.unpack("<HHIIHH", d[pos + 8:pos + 24])
        if cid == b"data":
            n = min(size, len(d) - pos - 8) // 4
            a = np.frombuffer(d[pos + 8:pos + 8 + n * 4], dtype="<f4")
            return fmt, a.reshape(-1, fmt[1])
        pos += 8 + size + (size & 1)
    raise ValueError("no data chunk")


def read_dump(manifest):
    m = json.loads(Path(manifest).read_text())
    out = []
    for s in m["streams"] if "streams" in m else [m]:
        a = np.fromfile(Path(manifest).parent / s["pcm"], dtype="<f4").reshape(-1, s["channels"])
        out.append((s, a))
    return out


def align(ours, apple, first):
    """ours: frames x ch at position `first` onward (a run); apple: frames x ch from 0. Both float."""
    ch = min(ours.shape[1], apple.shape[1])
    x = ours[:, :ch].astype(np.float64).sum(axis=1)
    y = apple[:, :ch].astype(np.float64).sum(axis=1)
    n = min(len(x), len(y), 60000)
    # Correlate a window of ours (after the start-up) against apple over every lag: Apple[t] ~ ours[t + lag].
    lo = MAXLAG
    w = min(n - 2 * MAXLAG, 30000)
    if w < 2048:
        return None
    ref = x[lo:lo + w]
    seg = y[0:min(len(y), lo + w + MAXLAG)]
    size = 1 << int(np.ceil(np.log2(len(seg) + len(ref))))
    corr = np.fft.irfft(np.fft.rfft(seg, size) * np.conj(np.fft.rfft(ref, size)), size)
    # corr[k] = sum_t apple[t + k] * ours[lo + t]
    best, bestv = None, -1.0
    for k in range(0, 2 * MAXLAG + 1):
        v = abs(corr[k])
        if v > bestv:
            best, bestv = k, v
    lag = lo - best  # Apple[i] ~ ours[i + lag]
    # The strongest other peaks at least 64 lags away, with their value relative to the best: a periodic signal has many.
    order = np.argsort(-np.abs(corr[:2 * MAXLAG + 1]))
    peaks = []
    for k in order:
        if all(abs(int(k) - q) > 64 for q, _ in peaks):
            peaks.append((int(k), float(abs(corr[k]) / bestv)))
        if len(peaks) == 8:
            break
    return lag, [(lo - q, round(v, 3)) for q, v in peaks]


def scan(ours, apple):
    ch = min(ours.shape[1], apple.shape[1])
    a = apple[8192:8192 + 4096, :ch].astype(np.float64)
    best, bl = None, 0
    for lag in range(-MAXLAG, MAXLAG + 1):
        lo = 8192 + lag
        if lo < 0 or lo + 4096 > len(ours):
            continue
        d = a - ours[lo:lo + 4096, :ch]
        v = float(np.sum(d * d))
        if best is None or v < best:
            best, bl = v, lag
    return bl


def residual(ours, apple, lag, first):
    ch = min(ours.shape[1], apple.shape[1])
    # apple[i] ~ ours[i + lag]
    i0 = max(0, -lag)
    n = min(len(apple) - i0, len(ours) - (i0 + lag))
    a = apple[i0:i0 + n, :ch].astype(np.float64)
    o = ours[i0 + lag:i0 + lag + n, :ch].astype(np.float64)
    res = {}
    res["compared_frames"] = int(n)
    num = float(np.sum(a * o))
    den = float(np.sum(o * o)) or 1.0
    g = num / den
    d = a - o
    rms_d = float(np.sqrt(np.mean(d * d)))
    rms_a = float(np.sqrt(np.mean(a * a))) or 1e-30
    res["gain"] = g
    res["rms_apple"] = rms_a
    res["rms_diff"] = rms_d
    res["residual_db_rel_apple"] = 20 * float(np.log10(max(rms_d, 1e-30) / rms_a))
    d2 = a - g * o
    res["residual_db_after_gain"] = 20 * float(np.log10(max(float(np.sqrt(np.mean(d2 * d2))), 1e-30) / rms_a))
    res["max_abs_diff"] = float(np.max(np.abs(d)))
    for c in range(ch):
        dc = d[:, c]
        res[f"ch{c}_rms_diff_db_rel_apple"] = 20 * float(np.log10(max(float(np.sqrt(np.mean(dc * dc))), 1e-30) / max(float(np.sqrt(np.mean(a[:, c] ** 2))), 1e-30)))
    return res


def main():
    dump, apple_dir, out = Path(sys.argv[1]), Path(sys.argv[2]), sys.argv[3]
    results = []
    for manifest in sorted(dump.glob("*.pcm.json")):
        name = manifest.name.split("-", 1)[1][:-len(".pcm.json")]
        stem = Path(name).stem
        sources = []
        f = apple_dir / f"{stem}.f32.wav"
        if f.exists():
            fmt, apple = read_wav_f32(f)
            sources.append(("afconvert", fmt[2], fmt[1], apple))
        # The Core Audio harness (audiotoolbox_probe pcm): raw interleaved floats and the JSON line it printed.
        raw, line = apple_dir / f"{stem}.coreaudio.f32", apple_dir / f"{stem}.coreaudio.json"
        if raw.exists() and line.exists():
            info = json.loads(line.read_text().strip().splitlines()[-1])
            if info.get("status") == 0:
                sources.append(("coreaudio", int(info["rate"]), info["channels"], np.fromfile(raw, dtype="<f4").reshape(-1, info["channels"])))
        for tool, rate, channels, apple in sources:
            for s, ours in read_dump(manifest):
                e = {"file": name, "apple_tool": tool, "apple_rate": rate, "apple_channels": channels, "apple_frames": int(len(apple)), "ours_rate": s["sampleRate"], "ours_channels": s["channels"], "ours_samples": s["samples"], "ours_runs": s["runs"][:6], "ours_stream_codec": s.get("streamCodec"), "ours_noSbrHeaderSamples": s.get("noSbrHeaderSamples")}
                if s["runs"] and s["runs"][0][0] != 0:
                    e["note"] = (e.get("note", "") + " first run starts at position %d" % s["runs"][0][0]).strip()
                if channels == 1 and s["channels"] == 2 and np.array_equal(ours[:, 0], ours[:, 1]):
                    ours = ours[:, :1]
                    e["note"] = "the analyzer's two channels are identical; the first is compared"
                    s = dict(s, channels=1)
                if rate != s["sampleRate"] or channels != s["channels"]:
                    e["note"] = (e.get("note", "") + " rate or channel count differs; not aligned").strip()
                else:
                    r = align(ours, apple, s["runs"][0][0] if s["runs"] else 0)
                    lag = r[0] if r else None
                    if r:
                        e["peaks"] = r[1]
                        # A tonal signal correlates at many lags, so every lag in the range is scored by the residual over a window of 4096 frames.
                        lag = scan(ours, apple)
                        e["candidate_residuals_db"] = [[c, round(residual(ours, apple, c, 0)["residual_db_after_gain"], 2)] for c in sorted({lag, *[c for c, _ in r[1]]})]
                    e["lag_frames"] = lag
                    if lag is not None:
                        e["lag_meaning"] = "Apple[i] ~ Encspect[i + lag]"
                        e.update(residual(ours, apple, lag, 0))
                results.append(e)
    Path(out).write_text(json.dumps(results, indent=1))
    for e in results:
        print(e["file"], e["apple_tool"], e.get("lag_frames"), e.get("residual_db_after_gain"), e.get("note", ""))


if __name__ == "__main__":
    main()
