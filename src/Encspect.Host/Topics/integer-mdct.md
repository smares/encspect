---
id: integer-mdct
title: Integer MDCT
related: mp3hd, block-switching
references: ISO/IEC 14496-3:2019, subpart 12 (MPEG-4 SLS), for the integer MDCT of a lossless coder; the clean-room description, for mp3HD's
---

**The problem.** A transform codec turns blocks of samples into frequency values with a modified discrete cosine transform (MDCT). In floating point, results are rounded, and two implementations can round differently. That is harmless for lossy audio and fatal for a lossless coder, which must return every sample exactly.

**How it works.** An integer MDCT takes integers to integers and can be undone exactly. It is built from lifting steps: each step changes one value by adding a rounded function of another value that stays as it is. Because that other value is still there afterwards, the decoder computes the same rounded number and subtracts it, whatever the rounding was. A rotation, the building block of a fast MDCT, can be written as three such steps.

Exactness needs more than the structure. Encoder and decoder must compute every rounded number alike, so the sines, the order of the steps and the rounding of each are part of the format.

**What you see in a file.** Nothing of the transform is stored. A file holds the coded difference between the transform's values and what a lossy layer already gives; the analyzer runs the inverse transform to get the samples back.

**Where it is used.** MPEG-4 SLS adds lossless layers to AAC on an integer MDCT. mp3HD uses one with MP3's 576 lines a granule ([mp3HD](mp3hd)); no specification of it is published.
