# Fixtures in `mpeg-audio/mp3pro`

Written by `scripts/fixtures/make_fixture_readmes.py`; do not edit it. A new fixture needs a `description` in its manifest, and this file is regenerated (`python3 scripts/fixtures/make_fixture_readmes.py`).

A topic folder of `mpeg-audio`; its scripts are those of that format.

Scripts of `scripts/fixtures` that write this folder (docs/development.md): `import_mp3pro_encodes.py`, `make_mp3pro_fixtures.py`.

- Fixtures: 19.
- With a manifest: 19, of which without a description: 0.
- Without a manifest: 0.

Parent folder: [`mpeg-audio`](../README.md).

Back to the [index of the folders](../../README.md).

## Written by an encoder (11)

- [`external-musicmatch10-mp3pro-44k-cbr18.mp3`](external-musicmatch10-mp3pro-44k-cbr18.mp3): MPEG audio; encoder: Musicmatch Jukebox 10 encoder plug-in (MP3Pro.out 10.0.4033).
  - A 5 s encode of Musicmatch Jukebox 10's mp3PRO plug-in (constant bit rate 18 kbit/s) of a passage of the sample kit's music-44k-stereo.wav: the lowest constant bit rate: mono at a 16 kHz core, frames that mix 16 and 24 kbit/s, header extras. MPEG-2 Layer III at 16000 Hz, mono, 143 frames.
  - Alongside: [manifest](external-musicmatch10-mp3pro-44k-cbr18.expected.json), [provenance](external-musicmatch10-mp3pro-44k-cbr18.provenance.json).
- [`external-musicmatch10-mp3pro-44k-cbr24.mp3`](external-musicmatch10-mp3pro-44k-cbr24.mp3): MPEG audio; encoder: Musicmatch Jukebox 10 encoder plug-in (MP3Pro.out 10.0.4033).
  - A 5 s encode of Musicmatch Jukebox 10's mp3PRO plug-in (constant bit rate 24 kbit/s) of a passage of the sample kit's music-44k-stereo.wav: mono at a 16 kHz core, a start frequency of 5. MPEG-2 Layer III at 16000 Hz, mono, 143 frames.
  - Alongside: [manifest](external-musicmatch10-mp3pro-44k-cbr24.expected.json), [provenance](external-musicmatch10-mp3pro-44k-cbr24.provenance.json).
- [`external-musicmatch10-mp3pro-44k-cbr32.mp3`](external-musicmatch10-mp3pro-44k-cbr32.mp3): MPEG audio; encoder: Musicmatch Jukebox 10 encoder plug-in (MP3Pro.out 10.0.4033).
  - A 5 s encode of Musicmatch Jukebox 10's mp3PRO plug-in (constant bit rate 32 kbit/s) of a passage of the sample kit's music-44k-stereo.wav: mono at a 22.05 kHz core with pseudo-stereo. MPEG-2 Layer III at 22050 Hz, mono, 195 frames.
  - Alongside: [manifest](external-musicmatch10-mp3pro-44k-cbr32.expected.json), [provenance](external-musicmatch10-mp3pro-44k-cbr32.provenance.json).
- [`external-musicmatch10-mp3pro-44k-cbr40.mp3`](external-musicmatch10-mp3pro-44k-cbr40.mp3): MPEG audio; encoder: Musicmatch Jukebox 10 encoder plug-in (MP3Pro.out 10.0.4033).
  - A 5 s encode of Musicmatch Jukebox 10's mp3PRO plug-in (constant bit rate 40 kbit/s) of a passage of the sample kit's music-44k-stereo.wav: the lowest joint stereo rate, with coupled and uncoupled frames. MPEG-2 Layer III at 22050 Hz, joint stereo, 195 frames.
  - Alongside: [manifest](external-musicmatch10-mp3pro-44k-cbr40.expected.json), [provenance](external-musicmatch10-mp3pro-44k-cbr40.provenance.json).
- [`external-musicmatch10-mp3pro-44k-cbr64.mp3`](external-musicmatch10-mp3pro-44k-cbr64.mp3): MPEG audio; encoder: Musicmatch Jukebox 10 encoder plug-in (MP3Pro.out 10.0.4033).
  - A 5 s encode of Musicmatch Jukebox 10's mp3PRO plug-in (constant bit rate 64 kbit/s) of a passage of the sample kit's music-44k-stereo.wav: joint stereo at the usual rate; border changes between frames. MPEG-2 Layer III at 22050 Hz, joint stereo, 195 frames.
  - Alongside: [manifest](external-musicmatch10-mp3pro-44k-cbr64.expected.json), [provenance](external-musicmatch10-mp3pro-44k-cbr64.provenance.json).
