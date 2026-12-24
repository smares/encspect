# Vorbis comments

- The comment format that Speex, Vorbis, Opus and FLAC share: a vendor string and a list of `NAME=value` comments.
- The codec parsers hand their comment packets to this parser: [Speex](../formats/speex.md), [Vorbis](../formats/vorbis.md) and [Opus](../formats/opus.md).
- The vendor string is how those codecs' encoders are named (a claim of the encoder role), unless it is ffmpeg's muxer version ("Lavf60.16.100"), which names the writer.
- An `ENCODER` field is a claim of the writer role: section 5.2.2 of the Vorbis I specification lists no such field, and RFC 7845 section 5.2 has Opus applications use it "to identify themselves". ffmpeg's libavcodec encoder ID in it ("Lavc60.31.102 libvorbis") names the encoder.
- Findings of one kind (not UTF-8, no `=`, an invalid field name) are reported once per tag with a count, pointing at the first case; a tag is never rejected for them.
- A tag of more than 1,024 comments keeps 12 bytes for each and builds the nodes of its comments in blocks when they are read, so a packet of millions of empty comments costs memory in proportion to its bytes.
- At most 16 `ENCODER` fields become claims.

## Stated gain and loudness

- `REPLAYGAIN_TRACK_GAIN`, `_ALBUM_GAIN`, `_TRACK_PEAK` and `_ALBUM_PEAK`, the key in any case ([cli.md](../cli.md#stated-gain-and-loudness)); what the values mean is in [APEv2](ape.md#stated-gain-and-loudness), which holds them the same way.
- `REPLAYGAIN_REFERENCE_LOUDNESS` (an extension; `metaflac` writes `89.0 dB`, values in dB SPL or LUFS) is the reference level of the gains of the same tag.
- A value that is no gain, peak or reference level is the finding `vorbis-comment.replaygain-invalid`.
- The R128 comments are read for Opus only ([Opus](../formats/opus.md#stated-gain-and-loudness)).

## Not covered

- The comment's content is not interpreted beyond the field names that name an encoder, a writer or a ReplayGain value; picture and chapter fields are shown as text.
