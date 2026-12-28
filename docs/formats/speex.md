# Speex

Speex in [Ogg](ogg.md).

## What is read

- the header (speex_header.h), every field, with findings for:
  - a size other than 80, an undefined mode, a frame size that is not the mode's;
  - a bit-stream version other than 4 (speexdec refuses it), channels other than 1 or 2, a sample rate of 0 or less, frames per packet outside 1 to 10;
  - a version ID other than 1 (a warning above 1, since speexdec refuses it), and reserved fields that are not 0;
  - extra headers are shown;
- the frames of every packet: the submodes of the narrowband, wideband and ultra-wideband layers, in-band requests, and the parameters of each layer (the entropy pass, in every analysis):
  - narrowband: the line spectral pair indexes, the open-loop pitch, the pitch coefficient of the forced-pitch submodes, the global gain, the pitch and pitch gain index of each subframe, the gain correction and the codebook entries of the innovation (two codebooks in submode 7);
  - wideband and ultra-wideband layers: the two line spectral pair indexes, and for each subframe the gain and the codebook entries with their signs (two codebooks in submode 4);
  - the intensity stereo requests (balance and energy ratio);
  - the bits each layer's parameters take are exactly those its submode fixes (libspeex's `bits_per_frame`), which `SpeexSyntaxTests` holds for every submode on random data;
