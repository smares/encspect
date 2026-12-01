# Fixtures in `aac/apple`

Written by `scripts/fixtures/make_fixture_readmes.py`; do not edit it. A new fixture needs a `description` in its manifest, and this file is regenerated (`python3 scripts/fixtures/make_fixture_readmes.py`).

Files written by Apple's AAC encoder (`afconvert`) on macOS runners, with their `.provenance.json` records.

Scripts of `scripts/fixtures` that write this folder (docs/development.md): `import_macos_aac_fixtures.py`.

- Fixtures: 31.
- With a manifest: 0, of which without a description: 0.
- Without a manifest: 31.

Parent folder: [`aac`](../README.md).

Back to the [index of the folders](../../README.md).

## Files without a manifest (31)

- [`apple-he-adts-cbr-st44.aac`](apple-he-adts-cbr-st44.aac): AAC; encoder: afconvert (Apple AudioToolbox).
  - afconvert -v -f adts -d aach -s 0 -b 64000 pcm/st44h.wav encoded/he-adts-cbr-st44.aac on 1.0 s of the tones signal of wma_signals.py.
  - Alongside: [decode golden](apple-he-adts-cbr-st44.decode.json), [provenance](apple-he-adts-cbr-st44.provenance.json).
- [`apple-he-m4a-cbr-mono22.m4a`](apple-he-m4a-cbr-mono22.m4a): MP4; encoder: afconvert (Apple AudioToolbox).
  - afconvert -v -f m4af -d aach -s 0 -b 16000 pcm/mono22.wav encoded/he-m4a-cbr-mono22.m4a on 0.5 s of the tones signal of wma_signals.py.
  - Alongside: [decode golden](apple-he-m4a-cbr-mono22.decode.json), [provenance](apple-he-m4a-cbr-mono22.provenance.json).
- [`apple-he-m4a-cbr-st44-32.m4a`](apple-he-m4a-cbr-st44-32.m4a): MP4; encoder: afconvert (Apple AudioToolbox).
  - afconvert -v -f m4af -d aach -s 0 -b 32000 pcm/st44h.wav encoded/he-m4a-cbr-st44-32.m4a on 1.0 s of the tones signal of wma_signals.py.
  - Alongside: [decode golden](apple-he-m4a-cbr-st44-32.decode.json), [provenance](apple-he-m4a-cbr-st44-32.provenance.json).
- [`apple-intel-he-m4a-cbr-mono22.m4a`](apple-intel-he-m4a-cbr-mono22.m4a): MP4; encoder: afconvert (Apple AudioToolbox).
  - afconvert -v -f m4af -d aach -s 0 -b 16000 pcm/mono22.wav encoded/he-m4a-cbr-mono22.m4a on 0.5 s of the tones signal of wma_signals.py.
  - Alongside: [decode golden](apple-intel-he-m4a-cbr-mono22.decode.json), [provenance](apple-intel-he-m4a-cbr-mono22.provenance.json).
- [`apple-intel-he-m4a-cbr-st44.m4a`](apple-intel-he-m4a-cbr-st44.m4a): MP4; encoder: afconvert (Apple AudioToolbox).
  - afconvert -v -f m4af -d aach -s 0 -b 64000 pcm/st44h.wav encoded/he-m4a-cbr-st44.m4a on 1.0 s of the tones signal of wma_signals.py.
  - Alongside: [decode golden](apple-intel-he-m4a-cbr-st44.decode.json), [provenance](apple-intel-he-m4a-cbr-st44.provenance.json).
- [`apple-intel-he-m4a-cbr-st44-32.m4a`](apple-intel-he-m4a-cbr-st44-32.m4a): MP4; encoder: afconvert (Apple AudioToolbox).
  - afconvert -v -f m4af -d aach -s 0 -b 32000 pcm/st44h.wav encoded/he-m4a-cbr-st44-32.m4a on 1.0 s of the tones signal of wma_signals.py.
  - Alongside: [decode golden](apple-intel-he-m4a-cbr-st44-32.decode.json), [provenance](apple-intel-he-m4a-cbr-st44-32.provenance.json).
