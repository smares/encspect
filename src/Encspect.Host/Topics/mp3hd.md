---
id: mp3hd
title: mp3HD
related: id3v2, encoder-detection
references: Thomson's patent US 8,731,946 (the file format of a codec named hd3, taken to be mp3HD); readme of the mp3HD tools 1.5.0; no public specification; the clean-room description
---

**The problem.** MP3 discards parts of the sound permanently. A lossless format keeps everything, but files of it do not play on an MP3 player.

**How it works.** mp3HD, released in March 2009 by Thomson and Fraunhofer, is both at once: an ordinary MP3 stream and, beside it, the data that restores the original samples exactly. That data sits in the [ID3v2](id3v2) tag, so an MP3 player skips it and plays the MP3 stream. A decoder does not use the MP3 decoder's output: it works from the MP3 stream's frequency values and adds a coded difference. The encoder's readme limits the input to 16 bits, mono or stereo, at 32, 44.1 or 48 kHz, so a frame before other audio, such as MPEG-2 Layer III, Layer II or a FLAC stream, probably does not belong to it, which the analyzer reports as a warning. Nor does any known encoder write it with MP3 Surround or MP3+V, so that is a warning too. A tag editor that drops the frame leaves a plain MP3.

**What you see.** In Encspect's test files, made with the mp3HD encoder 1.5.0, the tag is ID3v2.4, lies before the MP3 frames and holds one frame with the ID XHD3. The analyzer shows the data's header, which states the number of samples of the original and the sizes of the MP3 stream and of the lossless data, and the table of frame sizes, which serves only to find a place again: at most 100 entries, each the sum over a group of frames. It also reads each lossless frame and compares the check stored for each of its two granules with the one computed from the MP3 frame's lines and the coded difference. That shows whether the data belong to these MP3 frames and where they are damaged; it does not cover the decoded samples. No specification of the layout is published. Where the data belong, the analyzer decodes them: the stream is reported as mp3HD, lossless, and its figures and measurements are those of the restored audio, with the MP3 frames' figures under "Core". The check does not cover the decoded samples, so the verification never reads as verified.

An ID3v2 tag holds at most 268,435,455 bytes, which an hour of audio can exceed. The encoder 1.5.0 then ends the whole file there without a message. The table, laid out for the source before encoding, can show it; a file whose tag ends near the limit gets a finding.
