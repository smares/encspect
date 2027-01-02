---
id: latm-loas
title: LATM and LOAS, the multiplex of MPEG-4 audio
related: adts, audio-specific-config, aac-object-types, frame-sync, crc, sbr, usac
references: ISO/IEC 14496-3 1.6.3.10, 1.7; ETSI TS 101 154 6.4.1
---

**The problem.** A raw AAC access unit states neither its length nor how to decode it. [ADTS](adts) solves that with a header that can only name a few object types. Broadcast needs all of them, among them [SBR](sbr) signaled in the [configuration](audio-specific-config), the error resilient and low delay types and [USAC](usac).

**LATM.** The low-overhead multiplex puts access units into elements (AudioMuxElement). An element either carries a StreamMuxConfig, with the full AudioSpecificConfig, or one bit that says to keep the one before, so a receiver can join the stream at the next configuration. Payload lengths are sums of bytes, 255 meaning that more follows. The multiplex can hold several programs and layers, several subframes per element and other data.

**LOAS.** The synchronization layer makes the elements findable in a byte stream: AudioSyncStream puts the 11-bit sync word 0x2B7 and a 13-bit length before each. DVB allows this form only, with one program, one layer and one subframe.

**Bits, not bytes.** An element starts with a single bit, so the payloads begin anywhere in a byte. The analyzer shows their fields at the bit positions they have in the file.

**Configuration length.** In version 0 nothing states how long the AudioSpecificConfig is: its own syntax has to be read to the end before the rest can be found. Version 1 states the length.

**What you see.** The frames with their sync word, length and configuration, and the stream of access units with the figures of AAC.

**Limits of the analyzer.** The first layer of the first program is read. Access units sent in chunks and the frame lengths of the speech coders are named and not read, and a change of the configuration ends the reading.
