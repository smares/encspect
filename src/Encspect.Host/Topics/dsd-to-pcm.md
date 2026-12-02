---
id: dsd-to-pcm
title: DSD to PCM conversion for the measurements
related: wavpack-dsd, spectral-cutoff, ultrasonic-band-power, loudness, sample-peak-and-true-peak, measurements
references: Encspect design, docs/design/dsd-to-pcm.md; Kaiser 1974; Crochiere and Rabiner 1975; Schreier and Temes, Understanding Delta-Sigma Data Converters, 2005
---
**The problem.** The measurements read PCM, and DSD is one bit per sample at 2,822,400 samples a second or more. The host converts the bits into PCM only to measure them; nothing is played or exported.

**How it works.** A multistage decimation filter turns the bits into 32-bit float samples at 176.4 kHz (192 kHz for the 48 kHz family of DSD rates), whatever the DSD rate from DSD64 to DSD1024. The first stage works on the bits and decimates by 8; halfband stages decimate by 2 down to the output rate. The passband runs to 80 kHz (87.07 kHz at 192 kHz), the stopbands are at least 140 dB, and the arithmetic is in integers, so the result is the same on every platform. A run of ones converts to +1.0, a run of zeros to -1.0 and the pattern 0x55 to exactly 0.

**What you see in a file.** The Measured line says "converted from DSD64 to 176.4 kHz, passband to 80 kHz", and the record names the filter's version. A sigma-delta modulator pushes its quantization noise above the audio band, so the spectrum rises towards the passband's edge; where and how far depends on the modulator. The figures that search toward Nyquist (the spectral cutoff and the others) stop at the passband's edge, since above it lie the filter's transition and the aliases mirrored from above it. Levels, loudness and true peak are measured over the whole passband, noise included, so a quiet passage can read louder than its audible content; the [ultrasonic band power](ultrasonic-band-power) shows the noise beside them. Bit-depth usage and clipping runs are not measured, since they would describe the converter's rounding. The first and last 0.3 ms of a stream, and the same beside a gap, are withheld as "filter edge".

**Where it is specified.** The design is in Encspect's docs; the filters are Kaiser-window designs with the stage structure of a multistage decimator.
