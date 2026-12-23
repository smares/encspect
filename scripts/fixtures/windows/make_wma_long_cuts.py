#!/usr/bin/env python3
"""Cuts the two Professional fixtures with long frames so that Microsoft's decoder can be asked what it does where a long frame is at the end of the file or
loses a packet (docs/design/wma-pro-format.md, "Frames longer than their length prefix"). Packets are numbered from 0.

  make_wma_long_cuts.py <fixtures/asf folder> <output folder>

<name>-end-N.wma:    packets 0 to N, packet N's count set to its whole payload, as the last packet of a file has it: the frame that goes on into packet N ends in it.
<name>-cut-N.wma:    packets 0 to N as they are: the frame that starts in packet N is cut where it goes on.
<name>-without-N.wma: every packet but N.
"""
import pathlib
import struct
import sys

FILES = {"48k-48": (1024, [2, 4, 5, 7]), "44k-48": (1115, [2, 4, 5, 8])}
FILE_PROPERTIES = bytes.fromhex("a1dcab8c47a9cf118ee400c00c205365")
DATA = bytes.fromhex("3626b2758e66cf11a6d900aa0062ce6c")


def split(data, block):
    """The header objects, the data object's header and its packets."""
    at = data.index(DATA)
    total = struct.unpack_from("<Q", data, at + 40)[0]
    size = (struct.unpack_from("<Q", data, at + 16)[0] - 50) // total
    return data[:at], data[at:at + 50], [data[at + 50 + i * size:at + 50 + (i + 1) * size] for i in range(total)]


def joined(header, data_header, packets):
    header = bytearray(header)
    data_header = bytearray(data_header)
    length = 50 + sum(len(p) for p in packets)
    struct.pack_into("<Q", data_header, 16, length)
    struct.pack_into("<Q", data_header, 40, len(packets))
    at = header.index(FILE_PROPERTIES)
    struct.pack_into("<Q", header, at + 40, len(header) + length)
    struct.pack_into("<Q", header, at + 56, len(packets))
    return bytes(header) + bytes(data_header) + b"".join(packets)


def with_count(packet, block, count):
    """The packet with its count of bits that finish the frame before set: 14 bits after the sequence number and the two bits after it."""
    at = packet.index(struct.pack("<I", block)) + 8
    word = int.from_bytes(packet[at:at + 4], "big")
    word = word & ~(0x3FFF << 12) | (count << 12)
    return packet[:at] + word.to_bytes(4, "big") + packet[at + 4:]


def main():
    fixtures, out = pathlib.Path(sys.argv[1]), pathlib.Path(sys.argv[2])
    out.mkdir(parents=True, exist_ok=True)
    for name, (block, ends) in FILES.items():
        data = (fixtures / f"external-windows-wma10pro-cbr-stereo-{name}-av-long-frames.wma").read_bytes()
        header, data_header, packets = split(data, block)
        (out / f"{name}-whole.wma").write_bytes(joined(header, data_header, packets))
        for n in ends:
            last = with_count(packets[n], block, block * 8 - 20)
            (out / f"{name}-end-{n}.wma").write_bytes(joined(header, data_header, packets[:n] + [last]))
            (out / f"{name}-cut-{n}.wma").write_bytes(joined(header, data_header, packets[:n + 1]))
        for n in (6, 7, 8):
            (out / f"{name}-without-{n}.wma").write_bytes(joined(header, data_header, packets[:n] + packets[n + 1:]))


if __name__ == "__main__":
    main()
