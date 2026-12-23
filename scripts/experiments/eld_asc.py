#!/usr/bin/env python3
"""Experiment: reads the AudioSpecificConfig out of an AAC magic cookie (an ES_Descriptor) and parses ELDSpecificConfig, with the low delay MPEG Surround
configuration (ELDEXT_LDSAC = 2; field layout as libxaac's ixheaacd_ld_mps_config.c reads it, checked against nothing else)."""
import json
import pathlib
import sys


class Bits:
    def __init__(self, data):
        self.data, self.at = data, 0

    def read(self, n):
        v = 0
        for _ in range(n):
            if self.at >= len(self.data) * 8:
                raise ValueError("past the end")
            v = v << 1 | (self.data[self.at >> 3] >> (7 - (self.at & 7)) & 1)
            self.at += 1
        return v


def specific_info(cookie):
    """The DecoderSpecificInfo (tag 5) of the descriptors."""
    def walk(at, end):
        while at + 2 <= end:
            tag, at = cookie[at], at + 1
            length = 0
            while True:
                b, at = cookie[at], at + 1
                length = length << 7 | (b & 0x7F)
                if not b & 0x80:
                    break
            if tag == 5:
                return cookie[at:at + length]
            skip = {3: 3, 4: 13}.get(tag)
            if skip is not None:
                return walk(at + skip, at + length)
            at += length
    return walk(0, len(cookie))


def sbr_header(b):
    h = {n: b.read(w) for n, w in (("ampRes", 1), ("startFreq", 4), ("stopFreq", 4), ("xoverBand", 3), ("reserved", 2), ("extra1", 1), ("extra2", 1))}
    if h["extra1"]:
        h.update({n: b.read(w) for n, w in (("freqScale", 2), ("alterScale", 1), ("noiseBands", 2))})
    if h["extra2"]:
        h.update({n: b.read(w) for n, w in (("limiterBands", 2), ("limiterGains", 2), ("interpolFreq", 1), ("smoothing", 1))})
    return h


def ld_mps(data):
    b = Bits(data)
    c = {"samplingFrequencyIndex": b.read(4)}
    if c["samplingFrequencyIndex"] == 15:
        c["samplingFrequency"] = b.read(24)
    for n, w in (("frameLength", 5), ("freqRes", 3), ("treeConfig", 4), ("quantMode", 2)):
        c[n] = b.read(w)
    if c["treeConfig"] != 7:
        c["note"] = "tree config not 7 (2-1-2): the rest is not parsed"
        return c
    for n, w in (("arbitraryDownmix", 1), ("fixedGainDmx", 3), ("tempShapeConfig", 2), ("decorrConfig", 2)):
        c[n] = b.read(w)
    if c["tempShapeConfig"] == 2:
        c["envQuantMode"] = b.read(1)
    c["bitsRead"] = b.at
    return c


def config(asc):
    b = Bits(asc)
    aot = b.read(5)
    if aot == 31:
        aot = 32 + b.read(6)
    c = {"audioObjectType": aot, "samplingFrequencyIndex": b.read(4)}
    if c["samplingFrequencyIndex"] == 15:
        c["samplingFrequency"] = b.read(24)
    c["channelConfiguration"] = b.read(4)
    if aot != 39:
        return c
    for n in ("frameLengthFlag", "sectionDataResilience", "scalefactorDataResilience", "spectralDataResilience", "ldSbrPresent"):
        c[n] = b.read(1)
    if c["ldSbrPresent"]:
        c["ldSbrSamplingRate"], c["ldSbrCrc"] = b.read(1), b.read(1)
        c["sbrHeaders"] = [sbr_header(b) for _ in range({1: 1, 2: 1, 3: 2, 4: 3, 5: 3, 6: 3, 7: 4}.get(c["channelConfiguration"], 0))]
    c["extensions"] = []
    while True:
        kind = b.read(4)
        if kind == 0:
            break
        length = b.read(4)
        if length == 15:
            more = b.read(8)
            length += more
            if more == 255:
                length += b.read(16)
        data = bytes(b.read(8) for _ in range(length))
        extension = {"type": kind, "length": length, "hex": data.hex()}
        if kind == 2:
            extension["ldMps"] = ld_mps(data)
        c["extensions"].append(extension)
    c["epConfig"] = b.read(2)
    return c


def parse(path):
    cookie = pathlib.Path(path).read_bytes()
    asc = specific_info(cookie) if cookie[:1] == b"\x03" else cookie
    if not asc:
        return {"error": "no DecoderSpecificInfo", "cookie": cookie.hex()}
    try:
        return {"asc": asc.hex(), "config": config(asc)}
    except ValueError as e:
        return {"asc": asc.hex(), "error": str(e)}


if __name__ == "__main__":
    for p in sys.argv[1:]:
        print(json.dumps({"file": pathlib.Path(p).name, **parse(p)}))
