# Fixtures in `mpeg-audio/stats`

Written by `scripts/fixtures/make_fixture_readmes.py`; do not edit it. A new fixture needs a `description` in its manifest, and this file is regenerated (`python3 scripts/fixtures/make_fixture_readmes.py`).

MPEG audio.

Scripts of `scripts/fixtures` that write this folder (docs/development.md): `make_stats_fixtures.py`.

- Fixtures: 9.
- With a manifest: 9, of which without a description: 0.
- Without a manifest: 0.

Parent folder: [`mpeg-audio`](../README.md).

Back to the [index of the folders](../../README.md).

## Origin not recorded (9)

- [`free-format-statistics.mp3`](free-format-statistics.mp3): MPEG audio; origin not recorded.
  - Forty free-format frames of 500 bytes plus padding at 44100 Hz: the distribution has one bitrate, free, and the average comes from the frame lengths. ffmpeg does not read free format, so mpg123 counts the frames.
  - Alongside: [manifest](free-format-statistics.expected.json), [report](free-format-statistics.report.json), [decode golden](free-format-statistics.decode.json).
- [`gapless-exceeds-stream.mp3`](gapless-exceeds-stream.mp3): MPEG audio; origin not recorded.
  - A LAME tag whose delay and padding, 2000 and 3000 samples, are more than the 3456 samples of the stream's three frames. Decoders that trim by them output nothing, so mpg123 counts the frames without trimming.
  - Alongside: [manifest](gapless-exceeds-stream.expected.json), [report](gapless-exceeds-stream.report.json), [decode golden](gapless-exceeds-stream.decode.json).
- [`sample-rate-change-statistics.mp3`](sample-rate-change-statistics.mp3): MPEG audio; origin not recorded.
  - Twenty frames at 44100 Hz, then twenty at 48000 Hz in the same region: the duration adds both, and the reservoir starts again with the new stream.
  - Alongside: [manifest](sample-rate-change-statistics.expected.json), [report](sample-rate-change-statistics.report.json), [decode golden](sample-rate-change-statistics.decode.json).
- [`split-by-tag.mp3`](split-by-tag.mp3): MPEG audio; origin not recorded.
  - A Xing stream with an ID3v2.4 tag embedded after its fifth frame, which the SEEK frame of a leading tag points to: each region has its own statistics, and the header's counts cover the frames of both. ffmpeg stops at the embedded tag, so libmad counts the frames.
  - Alongside: [manifest](split-by-tag.expected.json), [report](split-by-tag.report.json), [decode golden](split-by-tag.decode.json).
- [`vbr-seconds.mp3`](vbr-seconds.mp3): MPEG audio; origin not recorded.
  - Three seconds of VBR audio after a Xing header and LAME tag, so the bitrate and reservoir series have a value for each second, and the gapless sample count leaves out LAME's delay and padding.
  - Alongside: [manifest](vbr-seconds.expected.json), [report](vbr-seconds.report.json), [decode golden](vbr-seconds.decode.json).
- [`vbri-claims-more.mp3`](vbri-claims-more.mp3): MPEG audio; origin not recorded.
  - A VBRI header written for a longer file: its frame and byte counts exceed the stream even counting its own frame.
  - Alongside: [manifest](vbri-claims-more.expected.json), [report](vbri-claims-more.report.json), [decode golden](vbri-claims-more.decode.json).
- [`xing-claims-fewer.mp3`](xing-claims-fewer.mp3): MPEG audio; origin not recorded.
  - A Xing header written for 40 frames before 60, as when frames are appended to a finished file without a header of their own.
  - Alongside: [manifest](xing-claims-fewer.expected.json), [report](xing-claims-fewer.report.json), [decode golden](xing-claims-fewer.decode.json).
- [`xing-claims-more.mp3`](xing-claims-more.mp3): MPEG audio; origin not recorded.
  - A Xing header and LAME tag written for 50 frames before a file that holds 40, as when a file is cut at a frame boundary: the frame and byte counts disagree with the stream.
  - Alongside: [manifest](xing-claims-more.expected.json), [report](xing-claims-more.report.json), [decode golden](xing-claims-more.decode.json).
- [`xing-counts-own-frame.mp3`](xing-counts-own-frame.mp3): MPEG audio; origin not recorded.
  - A Xing header without a LAME tag whose frame count includes its own frame, as the Xing and Helix encoders count; that is consistent with the stream.
  - Alongside: [manifest](xing-counts-own-frame.expected.json), [report](xing-counts-own-frame.report.json), [decode golden](xing-counts-own-frame.decode.json).