- [`apple-intel-lc-adts-cbr-st44.aac`](apple-intel-lc-adts-cbr-st44.aac): AAC; encoder: afconvert (Apple AudioToolbox).
  - afconvert -v -f adts -d aac -s 0 -b 128000 pcm/st44.wav encoded/lc-adts-cbr-st44.aac on 0.5 s of the tones signal of wma_signals.py.
  - Alongside: [decode golden](apple-intel-lc-adts-cbr-st44.decode.json), [provenance](apple-intel-lc-adts-cbr-st44.provenance.json).
- [`apple-intel-lc-m4a-cbr-mono44.m4a`](apple-intel-lc-m4a-cbr-mono44.m4a): MP4; encoder: afconvert (Apple AudioToolbox).
  - afconvert -v -f m4af -d aac -s 0 -b 64000 pcm/mono44.wav encoded/lc-m4a-cbr-mono44.m4a on 0.5 s of the tones signal of wma_signals.py.
  - Alongside: [decode golden](apple-intel-lc-m4a-cbr-mono44.decode.json), [provenance](apple-intel-lc-m4a-cbr-mono44.provenance.json).
- [`apple-intel-passthru-adts-from-fdkaac-m4a.aac`](apple-intel-passthru-adts-from-fdkaac-m4a.aac): AAC; encoder: afconvert (Apple AudioToolbox).
  - afconvert -v -f adts -d 0 foreign/fdkaac-m4a.m4a encoded/passthru-adts-from-fdkaac-m4a.aac: the packets of tests/fixtures/aac/fdkaac-lc.m4a copied (-d 0), not encoded.
  - Alongside: [decode golden](apple-intel-passthru-adts-from-fdkaac-m4a.decode.json), [provenance](apple-intel-passthru-adts-from-fdkaac-m4a.provenance.json).
- [`apple-intel-passthru-m4a-from-faac-m4a.m4a`](apple-intel-passthru-m4a-from-faac-m4a.m4a): MP4; encoder: afconvert (Apple AudioToolbox).
  - afconvert -v -f m4af -d 0 foreign/faac-m4a.m4a encoded/passthru-m4a-from-faac-m4a.m4a: the packets of tests/fixtures/aac/faac-1.40.m4a copied (-d 0), not encoded.
  - Alongside: [decode golden](apple-intel-passthru-m4a-from-faac-m4a.decode.json), [provenance](apple-intel-passthru-m4a-from-faac-m4a.provenance.json).
- [`apple-intel-passthru-m4a-from-fdkaac-he-adts.m4a`](apple-intel-passthru-m4a-from-fdkaac-he-adts.m4a): MP4; encoder: afconvert (Apple AudioToolbox).
  - afconvert -v -f m4af -d 0 foreign/fdkaac-he-adts.aac encoded/passthru-m4a-from-fdkaac-he-adts.m4a: the packets of tests/fixtures/aac/fdkaac-he-adts.aac copied (-d 0), not encoded.
  - Alongside: [decode golden](apple-intel-passthru-m4a-from-fdkaac-he-adts.decode.json), [provenance](apple-intel-passthru-m4a-from-fdkaac-he-adts.provenance.json).
- [`apple-intel-passthru-m4a-from-fdkaac-m4a.m4a`](apple-intel-passthru-m4a-from-fdkaac-m4a.m4a): MP4; encoder: afconvert (Apple AudioToolbox).
  - afconvert -v -f m4af -d 0 foreign/fdkaac-m4a.m4a encoded/passthru-m4a-from-fdkaac-m4a.m4a: the packets of tests/fixtures/aac/fdkaac-lc.m4a copied (-d 0), not encoded.
  - Alongside: [decode golden](apple-intel-passthru-m4a-from-fdkaac-m4a.decode.json), [provenance](apple-intel-passthru-m4a-from-fdkaac-m4a.provenance.json).
