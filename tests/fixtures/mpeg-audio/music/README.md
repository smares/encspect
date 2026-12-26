# Fixtures in `mpeg-audio/music`

Written by `scripts/fixtures/make_fixture_readmes.py`; do not edit it. A new fixture needs a `description` in its manifest, and this file is regenerated (`python3 scripts/fixtures/make_fixture_readmes.py`).

MPEG audio.

Scripts of `scripts/fixtures` that write this folder (docs/development.md): `make_extension_fixtures.py`, `make_mpeg_fixtures.py`, `make_layer2_fixtures.py`, `make_layer3_fixtures.py`, `make_layer3_derived_fixtures.py`, `make_mp3pro_fixtures.py`, `mp3pro_elements.py`, `import_mp3pro_encodes.py`, `make_mp3_surround_fixtures.py`, `import_mp3hd_encodes.py`, `make_plusv_fixtures.py`, `plusv_blocks.py`, `make_vbr_fixtures.py`, `make_stats_fixtures.py`, `make_emphasis_fixtures.py`, `make_external_mpeg_fixtures.py`, `make_dcc_studio_fixtures.py`.

- Fixtures: 1.
- With a manifest: 1, of which without a description: 0.
- Without a manifest: 0.

Parent folder: [`mpeg-audio`](../README.md).

Back to the [index of the folders](../../README.md).

## Written by an encoder (1)

- [`external-lame-magic-flute-v4.mp3`](external-lame-magic-flute-v4.mp3): MPEG audio; encoder: `lame --quiet -V 4 -m j`.
  - lame --quiet -V 4 -m j on Mozart's Magic Flute overture (400.8 s, 16-bit PCM from the 24-bit FLAC that Musopen released into the public domain), 48000 Hz, 2 channels.
  - Alongside: [manifest](external-lame-magic-flute-v4.expected.json), [report](external-lame-magic-flute-v4.report.json), [decode golden](external-lame-magic-flute-v4.decode.json), [measurements](external-lame-magic-flute-v4.measure.json).
