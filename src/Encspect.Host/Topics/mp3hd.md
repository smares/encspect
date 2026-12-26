---
id: mp3hd
title: mp3HD
related: integer-mdct, id3v2, encoder-detection, verification
references: Thomson's patent US 8,731,946 (the file format of a codec named hd3, taken to be mp3HD); readme of the mp3HD tools 1.5.0; no public specification; the clean-room description
---

**The problem.** MP3 discards parts of the sound permanently. A lossless format keeps everything, but files of it do not play on an MP3 player.

**How it works.** mp3HD, released in March 2009 by Thomson and Fraunhofer, is both at once: an ordinary MP3 stream and, beside it, the data that restores the original samples exactly. That data sits in the [ID3v2](id3v2) tag, so an MP3 player skips it and plays the MP3 stream. A lossless decoder does not use the MP3 player's output: it scales the MP3 stream's frequency values, maps them to the lines of an [integer MDCT](integer-mdct), adds a coded difference and turns the sum back into samples. The first 961 samples are the codec's delay and are not output.

The encoder's readme limits the input to 16 bits, mono or stereo, at 32, 44.1 or 48 kHz. A tag before other audio, such as MPEG-2 Layer III or a FLAC stream, or before MP3 Surround or MP3+V, is therefore reported with a warning.

**What you see.** In Encspect's test files (mp3HD encoder 1.5.0) the tag is ID3v2.4, lies before the MP3 frames and holds one frame with the ID XHD3. Its header states the original's number of samples and the sizes of both parts; a table of at most 100 entries gives the sizes of groups of lossless frames, which serves to find a place again. Each granule of a lossless frame stores a check of the MP3 frame's lines and the difference. It shows whether the data belong to these MP3 frames and where they are damaged; it does not cover the decoded samples, so the stream never reads as verified. Where the data belong, the stream is reported and measured as mp3HD, lossless, with the MP3 frames' figures under "Core".

**Editing a file.** A tag editor that drops the frame leaves a plain MP3. Cutting or re-encoding the MP3 frames separates them from the data. An ID3v2 tag holds at most 268,435,455 bytes, which an hour of audio can exceed; the encoder 1.5.0 then ends the whole file there without a message, and a file whose tag ends near the limit gets a finding.
