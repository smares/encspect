---
id: ultrasonic-band-power
title: Ultrasonic band power
related: dsd-to-pcm, spectral-cutoff, spectrogram, measurements
references: Encspect design, docs/design/dsd-to-pcm.md and docs/design/spectral-analysis.md
---
**The problem.** Content above 20 kHz hardly shows in the spectral cutoff, which looks for an edge, and a flat floor or a rising noise has none. The band power says how much power the average spectrum holds above 20 kHz.

**How it works.** The average spectrum has 512 rows from 0 Hz to half the sample rate. The figure sums the power of the rows in 20 to 40 kHz and in 40 to 80 kHz, each row counted with the part of it inside the band, and gives the power in decibels, where 0 dB is the power of a full-scale sine, for the combined spectrum and for each channel. A row is the mean power of its bins, so each row is multiplied by its number of bins (and the window's gain of 1.5 is divided out) before they are summed: the same signal reads the same at 96 kHz and at 192 kHz. A band is given only where the top of the search reaches its upper edge: every stream at 88.2 kHz or more has the first band and every stream at 176.4 kHz or more both; for converted DSD the top of the search is the edge of the passband.

**What it shows.** How much power lies in each ultrasonic band, whatever its source: content, noise shaped by a modulator, the floor of a resampler, or noise a decoder fills in where a format codes only its level ([noise substitution](noise-substitution), as in DTS 96/24). It is a figure, with a unit and a basis, and says nothing about where the audio came from. Compare it with the level of the audio band in the same spectrum.
