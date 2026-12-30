# ALAC (Apple Lossless)

The frames of an Apple Lossless track that a container stores: MP4 and M4A (`alac` sample entries) and Matroska (`A_ALAC`), through the "alac" codec parser (`src/Encspect.Formats.Alac`). ALAC has no file format of its own for the analyzer to open: CAF files, which Apple's tools write, wait for a CAF parser. The frames are decoded (below) for the measurements and for a front end that asks for the samples; the format stores no checksum over its samples, so there is nothing to verify ([decoders.md](../design/decoders.md)).

Sources: Apple's ALAC reference implementation (https://github.com/macosforge/alac, commit `c38887c5c5e64a4b31108733bd79ca9b2496d987`, Apache License 2.0) and its `ALACMagicCookieDescription.txt`. The walk follows `ALACDecoder.cpp` and `ag_dec.c`, and the decoder `dp_dec.c` and `matrix_dec.c`; both carry Apple's notice ([`THIRD-PARTY-NOTICES.md`](../../THIRD-PARTY-NOTICES.md)). FFmpeg 6.1.1 and 8.0.1, MediaInfo 26.01 and Apple's `afconvert` are black boxes: they write and read the test files, and FFmpeg's `alac.c` was not read ([decoders.md](../design/decoders.md), decision 10).

## What is read

- The magic cookie, from the `alac` box in the sample entry (MP4) or the CodecPrivate (Matroska):
  - the 24-byte ALACSpecificConfig: frame length, compatible version, bit depth, the Golomb parameters `pb`, `mb` and `kb`, channels, `maxRun`, the largest frame in bytes, the average bitrate and the sample rate;
  - the 24-byte channel layout info that follows it for more than two channels (a Core Audio layout tag, which the report names);
  - the older forms: the same inside an `alac` atom of 36 bytes, and with a `frma` atom before it and a terminator atom after it.
- Every frame (one packet each), walked to the bit:
  - the elements (single channel, channel pair, LFE, data stream, fill and end) with their instance tags and their 12 reserved bits;
  - the header flags: a partial frame's sample count, the bytes shifted out of every sample, and the escape flag (samples stored uncompressed);
  - for a compressed element, `mixBits` and `mixRes`, and for each channel the prediction type, the filter shift, the adaptation factor and the coefficients;
  - the residuals, walked with the adaptive Golomb code of `ag_dec.c` (`Residuals` in `FrameWalker.cs`) to find where each element ends: the long prefix (a value stored whole) and the zero runs are counted. The walk must consume exactly the packet's bytes; the reference decoder stops after the cookie's channels and needs no end tag.
- Limits: the report keeps at most 2,097,152 frames as records (`Records.MaxEntries`), 4,096 of them with their elements as nodes and 64 elements to a frame, 8 of them fill or data stream elements (`Records.MaxDetailedFillElements`; the rest of such a frame is one Further Elements node); the rest are counted (`alac.entries-limit`) and still walked. Large files use compact records, not one node per field.

## Reported

