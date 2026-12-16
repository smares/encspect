# Fixtures in `mpeg-audio/emphasis`

Written by `scripts/fixtures/make_fixture_readmes.py`; do not edit it. A new fixture needs a `description` in its manifest, and this file is regenerated (`python3 scripts/fixtures/make_fixture_readmes.py`).

MPEG audio.

Scripts of `scripts/fixtures` that write this folder (docs/development.md): `make_emphasis_fixtures.py`.

- Fixtures: 13.
- With a manifest: 13, of which without a description: 0.
- Without a manifest: 0.

Parent folder: [`mpeg-audio`](../README.md).

Back to the [index of the folders](../../README.md).

## Derived from other files (3)

- [`derived-lame-cbr128-no-info-5015.mp3`](derived-lame-cbr128-no-info-5015.mp3): MPEG audio; derived from `external-lame-cbr128-no-info.mp3`. Not an encoder's output: the source file with the emphasis field of every frame's header changed.
  - LAME 3.100 Layer III joint stereo at 44,100 Hz (the music signal of external-lame-cbr128-no-info) with the emphasis field of every frame set to 50/15 us.
  - Alongside: [manifest](derived-lame-cbr128-no-info-5015.expected.json).
- [`derived-lame-mpeg25-mono-j17.mp3`](derived-lame-mpeg25-mono-j17.mp3): MPEG audio; derived from `external-lame-mpeg25-mono.mp3`. Not an encoder's output: the source file with the emphasis field of every frame's header changed.
  - LAME Layer III mono at 8,000 Hz (MPEG-2.5, external-lame-mpeg25-mono) with the emphasis field of every frame set to CCITT J.17.
  - Alongside: [manifest](derived-lame-mpeg25-mono-j17.expected.json), [report](derived-lame-mpeg25-mono-j17.report.json), [decode golden](derived-lame-mpeg25-mono-j17.decode.json).
- [`derived-twolame-192-stereo-5015.mp2`](derived-twolame-192-stereo-5015.mp2): MPEG audio Layer II; derived from `external-twolame-192-stereo.mp2`. Not an encoder's output: the source file with the emphasis field of every frame's header changed.
  - TwoLAME Layer II stereo at 48,000 Hz (the music signal of external-twolame-192-stereo) with the emphasis field of every frame set to 50/15 us.
  - Alongside: [manifest](derived-twolame-192-stereo-5015.expected.json), [report](derived-twolame-192-stereo-5015.report.json), [decode golden](derived-twolame-192-stereo-5015.decode.json).

## Origin not recorded (10)

- [`layer1-steps-16k-5015.mp1`](layer1-steps-16k-5015.mp1): MPEG audio Layer I; origin not recorded.
  - MPEG-2 Layer I mono at 16,000 Hz and 64 kbps: 8 steady tones in turn, 6 frames each, at (subband + 1) * rate / 64 for every fourth subband from 1 (Layer I samples of one subband all equal), with the emphasis field of every header set to 50/15 us. The streams of the set differ in that field only, so the decoder's output for the others is the de-emphasized output of the one with none.
  - Alongside: [manifest](layer1-steps-16k-5015.expected.json), [report](layer1-steps-16k-5015.report.json), [decode golden](layer1-steps-16k-5015.decode.json).
- [`layer1-steps-16k-j17.mp1`](layer1-steps-16k-j17.mp1): MPEG audio Layer I; origin not recorded.
  - MPEG-2 Layer I mono at 16,000 Hz and 64 kbps: 8 steady tones in turn, 6 frames each, at (subband + 1) * rate / 64 for every fourth subband from 1 (Layer I samples of one subband all equal), with the emphasis field of every header set to CCITT J.17. The streams of the set differ in that field only, so the decoder's output for the others is the de-emphasized output of the one with none.
  - Alongside: [manifest](layer1-steps-16k-j17.expected.json), [report](layer1-steps-16k-j17.report.json), [decode golden](layer1-steps-16k-j17.decode.json).
- [`layer1-steps-16k-none.mp1`](layer1-steps-16k-none.mp1): MPEG audio Layer I; origin not recorded.
  - MPEG-2 Layer I mono at 16,000 Hz and 64 kbps: 8 steady tones in turn, 6 frames each, at (subband + 1) * rate / 64 for every fourth subband from 1 (Layer I samples of one subband all equal), with the emphasis field of every header set to none. The streams of the set differ in that field only, so the decoder's output for the others is the de-emphasized output of the one with none.
  - Alongside: [manifest](layer1-steps-16k-none.expected.json), [report](layer1-steps-16k-none.report.json), [decode golden](layer1-steps-16k-none.decode.json).
