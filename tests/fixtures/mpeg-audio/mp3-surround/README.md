# Fixtures in `mpeg-audio/mp3-surround`

Written by `scripts/fixtures/make_fixture_readmes.py`; do not edit it. A new fixture needs a `description` in its manifest, and this file is regenerated (`python3 scripts/fixtures/make_fixture_readmes.py`).

MPEG audio.

Scripts of `scripts/fixtures` that write this folder (docs/development.md): `make_mp3_surround_encoder_fixtures.py`, `make_mp3_surround_fixtures.py`.

- Fixtures: 20.
- With a manifest: 20, of which without a description: 0.
- Without a manifest: 0.

Parent folder: [`mpeg-audio`](../README.md).

Back to the [index of the folders](../../README.md).

## Derived from other files (20)

- [`element-crc-changed.mp3`](element-crc-changed.mp3): MPEG audio; derived from `mpeg-audio/layer3/external-fhg-surround-cbr.mp3` by `make_mp3_surround_fixtures.py`.
  - One byte of the fifth MP3 Surround element's data changed, so its CRC-12 fails; the stereo downmix is intact.
  - Alongside: [manifest](element-crc-changed.expected.json), [report](element-crc-changed.report.json), [decode golden](element-crc-changed.decode.json).
- [`element-cut.mp3`](element-cut.mp3): MPEG audio; derived from `mpeg-audio/layer3/external-fhg-surround-cbr.mp3` by `make_mp3_surround_fixtures.py`.
  - The file cut ten bytes into its last MP3 Surround element, which cuts the last frame.
  - Alongside: [manifest](element-cut.expected.json), [report](element-cut.report.json), [decode golden](element-cut.decode.json).
- [`element-length-past-frame.mp3`](element-length-past-frame.mp3): MPEG audio; derived from `mpeg-audio/layer3/external-fhg-surround-cbr.mp3` by `make_mp3_surround_fixtures.py`.
  - The fifth MP3 Surround element's length set to 255 bytes, more than the frame's ancillary data holds.
  - Alongside: [manifest](element-length-past-frame.expected.json), [report](element-length-past-frame.report.json), [decode golden](element-length-past-frame.decode.json).
- [`element-sync-changed.mp3`](element-sync-changed.mp3): MPEG audio; derived from `mpeg-audio/layer3/external-fhg-surround-cbr.mp3` by `make_mp3_surround_fixtures.py`.
  - The fifth MP3 Surround element's sync pattern changed, so the segment has no element.
  - Alongside: [manifest](element-sync-changed.expected.json), [report](element-sync-changed.report.json), [decode golden](element-sync-changed.decode.json).
- [`elements-configurations.mp3`](elements-configurations.mp3): MPEG audio; derived from `none` by `surround_elements.py`.
  - Built elements under both versions and several downmix gain codes, repeated and refused configurations, layers with sizes, the converter's flag, unknown layers and a second parameter block.
  - Alongside: [manifest](elements-configurations.expected.json), [decode golden](elements-configurations.decode.json).
- [`elements-every-code.mp3`](elements-every-code.mp3): MPEG audio; derived from `none` by `surround_elements.py`.
  - Built elements that use every prefix code of the 16 level books and the 16 coherence books, with escaped pairs, both directions and both pairings.
  - Alongside: [manifest](elements-every-code.expected.json), [decode golden](elements-every-code.decode.json).
- [`elements-invalid.mp3`](elements-invalid.mp3): MPEG audio; derived from `none` by `surround_elements.py`.
  - Built elements with a right CRC-12 that break a rule: a level out of range, filling bits that are not 0, data that end early in each block, a coherence value above 7 and a group number above its range.
  - Alongside: [manifest](elements-invalid.expected.json), [decode golden](elements-invalid.decode.json).