- **Units counted:** each frame whose first byte is in the file counts the samples its first element states, at most the cookie's frame length, or the frame length (4,096 in the fixtures) where that element is not read; a sample the container cut reads the count its first element states where the header is in the bytes present. A frame that cannot be read (`alac.frame-overrun`, `alac.element-unknown`, `alac.element-invalid`, `alac.residual-invalid`, `alac.element-reserved-bits`), or that the container says is cut, is also reported as Lost Samples (a cut sample is not read, declares the cookie's frame length and is in no frame count, size or bitrate) (and the stream's `lostSamples`); a cookie the walk refuses for every frame (`alac.tuning-invalid`) is a configuration refused as a whole and loses nothing; a frame with no byte counts nothing.
- Nodes: the cookie and its fields (with the layout the tag names), then each frame with its elements and their fields as nodes with bit positions, each with a description and, where one exists, a background article (`alac`, `alac-prediction`, `alac-adaptive-golomb`, `mid-side-stereo`, `wasted-bits`, `channel-layouts`).
- Stream: codec "Apple Lossless", sample rate, channels (with the layout where the cookie states one), bits per sample, samples (the sum of the frames' samples), duration, average and per-frame bitrate with its distribution, and the bitrate mode (variable where the frame bitrates differ, `IsVbr`).
- Statistics: the frames, partial and uncompressed frames, the elements by kind, channel pairs by their stereo coding (left/right, left/side, mid/side or a weighted mix, by `mixBits` and `mixRes` as `matrix_dec.c` reconstructs them), and tallies of the prediction types, filter orders, predictor shifts, weight factors and shifted bytes, the zero runs and long prefixes, and the bytes of fill and data stream elements.
- **Compression Ratio**, a statistics node ("Lowest", "Overall" and "Highest", in percent) and the series "Compression Ratio" and "Compression Ratio Over Time" (percent, concept `bitDistribution`, sharing the x of "Bitrate"): the coded size over the size of the audio as PCM, the bitrate over the stream's sample rate times channels times bits per sample. The bitrate series carry the concept `bitDistribution` and the quantity "Bitrate".
- Series: the numeric series "Highest Predictor Order" (concept `prediction`, unit "order", the highest number of coefficients among the channels of the frame's compressed elements, at the frames that have one, as FLAC's linear predictor order), and the bitrate per frame and per second, and category series of the element coding (compressed or uncompressed) and of the pair coding per frame (the four codings of the tally, and an unused "Side/right stereo" between left/side and mid/side, which ALAC never writes since the second channel of a pair is always left minus right, so that the categories and their colors are those of FLAC and Dolby TrueHD), each category named by the tally entry it counts.

## Verification

ALAC stores no checksum, so no figure is compared and the verdict stays unknown. The decoder declares no checksum, so `--verify` alone opens no session and reads no sample (the verification says the decoding was not asked for); `--measure` and output decode. The decoded samples are checked outside the analyzer: `crosscheck_alac_fixtures.py` compares the hash of each channel that Apple's `alacconvert` and FFmpeg decode with the encoder's input, and `crosscheck_alac_pcm.py` compares the analyzer's PCM with `alacconvert`'s sample by sample ([development.md](../development.md)).

## Channel layout

- The cookie states a channel count (1 to 8) and, for more than two channels, a Core Audio layout tag. ALAC's eight tags are named with their speakers (`100<<16|1` mono, `101<<16|2` left/right, `113<<16|3` center, left, right, and so on); other tags go through the shared Core Audio table. A layout that describes another count than the cookie is `alac.channel-layout-differs` and the report gives the count only.
- The elements per channel count are Apple's: 1 is a single channel element, 2 a pair, 3 a single and a pair, 4 a single, a pair and a single, 5 a single and two pairs, 6 a single, two pairs and a single, 7 one more single, 8 a single and three pairs and a single. The walk does not require this order. An LFE element (tag 3) is read as a single channel element.
- The channel mode of two channels is "Joint stereo" where "Stereo Coding" counts a channel pair that is not left/right, else "Stereo". Where no frame is read it is "Stereo".

## Routes

- MP4: a track whose sample entry is `alac` and holds an `alac` box (the cookie) is handed to the codec parser with the cookie and the samples, also when it is protected and encrypted (the frames are then not read: `AreSamplesEncrypted`). An entry with no `alac` box has no cookie to hand over and stays at container level (`mp4.codec-not-analyzed`).
- Matroska: `A_ALAC` with its CodecPrivate. A track without one is `alac.cookie-missing` and its frames are counted, not read.
- A payload handed in one piece is `alac.payload-not-analyzed`: a frame is a packet.

## Damage

- The cookie: shorter than the configuration (`alac.cookie-too-short`), a compatible version other than 0 (`alac.compatible-version`), a frame length of 0 or above 1,048,576 samples (`alac.frame-length-invalid`), a bit depth other than 16, 20, 24 and 32 (`alac.bit-depth-invalid`), channels outside 1 to 8 (`alac.channels-invalid`), a sample rate of 0 (`alac.sample-rate-zero`), a layout of another channel count (`alac.channel-layout-differs`), bytes after what the description defines (`alac.cookie-extra`, Info), no cookie in Matroska (`alac.cookie-missing`). Where a field makes a frame unreadable the report says so and does not read the frames.
- The frames:
  - the walk runs out of the packet (`alac.frame-overrun`) or stops before its end (`alac.frame-underrun`), or the last channel has no end tag (`alac.end-missing`);
  - an element tag with no syntax (`alac.element-unknown`: the program and coupling channel elements), a header the decoder refuses (`alac.element-invalid`: 3 shifted bytes or a sample width of no bits or above 32), reserved header bits that are not 0 (`alac.element-reserved-bits`: the reference decoder refuses the frame, so it is unreadable with no samples; in an element after the cookie's channels, which the decoder does not read, the walk goes on), a compressed element with a maximum Golomb parameter `kb` that defines no code (`alac.tuning-invalid`), a run of zeros past the element's samples (`alac.residual-invalid`);
  - more or fewer channels than the cookie states (`alac.channels-exceed`, `alac.channels-missing`), elements of one frame with different sample counts (`alac.element-samples-differ`), a partial frame longer than the frame length (`alac.partial-frame-too-long`; the frame is counted with the frame length, so that the frames after it keep their places);
  - an uncompressed element that also states shifted bytes, which the decoder ignores (`alac.escape-shifted`, Info).
  - a frame larger than the maximum frame size the cookie states (`alac.frame-larger-than-stated`).
- Anything the reference decoder refuses ends the walk of that frame; the rest of the file is read. Findings carry a count and point to the first element they occurred in.
- No input throws: the walk stops with a fault and the finding says where.
- ALAC stores no checksum, but a frame that is read and shows what none of the encoders of Encspect's test files writes is taken as damaged: it is decoded and written as read, and the measurements leave it out as withheld samples ("damaged data"). That is bytes after the end tag or no end tag, more or fewer channels than the cookie states, elements of differing or too long sample counts, reserved bits or a fault in an element the decoder does not read, and a sample outside the bit depth. An uncompressed element that states shifted bytes does not count.
- A frame in Matroska whose Cluster or Segment CRC-32 fails is decoded and written as before, but the measurements leave its positions out as withheld samples ("checksum failed"). ALAC stores no check of its own and keeps no audio state across frames, so only the frame is withheld; elsewhere no ALAC frame is protected ([the design](../design/damaged-units.md#as-built-pull-request-5)).

## Encoder detection

- From the containers' claims only: the MP4 writer's tool atom and Matroska's WritingApp and MuxingApp, weighed by the host's writer detection with low confidence. Two claims that name different software are `alac.writer-claim-differs`, and software known to write another format is `alac.writer-other-format`.
- The frames name no encoder and the analyzer applies no rule to them. Observed in Encspect's test files, and not used by the analyzer: Apple's `afconvert` and `alacconvert` write filters of 4 and 8 coefficients only, with prediction type 0, and `maxRun` 255; `alacconvert` leaves `maxFrameBytes` and the average bitrate at 0, `afconvert` states them; FFmpeg 6.1.1's encoder writes filters of 4 to 6 coefficients at its default compression level, `maxRun` 0, a `maxFrameBytes` of the raw frame's size plus 4 (16,388 for 16-bit stereo) and the average bitrate of the input's PCM, and at compression level 0 stores every frame uncompressed with `pb`, `mb` and `kb` of 0. FFmpeg's encoder takes 1, 2, 4, 5, 6 and 7 channels (it mixes 3 down to two and 8 down to seven) and 16-bit and 24-bit input (a 32-bit input becomes a 24-bit stream).

## lossyWAV output

- **What was checked:** ALAC's shifted bytes (whole bytes of each sample coded apart; "Bytes Shifted") are a different mechanism from lossyWAV's zeroed bits, which are not whole bytes. The two 24-bit stereo noise-floor files (see [tta.md](tta.md#lossywav-output)) coded with Apple's `alacconvert` (CAF copied into an M4A file by `ffmpeg -c copy`) and with FFmpeg's ALAC encoder (`scripts/fixtures/check_lossywav_coders.py`):
  - `alacconvert`, before lossyWAV and after: 154,278 and 154,474 bytes, 124,725 and 124,636 bytes; FFmpeg: 150,944 and 151,026 bytes, 126,115 and 126,254 bytes.
  - Every element of a 24-bit stream states one shifted byte, before and after lossyWAV: the shift does not follow the zeroed bits.
- **Fixture:** `external-alacconvert-24-stereo-lossywav.m4a` (124,706 bytes, Apple's `alacconvert` with the CAF copied into M4A by MP4Box, as the other `alacconvert` fixtures), made by `scripts/fixtures/make_external_alac_fixtures.py` from the samples of the committed lossyWAV fixture `flac/external-lossyflac-floor-44k.flac` (the input kind `lossywav-floor-44k` of `flac_signal.py`, decoded by `flac_model.py`); its manifest and golden are committed.
- **What Encspect reports:** the same as for any ALAC track, and with `--measure` the levels and the zeroed low bits of the decoded samples.
- **No claim:** nothing in the frames names lossyWAV.

## Decoding

- **What is decoded:** the frames of the "alac" codec parser, to 16, 20, 24 and 32-bit integer samples in the stream's channel order (`Encspect.Formats.Alac.Decoding`, ID `alac`), for the measurements and for an output sink. The decoder is registered in the host and opens only where a front end asks for measurements or output.
- **Where the syntax is read:** the parser's walk of each frame stores the residuals, the uncompressed samples and the prediction parameters of the elements in the buffers the session lends; the decoder reads the bits of the shifted bytes only. A frame the walk did not store is walked by the decoder with the same code and charged 16 units a byte.
- **What the decoder adds** (`dp_dec.c`, `matrix_dec.c`, `ALACDecoder.cpp`):
  - the adaptive predictor of each channel, with its first-order stage for a nonzero prediction type and the first-order difference of order 31, wrapping on 32 bits as the C code does;
  - the undoing of the mixing of a channel pair (the left/side, mid/side or weighted coding that `mixBits` and `mixRes` state);
  - the shifted bytes put back below the samples of 24-bit and 32-bit streams. For 16 and 20 bits Apple's decoder ignores them, and so does this one.
- **Output:** 20-bit samples are written as 20-bit integers (Apple's decoder left-justifies them in three bytes).
- **Samples outside the bit depth:** the channels of a pair are coded one bit wider than the depth, so a stream can state samples outside it (no encoder does).
  - As for [FLAC](flac.md#decoding), such a sample is written as its low bits, sign-extended, which is what Apple's decoder writes for 16, 20 and 24 bits (it stores those bytes); at 32 bits there is nothing to leave.
  - One `alac.sample-out-of-range` warning per stream counts the samples and points at the frame of the first. The frame is left out of the measurements ("damaged data").
  - Fixtures: `built-samples-out-of-range` (24 bits with a shifted byte), `-16` (a weighted mix) and `-20` (`make_alac_fixtures.py`), whose samples `alacconvert` decodes to the same values.
- **Departure from Apple's decoder:** for a 32-bit channel pair with a mixing resolution other than 0 and no shifted bytes, Apple's `unmix32` ORs in the 16-bit halves of whatever its shift buffer holds (the buffer shares memory with the predictor's residuals, and the code does not check `bytesShifted`); this decoder outputs the plain value. Apple's encoder always shifts 2 bytes at 32 bits and FFmpeg writes no 32-bit stream, so only a crafted file differs. Frames are placed by their position in the stream; a frame that cannot be decoded leaves a gap, counted as not decoded.
- **A frame whose walk fails after the cookie's last channel is decoded:** Apple's decoder stops reading once the cookie's channels are decoded, so an unknown tag or a cut element after them is never read. The parser reports the fault but does not count the frame as unreadable or its samples as lost, and the decoder decodes it (`built-element-unknown-after-channels`, `built-frame-overrun-after-channels`).
- **A frame is not decoded** (`decode.frame-invalid`, in addition to the parser's finding) where its elements cover fewer channels than the cookie states, where its elements state different sample counts, or where an element states more samples than the cookie's frame length (Apple's decoder reads past its buffers there). Where the walk fails (`alac.frame-overrun`, `alac.element-unknown` and the others) the frame is unreadable and not handed to the decoder.
- **Not decoded** (`decode.not-possible`): a cookie shorter than the configuration, a compatible version above 0, a frame length of 0 or above 1,048,576, a bit depth other than 16, 20, 24 and 32, channels outside 1 to 8, a sample rate of 0 (Encspect's refusal: Apple's decoder ignores the rate, but the PCM format needs one), and a stream without a cookie.
- **Work:** per sample of each channel `DecodeWork.ForSample`; per tap of the predictor 4 units, one more tap for a nonzero prediction type; 4 units a sample where bytes were shifted; an allowance of 16,384 units a byte of ALAC data, twice what a silent frame costs ([decoders.md](../design/decoders.md#as-built-alac)).
- **Memory:** the session lends one frame of the cookie's frame length per channel (at most 2^20 samples of 8 channels); the decoder holds one more output of the same size.

## Not covered

- CAF files.
- 20-bit streams against Apple's decoder: `alacconvert` decodes them but writes `channels * 2.5` bytes a frame of 3-byte samples, so the cross-check compares them with FFmpeg's.
- The program and coupling channel elements (tags 5 and 2), which the reference decoder refuses.
- Channel layouts other than the cookie's.

## Articles

- **Articles:** `alac`, `alac-adaptive-golomb`, `alac-prediction`.
- **Shared with other formats:** `mid-side-stereo`, `wasted-bits`, `channel-layouts`.