- [`external-musicmatch10-mp3pro-44k-cbr64-dual.mp3`](external-musicmatch10-mp3pro-44k-cbr64-dual.mp3): MPEG audio; encoder: Musicmatch Jukebox 10 encoder plug-in (MP3Pro.out 10.0.4033).
  - A 5 s encode of Musicmatch Jukebox 10's mp3PRO plug-in (constant bit rate 64 kbit/s, stereo mode setting 1 (SetParam 85=1: frames marked dual channel)) of a passage of the sample kit's music-44k-stereo.wav: dual channel frames. MPEG-2 Layer III at 22050 Hz, dual channel, 195 frames.
  - Alongside: [manifest](external-musicmatch10-mp3pro-44k-cbr64-dual.expected.json), [provenance](external-musicmatch10-mp3pro-44k-cbr64-dual.provenance.json).
- [`external-musicmatch10-mp3pro-44k-cbr96.mp3`](external-musicmatch10-mp3pro-44k-cbr96.mp3): MPEG audio; encoder: Musicmatch Jukebox 10 encoder plug-in (MP3Pro.out 10.0.4033).
  - A 5 s encode of Musicmatch Jukebox 10's mp3PRO plug-in (constant bit rate 96 kbit/s) of a passage of the sample kit's music-44k-stereo.wav: the highest rate: every frame uncoupled, a stop frequency of 13. MPEG-2 Layer III at 22050 Hz, joint stereo, 195 frames.
  - Alongside: [manifest](external-musicmatch10-mp3pro-44k-cbr96.expected.json), [provenance](external-musicmatch10-mp3pro-44k-cbr96.provenance.json).
- [`external-musicmatch10-mp3pro-44k-vbr-q25.mp3`](external-musicmatch10-mp3pro-44k-vbr-q25.mp3): MPEG audio; encoder: Musicmatch Jukebox 10 encoder plug-in (MP3Pro.out 10.0.4033).
  - A 5 s encode of Musicmatch Jukebox 10's mp3PRO plug-in (quality 25 (variable bit rate, with a VBRI header frame)) of a passage of the sample kit's music-44k-stereo.wav: variable bit rate with a VBRI header frame. MPEG-2 Layer III at 22050 Hz, joint stereo, 195 frames.
  - Alongside: [manifest](external-musicmatch10-mp3pro-44k-vbr-q25.expected.json), [provenance](external-musicmatch10-mp3pro-44k-vbr-q25.provenance.json).
- [`external-musicmatch10-mp3pro-48k-cbr32.mp3`](external-musicmatch10-mp3pro-48k-cbr32.mp3): MPEG audio; encoder: Musicmatch Jukebox 10 encoder plug-in (MP3Pro.out 10.0.4033).
  - A 5 s encode of Musicmatch Jukebox 10's mp3PRO plug-in (constant bit rate 32 kbit/s) of a passage of the sample kit's music-48k-stereo.wav: mono at a 24 kHz core with pseudo-stereo. MPEG-2 Layer III at 24000 Hz, mono, 212 frames.
  - Alongside: [manifest](external-musicmatch10-mp3pro-48k-cbr32.expected.json), [provenance](external-musicmatch10-mp3pro-48k-cbr32.provenance.json).
- [`external-musicmatch10-mp3pro-48k-cbr64.mp3`](external-musicmatch10-mp3pro-48k-cbr64.mp3): MPEG audio; encoder: Musicmatch Jukebox 10 encoder plug-in (MP3Pro.out 10.0.4033).
  - A 5 s encode of Musicmatch Jukebox 10's mp3PRO plug-in (constant bit rate 64 kbit/s) of a passage of the sample kit's music-48k-stereo.wav: joint stereo at a 24 kHz core. MPEG-2 Layer III at 24000 Hz, joint stereo, 212 frames.
  - Alongside: [manifest](external-musicmatch10-mp3pro-48k-cbr64.expected.json), [provenance](external-musicmatch10-mp3pro-48k-cbr64.provenance.json).
