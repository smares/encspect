# MP4

MP4, M4A, M4B, 3GP and QuickTime files.

## What is read

Box by box:

- every box's header;
- top-level boxes of a type the parser does not know at all, which are skipped by their size as ISO/IEC 14496-12 4.2 has it and shown as unread boxes:
  - a box counts when its type is four printable characters, its size is not 0 and fits the data, and it ends exactly at the end of the data or a box of a top-level type follows it (directly or after more such boxes, 64 in a row at most);
  - a box of a known type out of place (a `trak`, `ilst` or `senc` at the top level) is not skipped: it ends the run of boxes, and the bytes from it on are trailing data, as before;
  - a box of size 0 and bytes after the last box stay trailing data, so a tag, whose first four bytes read as a size past the data, is never taken for a box;
- the movie, track and media headers;
- sample descriptions, with their esds box and QuickTime's sound descriptions;
- the sample tables, edit lists, roll groups and movie fragments;
- iTunes metadata with every data type, iTunSMPB, Encoding Params, an ID32 box's ID3v2 tag, Nero's chapters and Nero's `tags` box;
- QuickTime's user data text atoms (the © atoms of `udta`), in a user data tag: see "QuickTime user data text";
- QuickTime's chan atom (Core Audio's layout tags, channel bitmap and channel labels) and the ISO chnl box;
- protection: the sinf box of a protected sample entry (frma, schm, schi with tenc), pssh, senc, saiz and saio boxes, the `seig` sample group, and the entries and boxes of iTunes protection and Audible (see "Protected tracks").

**The boxes in detail:**

- **Headers:** the 32-bit size, the 64-bit size after a size of 1, size 0 to the end of its parent, a uuid box's user type, and a full box's version and flags. The file's boxes sit under one MP4 node; bytes after the last box are trailing data.
- **The run of top-level boxes** ends at the first type ISO/IEC 14496-12 does not place at the top level, which is also the end `DeclaredEnd` gives.
  - A trailing ID3v1, APEv1 or APEv2 tag after the boxes is the file's; a `TAG` inside the last box is the container's (a near miss).
  - A last box of size 0 declares no end.
