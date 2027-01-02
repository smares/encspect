# Fixtures in `dts/dcadec`

Written by `scripts/fixtures/make_fixture_readmes.py`; do not edit it. A new fixture needs a `description` in its manifest, and this file is regenerated (`python3 scripts/fixtures/make_fixture_readmes.py`).

DTS and DTS-HD files.

Scripts of `scripts/fixtures` that write this folder (docs/development.md): `import_dcadec_dts_fixtures.py`.

- Fixtures: 9.
- With a manifest: 9, of which without a description: 0.
- Without a manifest: 0.

Parent folder: [`dts`](../README.md).

Back to the [index of the folders](../../README.md).

## Written by an encoder (9)

- [`external-dcadec-xll-51-16-192-768-0.dtshd`](external-dcadec-xll-51-16-192-768-0.dtshd): DTS-HD; encoder-written (name prefix), tool not recorded in the manifest.
  - 5.1 at 192 kHz and 16 bits, two frequency bands, beside a 768 kbps core: xll_51_16_192_768_0.dtshd of the dcadec project's test samples, released in public domain (github.com/foo86/dcadec-samples, commit 8665d5718888f2b9192516f86014cc3642ed653a).
  - Alongside: [manifest](external-dcadec-xll-51-16-192-768-0.expected.json), [report](external-dcadec-xll-51-16-192-768-0.report.json).
- [`external-dcadec-xll-51-16-192-768-1.dtshd`](external-dcadec-xll-51-16-192-768-1.dtshd): DTS-HD; encoder-written (name prefix), tool not recorded in the manifest.
  - 5.1 at 192 kHz and 16 bits, two frequency bands and two channel sets with an embedded downmix, beside a 768 kbps core: xll_51_16_192_768_1.dtshd of the dcadec project's test samples, released in public domain (github.com/foo86/dcadec-samples, commit 8665d5718888f2b9192516f86014cc3642ed653a).
  - Alongside: [manifest](external-dcadec-xll-51-16-192-768-1.expected.json), [report](external-dcadec-xll-51-16-192-768-1.report.json).
- [`external-dcadec-xll-51-24-48-768.dtshd`](external-dcadec-xll-51-24-48-768.dtshd): DTS-HD; encoder-written (name prefix), tool not recorded in the manifest.
  - 5.1 at 48 kHz and 24 bits beside a 768 kbps core: xll_51_24_48_768.dtshd of the dcadec project's test samples, released in public domain (github.com/foo86/dcadec-samples, commit 8665d5718888f2b9192516f86014cc3642ed653a).
  - Alongside: [manifest](external-dcadec-xll-51-24-48-768.expected.json), [report](external-dcadec-xll-51-24-48-768.report.json).
- [`external-dcadec-xll-51-24-48-none.dtshd`](external-dcadec-xll-51-24-48-none.dtshd): DTS-HD; encoder-written (name prefix), tool not recorded in the manifest.
  - 5.1 noise at 48 kHz and 24 bits without a core: xll_51_24_48_none.dtshd of the dcadec project's test samples, released in public domain (github.com/foo86/dcadec-samples, commit 8665d5718888f2b9192516f86014cc3642ed653a).
  - Alongside: [manifest](external-dcadec-xll-51-24-48-none.expected.json), [report](external-dcadec-xll-51-24-48-none.report.json).
- [`external-dcadec-xll-71-24-48-768-0.dtshd`](external-dcadec-xll-71-24-48-768-0.dtshd): DTS-HD; encoder-written (name prefix), tool not recorded in the manifest.
  - 7.1 at 48 kHz and 24 bits beside a 768 kbps core, loud enough that the scaled core passes 24 bits: xll_71_24_48_768_0.dtshd of the dcadec project's test samples, released in public domain (github.com/foo86/dcadec-samples, commit 8665d5718888f2b9192516f86014cc3642ed653a).
  - Alongside: [manifest](external-dcadec-xll-71-24-48-768-0.expected.json), [report](external-dcadec-xll-71-24-48-768-0.report.json).
- [`external-dcadec-xll-71-24-48-768-1.dtshd`](external-dcadec-xll-71-24-48-768-1.dtshd): DTS-HD; encoder-written (name prefix), tool not recorded in the manifest.
  - 7.1 at 48 kHz and 24 bits in three channel sets with embedded downmixes, one of them with negative scales, beside a 768 kbps core: xll_71_24_48_768_1.dtshd of the dcadec project's test samples, released in public domain (github.com/foo86/dcadec-samples, commit 8665d5718888f2b9192516f86014cc3642ed653a).
  - Alongside: [manifest](external-dcadec-xll-71-24-48-768-1.expected.json), [report](external-dcadec-xll-71-24-48-768-1.report.json).
- [`external-dcadec-xll-71-24-96-768.dtshd`](external-dcadec-xll-71-24-96-768.dtshd): DTS-HD; encoder-written (name prefix), tool not recorded in the manifest.
  - 7.1 at 96 kHz and 24 bits beside a 768 kbps core, loud enough that the scaled core passes 24 bits: xll_71_24_96_768.dtshd of the dcadec project's test samples, released in public domain (github.com/foo86/dcadec-samples, commit 8665d5718888f2b9192516f86014cc3642ed653a).
  - Alongside: [manifest](external-dcadec-xll-71-24-96-768.expected.json), [report](external-dcadec-xll-71-24-96-768.report.json).
- [`external-dcadec-xll-x96-51-24-96-1509.dtshd`](external-dcadec-xll-x96-51-24-96-1509.dtshd): DTS-HD; encoder-written (name prefix), tool not recorded in the manifest.
  - 5.1 at 96 kHz and 24 bits coded against a 1509 kbps core with X96: xll_x96_51_24_96_1509.dtshd of the dcadec project's test samples, released in public domain (github.com/foo86/dcadec-samples, commit 8665d5718888f2b9192516f86014cc3642ed653a).
  - Alongside: [manifest](external-dcadec-xll-x96-51-24-96-1509.expected.json), [report](external-dcadec-xll-x96-51-24-96-1509.report.json).
- [`external-dcadec-xll-xch-61-24-48-768.dtshd`](external-dcadec-xll-xch-61-24-48-768.dtshd): DTS-HD; encoder-written (name prefix), tool not recorded in the manifest.
  - 6.1 at 48 kHz and 24 bits beside a 768 kbps core with XCh: xll_xch_61_24_48_768.dtshd of the dcadec project's test samples, released in public domain (github.com/foo86/dcadec-samples, commit 8665d5718888f2b9192516f86014cc3642ed653a).
  - Alongside: [manifest](external-dcadec-xll-xch-61-24-48-768.expected.json), [report](external-dcadec-xll-xch-61-24-48-768.report.json).