- [`external-musicmatch10-mp3pro-48k-vbr-q50.mp3`](external-musicmatch10-mp3pro-48k-vbr-q50.mp3): MPEG audio; encoder: Musicmatch Jukebox 10 encoder plug-in (MP3Pro.out 10.0.4033).
  - A 5 s encode of Musicmatch Jukebox 10's mp3PRO plug-in (quality 50 (variable bit rate, with a VBRI header frame)) of a passage of the sample kit's music-48k-stereo.wav: variable bit rate whose last frames are the plug-in's end of stream quirk: a stereo frame, a mono frame and an element that runs into main data. MPEG-2 Layer III at 24000 Hz, joint stereo, 212 frames.
  - Alongside: [manifest](external-musicmatch10-mp3pro-48k-vbr-q50.expected.json), [provenance](external-musicmatch10-mp3pro-48k-vbr-q50.provenance.json).

## Derived from other files (8)

- [`derived-musicmatch10-mp3pro-44k-cbr64-border-mismatches.mp3`](derived-musicmatch10-mp3pro-44k-cbr64-border-mismatches.mp3): MPEG audio; derived from `mp3pro/external-musicmatch10-mp3pro-44k-cbr64.mp3`. Not an encoder's output: the first 168 frames of the source file with the bits of one mp3PRO element changed.
  - The first 168 frames of Musicmatch's mp3PRO 64 kbps encode (MPEG-2 Layer III, 22,050 Hz, joint stereo) with the mp3PRO element of these frames changed: frame 3, the leading border of the first envelope, coded across time (class VARFIX), raised by 1 slot, the CRC recomputed; frame 165, the leading border of the first envelope, coded across frequency (class VARVAR), set to 0 where the frame before ended at 1, the CRC recomputed.
  - Alongside: [manifest](derived-musicmatch10-mp3pro-44k-cbr64-border-mismatches.expected.json).
- [`derived-musicmatch10-mp3pro-44k-cbr64-crossover-above-band-32.mp3`](derived-musicmatch10-mp3pro-44k-cbr64-crossover-above-band-32.mp3): MPEG audio; derived from `mp3pro/external-musicmatch10-mp3pro-44k-cbr64.mp3`. Not an encoder's output: the first 168 frames of the source file with the bits of one mp3PRO element changed.
  - The first 168 frames of Musicmatch's mp3PRO 64 kbps encode (MPEG-2 Layer III, 22,050 Hz, joint stereo) with the mp3PRO element of these frames changed: frame 37, the continuity bit cleared, the CRC recomputed; frame 38, the header's crossover band set to 6, which puts the crossover at band 36, the CRC recomputed.
  - Alongside: [manifest](derived-musicmatch10-mp3pro-44k-cbr64-crossover-above-band-32.expected.json).
- [`derived-nero-rom-mp3pro-cbr64-before-header.mp3`](derived-nero-rom-mp3pro-cbr64-before-header.mp3): MPEG audio; derived from `sample-kit/external-nero-rom-mp3pro-cbr64.mp3`. Not an encoder's output: the first 80 frames of the source file with the bits of one mp3PRO element changed.
  - The first 80 frames of Nero's mp3PRO 64 kbps file (MPEG-2 Layer III, 22,050 Hz, joint stereo) with the mp3PRO element of frame 0 changed: the header flag of the element cleared.
  - Alongside: [manifest](derived-nero-rom-mp3pro-cbr64-before-header.expected.json), [report](derived-nero-rom-mp3pro-cbr64-before-header.report.json), [decode golden](derived-nero-rom-mp3pro-cbr64-before-header.decode.json).
- [`derived-nero-rom-mp3pro-cbr64-channels-changed.mp3`](derived-nero-rom-mp3pro-cbr64-channels-changed.mp3): MPEG audio; derived from `sample-kit/external-nero-rom-mp3pro-cbr64.mp3`. Not an encoder's output: the first 80 frames of the source file with the bits of one mp3PRO element changed.
  - The first 80 frames of Nero's mp3PRO 64 kbps file (joint stereo), then 24 frames of Nero's mp3PRO mono 32 kbps file from its first frame, so that the core's channel mode changes mid-stream.
  - Alongside: [manifest](derived-nero-rom-mp3pro-cbr64-channels-changed.expected.json), [report](derived-nero-rom-mp3pro-cbr64-channels-changed.report.json), [decode golden](derived-nero-rom-mp3pro-cbr64-channels-changed.decode.json).