- the granule positions:
  - speexenc and ffmpeg write the samples coded up to a page's last packet less the encoder's lookahead (40, 143 and 349 samples in narrowband, wideband and ultra-wideband); the last page's may be smaller, where the input ended;
  - the first position gives the delay (libspeex's lookahead is assumed where the last page holds the only one), every later one must agree with it, and the last gives the end trimming;
  - the samples are the coded samples less both, which equals the last granule position, and a gap re-anchors;
  - speexdec writes a different count where its trimming, which uses the decoder's lookahead, does not cancel out; the cross-check models it;
- the samples of each packet, from the header's frames per packet and the frame size: an empty packet, a packet whose frames break the syntax and a packet the container cut count them and are counted again as Lost Samples; a packet with fewer frames than the header gives, and no fault, counts the frames it holds;
- the sizes and bitrates cover the packets the container hands over whole; a cut packet counts in the samples only;
- the comments, through the [Vorbis comment](../tags/vorbis-comments.md) parser.

## Reported

- **Bitrate Mode** (the mode the stream or its container states where it states one (the nominal bitrates of AC-3 and of DTS without extension substreams, 0x7FF in ADTS, the variable flag of ASF), else variable or constant by the units' own bitrates, unknown for one unit) and **Bitrate Distribution** (the units' bitrates counted in ranges of 32 kbps, with each range's share), beside the minimum and maximum bitrate. The header's vbr flag states a variable mode when it is 1; a clear flag states nothing (speexenc and ffmpeg leave it unset in ABR), so the packets' own bitrates decide. The stream's `isVbr` (JSON, the GUI's VBR) follows the same decision, so the stream and the statistic agree; there is no separate `IsVbr` statistic.
- the delay, end trimming and duration;
- bitrates and packet sizes;
- the frames of each submode, as the tallies "Narrowband Submodes", "Wideband Submodes" and "Ultra-Wideband Submodes" and as ordered category series of the same names: one unit per packet with a value per frame, a wideband or ultra-wideband layer a frame lacks counted as "No wideband layer" or "No ultra-wideband layer", the first category of the ordered series; each category has its own description (the bits per frame or layer its submode takes), and the nine narrowband submodes outrun the eight steps of a ramp, so the GUI draws the last in the flat gray "Other" (see the palette in the design); a packet the container cut has no value;
- the bitrate of every packet and per second;
- "Coded Bandwidth": the lowest, most common and highest under the statistics, a numeric series with a value per frame and "Coded Bandwidth Over Time": the top of the frame's highest layer, half the sample rate with all of the mode's layers and half of that for each layer the frame lacks (libspeex 1.2.1, `sb_decode`);
- the coding graphs, from the parameters the entropy pass reads of each frame:
  - category series, with a tally each under the statistics: "Narrowband Line Spectral Pairs, First Stage", "Lower Half 1", "Lower Half 2", "Upper Half 1" and "Upper Half 2" (the five codebooks of the narrowband quantizer; the low-rate submodes send the first stage, lower half 1 and upper half 1), "Wideband Line Spectral Pairs, Stage 1" and "Stage 2", and the same two for the ultra-wideband layer: one unit per packet with a value per frame, the 64 entries "Index 0" to "Index 63", a frame without the stage holding no value; "Pitch Coding" ("Coded Pitch" for the submodes that code each subframe's lag, "Open-Loop Pitch" for those that use the frame's one value); and "Pitch Gain Index" (128 entries) and "Gain Correction Index" (8), with a value for each subframe;
  - numeric series at the packet's offset (the four subframes of a frame share it): "Pitch" (samples, the lag of each subframe, 17 to 144, anchored to "Pitch Coding", in the unit and on the axis of WMA Voice's and GSM 6.10's "Pitch"); "Excitation Gain" (dB, the frame's global excitation gain, which scales the excitation; not MPEG audio's or AAC's quantizer "Global Gain"), "Wideband Gain" and "Ultra-Wideband Gain" (dB, the gain of each subframe of a layer of submode 1); and "Wideband Gain Index" (index, the gain of each subframe of a wideband layer of submodes 2 to 4);
  - the gains in dB are those libspeex 1.2.1 defines by a formula: the excitation gain is exp(q / 3.5) in amplitude for its 5-bit index q (20 log10(e) / 3.5 = 2.48 dB a step, 0 dB at index 0), a layer of submode 1 exp(0.125 (q - 10)) (1.09 dB a step), as coded: the decoder divides the latter by the layer's filter ratio afterwards. They are rounded to 0.01 dB from integers. The other gains are codebooks the decoder reads, so they stay indexes: the pitch gain (32 entries in submodes 2 to 4 and 128 in 5 to 7), the gain correction (1 bit in submodes 3 and 4, 3 bits in 5 to 7) and the wideband gain of submodes 2 to 4 (4 bits); an index compares between frames of the same kind of submode.;
  - for each in-band stereo request, "Stereo Balance" (dB, the left channel's energy over the right's, positive where louder on the left, 1.09 dB a step of the request's exponent) and "Stereo Energy Ratio" (percent, the mono mix's energy over the two channels' together), anchored to "Stereo Parameters", which points to the intensity stereo article. A request is shown at the packet it came in; only the last request before a frame counts, as the decoder applies it;
  - a packet of 64 frames holds 256 subframe values, one more than the 254 a unit of a category series codes: the last 2 go uncoded while the tallies and the series' counts still include them;
  - a packet the container cut has no points. The parameters are kept as 32 bytes a frame until the series are built.

## Channel layout

Mono or stereo: two channels are intensity-coded stereo, which decodes to left and right. The channel mode of two channels is "Joint stereo" where packets carry the intensity stereo requests (code 9), else "Stereo".

## Memory

- Speex packets are small (70 bytes at 28 kbps), so what is kept per packet matters as much as the audio.
- Without the coding graphs a packet keeps an 8-byte record (its length and first frame), 4 bytes per frame and its two values of the per-packet bitrate series, whose x values are the packets' offsets, so the records keep no offset of their own: 30 bytes in all, plus its share of the 56-byte page records.
- The coding graphs read 32 bytes of figures for each frame and 8 bytes for each stereo request while the stream is read, and release them when the series are built. What the series keep, for a frame of narrowband submode 7 (the most): the pitch lags and the global gain as numeric series (8 bytes a value, the x values shared where the points are the same) and the line spectral pair, pitch gain and gain correction indexes as category series (a byte a value). Measured on linux-x64: 126 bytes kept and 161 peak per packet in all (bounds 220 and 260 in `MemoryTests`, which leave room for macOS on arm64); a frame of a cheaper submode keeps less.
- The packets' bytes and `MappedBytes` are not kept once the codec has read them.
- Measured before the coding graphs, on a 196 MB file of 2.74 million packets: the report kept 81 MB and the heap peaked at 91 MB; the process peaked at 285 MB, of which the collector's allocation budget is about 110 MB on the test machine (174 MB with `DOTNET_GCgen0size` at 16 MB); the CSV took 3.5 s.
- A 202 MB MP3 of 482,000 frames peaks at 247 MB on the same machine.
- Storing the per-packet series as 32-bit values would save 8 more bytes per packet, but needs `Series` to accept them, a contract change.

## Encoder detection

- **Encoder:** speexenc, from its vendor string ("Encoded with Speex 1.2.1") with the header's version agreeing (high), or libspeex from the header's version string, which libspeex writes whatever program encodes (low).
- **Encoder, too:** ffmpeg, from an ENCODER field that is its libavcodec ID ("Lavc60.31.102 libspeex"), with medium confidence (bit-exact, without a version: "Lavc libspeex", shown "FFmpeg (Lavc libspeex)"). A vendor string that names speexenc wins over it. An ID of another codec's encoder never becomes the encoder, stays as evidence under it, as does an own ID that a vendor string outranks (every ENCODER field is weighed, not the first), and is `speex.encoder-other-format`. A bit-exact ffmpeg writes "ffmpeg" as the vendor string, which names the writer "FFmpeg".
- **Writer:** a vendor string that is ffmpeg's muxer version ("Lavf60.16.100") and any other ENCODER field. Two claims that name different software are `speex.writer-claim-differs`, and software known to write another format is `speex.writer-other-format`.

## Not covered

- The pitch coefficient of the forced-pitch submodes (1 and 8) and the innovation codebook entries are read and reach the decoder, but are not graphed: an entry is an address in a table with no unit ([coding-graphs.md](../design/coding-graphs.md#speex)).
- The gains that libspeex defines by a codebook (the pitch gain, the gain correction and the wideband gain of submodes 2 to 4) are indexes, not decibels: turning them into decibels takes the decoder's tables, which the parser may not read.
- In-band requests other than the stereo parameters are skipped by their sizes (the standard handlers' and the user handler's); what they ask is counted, not applied. libspeex applies them only where an application registers a handler, and speexdec registers the stereo one only.
- Bits after the frames the header gives per packet: decoders never read them, so they are shown as ignored data and are no finding (only a complete extra frame is `speex.extra-frames`).
- A wideband layer before a frame of a narrowband stream is skipped as libspeex 1.2.1 skips it (submodes 1 to 4); submode 0 and 5 to 7 make that decoder read the layer again and report a corrupt stream, which is `speex.frame-invalid`; only the layers it skips count for `speex.wideband-layer-in-narrowband`.
- A stream whose first granule position comes only after 1 MiB of packets (or 512): the decoder starts with the range trimmed from 0 and gets the real delay only at the end, so what the measurements keep of those first packets is not checked against the delay (crafted streams only).

## Decoding

- **Scope:** narrowband, wideband and ultra-wideband, mono and in-band stereo, as libspeex 1.2.1's fixed-point decoder (`--enable-fixed-point`) decodes them, with the perceptual enhancer on, as speexdec decodes: bit for bit its 16-bit output ([the cross-check](../development.md#speex-decoding)). Codec ID `speex`; the stream stores no checksum, so the decoder runs where `--measure` or the library's output sink asks for the samples.
- **A stream the decoder refuses:** a mode other than 0 to 2, a bit-stream version other than 4 or a version ID above 1 (speexdec refuses them too), or a sample rate of 0 or less; the verification says it cannot be decoded.
- **The parser reads the coded bits:** the entropy pass lends the decoder the parameters of every frame (`SpeexLayout`: 200 integers a frame) and the decoder reads no coded bit. A packet is walked a second time, into the lent buffers, when it is handed to the decoder.
- **Output:** 16-bit integers, one or two channels. The stereo decoder expands the mono frame by the last stereo request's balance and energy ratio with the smoothing of libspeex's `speex_decode_stereo_int`. A header that names a channel count above 1 is decoded as stereo, as speexdec does (a count of 0 or less reads as 1, as libspeex's `speex_packet_to_header` clamps it). A stereo request with no frame after it in its packet (a crafted stream; speexenc writes one before every frame) is dropped with the packet, where libspeex's handler carries the balance into the next packet: the one place the output may differ from libspeex's.
- **Comfort noise:** submode 0 frames and the discontinuous transmission of the sub-band layers use libspeex's generator (`speex_rand`, seed 1000 per decoder) in the order libspeex draws from it, and restart at the seed after a gap.
- **Trims:** the granule positions give the range `[delay, delay + Samples)` of the coded stage (the delay and the end trimming above): the first packets wait for the first granule position (at most 512 packets or 1 MiB of them, then a delay of 0 is assumed, which is what the report's samples count from when no position comes; where nothing is decoded no packet's bytes are held at all) and the last four for the end of the stream, so that the trims reach them before they are decoded.
- **Gaps and withheld output:** a packet the walk cannot read, an empty one and one the container cut are lost, and the packet after them follows a gap. The decoder then starts over as at the beginning of the stream (libspeex conceals a lost packet with `nb_decode_lost`; the analyzer decodes nothing it did not read) and does not write the first 20 frames of 20 ms. A stream that begins with a gap is written from its first frame. Measuring starts again only once the decoder is known to give what an undamaged decode gives ([the design](../design/measured-bound.md#recursive-decoders-trial-decoders-that-must-agree)): two trial decoders run beside it, started from a reset with a loud disturbance in their memories, and both have to agree with it within 1 least significant bit for 100 ms (blocks that peak under 256, and frames without a submode, do not count), and again after each of two further disturbances of about 1. Two memories are not judged by agreement: the decoder carries the least and greatest possible value of the running mean of submode 1 and of the smoothed stereo gains. What only some frames write, such as the high band's level under discontinuous transmission, gets values of its own in the trial decoders while the last such frame was not decoded where they agree. The reason is "after a gap". The span is decoded three times. **This is tested, not proven**: in steady voiced audio a small difference can settle on one of several courses instead of dying out, so no proof is possible short of a reset. With one further disturbance in place of two, cuts in encodes of decaying notes were measured up to 56 least significant bits off. What was tested, and what it gave, is in [the design](../design/measured-bound.md#recursive-decoders-trial-decoders-that-must-agree). Steady tones can leave out the rest of a file, and so can a stream that stays under 256.
- **Packets whose container check fails:** a packet with a byte on an Ogg page whose CRC fails is decoded and written as before, so the decoded PCM and the samples decoded stay as they are, but the measurements leave its positions out as withheld samples ("checksum failed"). The decoder keeps its state, and the audio after the packet stays withheld until the trial decodes agree, as after a gap. Speex stores no check of its own, so the page CRC is the only one that protects a packet ([the design](../design/damaged-units.md#as-built-pull-request-5)).
- **Not decoded:** a frame libspeex's arithmetic cannot decode (a division by zero in the sub-band layer's filter ratio, which crashes libspeex; the enhancer's and the stereo expansion's divisors cannot reach zero) is `decode.frame-invalid`, and the decoder starts over at the next packet.

## Articles

- **Articles:** `speex-modes`, `speex-excitation`, `line-spectral-pairs`, `speex-enhancer`.
- **Shared with other formats:** `vorbis-comments`, `encoder-detection`, `bitrate-modes`, `granule-position`.
