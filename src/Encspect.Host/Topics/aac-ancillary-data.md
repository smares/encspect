---
id: aac-ancillary-data
title: MPEG4_ancillary_data in AAC
related: aac-dynamic-range-control, aac-raw-data-blocks, dialogue-normalization, mpeg-d-drc
references: ISO/IEC 14496-3:2019 Tables 4.12 and 4.132 to 4.141, 4.5.2.14; ETSI TS 101 154 V2.7.1 Annex C.4.2.13, C.4.2.14, C.5
---

**The problem.** A broadcaster sends one multichannel program to many receivers: some play 5.1, some only stereo, some in a noisy room. The decoder needs the mix levels for a stereo downmix, a compression value and the time of the frame. The AAC syntax has fields for part of this (dynamic_range_info, and the matrix mixdown of the program config element), and the DVB broadcast specifications (ETSI TS 101 154, Annex C.5) define one carrier for all of it.

**How it works.** MPEG4_ancillary_data (Table 4.12 of 14496-3, used by DVB) puts them in the bytes of a data stream element, the element that decoders otherwise skip. It starts with the sync byte 0xBC and two bits that say MPEG-4 audio data, then the Dolby surround mode, the DRC presentation mode and the stereo downmix mode. Five status bits announce what follows: the center and surround mix levels in steps of 1.5 dB, a compression value, two timecodes and an extension with more downmix levels, global gains and an LFE level, closed by a second sync byte 0xBD. The compression value is a gain from 48.164 dB down to -48.166 dB, a lower one meaning more compression. The element's instance tag is that of the first audio element it applies to. A value stays valid until it is sent again. The presentation mode says which of the two a receiver applies at the target level of -23 dB (ETSI TS 101 154, C.5.4): with mode 1 both are sent and the compression value is applied; with mode 2, dynamic_range_info is applied to stereo and multichannel output and the compression value only to a mono downmix.

**What you see.** A data stream element whose bytes start this way shows its fields under "MPEG4 Ancillary Data", each with its value in dB; any other data stream element keeps its bytes. The statistics count the elements, the stated compression values, presentation modes and mix levels. The series "Compression Gain" has a point for each block whose compression is on. All of it is what the file's creator wrote: nothing is applied, and a value that breaks the syntax is a finding.
