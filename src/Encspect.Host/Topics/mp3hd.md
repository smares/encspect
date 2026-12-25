---
id: mp3hd
title: mp3HD
related: id3v2, encoder-detection
references: Thomson's patent US 8,731,946 (the file format of a codec named hd3, taken to be mp3HD); readme of the mp3HD tools 1.5.0; no public specification
---

**The problem.** MP3 discards parts of the sound permanently. A lossless format keeps everything, but files of it do not play on an MP3 player.

**How it works.** mp3HD, released in March 2009 by Thomson and Fraunhofer, is both at once: an ordinary MP3 stream and, beside it, the data that restores the original samples exactly. That data sits in the [ID3v2](id3v2) tag, so an MP3 player skips it and plays the MP3 stream. Thomson's patents describe a decoder that does not use the MP3 decoder's output but works from the MP3 stream's frequency values and adds a coded difference. The encoder's readme limits the input to 16 bits, mono or stereo, at 32, 44.1 or 48 kHz, so a frame before other audio, such as MPEG-2 Layer III, Layer II or a FLAC stream, probably does not belong to it, which the analyzer reports as a warning. No known encoder writes mp3HD together with MP3 Surround or MP3+V, so that combination is a warning too. A tag editor that drops the frame leaves a plain MP3.

**What you see.** In Encspect's test files, made with the mp3HD encoder 1.5.0, the tag is ID3v2.4, lies before the MP3 frames and holds one frame with the ID XHD3. The analyzer names the frame and shows its size, and states its share of the file and its average bitrate. No public description of the data's layout was found, so it is not decoded: the format, the figures and the measurements of the file are those of the MP3 stream, which is lossy. Whether the lossless data still belong to the MP3 stream cannot be checked.