- **Movie and track:** ftyp and styp; moov, mvhd, trak, tkhd, edts and elst, mdia, mdhd (with its packed language), hdlr (QuickTime's component type and Pascal string name too), minf, smhd, dinf and dref. The gmhd box of QuickTime's text track is a container whose children, gmin and text, are shown as unread boxes.
- **Sample tables:** stbl with stsd and its sample entries, stts, ctts, stsc, stsz, stz2, stco, co64, stss, sgpd (roll and pre-roll distances) and sbgp. They are read a block at a time into arrays of the entries the box holds, never more, whatever count it declares.
- **Sample entries:** the audio sample entry with esds and its ES_Descriptor, DecoderConfigDescriptor (object type, bitrates) and DecoderSpecificInfo, and btrt.
  - QuickTime's sound sample descriptions of version 1 and 2, with their wave box, are read where the file is QuickTime's (without ftyp, or with the brand `qt  `) or the stsd box is of version 0 (QuickTime File Format, "Sound sample descriptions" for version 1; MediaInfo's File_Mpeg4_Elements.cpp reads version 2).
  - ISO/IEC 14496-12's own version 1 keeps version 0's layout.
- **Fragments:** mvex, mehd, trex, moof, mfhd, traf, tfhd, tfdt, trun, sidx, mfra, tfra and mfro.
- **Metadata boxes:** udta with QuickTime's international text atoms, meta (a full box, or QuickTime's plain container), keys, ilst, ID32, Nero's chpl and Nero's tags box, and the loudness box `ludt` with `tlou` and `alou`.

**Metadata:**

- **The tag:** an item list is a tag of the container, a Tag node named "iTunes Metadata"; under an `mdta` handler it is "QuickTime Metadata", and its items are named by their keys.
- **Items** are named for what they are ("Title", "Track Number"); a freeform item ("----") by its name atom.
- **Data types:** each data atom's value is typed by its well-known type: UTF-8, UTF-16, S/JIS, signed and unsigned integers of every width, floats, point, rectangle, images. The implicit type of track and disc numbers and of the ID3v1 genre is decoded.
- **iTunSMPB:** its hexadecimal words are read into the encoder delay, padding and samples, each a node at its characters.
- **Encoding Params:** read into its pairs of key and value: vers, acbf (Core Audio's bitrate control modes CBR, ABR, constrained VBR and VBR), brat, cdcv.
- **ID32:** its ID3v2 tag goes to the ID3v2 tag parser through `ParseTag`, so its TSSE frame reaches the codec as a claim.

**Stated gain and loudness** ([stated-gain.md](../design/stated-gain.md)); each value is a claim of the file, listed per stream and not checked:

- **`ludt`** (ISO/IEC 23003-4 Table I.3 names the boxes and refers them to ISO/IEC 14496-12, which was not read): `tlou` for the track and `alou` for the album, version 0 (one entry) or 1, loudness info type 0. Each entry's EQ set, downmix and DRC set, sample and true peak and measurements are nodes, coded as ISO/IEC 23003-4 codes those of MPEG-D's `loudnessInfo()`; the peaks and every measurement but the mixing level, room type and short-term loudness are entries. The syntax is that of mp4ff v0.47.0 (MIT); Apple's file reads with it to its last byte.
  - In a `trak`'s `udta` the entries are that track's streams'; in `moov/udta` they are the file's.
- **iTunNORM** (a freeform item, and a `COMM` frame in an `ID32` box): ten hexadecimal words as nodes, with names written out from the ones Apple's `afinfo` prints (left and right being this project's reading), and the higher of the two peak words as a peak. No gain is derived from the words.
- **ReplayGain** freeform items `replaygain_*` of the mean `com.apple.iTunes`, read as in [APEv2](../tags/ape.md#stated-gain-and-loudness); those of a track are the track's.

**Routes:**

- **AAC:** object types 0x40 and 0x66 to 0x68 go to "aac", with the DecoderSpecificInfo as the `CodecConfiguration`.
- **Bitrate mode:** whether the bitrate varies comes from Encoding Params, else from an avgBitrate of 0 (variable, ISO/IEC 14496-1 7.2.6.6.2); a nonzero avgBitrate states no mode, and the [AAC parser](aac.md#constant-or-variable-where-no-mode-is-stated) decides by the access units' sizes.
- **Where the samples node goes:** into the mdat box that holds all the track's samples, or with its ranges into the MP4 node where they span boxes.

Each audio track's samples go to its codec's parser: [AAC](aac.md), [MPEG audio](mpeg-audio.md) for MP3 in MP4, [AC-3 and E-AC-3](ac3.md), [DTS](dts.md), [Apple Lossless](alac.md), [FLAC](flac.md), [Dolby TrueHD](truehd.md), [PCM](#pcm) or [Opus](opus.md) (the `Opus` sample entry: its `dOps` box holds the identification header's fields, which are put together as the header and handed to the Opus parser as the first packet; each sample is one packet; the pre-skip is the box's, and what the track's samples hold after its one media edit is the end trimming, as the encapsulation's section 4.4 has the edit list carry it). Other codings are shown as boxes with `mp4.codec-not-analyzed`; so is an `fLaC` entry without a `dfLa` box and an `ipcm` or `fpcm` entry without a `pcmC` box, and so is the protected track of any of the three, whose samples are encrypted.

- **Units counted:** a sample counts when its first byte is in the file; one the file ends inside is handed to the codec parser with the bytes present and flagged as cut (`MappedBytes.IsCut`), so a raw AAC access unit of 1,024 samples counts them and is also reported as lost samples; a sample with no byte in the file or of 0 bytes counts nothing.
- **MPEG audio** goes to its parser as packets, whatever the number of stretches the samples lie in (a track interleaved with others has one chunk after another); the bytes of the other tracks between the stretches are no part of the stream, and a frame, the bit reservoir and the music CRC of a LAME tag run on across them ([mpeg-audio.md](mpeg-audio.md#packets-from-containers)). A sample that holds no whole frame, or the bytes of a frame in two samples, are read as the stream they make. The stream a track whose packets cannot be placed would be is still described by its sample entry and its sample tables ("frames not read: samples not in one stretch"), with `mpeg-audio.packets-not-analyzed`.
- **Playback groups:** the audio tracks of a movie play at the same time, so every stream that comes from a track has the movie's playback group ([architecture.md](../architecture.md#streams-and-series)).
- **The track's handler** is the one in its `mdia` box (ISO/IEC 14496-12 8.4.3); the handler of a `meta` box in the `trak` box is the metadata's.
- **Boxes where they do not belong** are shown and reported (`mp4.box-misplaced`): a `moov` box inside another box is not the movie, a `traf` box inside a `traf` box is a track fragment of its own whose protection evidence counts for every track, and a `moof` box inside a `moof` box is a fragment of its own. The tracks of a second `moov` box (`mp4.duplicate-box`; players read the first) are shown and not analyzed.
- **User data lists** may end in a 32-bit zero (QuickTime File Format, "User data list"); it is shown as a terminator, without a warning.

- **The Gapless node** under the trak box holds what the edit list (the first media edit's media time, the presented samples and the padding after them), the roll and pre-roll groups and iTunSMPB say, counted in the media's timescale: the sample rate for AAC LC, and the core's rate as fdkaac writes HE-AAC.
- **Start Offset** under the Gapless node, in samples (the media's timescale), as Vorbis and Opus name the position a stream starts later than its first sample: here it comes from the empty edits (media time -1, ISO/IEC 14496-12 8.6.6) at the start of the edit list, whose segment durations add up and are converted from the movie's timescale. It is the time the presentation holds before the media, so it comes before the start trimming and is not a part of it:
  - "Encoder Delay (Edit List)" is the media the first media edit skips and "Samples (Edit List)" what it presents; the Start Offset adds to neither;
  - an empty edit that is not at the start of the list gives no Start Offset;
  - the decoder writes no samples for it (no silence and no concealment), so its output starts at the first presented sample and the measurements do not change; a player that honors the edit list starts playing after that time;
  - it is not carried to the stream's start offset figure, which the report keeps for the formats whose position states it.
- **Container Duration** and **Container Samples** under a track's "Gapless" node: the media duration of the mdhd box (ISO/IEC 14496-12, 8.4.2) in seconds, and in samples at the stream's output sample rate (the timescale of an HE-AAC track is usually the core rate, so its figure is twice the mdhd duration in timescale units; nothing for a fragmented file whose mdhd states 0); the tkhd duration and the edit list are other figures.
- **Not covered:** the samples of a QuickTime text track, such as the chapter track of FAAC 3.0's `faam` (the chapters come from the Nero `chpl` box, and the track's `gmin` and `text` boxes are shown unread).

## Limits

The work and the memory the analysis takes are bounded by the file, not by what its boxes state:

- **Samples** of a valid file do not overlap, so the bytes of the samples that the sample tables and the track fragments place add up to at most the file's length. The fragments draw on that budget as they are read and each track's sample tables when the track is routed; where it runs out, the samples after that are not analyzed and a finding says so (`mp4.samples-overlap`). Chunks that share bytes, or runs that point back to the same data, reach it quickly.
- **Fragment samples** of audio tracks are kept up to 4,194,304 for the whole file, not per track (the cap counts audio samples only; `mp4.fragment-samples-limit`). Past it they are counted and never kept: their number, bytes and durations are added to the stream's samples, duration and average bitrate. Samples of no bytes are counted and not kept (`mp4.empty-samples`).
- **Nodes** of the tree are limited to 250,000 in all, the boxes' and those of their fields and entries. Boxes that start past the limit are still read, into compact records, for the tracks, samples, fragments, durations and protection evidence they describe, so a valid file is read in full however many fragments it has; they make no nodes, and the rest of their parent is shown as one "Boxes Not Shown" node with a finding (`mp4.node-limit`). A box with a hidden child skips the check for required boxes (the one missing may be among the hidden), while repeated boxes among the shown children are still found; boxes that are not shown are not checked. Findings about hidden boxes, and the codec's and tags' nodes made from them, point to the "Boxes Not Shown" node of the parent where they were hidden, and the nodes that a codec parser or a tag parser makes from them (a codec configuration, an ID32 tag) are placed under that node.
- **Long lists** (edits, channel descriptions, table entries) show their first 1,000 entries as nodes and count the rest ("More Entries").

## Findings

- loudness boxes and items: a `tlou` or `alou` whose entries end after the box (`mp4.loudness-box-truncated`), bytes after the last entry (`mp4.loudness-box-extra-data`), reserved bits, methods, reliabilities or measurement systems above 6, a room type above 2 or a mixing level above 31 (`mp4.loudness-reserved`; a reserved system's value is still listed), a version or loudness info type that is not read (`mp4.loudness-box-unread`), an iTunNORM item that is not ten hexadecimal words (`mp4.itunnorm-invalid`) and a ReplayGain item that is no number (`mp4.replaygain-invalid`);
- broken box sizes and inconsistent sample tables:
  - a box that declares more bytes than its parent holds is read up to the parent's end with a warning;
  - one whose size is smaller than its header ends the reading of its parent's boxes;
  - boxes nest at most 40 deep (a warning), so the tree stays within the nesting limit with the fields and the codec's nodes under the deepest box;
  - stts and stsz counting different samples, stsc's order and sample description indexes, and chunks that hold fewer or more samples than stsz sizes;
- samples of a sample description that codes differently from the one the track is read by (`mp4.mixed-sample-descriptions`, [Sample descriptions that differ](#sample-descriptions-that-differ));
- required boxes missing or present twice, and ftyp not first;
- edit lists with empty edits, more than one media edit, a rate other than 1, a media time below -1 or media past its end (of a fragmented file, past the larger of the sum of its mdhd duration and the durations its track runs state, with `trex` and `tfhd` defaults, and the end of its fragments' timeline, each fragment's `tfdt` plus its runs' durations, since mdhd holds the media before the fragments, often 0; a fragment with two `tfhd` boxes adds nothing);
- samples outside the file or outside mdat, samples the file ends inside (reported with the samples outside it, `mp4.sample-outside-file`), and samples that overlap;
- boxes where they do not belong (a moov inside another box, a traf in a traf, a moof in a moof) and more boxes than the limit;
- durations that disagree: mdhd's duration against the sum of stts's durations, tkhd's against the edit list or the media (ISO/IEC 14496-12 8.3.2.3);
- no moov, and moov after mdat (an info: the file does not start playing before it is read to the end);
- an edit list and iTunSMPB that disagree on the encoder delay or padding, or an iTunSMPB whose total is not the track's duration (Apple Lossless's duration leaves out the padding, which is accepted);
- a chan or chnl layout that disagrees with the codec's;
- a sample entry of FLAC that states another sample rate (`mp4.sample-rate-differs`), channel count (`mp4.channels-differ`) or bit depth (`mp4.bit-depth-differs`) than the stream, and one of Dolby TrueHD that states another sample rate or channel count, as an info: the comparison for TrueHD rests on the files of ffmpeg 6.1.1's muxer, which state the stream's own, and the rule of Dolby's binding was not read ([truehd-format.md](../design/truehd-format.md), open questions); a rate above 65,535 Hz, which the entry's 16.16 field cannot hold, is not compared;
- an AAC sample entry whose channel count differs from the stream's (`mp4.channels-differ`, as an info that cites ISO/IEC 14496-12 12.2.3: the entry's count may be ignored where the codec states its own configuration, though sensible values should be chosen). It is reported only where it says something: (1) for a plain mono stream (no SBR signaled or found, no implicit signaling left unread, so no parametric stereo can widen it; ER AAC LD and ELD streams qualify because they cannot carry parametric stereo, though the AAC parser does not read their blocks) whose entry states more channels, which Apple's ER AAC LD and ELD mono files and the AAC LC mono files of iTunes and Winamp's Fraunhofer encoder do with the template's default of 2; (2) for an AudioSampleEntryV1 (an entry of version 1 in a sample description box of version 1, outside QuickTime's layout), whose channel count ISO/IEC 14496-12 requires to be correct, in either direction and only against a count the stream establishes: the configuration's for plain AAC, 2 where parametric stereo was found in the blocks. QuickTime's sound description version 2 is not compared: the QuickTime File Format text at hand (2001) predates it, so no rule that its count must be correct was verified. Not reported: a mono stream with SBR and no parametric stereo found, including HE-AAC (`external-winamp-fhgaac-8k-mono-cbr16.m4a`, Apple's mono HE-AAC), because FDK, faad2 and ffprobe output two channels for mono HE-AAC, so the entry may be what a player gets and no count is settled; an entry of fewer channels than a stream with SBR or parametric stereo, which is the core's count that a version 0 entry may state; and an encrypted stream or one whose blocks were not read, whose count is not established. The report gives the stream's count;
- a PCM track whose samples all have one size that is not a whole number of sample frames of the entry's layout (`mp4.pcm-sample-size-differs`: ffmpeg 6.1.1 writes 24-bit `ipcm` samples in 3 bytes under a `pcmC` box of 32 bits); the samples are read as the entry says;
- an Opus specific box of a version other than 0 (`mp4.opus-version`): the encapsulation defines no other, so none of its fields is read and the track is not analyzed.
- a text item of a user data atom that states more bytes than the atom holds (`mp4.text-size-invalid`), and bytes at the end of such an atom that are too few for an item's size and language (`mp4.text-item-truncated`).

## Sample descriptions that differ

A track may hold several sample descriptions, and its chunks (stsc) or track fragments (tfhd, else trex) name the one their samples use.

- **Which is read:** the description the track is read by, the lowest-numbered one in use (for a protected track, the first protected one).
- **Alike:** another description whose samples the decoder set up for the read one reads rightly is part of the same stream, with no finding. Figures about the whole stream (bit rates, buffer sizes) do not count:
  - AC-3, E-AC-3, MPEG audio, DTS and Dolby TrueHD: the coding only, since every frame states its own setup;
  - AAC Main, LC, SSR and LTP with a channel configuration: object type, rate, channels, frame length, and SBR and parametric stereo (SBR signaled absent and not signaled differ for a core of 24 kHz or less, where the read description signals it absent); any other AAC configuration byte for byte;
  - ALAC: the cookie but for its largest frame and average bit rate;
  - FLAC: rate, channels and bits; Opus: channels, output gain and channel mapping;
  - PCM: channels, rate, sample type, size and byte order.
- **Figures for a part:** where FLAC or ALAC descriptions that samples use and that read alike state different figures about the stream (STREAMINFO; the largest frame), each holds for its own part only: `mp4.description-figures-differ` (info) says so, and the length, block and frame sizes and MD5 are not checked against the read one's (the MD5 counts as not compared, and the verification says that it is one part's). A description that no sample uses changes nothing.
- **Different:** samples of any other description are not handed to the codec. The samples after them are marked as following a gap, whatever the coding. One warning, `mp4.mixed-sample-descriptions`, names up to three of the descriptions with their sample counts and counts the rest; the track's samples node counts the analyzed ones.
- **Not done:** a stream for each description.

## QuickTime user data text

The © atoms of `udta` in `moov` and `trak` are international text (QuickTime File Format, "User data atoms"). A `udta` box that holds at least one of them is the tag: the same box node, of kind Tag, named "QuickTime User Data", so the summary, `--hide tags` and the CSV Tags column see it.

- **The tag:** `--hide tags` hides the whole box, atoms such as `WLOC` or `LOOP` included, since Apple defines all of them as user data. A tag it holds (an item list in `meta`, an ID32 box's ID3v2 tag) is listed in the summary too. The summary lists a tag once for each box that is one, so a movie's and a track's user data give the name twice, as two ID3v2 tags do.
- **Which atoms:** the ones the File Format's table lists (`©arg`, `©ark`, `©cok`, `©com`, `©cpy`, `©day`, `©dir`, `©ed1` to `©ed9`, `©fmt`, `©inf`, `©isr`, `©lab`, `©lal`, `©mak`, `©mal`, `©nak`, `©nam`, `©pdk`, `©phg`, `©prd`, `©prf`, `©prk`, `©prl`, `©req`, `©snk`, `©snm`, `©src`, `©swf`, `©swk`, `©swr`, `©wrt`); `©ART`, `©alb`, `©cmt` and `©des`, which its appendix on digital audio file formats names for the MP3 importer (it puts the ID3v1 track number in `©des`); and `©too`, which no Apple specification defines in user data and which ffmpeg's and MediaInfo's readers take as the encoding tool. Each is named for its field ("Title", "Artist", "Software", "Movie Writer" for `©wrt`, since "Writer" is the software that wrote the file).
- **Other © atoms** are shown as text items, without a field name, where their items fill the atom exactly (every size is read); otherwise they are unread boxes. Structural children of `udta` (`WLOC`, `LOOP`, `meta`, `hnti` and the like) are never read as text.
- **Items:** each atom holds one or more text items of a 16-bit size, a 16-bit language code and the text. The size is the length of the text alone, as ffmpeg and MediaInfo read it. The atom's value is its first non-empty text.
- **Language and encoding:** a code below 0x400, or 0x7FFF, is a Macintosh language code (named from the File Format's table), and its text is decoded as Macintosh Roman, as ffmpeg decodes it. Any other code is three packed ISO 639-2/T letters, and the text is UTF-16 after a byte order mark and UTF-8 otherwise; text that is not valid UTF-8 is read as Latin-1.
- **Damage:** an item whose size is beyond the atom is shown with the bytes that exist and ends the atom (`mp4.text-size-invalid`); fewer than 4 bytes at the end are shown as unused bytes (`mp4.text-item-truncated`).
- **Limits:** at most 1,000 items of an atom, and 10,000 of the whole file, are shown as nodes; the rest are counted in a "More Text Items" node. Atoms in boxes past the node budget build no item nodes at all; their items are only walked for the findings and the first text.
- **Writer:** the first text of `©swr` and `©too` is a claim about the writer (see "Encoder detection"); an item list's `©too` adds one for each text data atom.
- **MediaInfo** reads a movie's `©nam` as a version, flags and one UTF-8 text to the end of the atom, so it matches the analyzer only for an atom of one item; its other fields in `udta` are compared (title, artist, album, encoding application).
- **Not covered:** the atoms of `udta` that are not international text (`name`, `tnam`, `tagc`, `LOOP`, `WLOC` and the like) are shown as boxes and not read. Nero's `tags` box is read (next section) only where it holds Nero's boxes.

## Nero's tags box

Nero's software writes its tags twice: as iTunes metadata (`ilst` in `moov/udta/meta`) and in a `tags` box of its own in `moov/udta`. No specification is known; the layout is read from the bytes of the 19 committed files that hold the box, with neroAacTag's own listings (`-list-meta`, `-list-covers`, `-list-chapters`) as the cross-check for its four. Nothing of Nero's code is read; what the files do not show is left out.

- **Who writes it:** neroAacEnc 1.0.0.2, 1.0.7.0 and 1.1.34.2 (the `tool` field only), 1.3.3.0 (`cdec` and `tool`), Nero Burning ROM's encoder (ndaudio 1.7.27.0: twelve fields, most empty) and neroAacTag 1.5.4.0 (the four `external-neroaactag-*` files). neroAacEnc 1.5.3.0 and 1.5.4.0 write none.

- **The tag:** a `tags` box whose first box is `meta`, `cvrx` or `tseg` is the tag "Nero Tags", of kind Tag, so the summary, `--hide tags` and the CSV Tags column see it; any other `tags` box stays an unread box.
- **Fields** (`meta` in the box, and in a segment): a 32-bit count, then for each field a flags byte, a 16-bit key length and the key, a 16-bit value type (1: text) and a 32-bit value length with the value, UTF-8 in the files seen. A field is named as the iTunes item of the same meaning (Title, Artist, Album, Album Artist, Composer, Genre, Year, Comment, Encoding Tool for `tool`) or by its key (`cdec`, `iTunSMPB`, `track`, which holds the chapter's number, a name given with `-meta-user`). The flags byte is 0x00 in every `iTunSMPB` and `tool` field and in `cdec` of neroAacEnc 1.3.3.0, 0x80 in every other field; what it selects is not known.
- **Covers** (`cvrx`): two 32-bit values (0 and 1 in the cover seen, meaning unknown), the kind of cover as text ("front cover"), a 16-bit type (0) and a 32-bit length, then the image. The box states no image type; the analyzer names JPEG, PNG and BMP by their first bytes.
- **Segments** (`tseg`): a `tshd` header with the segment's number from 0 and, in the file with chapters, a field list with the chapter's `title` and `track`. A file without chapters has one segment and no fields in it.
- **Text:** the unicode file holds UTF-8 Cyrillic and Japanese letters in the box and in the iTunes items, though neroAacTag's listing prints question marks for them and shows the German letters in the console's code page.
- **Chapter starts:** in the four files the `chpl` start of each chapter is neroAacTag's listed start plus the encoder delay of iTunSMPB (2,624 samples: 59.5 ms), which `NeroTagsTests` holds.
- **Compared:** only text items of one data atom, with trailing NULs cut, against the item or freeform item of the same meaning; a segment's title against the chapter of the same number in the first `chpl` box (as far as its 255 bytes go); each cover against the `covr` image of the same position (a cut cover keeps its position and is not compared); a field with no item of its meaning, such as `composer` in Nero Burning ROM's files, against the freeform item of its name. They are Warnings, as `mp4.gapless-disagree` and `mp4.channel-layout-differs` are, the MP4 parser's findings for two copies of one fact that disagree.
- **Findings:** a field of the box whose text differs from the iTunes item of the same meaning (`mp4.nero-field-differs`; `cdec`, `iTunSMPB`, a user field and `tool` against the freeform or `©too` item of the same name), a segment's title that differs from the `chpl` chapter of the same number (`mp4.nero-chapter-differs`), a cover whose bytes differ from the iTunes `covr` image (`mp4.nero-cover-differs`); a value, or a cover's image, that states more bytes than its box holds (`mp4.nero-field-size-invalid`; a cut value or image is not compared, so no `-differs` finding follows it), and a field count that is not the number of fields (`mp4.nero-field-count-invalid`).
- **Not covered:** what the unknown values and the flags byte mean; other value types than text; fields no file shows (neroAacTag has more options than the four files use); the second and later covers' layout (one cover is seen).
- **Cross-check:** `NeroTagsTests` holds the parsed fields, covers and chapters to the listings in the provenance records, and the finding cases to patched copies of the files. ffprobe, MediaInfo and MP4Box show the same fields and chapters from the iTunes metadata and `chpl` (their first chapter at 0.059 s, as `chpl` states it); none of them reads the tags box, and its only fields that the iTunes metadata lacks are the chapters' `track` numbers (checked by hand with ffprobe 6.1.1, MediaInfo and MP4Box; not recorded in the manifests).

## Protected tracks

A protected track is reported on its stream (`StreamInfo.Protection`: the scheme, whether the samples are encrypted and the DRM systems the file names), in the JSON as `isProtected` and `protection`, in the CSV and in the GUI. Nothing is decrypted, and no key or license is read or fetched.

- **Sample entries:** `enca` and `encv` (and the other `enc*` entries) are read as the original format that their `sinf` box names in `frma`, so an `enca` entry of AAC, AC-3, E-AC-3, DTS or MPEG audio is routed to that codec. `drms` and `drmi` (the entries of iTunes purchases) and `aavd` (Audible) are protected whatever they contain; `aavd` has the layout of `mp4a`, as GStreamer's `qtdemux` reads it.
- **sinf:** the original format (`frma`), the scheme (`schm`: type, version and URI) and the scheme's data (`schi`). A protected entry without `sinf`, `frma` or `schm` is a finding (`mp4.protected-entry-no-sinf`, `-no-frma`, `-no-schm`); without `frma` the coding is unknown and the samples are not analyzed.
- **Common Encryption** (ISO/IEC 23001-7): the schemes `cenc`, `cens`, `cbc1` and `cbcs`, named from the MP4 registration authority's list; `tenc` (default IsProtected, per-sample IV size, KID, the crypt and skip blocks of version 1, a constant IV) with findings for an IV size that is not 0, 8 or 16 (`mp4.tenc-iv-size`) and a protected track with no usable constant IV (`mp4.tenc-constant-iv`), as GPAC and FFmpeg check them; `pssh` (versions 0 and 1, the system ID named from DASH-IF's registry, the key IDs and the data size); `senc` (flags and the number of samples), `saiz`, `saio` and `seig` sample groups. A `cenc`-family scheme without `tenc` is a finding (`mp4.protected-entry-no-tenc`).
- **Sample entries of a track:** the descriptions the track's samples use decide: `stsc` for the chunks the chunk offset box has, and `tfhd` or `trex` in fragments. A track that uses any protected entry is a protected stream, described through the first of them that encrypts; an index that points to no entry, or a track fragment without a `tfhd` box, may be any protected entry.
- **Encrypted samples:** a track counts as encrypted unless its key information says no sample is protected and nothing in the file says otherwise. Encspect does not prove sample by sample that encrypted tracks are partly clear. It counts a protected track as clear only if all of this holds:
  - every protected entry in use is a Common Encryption entry whose `sinf` boxes agree on a known scheme, name the original format and give `tenc` boxes that all set the default to not protected (the entries of `drms`, `drmi` and `aavd`, a scheme the project does not know, a missing `sinf` or `tenc`, or two `tenc` boxes that differ never qualify);
  - no `seig` sample group description protects, wherever it lies in the track or its fragments, in version 0, 1 or 2 of the box; one that cannot be read, or of a later version, counts as protecting;
  - there is no `senc` box, and no `saiz` or `saio` box of an encryption type or without a type, in the track or its fragments; one of these boxes that ends before the fields that say how it is laid out counts as present, and so does a `saiz` or `saio` box whose type cannot be read.

  Evidence counts wherever it lies in the file: a `tenc` box that protects, a `senc`, `saiz` or `saio` box as above, a `seig` description that protects, a `sinf` or `schm` box, and PIFF's sample and track encryption boxes (`uuid` boxes, identified by their UUIDs as Eyevinn's mp4ff (MIT) gives them, citing PIFF 1.1 sections 5.3.2 and 5.3.3; ExoPlayer confirms the sample encryption one, and MP4Box 2.2.1's box dump of `piff-scheme.m4a` names the track encryption one `PIFFTrackEncryptionBox`). A sample entry that carries a `sinf` box is a protected entry whatever its type. Evidence inside a trak box, or inside a track fragment that names exactly one existing track, is that track's; evidence anywhere else (the top level, moov, a track fragment that names no track, a missing track or more than one, a traf or moof inside a trak box) is every track's, and so is the rest of a file whose boxes stop before its end (an unknown or damaged top-level box), which is also a finding. A track fragment with more than one `tfhd` box is a finding and its runs are not placed.
  A track whose `tenc` protects by default is encrypted even if its sample groups put every sample in a clear group (MP4Box's `selectiveType="Clear"` writes such a file). The samples of an encrypted track are never handed to a codec parser: AAC, AC-3, E-AC-3 and DTS read the configuration of the sample entry (`esds`, `dac3`, `dec3`, `ddts`) without packets, and the stream shows "frames not read: encrypted"; for MPEG audio, which has no configuration, the container describes the stream from the sample entry. The duration, samples and average bitrate come from the sample tables. An info finding says so (`mp4.samples-encrypted`).
- **Sample groups:** `sgpd` and `sbgp` boxes are shown wherever they are, but they belong in `stbl` or `traf` (ISO/IEC 14496-12 8.9.2 and 8.9.3), and elsewhere they are a finding (`mp4.sample-group-misplaced`). A `sgpd` box is read as ISO/IEC 14496-12 8.9.3 lays it out: the default length from version 1, the default description index from version 2, and an entry length where the default length is 0; in version 0 a `seig` entry sizes itself. The runs and defaults are shown, not used to decide.
- **Clear protected tracks:** a Common Encryption track whose key information says no sample is protected, with nothing in the file that says otherwise, is read like any other, the stream is protected but not encrypted, and an info finding says so (`mp4.protected-samples-clear`). A run of `stsc` for chunks the chunk offset box does not have is a finding (`mp4.stsc-chunk-past-end`) and its sample description is not in use.
- **iTunes protection:** the `sinf` box of a `drms` entry holds `frma` and the atoms `user`, `key `, `iviv` and `priv` in `schi`. No public document describes their contents (MediaInfo reports only that the encryption is iTunes'), so they are shown by size.
- **Audible:** the `adrm` box of an `aavd` entry is split as FFmpeg's `mov_read_adrm` reads it: 8 bytes, a 56-byte blob, 4 bytes and a 20-byte checksum. A shorter box is a finding (`mp4.adrm-short`).
- **iTunes purchases:** the account (`apID`), purchase date (`purd`), owner (`ownr`) and store IDs are metadata items of the iTunes tag, never protection; a file with them and an ordinary `mp4a` entry is not protected.
- **Not covered:** the contents of `senc`, `saiz` and `saio` beyond their counts, the data of `pssh` boxes and the atoms of iTunes protection, PIFF's `uuid` boxes (no source at hand), item protection (`ipro`), and the encryption of video, text or metadata tracks, which the analyzer does not read.

## Reference for sample counts

- **AAC tracks:** the first sound track's samples (`stsz` or `stz2`, `stco` or `co64`, `stsc`, and `moof` and `trun` of fragments) are fed to Fraunhofer's FDK AAC decoder one by one, in file order, with the track's AudioSpecificConfig; its total at the coded stage is the reference for the stream's `samples` (see [aac.md](aac.md) and "AAC decoding by FDK AAC" in [development.md](../development.md)). A sample that is cut or outside the file is fed up to the last byte the file holds.
- **Not fed (108 files of this folder):** tracks with an `enca` sample entry (93) or another protection scheme (6), `aavd` (2), `drms` (1), `alac` (2), MP3 in MP4 (2) and files without `moov` (2). They have no reference here.
- **The gapless nodes are held to Core Audio's `ExtAudioFile`** (rollout step 5, run 41463609030): "Samples (iTunSMPB)" and "Samples (Edit List)" are compared with the reader's total converted to the core rate, the media timescale, at which the analyzer counts both. The reader applies iTunSMPB or the edit list (the edit list where both differ) and agrees with the analyzer in 5 of 6 files of this folder (52 of 52 in `aac`); `edit-list-beyond-unlisted.m4a` is `noted` (the edit list plays 44,100 units past the media's 20,480, `mp4.edit-beyond-media`; the reader reads 18,368, the media less its own default priming). A file with no gapless data reads 2,112 frames of the core rate fewer than its samples (the reader's own priming, `noted`).
- **Core Audio's converter** is fed the same samples as FDK and is the second reference of `samples` (77 totals in this folder, equal to the analyzer's in 62); it refuses every unit of the five hand-built xHE-AAC files and `usac-reserved-rate.m4a` as FDK does, outputs nothing for seven of the eight `eld-ld-sbr` files (a converter is built; `eld-ld-sbr-13.m4a` has none, `-50`, and neither has `chan-completes-reserved.m4a`), and decodes `sample-outside-mdat.m4a` to 11,264 against the analyzer's 20,480 (`noted`, the extra block unexplained).
- **Media Foundation's AAC decoder** (rollout step 6, run 41558366773) is fed the same samples as FDK and is the third decoder of the rule: 67 totals in this folder, equal to the analyzer's in 59 and to FDK's in 61 of 61. It gives no media type for the eight hand-built `eld-ld-sbr` files, `eld.m4a`, `chan-7-1-rear.m4a` (8 channels; Learn gives at most 6) and `chan-completes-reserved.m4a` (`explained` where a documented limit names it, else `noted`), is not asked for `rate-1-hz.m4a` (the probe builds no input type from its explicit sampling frequency), and outputs nothing for the five hand-built xHE-AAC files and `usac-reserved-rate.m4a`. It equals FDK in `truncated.m4a` (10,240, a frame for the cut sample) and `sample-outside-mdat.m4a` (10,240), where Core Audio's converter and the analyzer (`truncated.m4a`) or the converter alone (11,264) differ. The Source Reader applies neither iTunSMPB nor the edit list and is a witness of the coded stage; it reads 65 files to the end and equals the analyzer's `samples` in 56.
- The check is `AacOfficialDecodersTests`; the figures, the run and the differences are in `official-decoders.json` (FDK and the comparison in run 41558366773, Core Audio in the same run and Media Foundation in the same run; see "AAC, AC-3 and E-AC-3 decoding by Core Audio" and "AAC decoding by Media Foundation" in [development.md](../development.md)).

## FLAC

An `fLaC` sample entry that holds a `dfLa` box goes to the [FLAC](flac.md) codec parser with the box's metadata blocks as the first packets, one block each, and then the samples, one frame each, as Matroska hands over its CodecPrivate's blocks. The blocks' nodes go under the `dfLa` box in the movie box, and the frames and the statistics under the track's samples. The entry's channel count, bit depth and sample rate are compared with the STREAMINFO block's (see "Findings").

## Dolby TrueHD

An `mlpa` sample entry goes to the [Dolby TrueHD](truehd.md) codec parser with its samples, one access unit each. The `dmlp` box has no version and flags; the codec parser reads its 10 bytes (the format information of the first major sync, the 15-bit peak data rate and 32 reserved bits) as nodes under the box and compares them with the first major sync of the stream (`truehd.dmlp-differs`; a shorter box is `truehd.dmlp-short`). FFmpeg writes the entry's sampling rate as a 32-bit integer, where the field holds a 16.16 fixed-point number: the field reads as a fraction of a hertz, and the entry's rate is taken as the integer when its integer part is 0.

## PCM

A track whose sample entry states how its samples are laid out goes to the codec parser for PCM samples (codec ID `pcm-samples`, in the WAV project; the decoder is `pcm`, as for WAV and AIFF), with the layout as `CodecConfiguration.Pcm` and the bytes the track holds as `DataBytes`:

- **`ipcm` and `fpcm`** (ISO/IEC 23003-5): integers of 16, 24 or 32 bits, and floats of 32 or 64 bits; the `pcmC` box gives the bits and, in bit 0 of its format flags, whether the bytes are little-endian. The entry's own sample size field is not the sample's (ffmpeg writes 16 for every entry), so it is not compared.
- **QuickTime's entries:** `sowt` (16-bit little-endian), `twos` (8 or 16 bits, big-endian), `raw ` (8-bit unsigned), `in24`, `in32`, `fl32` and `fl64` (big-endian unless an `enda` box in the entry's `wave` box says little-endian), and `alaw` and `ulaw`. `lpcm` of sound description version 2 is read from its format flags (float, big-endian, signed integer) where its samples are packed, interleaved and one sample frame to a packet.
- **The samples** are counted from the bytes the track holds, whole sample frames of one sample for every channel; the packets are the track's bytes in slices of at most 64 KiB, read only where the decoder runs for measurements or output, so analyzing a file reads none of them. Bytes at the end that do not fill a sample frame are `pcm.partial-sample-frame`.
- **The stream** has the statistics a WAV file's has (sample frames, duration, rate, channels, layout, bits, sample format, byte order, bitrate); the channels and rate are those of the sample entry, and a `chnl` or `chan` box gives the layout.
- **Not read:** an entry whose layout is not stated or not whole bytes in packed samples (`ipcm` without a `pcmC` box, `lpcm` with aligned or non-interleaved samples), an entry of more than 65,535 channels (what WAV's channel field holds; QuickTime's version 2 description can state up to 2^31 - 1), and the samples of an encrypted track.
- **Not covered:** a QuickTime track of uncompressed sound whose sample size atom states a sample size of 1 and counts sample frames. Apple's QuickTime File Format Specification (2001-03-01, "Sound Media"; `qtff_specs.py` pins it) says that a version 0 sound sample is an uncompressed sample and that the sample tables "documented uncompressed samples", but not what size the sample size atom states for one; the files at hand (ffmpeg's) state the sample frame's size, so the track's bytes are taken as the tables give them and a size that is no whole number of sample frames is `mp4.pcm-sample-size-differs`.

## Apple Lossless

An `alac` sample entry that holds an `alac` box (the magic cookie) goes to the [ALAC](alac.md) codec parser with its samples, which reads them frame by frame. An entry without the box stays at container level (`mp4.codec-not-analyzed`), and an encrypted track hands over the cookie only.

## Channel layout

The codec's layout counts. The chan and chnl boxes complete a stream whose codec states no layout.

- **chan** (QuickTime, Core Audio's AudioChannelLayout): a layout tag named and decoded from Apple's constants in CoreAudioBaseTypes.h, a channel bitmap in the WAVE channel mask's order, or a description per channel with its label, flags and coordinates.
- **chnl** (ISO/IEC 14496-12, version 0): the stream structure, a ChannelConfiguration of ISO/IEC 23091-3 with its omitted channels, or a speaker position per channel of the sample entry, with azimuth and elevation for an explicit one, and the object count.
- In both, Ls and Rs are the back pair unless the layout also has rear surrounds or a back center, which make them the side pair, as for other formats ([aiff.md](aiff.md#channel-layout), [architecture.md](../architecture.md#channel-layout)); in chnl these are ISO/IEC 23091-3's positions 4 and 5 beside 8, 9 or 10.
- The container's layout completes the codec's only where the channel counts agree. One that names other speakers is a warning (`mp4.channel-layout-differs`), also where a mono AAC core meets a stereo container, since implicit parametric stereo is read from the blocks and a core without it is mono.

## Encoder detection

The container's metadata (©too, QuickTime's ©swr, in an item list or in `udta`) names the writer as written (a ©too item counts only if its data atom is of a text type: UTF-8, UTF-16, S/JIS or their sort variants; the first text of a `udta` atom counts), with low confidence: QuickTime defines ©swr as the software that generated the movie, and no Apple specification defines ©too, so both go to the writer, and the encoder comes from the stream. Text that is ffmpeg's muxer version (`Lavf…`) is the writer in any case, and a writer name is cut at 64 characters (FAAC 3.0's tool atom, below, at 160), and a libavcodec encoder ID (`Lavc…`) in either atom is an encoder claim. Encoding Params and iTunSMPB are shown but name neither. An ID32 box's TSSE frame is the encoder's, as in any ID3v2 tag.

FAAC 3.0's front end writes its settings after its version, as a ©too item (git build, as the fixtures `aac/faac-3.0*` were made):

- **Text:** "FAAC 3.0.0 (faac-3.0), ABR 128kbps, 44100Hz, cutoff 19293Hz, LC": the rate or mode, the sample rate, the cutoff and the profile always, the other settings (`stereo L/R`, `no TNS`, `no PNS`, `drc music (ref -23.00 LUFS)`) only where they differ from the defaults; none with `--no-encoder-info`.
- **Shown:** the writer, whole up to 160 characters where the text has the shape of that atom (a version and a parenthesized tag, then the settings), with low confidence; any other text is cut at 64.
- **Not tested:** a build without `.git`, which may omit the tag.

Apple's AudioToolbox is named from the layout of its files (see [AAC](aac.md)):

- the DecoderConfigDescriptor's stream type byte has its reserved bit clear (0x14, shown as "reserved bit 0"), where ISO/IEC 14496-1 sets it;
- with an sbtd box (the source bit depth, shown as a box of its own) in the audio sample entry, the encoder is named, "Apple AAC encoder (AudioToolbox)", with medium confidence: the box records the PCM source of an encode;
- with a free box before mdat that puts the audio data on a 4,096-byte boundary, the writer is named, "Apple AudioToolbox", with low confidence, whether or not there is an sbtd box.

Apple's writer adds the sbtd box to M4A and M4B files, not to MP4 or 3GP files. Sound Check adds a `udta/ludt/tlou` loudness box to the track, and a freeform iTunNORM item. A remux by other software drops the signs. The layout is the writer's: afconvert's `-d 0` copies the packets of another file as they are (run 4), and the writer gives every copy the padding, and the stream type byte 0x14 when the source is ADTS (an fdkaac stream copied that way gets the writer Apple at low confidence and no encoder; ffmpeg's and FAAC's keep their version text and are named by it as the encoder, with the writer Apple next to it), but never the sbtd box. An M4A source keeps its own esds, with the stream type byte 0x15, so its copy shows no layout and is not named. afconvert writes an iTunSMPB and no Encoding Params or ©too.

## Articles

- **Articles:** `iso-base-media-format`, `mp4-sample-tables`, `fragmented-mp4`, `edit-lists-and-priming`, `itunes-metadata`, `quicktime-user-data`, `flac-in-mp4`, `truehd-in-mp4`, `pcm-in-mp4`.
- **Shared with other formats:** `channel-layouts`, `gapless-playback`, `encoder-detection`, `id3v2`, `sound-check`.
- The chan and chnl boxes point to `channel-layouts`, which MPEG audio and AAC share.