- [`elements-missing.mp3`](elements-missing.mp3): MPEG audio; derived from `none` by `surround_elements.py`.
  - Built elements with differences over time next to a first frame without an element, a missing one and one with a failed CRC-12, and a mono frame.
  - Alongside: [manifest](elements-missing.expected.json), [decode golden](elements-missing.decode.json).
- [`external-fhg-channels-in-turn.mp3`](external-fhg-channels-in-turn.mp3): MPEG audio; derived from `none` by `make_mp3_surround_encoder_fixtures.py`.
  - Fraunhofer's MP3 Surround encoder 1.5 (-br 192000) on each channel alone in turn with silence between, 5.1 at 44100 Hz: channel order, activity and silence. The signal is the project's own.
  - Alongside: [manifest](external-fhg-channels-in-turn.expected.json), [report](external-fhg-channels-in-turn.report.json), [decode golden](external-fhg-channels-in-turn.decode.json).
- [`external-fhg-coherence-pairs.mp3`](external-fhg-coherence-pairs.mp3): MPEG audio; derived from `none` by `make_mp3_surround_encoder_fixtures.py`.
  - Fraunhofer's MP3 Surround encoder 1.5 (-br 192000) on front and back pairs from equal to independent and opposed noise, 5.1 at 44100 Hz: the coherence values. The signal is the project's own.
  - Alongside: [manifest](external-fhg-coherence-pairs.expected.json), [report](external-fhg-coherence-pairs.report.json), [decode golden](external-fhg-coherence-pairs.decode.json).
- [`external-fhg-lfe-sweep.mp3`](external-fhg-lfe-sweep.mp3): MPEG audio; derived from `none` by `make_mp3_surround_encoder_fixtures.py`.
  - Fraunhofer's MP3 Surround encoder 1.5 (-br 192000) on a sweep from 20 to 400 Hz in the LFE over quiet noise, 5.1 at 44100 Hz: where the LFE band ends. The signal is the project's own.
  - Alongside: [manifest](external-fhg-lfe-sweep.expected.json), [report](external-fhg-lfe-sweep.report.json), [decode golden](external-fhg-lfe-sweep.decode.json).
- [`external-fhg-moving-voices.mp3`](external-fhg-moving-voices.mp3): MPEG audio; derived from `none` by `make_mp3_surround_encoder_fixtures.py`.
  - Fraunhofer's MP3 Surround encoder 1.5 (-br 192000) on six voices that move between the channels and a low tone in the LFE, 5.1 at 44100 Hz: the usual case: bands, activity, both difference kinds. The signal is the project's own.
  - Alongside: [manifest](external-fhg-moving-voices.expected.json), [report](external-fhg-moving-voices.report.json), [decode golden](external-fhg-moving-voices.decode.json).
- [`external-fhg-moving-voices-48k-vbr.mp3`](external-fhg-moving-voices-48k-vbr.mp3): MPEG audio; derived from `none` by `make_mp3_surround_encoder_fixtures.py`.
  - Fraunhofer's MP3 Surround encoder 1.5 (-br 0 -m 2 -vbri) on six voices that move between the channels and a low tone in the LFE, 5.1 at 48000 Hz: the 48 kHz band table, variable bit rate. The signal is the project's own.
  - Alongside: [manifest](external-fhg-moving-voices-48k-vbr.expected.json), [report](external-fhg-moving-voices-48k-vbr.report.json), [decode golden](external-fhg-moving-voices-48k-vbr.decode.json).
- [`external-fhg-noise-bursts.mp3`](external-fhg-noise-bursts.mp3): MPEG audio; derived from `none` by `make_mp3_surround_encoder_fixtures.py`.
  - Fraunhofer's MP3 Surround encoder 1.5 (-br 128000) on noise bursts of changing levels, 5.1 at 44100 Hz: large differences, escapes and frames without refinement. The signal is the project's own.
  - Alongside: [manifest](external-fhg-noise-bursts.expected.json), [report](external-fhg-noise-bursts.report.json), [decode golden](external-fhg-noise-bursts.decode.json).