- [`apple-intel-passthru-m4a-from-ffmpeg-adts.m4a`](apple-intel-passthru-m4a-from-ffmpeg-adts.m4a): MP4; encoder: afconvert (Apple AudioToolbox).
  - afconvert -v -f m4af -d 0 foreign/ffmpeg-adts.aac encoded/passthru-m4a-from-ffmpeg-adts.m4a: the packets of tests/fixtures/aac/ffmpeg-adts.aac copied (-d 0), not encoded.
  - Alongside: [decode golden](apple-intel-passthru-m4a-from-ffmpeg-adts.decode.json), [provenance](apple-intel-passthru-m4a-from-ffmpeg-adts.provenance.json).
- [`apple-lc-3gp-cbr-st44.3gp`](apple-lc-3gp-cbr-st44.3gp): 3GP; encoder: afconvert (Apple AudioToolbox).
  - afconvert -v -f 3gpp -d aac -s 0 -b 128000 pcm/st44.wav encoded/lc-3gp-cbr-st44.3gp on 0.5 s of the tones signal of wma_signals.py.
  - Alongside: [provenance](apple-lc-3gp-cbr-st44.provenance.json).
- [`apple-lc-m4a-cbr-mono44.m4a`](apple-lc-m4a-cbr-mono44.m4a): MP4; encoder: afconvert (Apple AudioToolbox).
  - afconvert -v -f m4af -d aac -s 0 -b 64000 pcm/mono44.wav encoded/lc-m4a-cbr-mono44.m4a on 0.5 s of the tones signal of wma_signals.py.
  - Alongside: [decode golden](apple-lc-m4a-cbr-mono44.decode.json), [provenance](apple-lc-m4a-cbr-mono44.provenance.json).
- [`apple-lc-m4a-cbr-six48-lout.m4a`](apple-lc-m4a-cbr-six48-lout.m4a): MP4; encoder: afconvert (Apple AudioToolbox).
  - afconvert -v -f m4af -d aac -s 0 -b 384000 -l MPEG_5_1_D pcm/six48.wav encoded/lc-m4a-cbr-six48-lout.m4a on 0.5 s of the tones signal of wma_signals.py.
  - Alongside: [decode golden](apple-lc-m4a-cbr-six48-lout.decode.json), [provenance](apple-lc-m4a-cbr-six48-lout.provenance.json).
- [`apple-lc-m4a-cbr-st44-64.m4a`](apple-lc-m4a-cbr-st44-64.m4a): MP4; encoder: afconvert (Apple AudioToolbox).
  - afconvert -v -f m4af -d aac -s 0 -b 64000 pcm/st44.wav encoded/lc-m4a-cbr-st44-64.m4a on 0.5 s of the tones signal of wma_signals.py.
  - Alongside: [decode golden](apple-lc-m4a-cbr-st44-64.decode.json), [provenance](apple-lc-m4a-cbr-st44-64.provenance.json).
- [`apple-lc-m4a-condensed-st44.m4a`](apple-lc-m4a-condensed-st44.m4a): MP4; encoder: afconvert (Apple AudioToolbox).
  - afconvert -v -f m4af -d aac -s 0 -b 128000 --condensed-framing 16 pcm/st44.wav encoded/lc-m4a-condensed-st44.m4a on 0.5 s of the tones signal of wma_signals.py.
  - Alongside: [decode golden](apple-lc-m4a-condensed-st44.decode.json), [provenance](apple-lc-m4a-condensed-st44.provenance.json).