- [`layer1-steps-32k-stereo-5015.mp1`](layer1-steps-32k-stereo-5015.mp1): MPEG audio Layer I; origin not recorded.
  - MPEG-1 Layer I stereo at 32,000 Hz and 128 kbps: 8 steady tones in turn, 6 frames each, at (subband + 1) * rate / 64 for every fourth subband from 1 (Layer I samples of one subband all equal), with the emphasis field of every header set to 50/15 us. The streams of the set differ in that field only, so the decoder's output for the others is the de-emphasized output of the one with none.
  - Alongside: [manifest](layer1-steps-32k-stereo-5015.expected.json), [report](layer1-steps-32k-stereo-5015.report.json), [decode golden](layer1-steps-32k-stereo-5015.decode.json).
- [`layer1-steps-32k-stereo-none.mp1`](layer1-steps-32k-stereo-none.mp1): MPEG audio Layer I; origin not recorded.
  - MPEG-1 Layer I stereo at 32,000 Hz and 128 kbps: 8 steady tones in turn, 6 frames each, at (subband + 1) * rate / 64 for every fourth subband from 1 (Layer I samples of one subband all equal), with the emphasis field of every header set to none. The streams of the set differ in that field only, so the decoder's output for the others is the de-emphasized output of the one with none.
  - Alongside: [manifest](layer1-steps-32k-stereo-none.expected.json), [report](layer1-steps-32k-stereo-none.report.json), [decode golden](layer1-steps-32k-stereo-none.decode.json).
- [`layer1-steps-44k-5015.mp1`](layer1-steps-44k-5015.mp1): MPEG audio Layer I; origin not recorded.
  - MPEG-1 Layer I mono at 44,100 Hz and 96 kbps: 8 steady tones in turn, 6 frames each, at (subband + 1) * rate / 64 for every fourth subband from 1 (Layer I samples of one subband all equal), with the emphasis field of every header set to 50/15 us. The streams of the set differ in that field only, so the decoder's output for the others is the de-emphasized output of the one with none.
  - Alongside: [manifest](layer1-steps-44k-5015.expected.json), [report](layer1-steps-44k-5015.report.json), [decode golden](layer1-steps-44k-5015.decode.json).
- [`layer1-steps-44k-changes.mp1`](layer1-steps-44k-changes.mp1): MPEG audio Layer I; origin not recorded.
  - MPEG-1 Layer I mono at 44,100 Hz and 96 kbps: 8 steady tones in turn, 6 frames each, with the emphasis field changing every 5 frames through none, 50/15 us, CCITT J.17 and the reserved value, so the changes fall inside tones. The decoder's filter starts from rest at each change.
  - Alongside: [manifest](layer1-steps-44k-changes.expected.json), [report](layer1-steps-44k-changes.report.json), [decode golden](layer1-steps-44k-changes.decode.json).
- [`layer1-steps-44k-j17.mp1`](layer1-steps-44k-j17.mp1): MPEG audio Layer I; origin not recorded.
  - MPEG-1 Layer I mono at 44,100 Hz and 96 kbps: 8 steady tones in turn, 6 frames each, at (subband + 1) * rate / 64 for every fourth subband from 1 (Layer I samples of one subband all equal), with the emphasis field of every header set to CCITT J.17. The streams of the set differ in that field only, so the decoder's output for the others is the de-emphasized output of the one with none.
  - Alongside: [manifest](layer1-steps-44k-j17.expected.json), [report](layer1-steps-44k-j17.report.json), [decode golden](layer1-steps-44k-j17.decode.json).
- [`layer1-steps-44k-none.mp1`](layer1-steps-44k-none.mp1): MPEG audio Layer I; origin not recorded.
  - MPEG-1 Layer I mono at 44,100 Hz and 96 kbps: 8 steady tones in turn, 6 frames each, at (subband + 1) * rate / 64 for every fourth subband from 1 (Layer I samples of one subband all equal), with the emphasis field of every header set to none. The streams of the set differ in that field only, so the decoder's output for the others is the de-emphasized output of the one with none.
  - Alongside: [manifest](layer1-steps-44k-none.expected.json), [report](layer1-steps-44k-none.report.json), [decode golden](layer1-steps-44k-none.decode.json).
- [`layer1-steps-44k-reserved.mp1`](layer1-steps-44k-reserved.mp1): MPEG audio Layer I; origin not recorded.
  - MPEG-1 Layer I mono at 44,100 Hz and 96 kbps: 8 steady tones in turn, 6 frames each, at (subband + 1) * rate / 64 for every fourth subband from 1 (Layer I samples of one subband all equal), with the emphasis field of every header set to the reserved value. The streams of the set differ in that field only, so the decoder's output for the others is the de-emphasized output of the one with none.
  - Alongside: [manifest](layer1-steps-44k-reserved.expected.json), [report](layer1-steps-44k-reserved.report.json), [decode golden](layer1-steps-44k-reserved.decode.json).

## Other files

JSON files that belong to no fixture of this folder:

- [`derived-lame-cbr128-joint-5015.decode.json`](derived-lame-cbr128-joint-5015.decode.json)
- [`derived-lame-cbr128-joint-5015.report.json`](derived-lame-cbr128-joint-5015.report.json)
