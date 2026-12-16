# Fixtures in `fuzz`

Written by `scripts/fixtures/make_fixture_readmes.py`; do not edit it. A new fixture needs a `description` in its manifest, and this file is regenerated (`python3 scripts/fixtures/make_fixture_readmes.py`).

Inputs the fuzzer (`tests/Encspect.Fuzz`) once failed on, kept as regression inputs of `FuzzRegressionTests`; the name starts with the format. Covers several formats and has no manifests.

- Fixtures: 96.
- With a manifest: 0, of which without a description: 0.
- Without a manifest: 96.

Back to the [index of the folders](../README.md).

## Files without a manifest (96)

- [`aac-eld-sbr-border-beyond-slots.bin`](aac-eld-sbr-border-beyond-slots.bin): Raw bytes; no manifest.
- [`aac-ps-border-past-the-last-slot.bin`](aac-ps-border-past-the-last-slot.bin): Raw bytes; no manifest.
- [`aac-ps-fine-to-coarse-iid-without-envelopes.bin`](aac-ps-fine-to-coarse-iid-without-envelopes.bin): Raw bytes; no manifest.
- [`aac-sbr-element-width-changes.bin`](aac-sbr-element-width-changes.bin): Raw bytes; no manifest.
- [`aac-sbr-varvar-borders-outside-the-frame.bin`](aac-sbr-varvar-borders-outside-the-frame.bin): Raw bytes; no manifest.
- [`aac-usac-preroll-config-in-a-replayed-skeleton.bin`](aac-usac-preroll-config-in-a-replayed-skeleton.bin): Raw bytes; no manifest.
- [`aac-usac-preroll-unit-breaks-after-an-element.bin`](aac-usac-preroll-unit-breaks-after-an-element.bin): Raw bytes; no manifest.
- [`ac3-blocks-past-frame-end.bin`](ac3-blocks-past-frame-end.bin): Raw bytes; no manifest.
- [`ac3-crc1-in-a-frame-in-pieces.bin`](ac3-crc1-in-a-frame-in-pieces.bin): Raw bytes; no manifest.
- [`ac3-mantissa-finding-extent-2.bin`](ac3-mantissa-finding-extent-2.bin): Raw bytes; no manifest.
- [`ac3-mantissa-finding-with-no-coupled-channel.bin`](ac3-mantissa-finding-with-no-coupled-channel.bin): Raw bytes; no manifest.
- [`ac3-overrun-after-first-exponent.bin`](ac3-overrun-after-first-exponent.bin): Raw bytes; no manifest.
- [`ac3-overrun-after-first-exponent-2.bin`](ac3-overrun-after-first-exponent-2.bin): Raw bytes; no manifest.
- [`aiff-sample-rate-below-one.bin`](aiff-sample-rate-below-one.bin): Raw bytes; no manifest.
- [`asf-ac3-mantissa-finding-in-a-fragmented-frame.bin`](asf-ac3-mantissa-finding-in-a-fragmented-frame.bin): Raw bytes; no manifest.
- [`asf-encrypted-object-record-cut-by-the-object.bin`](asf-encrypted-object-record-cut-by-the-object.bin): Raw bytes; no manifest.
- [`dts-asset-descriptor-past-a-cut-substream.bin`](dts-asset-descriptor-past-a-cut-substream.bin): Raw bytes; no manifest.
- [`dts-component-past-the-end-of-its-asset.bin`](dts-component-past-the-end-of-its-asset.bin): Raw bytes; no manifest.
- [`dts-core-component-shorter-than-its-header.bin`](dts-core-component-shorter-than-its-header.bin): Raw bytes; no manifest.
- [`dts-core-component-without-sync-in-cut-substream.bin`](dts-core-component-without-sync-in-cut-substream.bin): Raw bytes; no manifest.
- [`dts-lbr-component-cut-to-a-byte.bin`](dts-lbr-component-cut-to-a-byte.bin): Raw bytes; no manifest.
- [`dts-matroska-stripped-frames-back-to-back.bin`](dts-matroska-stripped-frames-back-to-back.bin): Raw bytes; no manifest.
- [`dts-x96-component-past-a-one-byte-asset.bin`](dts-x96-component-past-a-one-byte-asset.bin): Raw bytes; no manifest.
- [`dts-xxch-channel-set-header-size-of-one.bin`](dts-xxch-channel-set-header-size-of-one.bin): Raw bytes; no manifest.
- [`dts-xxch-component-header-size-too-small.bin`](dts-xxch-component-header-size-too-small.bin): Raw bytes; no manifest.
- [`eac3-blocks-past-frame-end.bin`](eac3-blocks-past-frame-end.bin): Raw bytes; no manifest.
- [`eac3-crc-of-overrun-frame.bin`](eac3-crc-of-overrun-frame.bin): Raw bytes; no manifest.
- [`eac3-mix-data-overrun.bin`](eac3-mix-data-overrun.bin): Raw bytes; no manifest.
- [`eac3-mix-data-overrun-2.bin`](eac3-mix-data-overrun-2.bin): Raw bytes; no manifest.
- [`eac3-mix-data-overrun-3.bin`](eac3-mix-data-overrun-3.bin): Raw bytes; no manifest.
- [`eac3-reduced-rate-after-block-start-info.bin`](eac3-reduced-rate-after-block-start-info.bin): Raw bytes; no manifest.
- [`eac3-spectral-extension-band-structure-of-earlier-frame.bin`](eac3-spectral-extension-band-structure-of-earlier-frame.bin): Raw bytes; no manifest.
- [`flac-findings-on-unlisted-metadata-blocks.bin`](flac-findings-on-unlisted-metadata-blocks.bin): Raw bytes; no manifest.
- [`matroska-ac3-crc-past-the-pieces-of-a-stripped-frame.bin`](matroska-ac3-crc-past-the-pieces-of-a-stripped-frame.bin): Raw bytes; no manifest.
- [`matroska-crc-element-cut-at-the-end-of-the-file.bin`](matroska-crc-element-cut-at-the-end-of-the-file.bin): Raw bytes; no manifest.
- [`matroska-crc-element-cut-by-its-parent.bin`](matroska-crc-element-cut-by-its-parent.bin): Raw bytes; no manifest.
- [`matroska-five-byte-id-in-block-group.bin`](matroska-five-byte-id-in-block-group.bin): Raw bytes; no manifest.
- [`matroska-live-unknown-element-before-tag-shaped-frame-bytes.bin`](matroska-live-unknown-element-before-tag-shaped-frame-bytes.bin): Raw bytes; no manifest.
- [`matroska-mp3-writer-claim-of-a-stripped-track.bin`](matroska-mp3-writer-claim-of-a-stripped-track.bin): Raw bytes; no manifest.
- [`matroska-opus-head-after-the-frames.bin`](matroska-opus-head-after-the-frames.bin): Raw bytes; no manifest.
- [`matroska-opus-packets-with-stripped-header-bytes.bin`](matroska-opus-packets-with-stripped-header-bytes.bin): Raw bytes; no manifest.
- [`matroska-segment-crc-with-a-size-past-the-end-of-the-file.bin`](matroska-segment-crc-with-a-size-past-the-end-of-the-file.bin): Raw bytes; no manifest.
- [`matroska-tta-track-channels-2-pow-26.bin`](matroska-tta-track-channels-2-pow-26.bin): Raw bytes; no manifest.
- [`matroska-tta-track-channels-2-pow-31-minus-1.bin`](matroska-tta-track-channels-2-pow-31-minus-1.bin): Raw bytes; no manifest.
- [`matroska-unknown-size-cluster-with-long-size.bin`](matroska-unknown-size-cluster-with-long-size.bin): Raw bytes; no manifest.
- [`matroska-zlib-codec-private-that-is-no-zlib-data.bin`](matroska-zlib-codec-private-that-is-no-zlib-data.bin): Raw bytes; no manifest.
- [`matroska-zlib-frame-that-is-no-zlib-data.bin`](matroska-zlib-frame-that-is-no-zlib-data.bin): Raw bytes; no manifest.
- [`monkeys-audio-start-bit-past-frame-end.bin`](monkeys-audio-start-bit-past-frame-end.bin): Raw bytes; no manifest.
- [`mp4-aac-pce-without-channels.bin`](mp4-aac-pce-without-channels.bin): Raw bytes; no manifest.
- [`mp4-aac-trailing-bytes-outside-tree.bin`](mp4-aac-trailing-bytes-outside-tree.bin): Raw bytes; no manifest.
- [`mp4-chnl-all-omitted-channels.bin`](mp4-chnl-all-omitted-channels.bin): Raw bytes; no manifest.
- [`mp4-constant-size-count-past-file.bin`](mp4-constant-size-count-past-file.bin): Raw bytes; no manifest.
- [`mp4-empty-item-name.bin`](mp4-empty-item-name.bin): Raw bytes; no manifest.
- [`mp4-empty-sample-before-track.bin`](mp4-empty-sample-before-track.bin): Raw bytes; no manifest.
- [`mp4-empty-sample-outside-track.bin`](mp4-empty-sample-outside-track.bin): Raw bytes; no manifest.
- [`mp4-large-size-header-cut.bin`](mp4-large-size-header-cut.bin): Raw bytes; no manifest.
- [`mp4-mpeg-audio-stream-change-at-a-stretch-end.bin`](mp4-mpeg-audio-stream-change-at-a-stretch-end.bin): Raw bytes; no manifest.
- [`mp4-no-ftyp-seek-into-data.bin`](mp4-no-ftyp-seek-into-data.bin): Raw bytes; no manifest.
- [`mp4-opus-header-from-another-codecs-box.bin`](mp4-opus-header-from-another-codecs-box.bin): Raw bytes; no manifest.
- [`mp4-opus-writer-across-a-sample-gap.bin`](mp4-opus-writer-across-a-sample-gap.bin): Raw bytes; no manifest.
- [`mp4-seek-into-container.bin`](mp4-seek-into-container.bin): Raw bytes; no manifest.
- [`mp4-tags-after-declared-end.bin`](mp4-tags-after-declared-end.bin): Raw bytes; no manifest.
- [`musepack-sv4-frame-count-outside-header.bin`](musepack-sv4-frame-count-outside-header.bin): Raw bytes; no manifest.
- [`musepack-sv7-field-past-cut-word.bin`](musepack-sv7-field-past-cut-word.bin): Raw bytes; no manifest.
- [`musepack-sv7-overlapping-id3v2.bin`](musepack-sv7-overlapping-id3v2.bin): Raw bytes; no manifest.
- [`opus-extreme-frames.bin`](opus-extreme-frames.bin): Raw bytes; no manifest.
- [`opus-hybrid-redundancy-overrun.bin`](opus-hybrid-redundancy-overrun.bin): Raw bytes; no manifest.
- [`opus-packets-out-of-file-order.bin`](opus-packets-out-of-file-order.bin): Raw bytes; no manifest.
- [`opus-random-frames-51.bin`](opus-random-frames-51.bin): Raw bytes; no manifest.
- [`opus-random-frames-every-config.bin`](opus-random-frames-every-config.bin): Raw bytes; no manifest.
- [`truehd-cut-unit-after-damage.bin`](truehd-cut-unit-after-damage.bin): Raw bytes; no manifest.
- [`truehd-fields-of-a-read-that-overran.bin`](truehd-fields-of-a-read-that-overran.bin): Raw bytes; no manifest.
- [`truehd-lossless-checks-of-a-stream-that-adds-a-substream.bin`](truehd-lossless-checks-of-a-stream-that-adds-a-substream.bin): Raw bytes; no manifest.
- [`truehd-lossless-checks-of-a-stream-whose-first-unit-is-not-readable.bin`](truehd-lossless-checks-of-a-stream-whose-first-unit-is-not-readable.bin): Raw bytes; no manifest.
- [`truehd-search-for-a-sync-word-behind-the-unit.bin`](truehd-search-for-a-sync-word-behind-the-unit.bin): Raw bytes; no manifest.
- [`truehd-substream-count-above-four.bin`](truehd-substream-count-above-four.bin): Raw bytes; no manifest.
- [`usac-empty-access-unit.bin`](usac-empty-access-unit.bin): Raw bytes; no manifest.
- [`usac-preroll-position-node.bin`](usac-preroll-position-node.bin): Raw bytes; no manifest.
- [`vorbis-partitions-without-books-255-channels.bin`](vorbis-partitions-without-books-255-channels.bin): Raw bytes; no manifest.
- [`vorbis-residue-book-without-dimensions.bin`](vorbis-residue-book-without-dimensions.bin): Raw bytes; no manifest.
- [`vorbis-setup-codebooks-at-the-entry-bound.bin`](vorbis-setup-codebooks-at-the-entry-bound.bin): Raw bytes; no manifest.
- [`vorbis-setup-codebooks-one-past-the-entry-bound.bin`](vorbis-setup-codebooks-one-past-the-entry-bound.bin): Raw bytes; no manifest.
- [`vorbis-setup-codebooks-past-the-entry-bound.bin`](vorbis-setup-codebooks-past-the-entry-bound.bin): Raw bytes; no manifest.
- [`vorbis-setup-lookup-values-at-the-bound.bin`](vorbis-setup-lookup-values-at-the-bound.bin): Raw bytes; no manifest.
- [`vorbis-setup-lookup-values-one-past-the-bound.bin`](vorbis-setup-lookup-values-one-past-the-bound.bin): Raw bytes; no manifest.
- [`vorbis-setup-states-millions-of-entries-chained.bin`](vorbis-setup-states-millions-of-entries-chained.bin): Raw bytes; no manifest.
- [`vorbis-two-mappings-different-muxes.bin`](vorbis-two-mappings-different-muxes.bin): Raw bytes; no manifest.
- [`wavpack-id3v2-seek-tag-between-blocks.bin`](wavpack-id3v2-seek-tag-between-blocks.bin): Raw bytes; no manifest.
- [`wavpack-riff-format-chunk-shorter-than-its-fields.bin`](wavpack-riff-format-chunk-shorter-than-its-fields.bin): Raw bytes; no manifest.
- [`wavpack-riff-format-chunk-size-wraps.bin`](wavpack-riff-format-chunk-size-wraps.bin): Raw bytes; no manifest.
- [`wma-noise-levels-past-the-block.bin`](wma-noise-levels-past-the-block.bin): Raw bytes; no manifest.
- [`wma-noise-levels-past-the-block-2.bin`](wma-noise-levels-past-the-block-2.bin): Raw bytes; no manifest.
- [`wma-pro-channel-subframes-of-an-empty-tile-header.bin`](wma-pro-channel-subframes-of-an-empty-tile-header.bin): Raw bytes; no manifest.
- [`wma-standard-empty-field-in-empty-segment.bin`](wma-standard-empty-field-in-empty-segment.bin): Raw bytes; no manifest.
- [`wma-standard-empty-field-past-parts.bin`](wma-standard-empty-field-past-parts.bin): Raw bytes; no manifest.
- [`wma-superframe-shorter-than-its-header-fields.bin`](wma-superframe-shorter-than-its-header-fields.bin): Raw bytes; no manifest.