- [`apple-lc-m4a-music-st44.m4a`](apple-lc-m4a-music-st44.m4a): MP4; encoder: afconvert (Apple AudioToolbox).
  - afconvert -v -f m4af -d aac -s 0 -b 128000 --soundcheck-generate --media-kind Music pcm/st44.wav encoded/lc-m4a-music-st44.m4a on 0.5 s of the tones signal of wma_signals.py.
  - Alongside: [decode golden](apple-lc-m4a-music-st44.decode.json), [provenance](apple-lc-m4a-music-st44.provenance.json).
- [`apple-lc-m4a-soundcheck-st44.m4a`](apple-lc-m4a-soundcheck-st44.m4a): MP4; encoder: afconvert (Apple AudioToolbox).
  - afconvert -v -f m4af -d aac -s 0 -b 128000 --soundcheck-generate pcm/st44.wav encoded/lc-m4a-soundcheck-st44.m4a on 0.5 s of the tones signal of wma_signals.py.
  - Alongside: [decode golden](apple-lc-m4a-soundcheck-st44.decode.json), [provenance](apple-lc-m4a-soundcheck-st44.provenance.json).
- [`apple-lc-m4a-vbr-q64-st44.m4a`](apple-lc-m4a-vbr-q64-st44.m4a): MP4; encoder: afconvert (Apple AudioToolbox).
  - afconvert -v -f m4af -d aac -s 3 -u vbrq 64 pcm/st44.wav encoded/lc-m4a-vbr-q64-st44.m4a on 0.5 s of the tones signal of wma_signals.py.
  - Alongside: [decode golden](apple-lc-m4a-vbr-q64-st44.decode.json), [provenance](apple-lc-m4a-vbr-q64-st44.provenance.json).
- [`apple-lc-m4b-cbr-st44.m4b`](apple-lc-m4b-cbr-st44.m4b): MP4; encoder: afconvert (Apple AudioToolbox).
  - afconvert -v -f m4bf -d aac -s 0 -b 128000 --soundcheck-generate --media-kind Audiobook pcm/st44.wav encoded/lc-m4b-cbr-st44.m4b on 0.5 s of the tones signal of wma_signals.py.
  - Alongside: [provenance](apple-lc-m4b-cbr-st44.provenance.json).
- [`apple-passthru-adts-from-fdkaac-m4a.aac`](apple-passthru-adts-from-fdkaac-m4a.aac): AAC; encoder: afconvert (Apple AudioToolbox).
  - afconvert -v -f adts -d 0 foreign/fdkaac-m4a.m4a encoded/passthru-adts-from-fdkaac-m4a.aac: the packets of tests/fixtures/aac/fdkaac-lc.m4a copied (-d 0), not encoded.
  - Alongside: [decode golden](apple-passthru-adts-from-fdkaac-m4a.decode.json), [provenance](apple-passthru-adts-from-fdkaac-m4a.provenance.json).
- [`apple-passthru-adts-from-ffmpeg-adts.aac`](apple-passthru-adts-from-ffmpeg-adts.aac): AAC; encoder: afconvert (Apple AudioToolbox).
  - afconvert -v -f adts -d 0 foreign/ffmpeg-adts.aac encoded/passthru-adts-from-ffmpeg-adts.aac: the packets of tests/fixtures/aac/ffmpeg-adts.aac copied (-d 0), not encoded.
  - Alongside: [decode golden](apple-passthru-adts-from-ffmpeg-adts.decode.json), [provenance](apple-passthru-adts-from-ffmpeg-adts.provenance.json).
- [`apple-passthru-m4a-from-faac-m4a.m4a`](apple-passthru-m4a-from-faac-m4a.m4a): MP4; encoder: afconvert (Apple AudioToolbox).
  - afconvert -v -f m4af -d 0 foreign/faac-m4a.m4a encoded/passthru-m4a-from-faac-m4a.m4a: the packets of tests/fixtures/aac/faac-1.40.m4a copied (-d 0), not encoded.
  - Alongside: [decode golden](apple-passthru-m4a-from-faac-m4a.decode.json), [provenance](apple-passthru-m4a-from-faac-m4a.provenance.json).
