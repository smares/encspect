# APEv1 and APEv2 tags

- APEv1 and APEv2.
- Found through the footer at the end of the file or just before another trailing tag. An APEv2 tag can also be found through its header at the start of the file or directly after a leading tag; APEv1 has no header.
- Full confidence needs:
  - a header and footer that agree in everything but the is-header flag;
  - a footer that does not claim to be missing;
  - items that end exactly at the footer;
  - text items in UTF-8.
- An APEv2 tag whose header puts `TAG` at 128 bytes before the end of the file wins over a supposed ID3v1 tag there. [How tags are found](README.md#the-apev2-and-id3v1-collision) explains this collision.
- Musepack SV8 chapters hold APEv2 items, which go to this parser.
- Item limit, so that a tag of millions of items (11 bytes each at the least) cannot grow the report:
  - every item is checked;
  - the first 1,024 become nodes at once;
  - the later ones are listed in blocks of 1,024 when read (as the Vorbis comment parser lists its comments), from a 12-byte record and the item's bytes (the fixed part, the key and a text value of up to 4,096 bytes) kept in a store of at most 4 MiB. The report outlives the file and the tag parser has no handle on it to read the bytes again, so they must be kept; a binary value is not kept, only its size;
  - an item that does not fit the budget, or whose text value is longer than 4,096 bytes, is checked and counted but not listed, in one Info finding, `ape.items-limited`, which points at the Items node and says how many. It is made whenever items are not listed, also where the item loop stops at an item that does not fit or the declared count is too high.
- The findings about items (`ape.duplicate-key`, `ape.key-forbidden`, `ape.item-flags-unknown`, `ape.item-type-reserved`, `ape.text-not-utf8`, `ape.v1-flags`, `ape.v1-not-ascii`, `ape.v1-zero-byte`) are one per kind with a count. They point at the first case and name its key and, for several, the other cases it saw first (up to three in all) as others; for an item that is not listed they point at the Items node.
- Repeated keys are looked for against the keys of the first 1,024 items, so two later items that repeat each other's key are not reported.
- At most 16 `Encoder` items become claims, wherever they are; an item that is not listed gives a claim that points at the Items node.
- A text item with the key `Encoder` (in any case: FFmpeg writes `encoder`, with its Lavf version) is a claim of the writer role, which the format parsers resolve apart from the encoder. No source at hand lists an APEv2 key for the encoder (the key list could not be checked), so the item is given to neither role and goes to the writer, unless the text is a libavcodec encoder ID (`Lavc…`), which names the encoder in any field (ffmpeg's muxer version `Lavf…` stays the writer). The software that writes the tag fills it in, so a claim has low confidence. An empty item is none.

## Stated gain and loudness

The items below are listed in each audio stream's Stated block ([cli.md](../cli.md#stated-gain-and-loudness)); a tag around or beside the audio is marked as the file's. The keys and their forms follow the [ReplayGain 2.0 specification](https://wiki.hydrogenaud.io/index.php?title=ReplayGain_2.0_specification) and the common practice of taggers:

- `REPLAYGAIN_TRACK_GAIN` and `_ALBUM_GAIN`, the key in any case: a number with an optional `dB`, such as `-6.50 dB`, listed as Gain with the reference 89 dB SPL (ReplayGain 1.0; 2.0 words it as -18 LUFS).
- `REPLAYGAIN_TRACK_PEAK` and `_ALBUM_PEAK`: a fraction of full scale, listed in dBFS; 0 has no level and is not listed.
- `REPLAYGAIN_REFERENCE_LOUDNESS`: the reference level of the gains of the same tag, itself not listed.
- A value that is none of these, a negative peak included, is the finding `ape.replaygain-invalid`.
- **MP3Gain's items** (`MP3GAIN_MINMAX`, `MP3GAIN_ALBUM_MINMAX`, `MP3GAIN_UNDO`) are not stated gain: they record the range of the frames' global gain and a change MP3Gain already made to the audio, which lets it undo the change.