- [`derived-nero-rom-mp3pro-cbr64-damaged-elements.mp3`](derived-nero-rom-mp3pro-cbr64-damaged-elements.mp3): MPEG audio; derived from `sample-kit/external-nero-rom-mp3pro-cbr64.mp3`. Not an encoder's output: the first 80 frames of the source file with the bits of one mp3PRO element changed.
  - The first 80 frames of Nero's mp3PRO 64 kbps file (MPEG-2 Layer III, 22,050 Hz, joint stereo) with the mp3PRO element of these frames changed, each in its own way: frame 12, the continuity bit flipped, the CRC recomputed; frame 14, one bit the CRC covers flipped, the CRC left as it was; frame 18, a bit of the envelope data flipped, the CRC recomputed; frame 20, a bit of the grid flipped, the CRC recomputed; frame 24, the first byte of the element set to 0; frame 28, the length of the element raised by 1 byte.
  - Alongside: [manifest](derived-nero-rom-mp3pro-cbr64-damaged-elements.expected.json), [report](derived-nero-rom-mp3pro-cbr64-damaged-elements.report.json), [decode golden](derived-nero-rom-mp3pro-cbr64-damaged-elements.decode.json).
- [`derived-nero-rom-mp3pro-cbr64-damaged-headers.mp3`](derived-nero-rom-mp3pro-cbr64-damaged-headers.mp3): MPEG audio; derived from `sample-kit/external-nero-rom-mp3pro-cbr64.mp3`. Not an encoder's output: the first 80 frames of the source file with the bits of one mp3PRO element changed.
  - The first 80 frames of Nero's mp3PRO 64 kbps file (MPEG-2 Layer III, 22,050 Hz, joint stereo) with the mp3PRO element of these frames changed, each in its own way: frame 0, a reserved bit of the header set, the CRC recomputed; frame 38, the first bit of the header's field 1 flipped, the CRC recomputed; frame 76, a bit of the header's start or stop band flipped, the CRC recomputed.
  - Alongside: [manifest](derived-nero-rom-mp3pro-cbr64-damaged-headers.expected.json), [report](derived-nero-rom-mp3pro-cbr64-damaged-headers.report.json), [decode golden](derived-nero-rom-mp3pro-cbr64-damaged-headers.decode.json).
- [`derived-nero-rom-mp3pro-cbr64-decoded-as-core.mp3`](derived-nero-rom-mp3pro-cbr64-decoded-as-core.mp3): MPEG audio; derived from `sample-kit/external-nero-rom-mp3pro-cbr64.mp3`. Not an encoder's output: the first 80 frames of the source file with the bits of one mp3PRO element changed.
  - The first 80 frames of Nero's mp3PRO 64 kbps file (MPEG-2 Layer III, 22,050 Hz, joint stereo) with the mp3PRO element of frame 0 changed: the first byte of the element set to 0, which leaves the stream without the evidence of its first frames.
  - Alongside: [manifest](derived-nero-rom-mp3pro-cbr64-decoded-as-core.expected.json), [report](derived-nero-rom-mp3pro-cbr64-decoded-as-core.report.json), [decode golden](derived-nero-rom-mp3pro-cbr64-decoded-as-core.decode.json).
- [`derived-nero-rom-mp3pro-cbr64-element-type-changed.mp3`](derived-nero-rom-mp3pro-cbr64-element-type-changed.mp3): MPEG audio; derived from `sample-kit/external-nero-rom-mp3pro-cbr64.mp3`. Not an encoder's output: the first 80 frames of the source file with the bits of one mp3PRO element changed.
  - The first 80 frames of Nero's mp3PRO 64 kbps file (joint stereo), then 14 frames of Nero's mp3PRO mono 32 kbps file from its frame 10 on: the mono elements that follow have no header of their own, and the stored header is a stereo one.
  - Alongside: [manifest](derived-nero-rom-mp3pro-cbr64-element-type-changed.expected.json), [report](derived-nero-rom-mp3pro-cbr64-element-type-changed.report.json), [decode golden](derived-nero-rom-mp3pro-cbr64-element-type-changed.decode.json).