- [`apple-passthru-m4a-from-fdkaac-he-adts.m4a`](apple-passthru-m4a-from-fdkaac-he-adts.m4a): MP4; encoder: afconvert (Apple AudioToolbox).
  - afconvert -v -f m4af -d 0 foreign/fdkaac-he-adts.aac encoded/passthru-m4a-from-fdkaac-he-adts.m4a: the packets of tests/fixtures/aac/fdkaac-he-adts.aac copied (-d 0), not encoded.
  - Alongside: [decode golden](apple-passthru-m4a-from-fdkaac-he-adts.decode.json), [provenance](apple-passthru-m4a-from-fdkaac-he-adts.provenance.json).
- [`apple-passthru-m4a-from-fdkaac-m4a.m4a`](apple-passthru-m4a-from-fdkaac-m4a.m4a): MP4; encoder: afconvert (Apple AudioToolbox).
  - afconvert -v -f m4af -d 0 foreign/fdkaac-m4a.m4a encoded/passthru-m4a-from-fdkaac-m4a.m4a: the packets of tests/fixtures/aac/fdkaac-lc.m4a copied (-d 0), not encoded.
  - Alongside: [decode golden](apple-passthru-m4a-from-fdkaac-m4a.decode.json), [provenance](apple-passthru-m4a-from-fdkaac-m4a.provenance.json).
- [`apple-passthru-m4a-from-ffmpeg-adts.m4a`](apple-passthru-m4a-from-ffmpeg-adts.m4a): MP4; encoder: afconvert (Apple AudioToolbox).
  - afconvert -v -f m4af -d 0 foreign/ffmpeg-adts.aac encoded/passthru-m4a-from-ffmpeg-adts.m4a: the packets of tests/fixtures/aac/ffmpeg-adts.aac copied (-d 0), not encoded.
  - Alongside: [decode golden](apple-passthru-m4a-from-ffmpeg-adts.decode.json), [provenance](apple-passthru-m4a-from-ffmpeg-adts.provenance.json).
- [`apple-win-lc-m4a-q127-cbr128-tones.m4a`](apple-win-lc-m4a-q127-cbr128-tones.m4a): MP4; encoder: afconvert (Apple AudioToolbox).
  - afconvert -v -f m4af -d aac -s 0 -b 128000 -q 127 pcm/win-tones.wav encoded/win-lc-m4a-q127-cbr128-tones.m4a on 8 s of the tones signal of window_signals.py.
  - Alongside: [decode golden](apple-win-lc-m4a-q127-cbr128-tones.decode.json), [provenance](apple-win-lc-m4a-q127-cbr128-tones.provenance.json).
- [`apple-win-lc-m4a-q127-cbr64-clicks.m4a`](apple-win-lc-m4a-q127-cbr64-clicks.m4a): MP4; encoder: afconvert (Apple AudioToolbox).
  - afconvert -v -f m4af -d aac -s 0 -b 64000 -q 127 pcm/win-clicks.wav encoded/win-lc-m4a-q127-cbr64-clicks.m4a on 8 s of the clicks signal of window_signals.py.
  - Alongside: [decode golden](apple-win-lc-m4a-q127-cbr64-clicks.decode.json), [provenance](apple-win-lc-m4a-q127-cbr64-clicks.provenance.json).
- [`apple-win-lc-m4a-q127-cbr64-pluck.m4a`](apple-win-lc-m4a-q127-cbr64-pluck.m4a): MP4; encoder: afconvert (Apple AudioToolbox).
  - afconvert -v -f m4af -d aac -s 0 -b 64000 -q 127 pcm/win-pluck.wav encoded/win-lc-m4a-q127-cbr64-pluck.m4a on 8 s of the pluck signal of window_signals.py.
  - Alongside: [decode golden](apple-win-lc-m4a-q127-cbr64-pluck.decode.json), [provenance](apple-win-lc-m4a-q127-cbr64-pluck.provenance.json).
