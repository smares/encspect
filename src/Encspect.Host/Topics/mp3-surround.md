---
id: mp3-surround
title: MP3 Surround
related: ancillary-data, mp3pro, mpeg-multichannel, encoder-detection
references: mp3guessenc (MP3 Surround detection); Encspect's test files (the element, encoder 1.5); no public specification
---

**The problem.** Surround sound needs five or six channels, but players, portable devices and existing files expect stereo.

**How it works.** Fraunhofer's MP3 Surround, introduced around 2004, mixes the 5.1 channels down to stereo and codes that downmix as an ordinary MPEG-1 Layer III stream at 44.1 or 48 kHz. Alongside, it extracts a compact description of the spatial image, how the channels relate in level and correlation band by band, and stores it in the [ancillary data](ancillary-data) of every frame. An MP3 Surround decoder uses that description to spread the downmix back over 5.1 channels; any other decoder plays the stereo downmix. The same approach, spatial audio coding, was later standardized as MPEG Surround.

**What you see.** No specification of the extension data is public. In Encspect's test files each frame's data form an element: the pattern 0xCF3, a length in bytes and a CRC-12 over the rest. The analyzer recognizes MP3 Surround by these elements: at least eight whose checksum holds, wherever in a frame's ancillary data they lie, or else the pattern and a fitting length in three quarters of the frames. It shows an Enhancement node with the bytes and their data rate, and names Fraunhofer's MP3 Surround encoder where the data are written as that encoder writes them. It checks each CRC and shows the size and rate of the elements, without the padding behind them; a length that runs past the frame or a CRC that differs is a finding. What the CRC protects is not decoded, so only the stereo downmix is. The [MPEG-2 multichannel extension](mpeg-multichannel) of Layer II follows the same idea of a playable stereo base, in a standardized way.

**Other extensions.** No known encoder writes [mp3PRO](mp3pro) or [MP3+V](mp3v) into the same stream. Where joined files carry two, elements with a right checksum name it, and a finding counts the other's frames.