- [`external-fhg-quiet-tones.mp3`](external-fhg-quiet-tones.mp3): MPEG audio; derived from `none` by `make_mp3_surround_encoder_fixtures.py`.
  - Fraunhofer's MP3 Surround encoder 1.5 (-br 192000) on quiet steady tones whose levels change once, 5.1 at 44100 Hz: refined levels and the smoothing. The signal is the project's own.
  - Alongside: [manifest](external-fhg-quiet-tones.expected.json), [report](external-fhg-quiet-tones.report.json), [decode golden](external-fhg-quiet-tones.decode.json).
- [`external-mp3sx-fhg-cbr128-gaps.mp3`](external-mp3sx-fhg-cbr128-gaps.mp3): MPEG audio; derived from `none` by `MP3 SX converter 1.1.0 (Linux command line build)`.
  - MP3 Surround made by Fraunhofer's MP3 SX converter 1.1.0 from Fraunhofer's constant 128 kbit/s for stereo, with silence at the start and in the middle and no header frame. The signals are the project's own.
  - Alongside: [manifest](external-mp3sx-fhg-cbr128-gaps.expected.json), [report](external-mp3sx-fhg-cbr128-gaps.report.json), [decode golden](external-mp3sx-fhg-cbr128-gaps.decode.json).
- [`external-mp3sx-fhg-vbr-vbri.mp3`](external-mp3sx-fhg-vbr-vbri.mp3): MPEG audio; derived from `none` by `MP3 SX converter 1.1.0 (Linux command line build)`.
  - MP3 Surround made by Fraunhofer's MP3 SX converter 1.1.0 from the variable bit rate of Fraunhofer's encoder for stereo, with a VBRI header frame. The signals are the project's own.
  - Alongside: [manifest](external-mp3sx-fhg-vbr-vbri.expected.json), [report](external-mp3sx-fhg-vbr-vbri.report.json), [decode golden](external-mp3sx-fhg-vbr-vbri.decode.json).
- [`external-mp3sx-lame-cbr128-levels.mp3`](external-mp3sx-lame-cbr128-levels.mp3): MPEG audio; derived from `none` by `MP3 SX converter 1.1.0 (Linux command line build)`.
  - MP3 Surround made by Fraunhofer's MP3 SX converter 1.1.0 from LAME's constant 128 kbit/s of noise whose six source channels change level and fall silent, with an Info header frame whose element switches channels off. The signals are the project's own.
  - Alongside: [manifest](external-mp3sx-lame-cbr128-levels.expected.json), [report](external-mp3sx-lame-cbr128-levels.report.json), [decode golden](external-mp3sx-lame-cbr128-levels.decode.json).
- [`external-mp3sx-lame-cbr192-info-gaps.mp3`](external-mp3sx-lame-cbr192-info-gaps.mp3): MPEG audio; derived from `none` by `MP3 SX converter 1.1.0 (Linux command line build)`.
  - MP3 Surround made by Fraunhofer's MP3 SX converter 1.1.0 from LAME's constant 192 kbit/s of noise and tones with silence at the start and in the middle. The signals are the project's own.
  - Alongside: [manifest](external-mp3sx-lame-cbr192-info-gaps.expected.json), [report](external-mp3sx-lame-cbr192-info-gaps.report.json), [decode golden](external-mp3sx-lame-cbr192-info-gaps.decode.json).
- [`external-mp3sx-lame-v2-xing.mp3`](external-mp3sx-lame-v2-xing.mp3): MPEG audio; derived from `none` by `MP3 SX converter 1.1.0 (Linux command line build)`.
  - MP3 Surround made by Fraunhofer's MP3 SX converter 1.1.0 from LAME's -V 2 of noise and tones, with a Xing header frame. The signals are the project's own.
  - Alongside: [manifest](external-mp3sx-lame-v2-xing.expected.json), [report](external-mp3sx-lame-v2-xing.report.json), [decode golden](external-mp3sx-lame-v2-xing.decode.json).
