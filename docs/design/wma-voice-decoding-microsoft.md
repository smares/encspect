# Windows Media Audio Voice: Microsoft's output against the decoding supplement

The details behind "What Microsoft's output showed" in [wma-voice-decoding.md](wma-voice-decoding.md#what-microsofts-output-showed). Written on 2026-11-30 by the author of that supplement, from run 46400567394 of `windows-wma-decode.yml` (branch `ci/wma-voice-pcm`, commit 09f224dba).

## The run

- Windows Server 2025 (build 26100.33828), Media Foundation's Source Reader with `WMSPDMOD.DLL` 10.0.26100.33438 ("WMSpeech Decoder DMO"), the probe of `scripts/fixtures/windows/WmaDecodeProbe`.
- **PCM:** the Source Reader's samples of the six `external-windows-wmavoice-*.wma` fixtures and of `voice-config-denoise.asf`, written as floats. The decoder's own output type is 16-bit PCM: every value is a multiple of 1/32,768, and the 16 kbit/s speech fixture has 75 samples at full scale where FFmpeg's output reaches 1.13.
- **Records:** what the Source Reader and the decoder used directly (fed one media object at a time) did with all 35 Voice fixtures.
- **Alignment:** every read starts at time 0 with sample 0, and there is no priming. The comparisons below take the lag of the highest correlation within ±600 samples; it is 0 for ffmpeg 6.1.1's output on all six fixtures.

## The six Windows fixtures

Signal-to-difference ratio of Microsoft's output against three decodes, and the difference's RMS and peak in units of 1/32,768 (LSB):

| Fixture | FFmpeg 6.1.1 (ffmpeg binary) | 5.1.4 reading of the denoise filter | no postfilter |
| --- | --- | --- | --- |
| 16 kbit/s, 16 kHz, speech | 23.2 dB, RMS 518, peak 7,485 | 19.1 dB, RMS 825, peak 7,286 | 20.1 dB, RMS 739, peak 10,762 |
| 16 kbit/s, 16 kHz, tones | 22.5 dB, RMS 600, peak 5,292 | 19.6 dB (lag −1), RMS 835, peak 10,980 | 20.8 dB, RMS 730, peak 6,053 |
| 4 kbit/s, 8 kHz, speech | 15.1 dB, RMS 703, peak 5,844 | 11.3 dB, RMS 1,096, peak 8,040 | 14.3 dB, RMS 770, peak 6,861 |
| 5 kbit/s, 8 kHz, speech | 19.2 dB, RMS 441, peak 5,493 | 14.2 dB, RMS 785, peak 6,352 | 17.1 dB, RMS 566, peak 6,726 |
| 5 kbit/s, 8 kHz, tones | 18.1 dB, RMS 955, peak 12,302 | 17.0 dB (lag −1), RMS 1,087, peak 14,433 | 16.6 dB, RMS 1,128, peak 6,392 |
| 8 kbit/s, 8 kHz, speech | 18.6 dB, RMS 477, peak 5,471 | 15.0 dB, RMS 717, peak 5,025 | 19.5 dB, RMS 428, peak 6,822 |

- The second and third columns are the supplement's throwaway decoder (which matches ffmpeg 6.1.1 at 60 to 116 dB on these files) with the 5.1.4 reading, and with the postfilter left out.
- **The 5.1.4 reading is farther from Microsoft's output than the 6.1.1 reading on every fixture,** by 1.1 to 5.0 dB. The 6.1.1 reading is the closest on five of the six; on the 8 kbit/s fixture (the one with tilt correction) leaving the postfilter out is 0.9 dB closer.
- **No reading matches.** The best is 15 to 23 dB. The first samples of each file agree to about 10⁻⁴ (−0.0013, 0.0031, −0.0032 against −0.0014, 0.0031, −0.0031 at the start of the 16 kHz tone fixture), and the outputs diverge within the first frame.
- **By frame type** (the 16 kHz speech fixture; the 5 kbit/s speech fixture in brackets): hardcoded frames 22.2 dB (25.1) with FFmpeg 6.1.1 against 23.7 (28.4) without the postfilter; frames with a block pitch and pulse sets 23.2 (13 to 16) against 20.1 (13 to 15); frames with a frame pitch 9 to 25 (5 kbit/s, by type) against 10 to 18.
- **By band:** the difference is broadband, 18.6 to 24.7 dB in every band up to 8 kHz on the 16 kHz speech fixture; on the 8 kbit/s fixture 21 to 22 dB below 500 Hz and 7 to 9 dB above 2 kHz with the postfilter, 15 to 16 dB without.
- **Not a postfilter alone:** a linear filter of 41 taps fitted anew for each superframe (by least squares, from FFmpeg's unfiltered synthesis output to Microsoft's) reaches only 22.5 dB (16 kHz speech) and 24.7 dB (8 kbit/s). A difference confined to a postfilter that is linear over a superframe would fit far better, so part of it lies in the excitation or the synthesis. Which part is not determined.
- **The denoise filter's own effect** in the 6.1.1 reading is 18.6 to 23.8 dB (the output with and without it); removing it moves the distance to Microsoft's output by at most 0.1 dB on the 8 kbit/s and 16 kHz speech fixtures and 1.3 dB on the 5 kbit/s speech fixture.

## The denoise strength of 12

`voice-config-denoise.asf` (8 kHz, DC level 9, random excitation fields, strength 12, which FFmpeg refuses): Microsoft outputs 2,880 samples. Against the throwaway decoder with strengths 0, 6 and 11 the ratio is 2.7 to 3.0 dB (correlation 0.69 to 0.72), without the denoise filter 3.2 dB, without the postfilter 5.3 dB (correlation 0.84). On a stream of random fields the decoders diverge too far for the strength's gains to show; which gains Microsoft uses is not determined.

## Records of the other fixtures

The Source Reader stops at the first failed read; the decoder fed directly goes on with the next media object.

| Fixture | Microsoft's decoder | ffmpeg (9.0.2, the run's) |
| --- | --- | --- |
| `voice-11k-two-blocks`, `voice-16k-independent`, `voice-8k-residual`, `voice-config-unreachable`, `voice-superframe-exact-fill` | decoded whole, the same sample counts | the same |
| `voice-config-denoise` | decoded (strength 12) | refused |
| `voice-config-overlap` (four types in a group) | refused at the input type (0x80004005) | decoded, 5,760 samples |
| `voice-config-align`, `-extra`, `-rate`, `-rate-low`, `-size`, `-table` | refused at the input type (0x80004005; `-size` 0x80040205) | refused |
| `voice-lsp-flag-changes` (a valid stream whose packets change the residual LSP flag) | objects 3, 5 and 7 fail, the others decode: 8,460 samples | 11,340 |
| `voice-invalid-superframes` | objects 1, 3 and 5 fail: 7,680 | 10,080 |
| `voice-spillover` | object 4 fails: 7,200 | 7,200 |
| `voice-cache-overflow` | object 2 fails, object 1 gives 1,504 samples: 8,224 | 5,280 |
| `voice-object-dropped` | object 1 fails: 7,200 | 7,680 |
| `voice-object-dropped-blocks` | object 1 fails: 3,840 | 6,240 |
| `voice-object-not-whole` | object 5 fails: 7,680 | 7,680 |
| `voice-object-short` | objects 3 to 12 fail: 1,920 | 8,160 |
| `voice-object-remainder-first` | objects 1 to 5 fail: 1,440 | 8,160 |
| `voice-object-headerless-start` | every object fails: 0 | 4,800 |
| `voice-object-skip-kept` | objects 2 and 3 fail: 480 | 960 |
| `voice-object-start-in-lead`, `-superframe-in-lead` | objects after the first fail: 960 | 2,880 |
| `voice-packet-header` | every object fails: 0 | stops with an error, nothing |
| `voice-truncated` | the cut last object gives nothing: 10,760 | 10,760 |

- Where Microsoft's decoder fails an object, it outputs nothing for it and decodes the next object; it never outputs part of an object that fails.
- On `voice-lsp-flag-changes` the residual LSP flag differs from the packet before in objects 1, 3, 4, 5, 7, 9, 10 and 11; Microsoft's decoder fails 3, 5 and 7 and decodes the others. What makes those three fail is not determined from the counts.
- These are the walk's questions, which [wma-voice-format.md](wma-voice-format.md) covers; the plan's damaged-input item takes them from these records.
